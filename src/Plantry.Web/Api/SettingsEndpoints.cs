using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Plantry.Identity.Application;
using Plantry.Identity.Domain;
using Plantry.Identity.Infrastructure;
using Plantry.Market.Application;
using Plantry.Market.Domain;
using Plantry.Pantry.Application;
using Plantry.Pantry.Domain;
using Plantry.Planning.Application;
using Plantry.Planning.Domain;
using Plantry.Recipes.Application;
using Plantry.Recipes.Domain;
using Plantry.SharedKernel;
using Plantry.SharedKernel.Tenancy;

namespace Plantry.Web.Api;

internal static class SettingsEndpoints
{
    /// <summary>Curated 2-minor-unit currencies offered in the picker (label → ISO code).</summary>
    private static readonly IReadOnlyList<(string Code, string Label)> CurrencyOptions =
    [
        ("USD", "USD — US Dollar"),
        ("CAD", "CAD — Canadian Dollar"),
        ("EUR", "EUR — Euro"),
        ("GBP", "GBP — British Pound"),
        ("AUD", "AUD — Australian Dollar"),
        ("NZD", "NZD — New Zealand Dollar"),
    ];

    public static RouteGroupBuilder MapSettingsEndpoints(this RouteGroupBuilder v1)
    {
        var group = v1.MapGroup("/settings")
            .WithTags("Settings")
            .RequireAuthorization();

        // ── Members & invites ─────────────────────────────────────────────────
        group.MapGet("/members", GetMembersAsync)
            .WithName("GetSettingsMembers")
            .Produces<SettingsMembersResponse>(StatusCodes.Status200OK);

        group.MapPost("/members/invites", CreateInviteAsync)
            .WithName("PostSettingsMemberInvite")
            .Produces<SettingsMembersResponse>(StatusCodes.Status201Created)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest);

        group.MapDelete("/members/invites/{id:guid}", RevokeInviteAsync)
            .WithName("DeleteSettingsMemberInvite")
            .Produces<SettingsMembersResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        // ── Display currency ──────────────────────────────────────────────────
        group.MapGet("/currency", GetCurrencyAsync)
            .WithName("GetSettingsCurrency")
            .Produces<SettingsCurrencyResponse>(StatusCodes.Status200OK);

