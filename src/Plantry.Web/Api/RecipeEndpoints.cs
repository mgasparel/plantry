using Plantry.Identity.Services;
using System.Security.Claims;
using Microsoft.AspNetCore.Mvc.Rendering;
using Plantry.Recipes.Application;
using Plantry.Recipes.Domain;
using Plantry.SharedKernel;
using Plantry.Web.Intake;
using Plantry.Web.Recipes;

namespace Plantry.Web.Api;

internal static class RecipeEndpoints
{
    public static void MapRecipeEndpoints(this RouteGroupBuilder v1)
    {
        var recipes = v1.MapGroup("/recipes").WithTags("Recipes").RequireAuthorization();
        recipes.MapGet("", BrowseAsync).Produces<RecipeBrowseResponse>();
        recipes.MapGet("/editor", (RecipeEditorService editor, CancellationToken ct) =>
            EditorAsync(null, editor, ct)).Produces<RecipeEditorResponse>();
        recipes.MapGet("/search", (Guid? excludeId, string? q, RecipeEditorService editor, CancellationToken ct) =>
        {
            editor.Id = excludeId;
            return editor.SearchRecipesAsync(q, ct);
        });
        recipes.MapGet("/check-conversion", (Guid? productId, Guid? defaultUnitId, Guid fromUnitId,
            RecipeEditorService editor, CancellationToken ct) =>
            editor.CheckConversionAsync(productId, defaultUnitId, fromUnitId, ct));
        recipes.MapPost("/suggest-tags", (SuggestTagsRequest input, RecipeEditorService editor, CancellationToken ct) =>
            editor.SuggestTagsAsync(input.ProductIds, input.AppliedTagNames, ct));
        recipes.MapPost("/reconcile-pending", async (ReconcilePendingCooks reconciler, CancellationToken ct) =>
            new ReconciledCooks((await reconciler.ExecuteAsync(ct)).ReconciledLineCount));
        recipes.MapPost("", (RecipeSaveRequest body, RecipeEditorService editor, IRecipeRepository repository, CancellationToken ct) =>
            SaveAsync(null, body, editor, repository, ct)).Produces<SavedRecipe>(201).ProducesProblem(422);

        var recipe = recipes.MapGroup("/{id:guid}");
        recipe.MapGet("", DetailAsync).Produces<RecipeDetailResponse>().ProducesProblem(404);
        recipe.MapGet("/photo", PhotoAsync).Produces<byte[]>(200, "image/jpeg", "image/png", "image/webp", "image/heif").ProducesProblem(404);
        recipe.MapGet("/editor", (Guid id, RecipeEditorService editor, CancellationToken ct) =>
            EditorAsync(id, editor, ct)).Produces<RecipeEditorResponse>().ProducesProblem(404);
        recipe.MapPut("", (Guid id, RecipeSaveRequest body, RecipeEditorService editor, IRecipeRepository repository, CancellationToken ct) =>
            SaveAsync(id, body, editor, repository, ct)).Produces<SavedRecipe>().ProducesProblem(422);
        recipe.MapPut("/rating", (Guid id, RecipeRatingRequest body, ClaimsPrincipal user, RecipeDetailService service, CancellationToken ct) =>
            RateAsync(id, body.Stars, user, service, ct)).Produces<RecipeRatingView>().ProducesProblem(422);
        recipe.MapDelete("/rating", (Guid id, ClaimsPrincipal user, RecipeDetailService service, CancellationToken ct) =>
            RateAsync(id, 0, user, service, ct)).Produces<RecipeRatingView>();
        recipe.MapPost("/archive", ArchiveAsync).Produces(204).ProducesProblem(409);
        recipe.MapPost("/shop", ShopAsync).Produces<RecipeShopResponse>().ProducesProblem(422);
        recipe.MapGet("/diet-nudge", NudgeAsync).Produces<RecipeNudgeResponse>();
        recipe.MapPost("/diet-nudge", ResolveNudgeAsync).Produces(204);
        recipe.MapGet("/cook", CookAsync).Produces<RecipeCookResponse>().ProducesProblem(404);
        recipe.MapPost("/cook", CommitCookAsync).Produces(204).ProducesProblem(422);
    }

