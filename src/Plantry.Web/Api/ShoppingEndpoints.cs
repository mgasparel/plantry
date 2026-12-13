using System.Security.Claims;
using Plantry.Pantry.Domain;
using Plantry.Planning.Application;
using Plantry.SharedKernel;
using Plantry.Web.Shopping;

namespace Plantry.Web.Api;

internal static class ShoppingEndpoints
{
    public static RouteGroupBuilder MapShoppingEndpoints(this RouteGroupBuilder v1)
    {
        var group = v1.MapGroup("/shopping")
            .WithTags("Shopping")
            .RequireAuthorization();

        group.MapGet("/", GetShoppingAsync)
            .WithName("GetShopping")
            .Produces<ShoppingResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        group.MapGet("/products/search", SearchShoppingProductsAsync)
            .WithName("SearchShoppingProducts")
            .Produces<ShoppingProductSearchResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        group.MapPost("/items", AddShoppingItemAsync)
            .WithName("AddShoppingItem")
            .Produces<ShoppingItemCreatedResponse>(StatusCodes.Status201Created)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPatch("/items/{itemId:guid}", UpdateShoppingItemAsync)
            .WithName("UpdateShoppingItem")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapDelete("/items/{itemId:guid}", DeleteShoppingItemAsync)
            .WithName("DeleteShoppingItem")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/items/{itemId:guid}/check", CheckShoppingItemAsync)
            .WithName("CheckShoppingItem")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapDelete("/items/{itemId:guid}/check", UncheckShoppingItemAsync)
            .WithName("UncheckShoppingItem")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapDelete("/checked", ClearCheckedShoppingItemsAsync)
            .WithName("ClearCheckedShoppingItems")
            .Produces<ClearCheckedResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound);