        group.MapPut("/currency", PutCurrencyAsync)
            .WithName("PutSettingsCurrency")
            .Produces<SettingsCurrencyResponse>(StatusCodes.Status200OK)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest);

        // ── Tags & diversity metadata ─────────────────────────────────────────
        group.MapGet("/tags", GetTagsAsync)
            .WithName("GetSettingsTags")
            .Produces<SettingsTagsResponse>(StatusCodes.Status200OK);

        group.MapPost("/tags", CreateTagAsync)
            .WithName("PostSettingsTag")
            .Produces<SettingsTagsResponse>(StatusCodes.Status201Created)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPatch("/tags/{id:guid}", UpdateTagAsync)
            .WithName("PatchSettingsTag")
            .Produces<SettingsTagsResponse>(StatusCodes.Status200OK)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        // ── Meal slots ────────────────────────────────────────────────────────
        group.MapGet("/meal-slots", GetMealSlotsAsync)
            .WithName("GetSettingsMealSlots")
            .Produces<SettingsMealSlotsResponse>(StatusCodes.Status200OK);

        group.MapPost("/meal-slots", CreateMealSlotAsync)
            .WithName("PostSettingsMealSlot")
            .Produces<SettingsMealSlotsResponse>(StatusCodes.Status201Created)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPatch("/meal-slots/{id:guid}", RenameMealSlotAsync)
            .WithName("PatchSettingsMealSlot")
            .Produces<SettingsMealSlotsResponse>(StatusCodes.Status200OK)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest);

        group.MapPut("/meal-slots/order", ReorderMealSlotsAsync)
            .WithName("PutSettingsMealSlotsOrder")
            .Produces<SettingsMealSlotsResponse>(StatusCodes.Status200OK)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest);

        group.MapPut("/meal-slots/{id:guid}/attendees", SetMealSlotAttendeesAsync)
            .WithName("PutSettingsMealSlotAttendees")
            .Produces<SettingsMealSlotsResponse>(StatusCodes.Status200OK);

        group.MapPut("/meal-slots/{id:guid}/auto-plan", SetMealSlotAutoPlanAsync)
            .WithName("PutSettingsMealSlotAutoPlan")
            .Produces<SettingsMealSlotsResponse>(StatusCodes.Status200OK);

        group.MapDelete("/meal-slots/{id:guid}", ArchiveMealSlotAsync)
            .WithName("DeleteSettingsMealSlot")
            .Produces<SettingsMealSlotsResponse>(StatusCodes.Status200OK);

        // ── Dietary preferences ───────────────────────────────────────────────
        group.MapGet("/preferences", GetPreferencesAsync)
            .WithName("GetSettingsPreferences")
            .Produces<SettingsPreferencesResponse>(StatusCodes.Status200OK);

        group.MapPut("/preferences", PutPreferenceStanceAsync)
            .WithName("PutSettingsPreferenceStance")
            .Produces<SettingsPreferencesResponse>(StatusCodes.Status200OK)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest);

        group.MapDelete("/preferences", ResetPreferencesAsync)
            .WithName("DeleteSettingsPreferences")
            .Produces<SettingsPreferencesResponse>(StatusCodes.Status200OK);

        // ── Meal planning defaults ────────────────────────────────────────────
        group.MapGet("/meal-planning", GetMealPlanningAsync)
            .WithName("GetSettingsMealPlanning")
            .Produces<SettingsMealPlanningResponse>(StatusCodes.Status200OK);

        group.MapPut("/meal-planning", PutMealPlanningAsync)
            .WithName("PutSettingsMealPlanning")
            .Produces<SettingsMealPlanningResponse>(StatusCodes.Status200OK)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest);

        // ── Pantry settings ───────────────────────────────────────────────────
        group.MapGet("/pantry", GetPantrySettingsAsync)
            .WithName("GetSettingsPantry")
            .Produces<SettingsPantryResponse>(StatusCodes.Status200OK);

        group.MapPut("/pantry", PutPantrySettingsAsync)
            .WithName("PutSettingsPantry")
            .Produces<SettingsPantryResponse>(StatusCodes.Status200OK)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest);

        // ── Expiry defaults ───────────────────────────────────────────────────
        group.MapGet("/expiry", GetExpiryDefaultsAsync)
            .WithName("GetSettingsExpiry")
            .Produces<SettingsExpiryResponse>(StatusCodes.Status200OK);

        group.MapPut("/expiry", PutExpiryDefaultsAsync)
            .WithName("PutSettingsExpiry")
            .Produces<SettingsExpiryResponse>(StatusCodes.Status200OK)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest);

        // ── AI assistance ─────────────────────────────────────────────────────
        group.MapGet("/ai", GetAiSettingsAsync)
            .WithName("GetSettingsAi")
            .Produces<SettingsAiResponse>(StatusCodes.Status200OK);

        group.MapPut("/ai", PutAiSettingsAsync)
            .WithName("PutSettingsAi")
            .Produces<SettingsAiResponse>(StatusCodes.Status200OK);

        // ── Stores & Deals subscriptions ──────────────────────────────────────
        group.MapGet("/stores/subscriptions", GetStoreSubscriptionsAsync)
            .WithName("GetSettingsStoreSubscriptions")
            .Produces<SettingsStoreSubscriptionsResponse>(StatusCodes.Status200OK);

        group.MapGet("/stores/search", SearchStoreDirectoryAsync)
            .WithName("GetSettingsStoresSearch")
            .Produces<SettingsStoreSearchResponse>(StatusCodes.Status200OK);

        group.MapPost("/stores/subscriptions", SubscribeStoreAsync)
            .WithName("PostSettingsStoreSubscription")
            .Produces<SettingsStoreSubscriptionsResponse>(StatusCodes.Status201Created)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest);

        group.MapPatch("/stores/subscriptions/{id:guid}", PatchStoreSubscriptionAsync)
            .WithName("PatchSettingsStoreSubscription")
            .Produces<SettingsStoreSubscriptionsResponse>(StatusCodes.Status200OK)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapDelete("/stores/subscriptions/{id:guid}", UnsubscribeStoreAsync)
            .WithName("DeleteSettingsStoreSubscription")
            .Produces<SettingsStoreSubscriptionsResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound);

        return group;
    }

    // ── Members ───────────────────────────────────────────────────────────────

    private static async Task<IResult> GetMembersAsync(
        HttpContext http,
        IHouseholdDirectory directory,
        HouseholdInviteService invites,
        CancellationToken ct) =>
        TypedResults.Ok(await BuildMembersResponseAsync(http, directory, invites, ct));

    private static async Task<IResult> CreateInviteAsync(
        [FromBody] CreateMemberInviteRequest request,
        HttpContext http,
        IHouseholdDirectory directory,
        HouseholdInviteService invites,
        CancellationToken ct)
    {
        var userId = Guid.TryParse(http.User.FindFirstValue(ClaimTypes.NameIdentifier), out var parsed)
            ? parsed
            : Guid.Empty;

        var result = await invites.IssueAsync(request.Email ?? string.Empty, userId, ct);
        if (result.IsFailure)
        {
            if (result.Error == Error.Unauthorized)
                return ApiProblem.Create(StatusCodes.Status401Unauthorized, "Unauthorized", result.Error.Description, "unauthorized");

            return ApiProblem.Validation(new Dictionary<string, string[]>
            {
                ["email"] = [result.Error.Description],
            });
        }

        var response = await BuildMembersResponseAsync(http, directory, invites, ct);
        return TypedResults.Created($"/api/v1/settings/members/invites/{result.Value.Value}", response);
    }

    private static async Task<IResult> RevokeInviteAsync(
        Guid id,
        HttpContext http,
        IHouseholdDirectory directory,
        HouseholdInviteService invites,
        CancellationToken ct)
    {
        var result = await invites.RevokeAsync(HouseholdInviteId.From(id), ct);
        if (result.IsFailure)
        {
            if (result.Error == Error.NotFound)
                return ApiProblem.Create(StatusCodes.Status404NotFound, "Not found", result.Error.Description, "not_found");
            if (result.Error == Error.Unauthorized)
                return ApiProblem.Create(StatusCodes.Status401Unauthorized, "Unauthorized", result.Error.Description, "unauthorized");

            return ApiProblem.Create(StatusCodes.Status409Conflict, "Invite cannot be revoked", result.Error.Description, "invite_not_pending");
        }

        return TypedResults.Ok(await BuildMembersResponseAsync(http, directory, invites, ct));
    }

    private static async Task<SettingsMembersResponse> BuildMembersResponseAsync(
        HttpContext http,
        IHouseholdDirectory directory,
        HouseholdInviteService invites,
        CancellationToken ct)
    {
        var members = await directory.ListMembersAsync(ct);
        var namesByUserId = members
            .GroupBy(m => m.UserId)
            .ToDictionary(g => g.Key, g => g.First().DisplayName);

        var memberDtos = members
            .Select(m => new SettingsMemberDto(
                m.UserId,
                m.DisplayName,
                string.IsNullOrWhiteSpace(m.DisplayName) ? "?" : m.DisplayName.Trim()[..1].ToUpperInvariant()))
            .ToList();

        var req = http.Request;
        var baseUrl = $"{req.Scheme}://{req.Host}{req.PathBase}";
        var pending = await invites.ListPendingAsync(ct);
        var inviteDtos = pending
            .Select(i => new SettingsInviteDto(
                i.Id.Value,
                i.Email,
                i.Token,
                $"{baseUrl}/join?token={Uri.EscapeDataString(i.Token)}",
                namesByUserId.TryGetValue(i.InvitedByUserId.ToString(), out var name) ? name : "A household member",
                i.ExpiresAt,
                i.IsExpired))
            .ToList();

        return new SettingsMembersResponse(memberDtos, inviteDtos);
    }

    // ── Currency ──────────────────────────────────────────────────────────────

    private static async Task<IResult> GetCurrencyAsync(
        DisplayCurrencyService settings,
        CancellationToken ct)
    {
        var current = await settings.GetAsync(ct);
        return TypedResults.Ok(new SettingsCurrencyResponse(
            current,
            CurrencyOptions.Select(o => new CurrencyOptionDto(o.Code, o.Label)).ToList()));
    }

    private static async Task<IResult> PutCurrencyAsync(
        [FromBody] UpdateCurrencyRequest request,
        DisplayCurrencyService settings,
        CancellationToken ct)
    {
        if (!CurrencyOptions.Any(o => o.Code == request.Currency))
        {
            return ApiProblem.Validation(new Dictionary<string, string[]>
            {
                ["currency"] = ["Choose a currency from the list."],
            });
        }

        var result = await settings.SetAsync(request.Currency, ct);
        if (result.IsFailure)
        {
            if (result.Error == Error.Unauthorized)
                return ApiProblem.Create(StatusCodes.Status401Unauthorized, "Unauthorized", result.Error.Description, "unauthorized");
            return ApiProblem.Create(StatusCodes.Status404NotFound, "Not found", result.Error.Description, "not_found");
        }

        var persisted = await settings.GetAsync(ct);
        return TypedResults.Ok(new SettingsCurrencyResponse(
            persisted,
            CurrencyOptions.Select(o => new CurrencyOptionDto(o.Code, o.Label)).ToList()));
    }

    // ── Tags ──────────────────────────────────────────────────────────────────

    private static async Task<IResult> GetTagsAsync(
        ManageTagsService service,
        RecipeDiversityMetadataQuery metadataQuery,
        CancellationToken ct) =>
        TypedResults.Ok(await BuildTagsResponseAsync(service, metadataQuery, ct));

    private static async Task<IResult> CreateTagAsync(
        [FromBody] CreateTagRequest request,
        ManageTagsService service,
        RecipeDiversityMetadataQuery metadataQuery,
        CancellationToken ct)
    {
        if (!TryParseTagCategory(request.Category, out var category))
        {
            return ApiProblem.Validation(new Dictionary<string, string[]>
            {
                ["category"] = ["Category must be Diet, Protein, Flavor, Cuisine, or empty."],
            });
        }

        var result = await service.CreateAsync(request.Name ?? string.Empty, category, ct);
        if (!result.IsSuccess)
            return MapTagFailure(result.Error);

        var response = await BuildTagsResponseAsync(service, metadataQuery, ct);
        return TypedResults.Created($"/api/v1/settings/tags/{result.TagId?.Value}", response);
    }

    private static async Task<IResult> UpdateTagAsync(
        Guid id,
        [FromBody] UpdateTagRequest request,
        ManageTagsService service,
        RecipeDiversityMetadataQuery metadataQuery,
        CancellationToken ct)
    {
        var tagId = TagId.From(id);

        if (request.Name is not null)
        {
            var res = await service.RenameAsync(tagId, request.Name, ct);
            if (!res.IsSuccess) return MapTagFailure(res.Error);
        }

        if (request.UpdateCategory == true)
        {
            if (!TryParseTagCategory(request.Category, out var category))
            {
                return ApiProblem.Validation(new Dictionary<string, string[]>
                {
                    ["category"] = ["Category must be Diet, Protein, Flavor, Cuisine, or empty."],
                });
            }

            var res = await service.SetCategoryAsync(tagId, category, ct);
            if (!res.IsSuccess) return MapTagFailure(res.Error);
        }

        if (request.IsArchived is true)
        {
            var res = await service.ArchiveAsync(tagId, ct);
            if (!res.IsSuccess) return MapTagFailure(res.Error);
        }
        else if (request.IsArchived is false)
        {
            var res = await service.UnarchiveAsync(tagId, ct);
            if (!res.IsSuccess) return MapTagFailure(res.Error);
        }

        return TypedResults.Ok(await BuildTagsResponseAsync(service, metadataQuery, ct));
    }

    private static bool TryParseTagCategory(string? value, out TagCategory? parsed)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            parsed = null;
            return true;
        }

        if (Enum.TryParse<TagCategory>(value.Trim(), ignoreCase: true, out var cat))
        {
            parsed = cat;
            return true;
        }

        parsed = null;
        return false;
    }

    private static IResult MapTagFailure(string? error)
    {
        var message = error ?? "Tag operation failed.";
        if (message.Contains("not found", StringComparison.OrdinalIgnoreCase))
            return ApiProblem.Create(StatusCodes.Status404NotFound, "Not found", message, "not_found");
        if (message.Contains("already exists", StringComparison.OrdinalIgnoreCase))
            return ApiProblem.Create(StatusCodes.Status409Conflict, "Duplicate tag", message, "duplicate_tag");

        return ApiProblem.Validation(new Dictionary<string, string[]> { ["name"] = [message] });
    }

    private static async Task<SettingsTagsResponse> BuildTagsResponseAsync(
        ManageTagsService service,
        RecipeDiversityMetadataQuery metadataQuery,
        CancellationToken ct)
    {
        var all = await service.ListAllAsync(ct);
        var gaps = await metadataQuery.ExecuteAsync(ct);
        return new SettingsTagsResponse(
            all.Select(t => new SettingsTagDto(
                t.Id.Value, t.Name, t.Category?.ToString(), t.IsArchived)).ToList(),
            gaps.Select(g => new RecipeMetadataGapDto(
                g.RecipeId.Value,
                g.Name,
                g.MissingCategories.Select(c => c.ToString()).ToList())).ToList());
    }

    // ── Meal Slots ────────────────────────────────────────────────────────────

    private static async Task<IResult> GetMealSlotsAsync(
        ManageSlotsService service,
        ITenantContext tenant,
        CancellationToken ct) =>
        TypedResults.Ok(await BuildMealSlotsResponseAsync(service, tenant, ct));

    private static async Task<IResult> CreateMealSlotAsync(
        [FromBody] CreateMealSlotRequest request,
        ManageSlotsService service,
        ITenantContext tenant,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Label))
        {
            return ApiProblem.Validation(new Dictionary<string, string[]>
            {
                ["label"] = ["Label is required."],
            });
        }

        var hid = HouseholdId.From(tenant.HouseholdId!.Value);
        try
        {
            await service.AddSlotAsync(hid, request.Label.Trim(), ct);
        }
        catch (InvalidOperationException ex)
        {
            return ApiProblem.Create(StatusCodes.Status409Conflict, "Invalid meal slot", ex.Message, "invalid_meal_slot");
        }

        return TypedResults.Created("/api/v1/settings/meal-slots", await BuildMealSlotsResponseAsync(service, tenant, ct));
    }

    private static async Task<IResult> RenameMealSlotAsync(
        Guid id,
        [FromBody] RenameMealSlotRequest request,
        ManageSlotsService service,
        ITenantContext tenant,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Label))
        {
            return ApiProblem.Validation(new Dictionary<string, string[]>
            {
                ["label"] = ["Label is required."],
            });
        }

        var hid = HouseholdId.From(tenant.HouseholdId!.Value);
        try
        {
            await service.RenameSlotAsync(hid, MealSlotId.From(id), request.Label.Trim(), ct);
        }
        catch (InvalidOperationException)
        {
            // Tolerated benignly (unchanged label or already archived).
        }

        return TypedResults.Ok(await BuildMealSlotsResponseAsync(service, tenant, ct));
    }

    private static async Task<IResult> ReorderMealSlotsAsync(
        [FromBody] ReorderMealSlotsRequest request,
        ManageSlotsService service,
        ITenantContext tenant,
        CancellationToken ct)
    {
        if (request.Ids is null || request.Ids.Count == 0)
        {
            return ApiProblem.Validation(new Dictionary<string, string[]>
            {
                ["ids"] = ["Provide at least one meal slot ID."],
            });
        }

        var hid = HouseholdId.From(tenant.HouseholdId!.Value);
        try
        {
            await service.ReorderSlotsAsync(hid, request.Ids.Select(MealSlotId.From).ToList(), ct);
        }
        catch (InvalidOperationException)
        {
            // Tolerated benignly when stale/archived ids are submitted.
        }

        return TypedResults.Ok(await BuildMealSlotsResponseAsync(service, tenant, ct));
    }

    private static async Task<IResult> SetMealSlotAttendeesAsync(
        Guid id,
        [FromBody] SetMealSlotAttendeesRequest request,
        ManageSlotsService service,
        ITenantContext tenant,
        CancellationToken ct)
    {
        var hid = HouseholdId.From(tenant.HouseholdId!.Value);
        await service.SetDefaultAttendeesAsync(hid, MealSlotId.From(id), (request.MemberIds ?? []).ToList(), ct);
        return TypedResults.Ok(await BuildMealSlotsResponseAsync(service, tenant, ct));
    }

    private static async Task<IResult> SetMealSlotAutoPlanAsync(
        Guid id,
        [FromBody] SetMealSlotAutoPlanRequest request,
        ManageSlotsService service,
        ITenantContext tenant,
        CancellationToken ct)
    {
        var hid = HouseholdId.From(tenant.HouseholdId!.Value);
        try
        {
            await service.SetAutoPlanEnabledAsync(hid, MealSlotId.From(id), request.Enabled, ct);
        }
        catch (InvalidOperationException)
        {
            // Tolerated benignly when slot was already archived.
        }

        return TypedResults.Ok(await BuildMealSlotsResponseAsync(service, tenant, ct));
    }

    private static async Task<IResult> ArchiveMealSlotAsync(
        Guid id,
        ManageSlotsService service,
        ITenantContext tenant,
        CancellationToken ct)
    {
        var hid = HouseholdId.From(tenant.HouseholdId!.Value);
        try
        {
            await service.ArchiveSlotAsync(hid, MealSlotId.From(id), ct);
        }
        catch (InvalidOperationException)
        {
            // Tolerated benignly when slot was already archived.
        }

        return TypedResults.Ok(await BuildMealSlotsResponseAsync(service, tenant, ct));
    }

    private static async Task<SettingsMealSlotsResponse> BuildMealSlotsResponseAsync(
        ManageSlotsService service,
        ITenantContext tenant,
        CancellationToken ct)
    {
        var hid = HouseholdId.From(tenant.HouseholdId ?? Guid.Empty);
        var config = await service.GetSlotsAsync(hid, ct);
        var members = await service.ListMembersAsync(ct);

        var slots = config?.Slots
            .Where(s => s.IsActive)
            .OrderBy(s => s.Ordinal)
            .Select(s => new SettingsMealSlotDto(
                s.Id.Value, s.Label, s.Ordinal, [.. s.DefaultAttendees], s.IncludeInAutoPlan))
            .ToList() ?? [];

        return new SettingsMealSlotsResponse(
            slots,
            members.Select(m => new SettingsSlotMemberDto(m.UserId, m.DisplayName, m.Initials)).ToList());
    }

    // ── Dietary Preferences ───────────────────────────────────────────────────

    private static async Task<IResult> GetPreferencesAsync(
        HttpContext http,
        SetPreferences service,
        UserManager<AppUser> userManager,
        CancellationToken ct)
    {
        var userId = await ResolveCurrentUserIdAsync(http, userManager);
        if (userId is null)
            return ApiProblem.Create(StatusCodes.Status401Unauthorized, "Unauthorized", "No authenticated user.", "unauthorized");

        var vm = await service.GetViewModelAsync(userId.Value, ct);
        return TypedResults.Ok(ToPreferencesResponse(vm));
    }

    private static async Task<IResult> PutPreferenceStanceAsync(
        [FromBody] SetPreferenceStanceRequest request,
        HttpContext http,
        SetPreferences service,
        UserManager<AppUser> userManager,
        CancellationToken ct)
    {
        var userId = await ResolveCurrentUserIdAsync(http, userManager);
        if (userId is null)
            return ApiProblem.Create(StatusCodes.Status401Unauthorized, "Unauthorized", "No authenticated user.", "unauthorized");

        if (request.Stance is not ("Required" or "Preferred" or "Neutral" or "Disliked" or "Restricted"))
        {
            return ApiProblem.Validation(new Dictionary<string, string[]>
            {
                ["stance"] = ["Stance must be Required, Preferred, Neutral, Disliked, or Restricted."],
            });
        }

        await service.SetStanceAsync(userId.Value, request.TagId, request.Stance, ct);
        var vm = await service.GetViewModelAsync(userId.Value, ct);
        return TypedResults.Ok(ToPreferencesResponse(vm));
    }

    private static async Task<IResult> ResetPreferencesAsync(
        HttpContext http,
        SetPreferences service,
        UserManager<AppUser> userManager,
        CancellationToken ct)
    {
        var userId = await ResolveCurrentUserIdAsync(http, userManager);
        if (userId is null)
            return ApiProblem.Create(StatusCodes.Status401Unauthorized, "Unauthorized", "No authenticated user.", "unauthorized");

        await service.ResetToNeutralAsync(userId.Value, ct);
        var vm = await service.GetViewModelAsync(userId.Value, ct);
        return TypedResults.Ok(ToPreferencesResponse(vm));
    }

    private static async Task<Guid?> ResolveCurrentUserIdAsync(
        HttpContext http,
        UserManager<AppUser> userManager)
    {
        if (Guid.TryParse(http.User.FindFirstValue(ClaimTypes.NameIdentifier), out var claimId))
            return claimId;

        var user = await userManager.GetUserAsync(http.User);
        return user is not null && Guid.TryParse(user.Id, out var userId) ? userId : null;
    }

    private static SettingsPreferencesResponse ToPreferencesResponse(PreferencesViewModel vm) =>
        new(
            vm.CurrentUserId,
            vm.TotalTags,
            vm.SetCount,
            vm.TotalTags - vm.SetCount,
            vm.Members.Select(m => new SettingsSlotMemberDto(m.UserId, m.DisplayName, m.Initials)).ToList(),
            vm.Groups.Select(g => new SettingsPreferenceGroupDto(
                g.Category,
                g.CategoryHue,
                g.SetCount,
                g.Tags.Select(t => new SettingsPreferenceTagDto(t.TagId, t.Name, t.Stance)).ToList())).ToList());

    // ── Meal Planning Defaults ────────────────────────────────────────────────

    private static async Task<IResult> GetMealPlanningAsync(
        IHouseholdPlanningSettingsRepository settingsRepo,
        IDisplayCurrency displayCurrency,
        ITenantContext tenant,
        CancellationToken ct) =>
        TypedResults.Ok(await BuildMealPlanningResponseAsync(settingsRepo, displayCurrency, tenant, ct));

    private static async Task<IResult> PutMealPlanningAsync(
        [FromBody] UpdateMealPlanningRequest request,
        IHouseholdPlanningSettingsRepository settingsRepo,
        SetPlanningSettingsService setPlanningSettingsService,
        IDisplayCurrency displayCurrency,
        ITenantContext tenant,
        CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        if (request.Budget is < 0)
            errors["budget"] = ["Weekly budget cannot be negative."];

        PlanningWeights? weights = null;
        if (request.WasteWeight.HasValue || request.CostWeight.HasValue || request.VarietyWeight.HasValue)
        {
            if (!request.WasteWeight.HasValue || !request.CostWeight.HasValue || !request.VarietyWeight.HasValue)
            {
                errors["weights"] = ["Provide wasteWeight, costWeight, and varietyWeight together."];
            }
            else
            {
                try
                {
                    weights = new PlanningWeights(
                        request.WasteWeight.Value,
                        request.CostWeight.Value,
                        request.VarietyWeight.Value);
                }
                catch (ArgumentException ex)
                {
                    errors["weights"] = [ex.Message];
                }
            }
        }

        if (errors.Count > 0)
            return ApiProblem.Validation(errors);

        var householdId = HouseholdId.From(tenant.HouseholdId ?? Guid.Empty);
        Money? budgetMoney = request.Budget is > 0
            ? Money.FromDecimal(request.Budget.Value, await displayCurrency.GetAsync(ct))
            : null;

        await setPlanningSettingsService.ExecuteAsync(householdId, weekStart: null, budgetMoney, weights, ct);
        return TypedResults.Ok(await BuildMealPlanningResponseAsync(settingsRepo, displayCurrency, tenant, ct));
    }

    private static async Task<SettingsMealPlanningResponse> BuildMealPlanningResponseAsync(
        IHouseholdPlanningSettingsRepository settingsRepo,
        IDisplayCurrency displayCurrency,
        ITenantContext tenant,
        CancellationToken ct)
    {
        var householdId = HouseholdId.From(tenant.HouseholdId ?? Guid.Empty);
        var settings = await settingsRepo.FindByHouseholdAsync(householdId, ct);
        var currency = await displayCurrency.GetAsync(ct);
        var weights = settings?.DefaultPlanningWeights ?? PlanningWeights.Default;

        return new SettingsMealPlanningResponse(
            settings?.DefaultWeeklyBudget?.ToDecimal(),
            currency,
            weights.Waste,
            weights.Cost,
            weights.Variety,
            settings?.DefaultPlanningWeights is not null);
    }

    // ── Pantry Settings ───────────────────────────────────────────────────────

    private static async Task<IResult> GetPantrySettingsAsync(
        ExpiringSoonSettingsService expiringSoonSettings,
        HouseholdDefaultLocationService defaultLocationSettings,
        HouseholdDefaultProducedCategoryService producedCategorySettings,
        ILocationRepository locations,
        ICategoryRepository categories,
        CancellationToken ct) =>
        TypedResults.Ok(await BuildPantrySettingsResponseAsync(
            expiringSoonSettings, defaultLocationSettings, producedCategorySettings, locations, categories, ct));

    private static async Task<IResult> PutPantrySettingsAsync(
        [FromBody] UpdatePantrySettingsRequest request,
        ExpiringSoonSettingsService expiringSoonSettings,
        HouseholdDefaultLocationService defaultLocationSettings,
        HouseholdDefaultProducedCategoryService producedCategorySettings,
        ILocationRepository locations,
        ICategoryRepository categories,
        CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        if (request.ExpiringSoonDays < HouseholdInventorySettings.MinExpiringSoonDays
            || request.ExpiringSoonDays > HouseholdInventorySettings.MaxExpiringSoonDays)
        {
            errors["expiringSoonDays"] =
            [
                $"Choose between {HouseholdInventorySettings.MinExpiringSoonDays} and {HouseholdInventorySettings.MaxExpiringSoonDays} days.",
            ];
        }

        // Validate location and category up front before writing any field (atomic validation parity).
        var locationValidation = await defaultLocationSettings.ValidateLocationAsync(request.DefaultLocationId, ct);
        if (locationValidation.IsFailure)
            errors["defaultLocationId"] = [locationValidation.Error.Description];

        var categoryValidation = await producedCategorySettings.ValidateAsync(request.DefaultProducedCategoryId, ct);
        if (categoryValidation.IsFailure)
            errors["defaultProducedCategoryId"] = [categoryValidation.Error.Description];

        if (errors.Count > 0)
            return ApiProblem.Validation(errors);

        var daysResult = await expiringSoonSettings.SetDaysAsync(request.ExpiringSoonDays, ct);
        if (daysResult.IsFailure)
            return ApiProblem.Validation(new Dictionary<string, string[]> { ["expiringSoonDays"] = [daysResult.Error.Description] });

        var categoryResult = await producedCategorySettings.SetAsync(request.DefaultProducedCategoryId, ct);
        if (categoryResult.IsFailure)
            return ApiProblem.Validation(new Dictionary<string, string[]> { ["defaultProducedCategoryId"] = [categoryResult.Error.Description] });

        var locationResult = await defaultLocationSettings.SetDefaultLocationAsync(request.DefaultLocationId, ct);
        if (locationResult.IsFailure)
            return ApiProblem.Validation(new Dictionary<string, string[]> { ["defaultLocationId"] = [locationResult.Error.Description] });

        return TypedResults.Ok(await BuildPantrySettingsResponseAsync(
            expiringSoonSettings, defaultLocationSettings, producedCategorySettings, locations, categories, ct));
    }

    private static async Task<SettingsPantryResponse> BuildPantrySettingsResponseAsync(
        ExpiringSoonSettingsService expiringSoonSettings,
        HouseholdDefaultLocationService defaultLocationSettings,
        HouseholdDefaultProducedCategoryService producedCategorySettings,
        ILocationRepository locations,
        ICategoryRepository categories,
        CancellationToken ct)
    {
        var days = await expiringSoonSettings.GetDaysAsync(ct);
        var defaultLocationId = await defaultLocationSettings.GetDefaultLocationIdAsync(ct);
        var defaultProducedCategoryId = await producedCategorySettings.GetDefaultProducedCategoryIdAsync(ct);

        var locationOptions = (await locations.ListActiveAsync(ct))
            .OrderBy(l => l.Name, StringComparer.OrdinalIgnoreCase)
            .Select(l => new CatalogOptionDto(l.Id.Value, l.Name, IsArchived: false))
            .ToList();

        var categoryOptions = (await categories.ListActiveAsync(ct))
            .Select(c => new CatalogOptionDto(c.Id.Value, c.Name, IsArchived: false))
            .ToList();

        return new SettingsPantryResponse(
            days,
            defaultLocationId,
            defaultProducedCategoryId,
            locationOptions,
            categoryOptions);
    }

    // ── Expiry Defaults ───────────────────────────────────────────────────────

    private static async Task<IResult> GetExpiryDefaultsAsync(
        HouseholdExpiryDefaultsService service,
        CancellationToken ct)
    {
        var (afterFreezing, afterThawing) = await service.GetAsync(ct);
        return TypedResults.Ok(new SettingsExpiryResponse(afterFreezing, afterThawing));
    }

    private static async Task<IResult> PutExpiryDefaultsAsync(
        [FromBody] UpdateExpiryDefaultsRequest request,
        HouseholdExpiryDefaultsService service,
        CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        if (request.AfterFreezing is < HouseholdExpiryDefaultsService.MinDays or > HouseholdExpiryDefaultsService.MaxDays)
            errors["afterFreezing"] = [$"Choose between {HouseholdExpiryDefaultsService.MinDays} and {HouseholdExpiryDefaultsService.MaxDays} days."];
        if (request.AfterThawing is < HouseholdExpiryDefaultsService.MinDays or > HouseholdExpiryDefaultsService.MaxDays)
            errors["afterThawing"] = [$"Choose between {HouseholdExpiryDefaultsService.MinDays} and {HouseholdExpiryDefaultsService.MaxDays} days."];
        if (errors.Count > 0)
            return ApiProblem.Validation(errors);

        var result = await service.SetAllAsync(request.AfterFreezing, request.AfterThawing, ct);
        if (result.IsFailure)
        {
            if (result.Error == Error.Unauthorized)
                return ApiProblem.Create(StatusCodes.Status401Unauthorized, "Unauthorized", result.Error.Description, "unauthorized");
            if (result.Error == Error.NotFound)
                return ApiProblem.Create(StatusCodes.Status404NotFound, "Not found", result.Error.Description, "not_found");
            return ApiProblem.Validation(new Dictionary<string, string[]> { ["expiry"] = [result.Error.Description] });
        }

        return TypedResults.Ok(new SettingsExpiryResponse(result.Value.AfterFreezing, result.Value.AfterThawing));
    }

    // ── AI Assistance ─────────────────────────────────────────────────────────

    private static async Task<IResult> GetAiSettingsAsync(
        AiAssistanceSettingsService service,
        CancellationToken ct) =>
        TypedResults.Ok(new SettingsAiResponse(await service.IsEnabledAsync(ct)));

    private static async Task<IResult> PutAiSettingsAsync(
        [FromBody] UpdateAiSettingsRequest request,
        AiAssistanceSettingsService service,
        CancellationToken ct)
    {
        var result = await service.SetEnabledAsync(request.Enabled, ct);
        if (result.IsFailure)
        {
            if (result.Error == Error.Unauthorized)
                return ApiProblem.Create(StatusCodes.Status401Unauthorized, "Unauthorized", result.Error.Description, "unauthorized");
            return ApiProblem.Create(StatusCodes.Status404NotFound, "Not found", result.Error.Description, "not_found");
        }

        return TypedResults.Ok(new SettingsAiResponse(await service.IsEnabledAsync(ct)));
    }

    // ── Stores & Deals ────────────────────────────────────────────────────────

    private static async Task<IResult> GetStoreSubscriptionsAsync(
        ManageSubscriptions service,
        CancellationToken ct) =>
        TypedResults.Ok(await BuildStoreSubscriptionsResponseAsync(service, ct));

    private static async Task<IResult> SearchStoreDirectoryAsync(
        [FromQuery] string? postalCode,
        [FromQuery] string? q,
        ManageSubscriptions service,
        CancellationToken ct)
    {
        var trimmedPostal = (postalCode ?? string.Empty).Trim();
        var trimmedQuery = string.IsNullOrWhiteSpace(q) ? null : q.Trim();

        var results = await service.SearchDirectoryAsync(trimmedPostal, trimmedQuery, ct);
        var subscriptions = await service.ListAsync(ct);
        var activeNames = subscriptions
            .Where(s => s.IsActive)
            .Select(s => s.StoreName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var items = results
            .Select(m => new StoreDirectoryMerchantDto(
                m.ExternalRef,
                m.Name,
                trimmedPostal,
                activeNames.Contains(m.Name)))
            .ToList();

        return TypedResults.Ok(new SettingsStoreSearchResponse(trimmedPostal, trimmedQuery, items));
    }

    private static async Task<IResult> SubscribeStoreAsync(
        [FromBody] SubscribeStoreRequest request,
        ManageSubscriptions service,
        CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(request.ExternalRef))
            errors["externalRef"] = ["Merchant reference is required."];
        if (string.IsNullOrWhiteSpace(request.Name))
            errors["name"] = ["Store name is required."];
        if (errors.Count > 0)
            return ApiProblem.Validation(errors);

        var result = await service.SubscribeAsync(
            request.ExternalRef.Trim(),
            request.Name.Trim(),
            (request.PostalCode ?? string.Empty).Trim(),
            ct);

        if (result.IsFailure)
        {
            if (result.Error == Error.Unauthorized)
                return ApiProblem.Create(StatusCodes.Status401Unauthorized, "Unauthorized", result.Error.Description, "unauthorized");
            return ApiProblem.Validation(new Dictionary<string, string[]> { ["postalCode"] = [result.Error.Description] });
        }

        return TypedResults.Created(
            $"/api/v1/settings/stores/subscriptions/{result.Value.Value}",
            await BuildStoreSubscriptionsResponseAsync(service, ct));
    }

    private static async Task<IResult> PatchStoreSubscriptionAsync(
        Guid id,
        [FromBody] PatchStoreSubscriptionRequest request,
        ManageSubscriptions service,
        CancellationToken ct)
    {
        Result result;
        if (string.Equals(request.Action, "pause", StringComparison.OrdinalIgnoreCase))
            result = await service.PauseAsync(StoreSubscriptionId.From(id), ct);
        else if (string.Equals(request.Action, "resume", StringComparison.OrdinalIgnoreCase))
            result = await service.ResumeAsync(StoreSubscriptionId.From(id), ct);
        else
        {
            return ApiProblem.Validation(new Dictionary<string, string[]>
            {
                ["action"] = ["Action must be 'pause' or 'resume'."],
            });
        }

        if (result.IsFailure)
            return ApiProblem.Create(StatusCodes.Status404NotFound, "Not found", result.Error.Description, "not_found");

        return TypedResults.Ok(await BuildStoreSubscriptionsResponseAsync(service, ct));
    }

    private static async Task<IResult> UnsubscribeStoreAsync(
        Guid id,
        ManageSubscriptions service,
        CancellationToken ct)
    {
        var result = await service.UnsubscribeAsync(StoreSubscriptionId.From(id), ct);
        if (result.IsFailure)
            return ApiProblem.Create(StatusCodes.Status404NotFound, "Not found", result.Error.Description, "not_found");

        return TypedResults.Ok(await BuildStoreSubscriptionsResponseAsync(service, ct));
    }

    private static async Task<SettingsStoreSubscriptionsResponse> BuildStoreSubscriptionsResponseAsync(
        ManageSubscriptions service,
        CancellationToken ct)
    {
        var all = await service.ListAsync(ct);
        var dtos = all.Select(s =>
        {
            var (statusTone, statusLabel) = ResolveFreshnessBadge(s);
            return new StoreSubscriptionDto(
                s.Id.Value,
                s.StoreId,
                s.StoreName,
                s.PostalCode,
                s.IsActive,
                s.FlyerValidityLapsed,
                s.FlyerValidTo?.ToString("yyyy-MM-dd"),
                statusTone,
                statusLabel);
        }).ToList();

        return new SettingsStoreSubscriptionsResponse(dtos);
    }

    private static (string Tone, string Label) ResolveFreshnessBadge(SubscriptionView s)
    {
        if (!s.IsActive)
            return ("neutral", "Paused");
        if (s.LastPulledAt is null)
            return ("neutral", "Not pulled yet");
        if (s.FlyerValidityLapsed)
            return ("warning", s.FlyerValidTo is { } validTo ? $"Expired {validTo:d MMM}" : "Expired");
        if (s.LastNewContentAt is null)
            return ("neutral", "No new content yet");
        return ("success", $"Confirmed current · {s.LastNewContentAt.Value:d MMM}");
    }
}