    private static Guid UserId(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : Guid.Empty;

    private static IResult Missing() => ApiProblem.Create(404, "Recipe not found", "Recipe not found.", "not_found");
    private static IResult Invalid(string detail) => ApiProblem.Create(422, "Invalid recipe", detail, "invalid_recipe");

    private static IResult Failure(Error error)
    {
        if (error == Error.NotFound) return Missing();
        if (error == Error.Unauthorized) return TypedResults.Forbid();
        return Invalid(error.Description);
    }

    private static async Task<IResult> BrowseAsync(
        string? q, Guid? tagId, bool? soon, string? scope, string? sort, bool? desc,
        ClaimsPrincipal user, RecipeBrowseService browse, DisplayCurrencyAccessor currency, CancellationToken ct)
    {
        var data = await browse.BrowseAsync(q, tagId, soon ?? false, sort, desc ?? true, scope, UserId(user), ct);
        return TypedResults.Ok(new RecipeBrowseResponse(data.Rows,
            data.AllTags.Select(tag => new RecipeOption(tag.Id.Value, tag.Name)).ToList(),
            data.CookableCount, data.ActiveRecipeCount, await currency.GetAsync(ct)));
    }

    private static async Task<IResult> DetailAsync(
        Guid id, int? servings, ClaimsPrincipal user, RecipeDetailService service, CancellationToken ct)
    {
        if (!await service.LoadDetailAsync(id, UserId(user), servings, ct)) return Missing();
        var recipe = service.Recipe;
        var card = service.FulfilmentCard;
        var groups = recipe.IngredientGroups.Select(group =>
            new RecipeGroup(group.Heading, group.Items.Select(row => row switch
            {
                IngredientRowView direct => new RecipeRow(direct.Item, null),
                InclusionRowView inclusion => new RecipeRow(null, inclusion),
                _ => throw new InvalidOperationException("Unknown ingredient row."),
            }).ToList())).ToList();

        return TypedResults.Ok(new RecipeDetailResponse(recipe.Id, recipe.Name, recipe.DefaultServings,
            recipe.CookTimeMinutes, recipe.Source, recipe.HasPhoto, recipe.Tags, groups, recipe.DirectionBlocks,
            recipe.Fulfillment.Overall, recipe.Cost, recipe.MissingPriceIngredients, service.DisplayCurrency,
            service.Rating, card.MissingButton, card.AllButton, RecipePantrySummary.From(recipe.Fulfillment)));
    }

    private static async Task<IResult> PhotoAsync(
        Guid id, HttpResponse response, RecipeDetailService service, CancellationToken ct)
    {
        var photo = await service.PhotoAsync(id, ct);
        if (photo is null) return Missing();
        response.Headers.CacheControl = "private, no-cache";
        response.Headers.XContentTypeOptions = "nosniff";
        response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
        return TypedResults.File(photo.Content, photo.ContentType, lastModified: photo.UpdatedAt);
    }

    private static RecipeOption[] Options(IEnumerable<SelectListItem> items) =>
        items.Select(item => new RecipeOption(Guid.Parse(item.Value!), item.Text!)).ToArray();

    private static async Task<IResult> EditorAsync(Guid? id, RecipeEditorService editor, CancellationToken ct)
    {
        editor.Id = id;
        if (!await editor.LoadAsync(ct)) return Missing();
        return TypedResults.Ok(new RecipeEditorResponse(editor.Input, editor.OriginalServings, editor.HasPhoto,
            editor.TagSuggestionEligible, editor.IncludedByNames, editor.ServingUnitId, Options(editor.UnitOptions),
            Options(editor.TagOptions), Options(editor.LocationOptions), Options(editor.CategoryOptions),
            editor.GroupOptions.Select(group => new RecipeOption(Guid.Parse(group.Id), group.Name)).ToList()));
    }

    private static async Task<IResult> SaveAsync(Guid? id, RecipeSaveRequest body, RecipeEditorService editor,
        IRecipeRepository repository, CancellationToken ct)
    {
        if (id is { } existing && await repository.GetByIdAsync(RecipeId.From(existing), ct) is null) return Missing();
        var input = body.Input;
        if (input is null || string.IsNullOrWhiteSpace(input.Name) || input.DefaultServings < 1 ||
            input.Lines is null || input.Inclusions is null || input.TagIds is null || input.NewTags is null ||
            input.Lines.Any(line => line is null) || input.Inclusions.Any(row => row is null) ||
            input.NewTags.Any(tag => tag is null) || !Enum.IsDefined(input.ScaleMode))
            return Invalid("Provide a recipe name, servings and ingredients.");

        using var stream = body.Photo is null ? null : new MemoryStream(body.Photo);
        IFormFile? photo = null;
        if (stream is not null)
        {
            var format = ReceiptImageSignature.DetectFormat(body.Photo);
            if (format is null) return Invalid("Choose a JPEG, PNG, WebP or HEIF photo.");
            photo = new FormFile(stream, 0, stream.Length, "photo", "recipe." + format)
            {
                Headers = new HeaderDictionary(),
                ContentType = "image/" + format,
            };
        }

        editor.Id = id;
        editor.Input = input;
        var saved = await editor.SaveAsync(photo, true, ct);
        if (saved is not null)
            return id is null ? TypedResults.Created($"/api/v1/recipes/{saved.Id}", saved) : TypedResults.Ok(saved);
        if (editor.ConversionRequiredOrdinals.Count > 0)
            return TypedResults.Problem(statusCode: 422, title: "Conversion required", detail: editor.SaveError,
                extensions: new Dictionary<string, object?>
                {
                    ["errorCode"] = "needs_conversion", ["ordinals"] = editor.ConversionRequiredOrdinals,
                });
        return Invalid(editor.SaveError ?? "Could not save this recipe.");
    }

    private static async Task<IResult> RateAsync(
        Guid id, int stars, ClaimsPrincipal user, RecipeDetailService service, CancellationToken ct)
    {
        if (stars is < 0 or > 5) return Invalid("Select a rating from 1 to 5.");
        var userId = UserId(user);
        if (userId == Guid.Empty) return TypedResults.Forbid();
        var result = await service.RateAsync(id, userId, stars, ct);
        return result.IsSuccess ? TypedResults.Ok(result.Value) : Failure(result.Error);
    }

    private static async Task<IResult> ArchiveAsync(
        Guid id, ArchiveRecipe archive, IRecipeRepository repository, CancellationToken ct)
    {
        var recipeId = RecipeId.From(id);
        var result = await archive.ExecuteAsync(recipeId, ct);
        if (result.IsSuccess) return TypedResults.NoContent();
        if (result.Error.Code != "Recipes.IncludedByOthers") return Failure(result.Error);
        var parents = await repository.GetIncluderIdsAsync(recipeId, transitive: false, ct);
        var names = await repository.GetRecipeNamesByIdAsync(parents.ToList(), ct);
        return TypedResults.Problem(statusCode: 409, title: "Recipe in use", detail: result.Error.Description,
            extensions: new Dictionary<string, object?>
            {
                ["errorCode"] = "archive_blocked", ["includers"] = names.Values.Order().ToList(),
            });
    }

    private static async Task<IResult> ShopAsync(
        Guid id, RecipeShopRequest body, RecipeDetailService service, CancellationToken ct)
    {
        if (body.Mode is not ("all" or "missing") || body.Servings < 1) return Invalid("Choose a mode and servings.");
        var result = await service.ShopAsync(id, body.Servings, body.Mode == "all", ct);
        if (result.IsFailure) return Failure(result.Error);
        var card = result.Value;
        return TypedResults.Ok(new RecipeShopResponse(card.MissingButton, card.AllButton, card.Summary!));
    }

    private static async Task<IResult> NudgeAsync(Guid id, bool? ripple, IRecipeRepository repository,
        DietTagNudgeService nudges, CancellationToken ct)
    {
        var recipeId = RecipeId.From(id);
        if (await repository.GetByIdAsync(recipeId, ct) is null) return Missing();
        return TypedResults.Ok(ripple == true
            ? new RecipeNudgeResponse(null, await nudges.EvaluateRippleAsync(recipeId, ct))
            : new RecipeNudgeResponse(await nudges.EvaluateAsync(recipeId, ct), null));
    }

    private static async Task<IResult> ResolveNudgeAsync(Guid id, RecipeNudgeAction body,
        IRecipeRepository repository, DietTagNudgeService nudges, CancellationToken ct)
    {
        var recipeId = RecipeId.From(id);
        if (await repository.GetByIdAsync(recipeId, ct) is null) return Missing();
        if (body.RemoveTagId is { } tagId) await nudges.RemoveTagAsync(recipeId, tagId, ct);
        else await nudges.DismissAsync(recipeId, ct);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> CookAsync(Guid id, int? servings, int? eatingTonight,
        CookSessionService session, CancellationToken ct)
    {
        if (servings is < 1 || eatingTonight is < 0) return Invalid("Check the servings and attendee count.");
        if (!await session.LoadAsync(id, servings, eatingTonight, ct)) return Missing();
        return TypedResults.Ok(new RecipeCookResponse(session.Cook, Options(session.UnitOptions)));
    }

    private static async Task<IResult> CommitCookAsync(
        Guid id, RecipeCookInput input, ClaimsPrincipal user, CookSessionService session, CancellationToken ct)
    {
        var userId = UserId(user);
        if (userId == Guid.Empty) return TypedResults.Forbid();
        if (input.Servings is not > 0 || input.StoreYieldQuantity < 0 ||
            input.SkippedIngredientIds is null || input.SkippedInclusions is null ||
            input.SkippedInclusionLineKeys is null || input.InclusionPickerSelections is null ||
            input.QuantityOverrides is null || input.InclusionQuantityOverrides is null ||
            input.PickerSelections is null || input.AddedLines is null ||
            input.PickerSelections.Any(p => p is null) || input.SkippedInclusions.Any(string.IsNullOrEmpty) ||
            input.QuantityOverrides.Values.Concat(input.InclusionQuantityOverrides.Values).Any(q => q < 0) ||
            input.AddedLines.Any(a => a is null || a.ProductId == Guid.Empty || a.UnitId == Guid.Empty || a.Quantity <= 0))
            return Invalid("Check the serving and ingredient quantities.");
        var outcome = await session.CommitAsync(id, userId, input, ct);
        if (outcome is null) return Missing();
        return outcome.Error is null ? TypedResults.NoContent() : Invalid(outcome.Error);
    }
}

public sealed record RecipeBrowseResponse(IReadOnlyList<RecipeBrowseRow> Rows, IReadOnlyList<RecipeOption> Tags,
    int CookableCount, int ActiveRecipeCount, string Currency);
public sealed record RecipeOption(Guid Id, string Name);
public sealed record RecipeGroup(string? Heading, IReadOnlyList<RecipeRow> Items);
public sealed record RecipeRow(IngredientItemView? Ingredient, InclusionRowView? Inclusion);
public sealed record RecipeDetailResponse(Guid Id, string Name, int DefaultServings, int? CookTimeMinutes, string? Source,
    bool HasPhoto, IReadOnlyList<TagView> Tags, IReadOnlyList<RecipeGroup> Groups, IReadOnlyList<DirectionBlock> Directions,
    FulfillmentOverall Overall, CostPerServing Cost, IReadOnlyList<MissingPriceIngredientView> MissingPriceIngredients,
    string Currency, RecipeRatingView Rating, AddButtonView? MissingButton, AddButtonView? AllButton,
    RecipePantrySummary Pantry);

public sealed record RecipePantrySummary(int InStock, int Tracked, int ExpiringSoon, int Expired)
{
    // Several displayed rows can share an aggregated product (including nested recipes).
    // Count fulfillment lines once, regardless of how they are grouped for display.
    public static RecipePantrySummary From(ExpandedFulfillmentResult result) => new(
        result.Lines.Count(l => l.Status is IngredientStatus.InStock or IngredientStatus.InStockViaSubstitute),
        result.Lines.Count(l => l.Status != IngredientStatus.Untracked),
        result.Lines.Count(l => l.ExpiresWithinDays is >= 0),
        result.Lines.Count(l => l.ExpiresWithinDays is < 0));
}

public sealed record RecipeEditorResponse(RecipeEditInput Input, int OriginalServings, bool HasPhoto,
    bool TagSuggestionEligible, IReadOnlyList<string> IncludedByNames, Guid? ServingUnitId, IReadOnlyList<RecipeOption> Units,
    IReadOnlyList<RecipeOption> Tags, IReadOnlyList<RecipeOption> Locations, IReadOnlyList<RecipeOption> Categories,
    IReadOnlyList<RecipeOption> Groups);
public sealed record RecipeSaveRequest(RecipeEditInput Input, byte[]? Photo = null);
public sealed record SuggestTagsRequest(Guid[] ProductIds, string[] AppliedTagNames);
public sealed record RecipeRatingRequest(int Stars);
public sealed record RecipeShopRequest(string Mode, int Servings);
public sealed record RecipeShopResponse(AddButtonView? MissingButton, AddButtonView? AllButton, ShoppingSyncOutcome Summary);
public sealed record RecipeNudgeResponse(DietTagNudgeView? Direct, DietTagRippleNudgeView? Ripple);
public sealed record RecipeNudgeAction(Guid? RemoveTagId);
public sealed record RecipeCookResponse(CookViewModel Cook, IReadOnlyList<RecipeOption> Units);
public sealed record ReconciledCooks(int ReconciledLineCount);