        return group;
    }

    private static async Task<IResult> GetShoppingAsync(
        ShoppingService shopping,
        CancellationToken ct)
    {
        var board = await shopping.GetBoardAsync(ct);
        var list = board.List;

        var totalCount = list?.TotalCount ?? 0;
        var checkedCount = list?.CheckedCount ?? 0;
        var activeCount = totalCount - checkedCount;

        string? formattedEstimate = null;
        if (list is not null && list.HasEstimate)
        {
            formattedEstimate = list.IsRangeEstimate
                ? $"{MoneyDisplay.Format(list.EstimatedLow!.Value, board.DisplayCurrency)}–{MoneyDisplay.Format(list.EstimatedHigh!.Value, board.DisplayCurrency)}"
                : MoneyDisplay.Format(list.EstimatedLow!.Value, board.DisplayCurrency);
        }

        var estimate = new ShoppingEstimateDto(
            list?.HasEstimate ?? false,
            list?.IsRangeEstimate ?? false,
            list?.EstimatedLow,
            list?.EstimatedHigh,
            formattedEstimate,
            list?.UnpricedItemCount ?? 0,
            list?.ActiveDealItemCount ?? 0);

        var groups = list is null
            ? new List<ShoppingCategoryGroupDto>()
            : list.Groups.Select(g => new ShoppingCategoryGroupDto(
                    g.CategoryName,
                    g.Items.FirstOrDefault()?.CategoryHue,
                    g.Items.Select(MapItem).ToList()))
                .ToList();

        var uncategorized = list is null
            ? new List<ShoppingItemDto>()
            : list.UncategorizedItems.Select(MapItem).ToList();

        var checkedItems = list is null
            ? new List<ShoppingItemDto>()
            : list.CheckedItems.Select(MapItem).ToList();

        var suggestions = board.Suggestions
            .Select(s => new PantrySuggestionDto(
                s.ProductId,
                s.Name,
                s.OnHand,
                s.UnitCode,
                s.IsLow,
                s.OnHand <= 0m,
                s.IsFrequentStaple,
                s.StockLabel,
                s.CategoryName,
                s.CategoryHue))
            .ToList();

        var units = board.Units
            .OrderBy(u => DimensionSortOrder(DimensionExtensions.Parse(u.Dimension)))
            .ThenBy(u => u.Code, StringComparer.OrdinalIgnoreCase)
            .Select(u => new ShoppingUnitOptionDto(u.UnitId, u.Code, u.Name, u.Dimension))
            .ToList();

        var categories = board.Categories
            .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .Select(c => new ShoppingCategoryOptionDto(c.CategoryId, c.Name, c.Hue))
            .ToList();

        return TypedResults.Ok(new ShoppingResponse(
            list?.ListId,
            list?.ListName ?? "Shopping List",
            board.DisplayCurrency,
            totalCount,
            checkedCount,
            activeCount,
            estimate,
            groups,
            uncategorized,
            checkedItems,
            suggestions,
            units,
            categories));
    }

    private static async Task<IResult> SearchShoppingProductsAsync(
        ShoppingService shopping,
        string? q,
        int? limit,
        CancellationToken ct)
    {
        var hits = await shopping.SearchProductsAsync(q, limit ?? 20, ct);
        return TypedResults.Ok(new ShoppingProductSearchResponse(
            hits.Select(h => new ShoppingProductSearchHitDto(
                h.ProductId,
                h.Name,
                h.IsParent,
                h.RankLabel,
                h.HasStockRecord,
                h.OnHand,
                h.UnitCode,
                h.IsLow)).ToList()));
    }

    private static async Task<IResult> AddShoppingItemAsync(
        AddShoppingItemRequest request,
        ShoppingService shopping,
        CancellationToken ct)
    {
        var result = await shopping.AddItemAsync(
            request.ProductId,
            request.FreeText,
            request.Quantity,
            request.UnitId,
            request.Note,
            ct);

        if (result.IsFailure)
            return MapShoppingError(result.Error);

        return TypedResults.Created(
            $"/api/v1/shopping/items/{result.Value.Value}",
            new ShoppingItemCreatedResponse(result.Value.Value));
    }

    private static async Task<IResult> UpdateShoppingItemAsync(
        Guid itemId,
        UpdateShoppingItemRequest request,
        ShoppingService shopping,
        CancellationToken ct)
    {
        var listId = await shopping.ResolveHouseholdListIdAsync(ct);
        if (listId is null)
            return ApiProblem.Create(StatusCodes.Status404NotFound, "Shopping list not found", "No shopping list found for this household.", "no_shopping_list");

        if (request.UpdateQuantity == true)
        {
            if (request.Quantity is <= 0)
            {
                return ApiProblem.Validation(new Dictionary<string, string[]>
                {
                    ["quantity"] = ["Quantity must be greater than zero."],
                });
            }

            var qtyResult = await shopping.EditQuantityAsync(listId.Value.Value, itemId, request.Quantity, request.UnitId, ct);
            if (qtyResult.IsFailure)
                return MapShoppingError(qtyResult.Error);
        }

        if (request.UpdateNote == true)
        {
            if (request.Note is { Length: > 500 })
            {
                return ApiProblem.Validation(new Dictionary<string, string[]>
                {
                    ["note"] = ["Note must be 500 characters or fewer."],
                });
            }

            var noteResult = await shopping.SetNoteAsync(listId.Value.Value, itemId, request.Note, ct);
            if (noteResult.IsFailure)
                return MapShoppingError(noteResult.Error);
        }

        if (request.UpdateCategory == true)
        {
            var catResult = await shopping.SetCategoryAsync(listId.Value.Value, itemId, request.CategoryId, ct);
            if (catResult.IsFailure)
                return MapShoppingError(catResult.Error);
        }

        return TypedResults.NoContent();
    }

    private static async Task<IResult> DeleteShoppingItemAsync(
        Guid itemId,
        ShoppingService shopping,
        CancellationToken ct)
    {
        var listId = await shopping.ResolveHouseholdListIdAsync(ct);
        if (listId is null)
            return ApiProblem.Create(StatusCodes.Status404NotFound, "Shopping list not found", "No shopping list found for this household.", "no_shopping_list");

        var result = await shopping.DeleteItemAsync(listId.Value.Value, itemId, ct);
        return result.IsFailure ? MapShoppingError(result.Error) : TypedResults.NoContent();
    }

    private static async Task<IResult> CheckShoppingItemAsync(
        Guid itemId,
        ClaimsPrincipal user,
        ShoppingService shopping,
        CancellationToken ct)
    {
        var listId = await shopping.ResolveHouseholdListIdAsync(ct);
        if (listId is null)
            return ApiProblem.Create(StatusCodes.Status404NotFound, "Shopping list not found", "No shopping list found for this household.", "no_shopping_list");

        var userId = Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : Guid.Empty;
        var result = await shopping.CheckOffAsync(listId.Value.Value, itemId, userId, ct);
        return result.IsFailure ? MapShoppingError(result.Error) : TypedResults.NoContent();
    }

    private static async Task<IResult> UncheckShoppingItemAsync(
        Guid itemId,
        ShoppingService shopping,
        CancellationToken ct)
    {
        var listId = await shopping.ResolveHouseholdListIdAsync(ct);
        if (listId is null)
            return ApiProblem.Create(StatusCodes.Status404NotFound, "Shopping list not found", "No shopping list found for this household.", "no_shopping_list");

        var result = await shopping.UncheckItemAsync(listId.Value.Value, itemId, ct);
        return result.IsFailure ? MapShoppingError(result.Error) : TypedResults.NoContent();
    }

    private static async Task<IResult> ClearCheckedShoppingItemsAsync(
        ShoppingService shopping,
        CancellationToken ct)
    {
        var result = await shopping.ClearCheckedAsync(ct);
        if (result.IsFailure)
            return MapShoppingError(result.Error);

        return TypedResults.Ok(new ClearCheckedResponse(result.Value));
    }

    private static ShoppingItemDto MapItem(ShoppingListItemView i) => new(
        i.ItemId,
        i.ListId,
        i.ProductId,
        i.ProductName,
        i.FreeText,
        i.DisplayName,
        !i.ProductId.HasValue,
        i.Quantity,
        i.UnitId,
        i.UnitCode,
        i.CategoryName,
        i.CategoryHue,
        i.Note,
        i.IsChecked,
        i.CheckedAt,
        i.CreatedAt,
        i.HasPantryStock,
        i.OnHand,
        i.PantryUnitCode,
        i.IsLow,
        (i.AttributionLabels ?? [])
            .Select(a => new ShoppingAttributionDto(a.Kind.ToString(), a.Text))
            .ToList(),
        i.HasDeal,
        i.DealId,
        i.DealStoreName);

    private static int DimensionSortOrder(Dimension dimension) => dimension switch
    {
        Dimension.Mass => 0,
        Dimension.Volume => 1,
        Dimension.Count => 2,
        _ => 3,
    };

    private static IResult MapShoppingError(Error error)
    {
        if (error == Error.Unauthorized)
            return ApiProblem.Create(StatusCodes.Status403Forbidden, "Forbidden", error.Description, "forbidden");

        if (error == Error.NotFound)
            return ApiProblem.Create(StatusCodes.Status404NotFound, "Not found", error.Description, "not_found");

        if (error.Code == "Shopping.NoList")
            return ApiProblem.Create(StatusCodes.Status404NotFound, "Shopping list not found", error.Description, "no_shopping_list");

        return ApiProblem.Validation(new Dictionary<string, string[]>
        {
            ["shopping"] = [error.Description],
        });
    }
}