public sealed record SettingsMembersResponse(
    IReadOnlyList<SettingsMemberDto> Members,
    IReadOnlyList<SettingsInviteDto> Invites);

public sealed record SettingsMemberDto(string UserId, string DisplayName, string Initial);

public sealed record SettingsInviteDto(
    Guid Id,
    string Email,
    string Token,
    string JoinUrl,
    string InvitedBy,
    DateTimeOffset ExpiresAt,
    bool IsExpired);

public sealed record CreateMemberInviteRequest(string Email);

public sealed record SettingsCurrencyResponse(
    string Currency,
    IReadOnlyList<CurrencyOptionDto> Options);

public sealed record CurrencyOptionDto(string Code, string Label);

public sealed record UpdateCurrencyRequest(string Currency);

public sealed record SettingsTagsResponse(
    IReadOnlyList<SettingsTagDto> Tags,
    IReadOnlyList<RecipeMetadataGapDto> MetadataGaps);

public sealed record SettingsTagDto(
    Guid Id,
    string Name,
    string? Category,
    bool IsArchived);

public sealed record RecipeMetadataGapDto(
    Guid RecipeId,
    string Name,
    IReadOnlyList<string> MissingCategories);

public sealed record CreateTagRequest(string Name, string? Category);

public sealed record UpdateTagRequest(
    string? Name = null,
    bool? UpdateCategory = null,
    string? Category = null,
    bool? IsArchived = null);

public sealed record SettingsMealSlotsResponse(
    IReadOnlyList<SettingsMealSlotDto> Slots,
    IReadOnlyList<SettingsSlotMemberDto> Members);

public sealed record SettingsMealSlotDto(
    Guid Id,
    string Label,
    int Ordinal,
    IReadOnlyList<Guid> DefaultAttendees,
    bool IncludeInAutoPlan);

public sealed record SettingsSlotMemberDto(Guid UserId, string DisplayName, string Initials);

public sealed record CreateMealSlotRequest(string Label);

public sealed record RenameMealSlotRequest(string Label);

public sealed record ReorderMealSlotsRequest(IReadOnlyList<Guid> Ids);

public sealed record SetMealSlotAttendeesRequest(IReadOnlyList<Guid> MemberIds);

public sealed record SetMealSlotAutoPlanRequest(bool Enabled);

public sealed record SettingsPreferencesResponse(
    Guid CurrentUserId,
    int TotalTags,
    int SetCount,
    int NeutralCount,
    IReadOnlyList<SettingsSlotMemberDto> Members,
    IReadOnlyList<SettingsPreferenceGroupDto> Groups);

public sealed record SettingsPreferenceGroupDto(
    string Category,
    int? CategoryHue,
    int SetCount,
    IReadOnlyList<SettingsPreferenceTagDto> Tags);