public sealed record ShoppingResponse(
    Guid? ListId,
    string ListName,
    string DisplayCurrency,
    int TotalCount,
    int CheckedCount,
    int ActiveCount,
    ShoppingEstimateDto Estimate,
    IReadOnlyList<ShoppingCategoryGroupDto> Groups,
    IReadOnlyList<ShoppingItemDto> UncategorizedItems,
    IReadOnlyList<ShoppingItemDto> CheckedItems,
    IReadOnlyList<PantrySuggestionDto> Suggestions,
    IReadOnlyList<ShoppingUnitOptionDto> Units,
    IReadOnlyList<ShoppingCategoryOptionDto> Categories);

public sealed record ShoppingEstimateDto(
    bool HasEstimate,
    bool IsRangeEstimate,
    decimal? EstimatedLow,
    decimal? EstimatedHigh,
    string? FormattedEstimate,
    int UnpricedItemCount,
    int ActiveDealItemCount);

public sealed record ShoppingCategoryGroupDto(
    string CategoryName,
    int? Hue,
    IReadOnlyList<ShoppingItemDto> Items);

public sealed record ShoppingItemDto(
    Guid ItemId,
    Guid ListId,
    Guid? ProductId,
    string? ProductName,
    string? FreeText,
    string DisplayName,
    bool IsFreeText,
    decimal? Quantity,
    Guid? UnitId,
    string? UnitCode,
    string? CategoryName,
    int? CategoryHue,
    string? Note,
    bool IsChecked,
    DateTimeOffset? CheckedAt,
    DateTimeOffset CreatedAt,
    bool HasPantryStock,
    decimal? OnHand,
    string? PantryUnitCode,
    bool? IsLow,
    IReadOnlyList<ShoppingAttributionDto> Attributions,
    bool HasDeal,
    Guid? DealId,
    string? DealStoreName);

public sealed record ShoppingAttributionDto(string Kind, string Text);

public sealed record PantrySuggestionDto(
    Guid ProductId,
    string Name,
    decimal OnHand,
    string UnitCode,
    bool IsLow,
    bool IsOut,
    bool IsFrequentStaple,
    string StockLabel,
    string? CategoryName,
    int? CategoryHue);

public sealed record ShoppingUnitOptionDto(Guid UnitId, string Code, string Name, string Dimension);

public sealed record ShoppingCategoryOptionDto(Guid CategoryId, string Name, int? Hue);

public sealed record ShoppingProductSearchResponse(IReadOnlyList<ShoppingProductSearchHitDto> Items);

public sealed record ShoppingProductSearchHitDto(
    Guid ProductId,
    string Name,
    bool IsParent,
    string? RankLabel,
    bool HasStockRecord,
    decimal? OnHand,
    string? UnitCode,
    bool IsLow);

public sealed record AddShoppingItemRequest(
    Guid? ProductId,
    string? FreeText,
    decimal? Quantity,
    Guid? UnitId,
    string? Note);

public sealed record ShoppingItemCreatedResponse(Guid ItemId);

public sealed record UpdateShoppingItemRequest(
    bool? UpdateQuantity,
    decimal? Quantity,
    Guid? UnitId,
    bool? UpdateNote,
    string? Note,
    bool? UpdateCategory,
    Guid? CategoryId);

public sealed record ClearCheckedResponse(int ClearedCount);