public sealed record SettingsPreferenceTagDto(Guid TagId, string Name, string Stance);

public sealed record SetPreferenceStanceRequest(Guid TagId, string Stance);

public sealed record SettingsMealPlanningResponse(
    decimal? Budget,
    string Currency,
    int WasteWeight,
    int CostWeight,
    int VarietyWeight,
    bool HasCustomWeights);

public sealed record UpdateMealPlanningRequest(
    decimal? Budget,
    int? WasteWeight,
    int? CostWeight,
    int? VarietyWeight);

public sealed record SettingsPantryResponse(
    int ExpiringSoonDays,
    Guid? DefaultLocationId,
    Guid? DefaultProducedCategoryId,
    IReadOnlyList<CatalogOptionDto> Locations,
    IReadOnlyList<CatalogOptionDto> Categories);

public sealed record UpdatePantrySettingsRequest(
    int ExpiringSoonDays,
    Guid? DefaultLocationId,
    Guid? DefaultProducedCategoryId);

public sealed record SettingsExpiryResponse(int AfterFreezing, int AfterThawing);

public sealed record UpdateExpiryDefaultsRequest(int AfterFreezing, int AfterThawing);

public sealed record SettingsAiResponse(bool Enabled);

public sealed record UpdateAiSettingsRequest(bool Enabled);

public sealed record SettingsStoreSubscriptionsResponse(
    IReadOnlyList<StoreSubscriptionDto> Subscriptions);

public sealed record StoreSubscriptionDto(
    Guid Id,
    Guid StoreId,
    string StoreName,
    string PostalCode,
    bool IsActive,
    bool FlyerValidityLapsed,
    string? FlyerValidTo,
    string StatusTone,
    string StatusLabel);

public sealed record SettingsStoreSearchResponse(
    string PostalCode,
    string? Query,
    IReadOnlyList<StoreDirectoryMerchantDto> Results);

public sealed record StoreDirectoryMerchantDto(
    string ExternalRef,
    string Name,
    string PostalCode,
    bool IsSubscribed);

public sealed record SubscribeStoreRequest(
    string ExternalRef,
    string Name,
    string PostalCode);

public sealed record PatchStoreSubscriptionRequest(string Action);
