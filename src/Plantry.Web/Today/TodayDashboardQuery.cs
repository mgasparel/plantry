using System.Globalization;
using Plantry.Identity.Domain;
using Plantry.Intake.Application;
using Plantry.Intake.Domain;
using Plantry.Market.Application;
using Plantry.Pantry.Application;
using Plantry.Pantry.Domain;
using Plantry.Planning.Application;
using Plantry.Planning.Domain;
using Plantry.Recipes.Domain;
using Plantry.SharedKernel;
using Plantry.SharedKernel.Domain;
using Plantry.SharedKernel.Tenancy;
using Plantry.Web.Pages.Today;

namespace Plantry.Web.Today;

public sealed record TodayDashboardData(
    string Greeting,
    string HouseholdName,
    string DateDisplay,
    DateOnly TodayUtc,
    int ExpiringSoonDays,
    bool IsColdStart,
    bool ShowTakeStockCta,
    IReadOnlyList<ExpiringSoonItem> ExpiringSoon,
    IReadOnlyList<PlannedMealSlotVm> PlannedMealsToday,
    List<HouseholdMember> Members,
    IReadOnlyList<ReviewBannerItem> PendingReviewBanners,
    TodayStatsVm? TodayStats)
{
    public bool AllMealsPlanned => PlannedMealsToday.Count > 0 && PlannedMealsToday.All(s => s.IsPlanned);
    public bool ExpiringUrgent => ExpiringSoon.Any(x => x.DaysLeft <= 1);
}

/// <summary>
/// Lifted dashboard orchestration shared by legacy <c>Pages/Today/Index.cshtml.cs</c> and
/// <c>GET /api/v1/today</c> (ADR-025 Slice 3). Preserves the exact UTC vs Local calendar split
/// and zero-N+1 batched pre-passes.
/// </summary>
public sealed class TodayDashboardQuery(
    IHouseholdRepository households,
    IProductStockRepository stocks,
    IImportSessionRepository sessions,
    PendingReviewQuery pendingReview,
    InventoryQueryService inventoryQueries,
    IExpiringSoonHorizon expiringSoonHorizon,
    IMealPlanRepository mealPlanRepo,
    IMealSlotConfigRepository slotConfigRepo,
    PlanFulfillmentService planFulfillmentService,
    IRecipeReadModel recipeReadModel,
    IRecipeRepository recipeRepo,
    IHouseholdMemberReader memberReader,
    BrowseDeals browseDeals,
    IMealPlanCatalogProductReader catalogReader,
    IMealPlanCookStatusReader cookStatusReader,
    TodayStatsService todayStats,
    IClock clock,
    ITenantContext tenant)
{
    public async Task<TodayDashboardData> LoadAsync(CancellationToken ct = default)
    {
        var now = clock.UtcNow;
        var localNow = clock.ToLocal(now);
        var dateDisplay = localNow.ToString("dddd, MMMM d");
        var todayUtc = DateOnly.FromDateTime(now.UtcDateTime);

        if (tenant.HouseholdId is not { } hid)
        {
            return new TodayDashboardData(
                Greeting: BuildGreeting(localNow.Hour, string.Empty),
                HouseholdName: string.Empty,
                DateDisplay: dateDisplay,
                TodayUtc: todayUtc,
                ExpiringSoonDays: HouseholdInventorySettings.DefaultExpiringSoonDays,
                IsColdStart: true,
                ShowTakeStockCta: true,
                ExpiringSoon: [],
                PlannedMealsToday: [],
                Members: [],
                PendingReviewBanners: [],
                TodayStats: null);
        }

        var houseId = HouseholdId.From(hid);
        var household = await households.FindAsync(houseId, ct);
        var householdName = household?.Name ?? string.Empty;
        var greeting = BuildGreeting(localNow.Hour, householdName);

        var hasStock = await stocks.AnyForHouseholdAsync(houseId, ct);
        var hasRecipes = await recipeRepo.AnyForHouseholdAsync(houseId, ct);
        var hasPendingIntake = await sessions.HasPendingAsync(houseId, ct);

        var isColdStart = !hasStock && !hasRecipes && !hasPendingIntake;
        var showTakeStockCta = !hasStock;
        var expiringSoonDays = await expiringSoonHorizon.GetDaysAsync(ct);

        if (isColdStart)
        {
            return new TodayDashboardData(
                Greeting: greeting,
                HouseholdName: householdName,
                DateDisplay: dateDisplay,
                TodayUtc: todayUtc,
                ExpiringSoonDays: expiringSoonDays,
                IsColdStart: true,
                ShowTakeStockCta: showTakeStockCta,
                ExpiringSoon: [],
                PlannedMealsToday: [],
                Members: [],
                PendingReviewBanners: [],
                TodayStats: null);
        }

        var expiringSoon = await inventoryQueries.ExpiringSoonAsync(ct);
        var members = (await memberReader.ListMembersAsync(ct)).ToList();
        var plannedMealsToday = await LoadPlannedMealsTodayAsync(houseId, now, ct);
        var stats = await todayStats.BuildAsync(houseId, household?.CreatedAt ?? now, clock.ToLocalDate(now), ct);

        var banners = new List<ReviewBannerItem>(await LoadReviewBannersAsync(houseId, now, ct));
        if (await LoadDealReviewBannerAsync(now, ct) is { } dealBanner)
            banners.Add(dealBanner);

        return new TodayDashboardData(
            Greeting: greeting,
            HouseholdName: householdName,
            DateDisplay: dateDisplay,
            TodayUtc: todayUtc,
            ExpiringSoonDays: expiringSoonDays,
            IsColdStart: false,
            ShowTakeStockCta: showTakeStockCta,
            ExpiringSoon: expiringSoon,
            PlannedMealsToday: plannedMealsToday,
            Members: members,
            PendingReviewBanners: banners,
            TodayStats: stats);
    }

    private async Task<IReadOnlyList<PlannedMealSlotVm>> LoadPlannedMealsTodayAsync(
        HouseholdId householdId,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var today = clock.ToLocalDate(now);

        var slotConfig = await slotConfigRepo.FindByHouseholdAsync(householdId, ct);
        if (slotConfig is null) return [];

        var activeSlots = slotConfig.Slots
            .Where(s => s.IsActive)
            .OrderBy(s => s.Ordinal)
            .ToList();
        if (activeSlots.Count == 0) return [];

        var weekStart = Plantry.Planning.Domain.MealPlan.NormalizeToMonday(today);
        var plan = await mealPlanRepo.FindByWeekAsync(householdId, weekStart, ct);

        var slotMeals = new List<(MealSlot Slot, PlannedMeal? Meal)>(activeSlots.Count);
        foreach (var slot in activeSlots)
        {
            var meal = plan?.MealsInCell(today, slot.Id)
                .OrderBy(m => m.Ordinal)
                .FirstOrDefault();
            slotMeals.Add((slot, meal));
        }

        var allProductIds = slotMeals
            .Where(sm => sm.Meal is { Note: null })
            .SelectMany(sm => sm.Meal!.PlannedDishes)
            .Where(d => d.ProductId.HasValue)
            .Select(d => d.ProductId!.Value)
            .Distinct()
            .ToList();

        IReadOnlyDictionary<Guid, string> productNames = allProductIds.Count > 0
            ? await catalogReader.ResolveNamesAsync(allProductIds, ct)
            : new Dictionary<Guid, string>();
        if (allProductIds.Count > 0)
            _ = await catalogReader.ResolveDefaultUnitCodesAsync(allProductIds, ct);
        var savedUnitIds = slotMeals
            .Where(sm => sm.Meal is { Note: null })
            .SelectMany(sm => sm.Meal!.PlannedDishes)
            .Where(d => d.ProductId.HasValue && d.UnitId.HasValue && d.UnitId.Value != Guid.Empty)
            .Select(d => d.UnitId!.Value)
            .Distinct()
            .ToList();
        IReadOnlyDictionary<Guid, string> savedUnitCodes = savedUnitIds.Count > 0
            ? await catalogReader.ResolveUnitCodesAsync(savedUnitIds, ct)
            : new Dictionary<Guid, string>();

        var allRecipeIds = slotMeals
            .Where(sm => sm.Meal is { Note: null })
            .SelectMany(sm => sm.Meal!.PlannedDishes)
            .Where(d => d.RecipeId.HasValue)
            .Select(d => d.RecipeId!.Value)
            .Distinct()
            .ToList();

        IReadOnlyDictionary<Guid, RecipeReadModel> recipeModels = allRecipeIds.Count > 0
            ? await recipeReadModel.GetByIdsAsync(allRecipeIds, ct)
            : new Dictionary<Guid, RecipeReadModel>();

        var allTodayDishIds = slotMeals
            .Where(sm => sm.Meal is { Note: null })
            .SelectMany(sm => sm.Meal!.PlannedDishes)
            .Select(d => d.Id.Value)
            .Distinct()
            .ToList();

        IReadOnlyDictionary<Guid, DishCookStatus> cookStatusByDish = allTodayDishIds.Count > 0
            ? await cookStatusReader.GetStatusesAsync(allTodayDishIds, ct)
            : new Dictionary<Guid, DishCookStatus>();

        var result = new List<PlannedMealSlotVm>(activeSlots.Count);

        foreach (var (slot, meal) in slotMeals)
        {
            if (meal is null)
            {
                result.Add(new PlannedMealSlotVm(
                    SlotId: slot.Id,
                    SlotLabel: slot.Label,
                    IsPlanned: false,
                    RecipeId: null,
                    RecipeName: null,
                    HasPhoto: false,
                    Dishes: [],
                    Note: null,
                    CookTimeMinutes: null,
                    EffectiveAttendees: slot.DefaultAttendees,
                    IsFullyCookable: false,
                    MealId: Guid.Empty,
                    HasExpiringIngredients: false,
                    IsCooked: false));
                continue;
            }

            MealFulfillment fulfillment = MealFulfillment.None;
            if (meal.Note is null && meal.PlannedDishes.Count > 0)
                fulfillment = await planFulfillmentService.RollUpMealAsync(meal, today, ct);

            Guid? primaryRecipeId = null;
            string? primaryRecipeName = null;
            bool hasPhoto = false;
            int? cookTimeMinutes = null;
            var dishVms = new List<PlannedMealDishVm>();

            if (meal.Note is null)
            {
                foreach (var dish in meal.PlannedDishes.OrderBy(d => d.Ordinal))
                {
                    if (dish.RecipeId.HasValue)
                    {
                        var recipeModel = recipeModels.GetValueOrDefault(dish.RecipeId.Value);
                        var name = recipeModel?.Name ?? "Unknown recipe";
                        dishVms.Add(new PlannedMealDishVm(name, DishKind.Recipe, dish.Servings ?? 0));

                        if (!primaryRecipeId.HasValue)
                        {
                            primaryRecipeId = dish.RecipeId.Value;
                            primaryRecipeName = name;
                            hasPhoto = recipeModel?.HasPhoto ?? false;
                            cookTimeMinutes = recipeModel?.CookTimeMinutes;
                        }
                    }
                    else if (dish.ProductId.HasValue)
                    {
                        var name = productNames.GetValueOrDefault(
                            dish.ProductId.Value, DishDisplayPlaceholders.UnknownProductName);
                        var unitCode = dish.UnitId is { } savedUnit && savedUnit != Guid.Empty
                            ? savedUnitCodes.GetValueOrDefault(savedUnit, DishDisplayPlaceholders.UnresolvedUnitCode)
                            : DishDisplayPlaceholders.UnresolvedUnitCode;
                        dishVms.Add(new PlannedMealDishVm(name, DishKind.Product, dish.Servings ?? 0, unitCode, dish.Quantity));
                    }
                }
            }

            var effectiveAttendees = (IReadOnlyList<Guid>)(meal.AttendeesOverride ?? slot.DefaultAttendees);
            var isCooked = meal.Note is null
                && meal.PlannedDishes.Count > 0
                && meal.PlannedDishes.All(d => cookStatusByDish.ContainsKey(d.Id.Value));

            result.Add(new PlannedMealSlotVm(
                SlotId: slot.Id,
                SlotLabel: slot.Label,
                IsPlanned: true,
                RecipeId: primaryRecipeId,
                RecipeName: primaryRecipeName,
                HasPhoto: hasPhoto,
                Dishes: dishVms,
                Note: meal.Note,
                CookTimeMinutes: cookTimeMinutes,
                EffectiveAttendees: effectiveAttendees,
                IsFullyCookable: fulfillment.FulfillmentPercent == 100,
                MealId: meal.Id.Value,
                HasExpiringIngredients: fulfillment.HasExpiringIngredients,
                IsCooked: isCooked));
        }

        return result;
    }

    private async Task<IReadOnlyList<ReviewBannerItem>> LoadReviewBannersAsync(
        HouseholdId householdId,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var rows = await pendingReview.ExecuteAsync(householdId, ct);
        return rows.Select(r =>
        {
            var storePart = string.IsNullOrWhiteSpace(r.Store) ? "your receipt" : r.Store;
            var itemWord = r.ItemCount == 1 ? "item" : "items";
            var title = $"{r.ItemCount} {itemWord} from {storePart} {(r.ItemCount == 1 ? "is" : "are")} ready to review";
            return new ReviewBannerItem(
                Kind: "intake",
                SessionId: r.Id.Value.ToString(),
                Title: title,
                Sub: BuildBannerSub(r, now),
                ActionUrl: $"/Intake/Review/{r.Id.Value}",
                CreatedAt: r.CreatedAt);
        }).ToList();
    }

    private async Task<ReviewBannerItem?> LoadDealReviewBannerAsync(DateTimeOffset now, CancellationToken ct)
    {
        var board = await browseDeals.BrowseAsync(ct);
        var pending = board.PendingCount;
        if (pending == 0) return null;

        var dealWord = pending == 1 ? "deal" : "deals";
        return new ReviewBannerItem(
            Kind: "deal",
            SessionId: "deal-review",
            Title: $"{pending} flyer {dealWord} ready to review",
            Sub: "Confirm the matches to start tracking their sale prices",
            ActionUrl: Plantry.Web.Pages.Deals.IndexModel.ReviewQueueUrl,
            CreatedAt: now);
    }

    public static string FormatDishQuantity(PlannedMealDishVm dish) =>
        dish.Kind == DishKind.Product
            ? $"{dish.Quantity?.ToString("0.###", CultureInfo.InvariantCulture) ?? "?"} {dish.UnitCode ?? DishDisplayPlaceholders.UnresolvedUnitCode}"
            : $"{dish.Servings} serving{(dish.Servings == 1 ? "" : "s")}";

    public static string BuildBannerSub(PendingReviewRow row, DateTimeOffset now)
    {
        var age = now - row.CreatedAt;
        string relTime;
        if (age.TotalMinutes < 1)
            relTime = "just now";
        else if (age.TotalMinutes < 60)
            relTime = $"{(int)age.TotalMinutes} minute{((int)age.TotalMinutes == 1 ? "" : "s")} ago";
        else if (age.TotalHours < 24)
            relTime = $"{(int)age.TotalHours} hour{((int)age.TotalHours == 1 ? "" : "s")} ago";
        else
            relTime = $"{(int)age.TotalDays} day{((int)age.TotalDays == 1 ? "" : "s")} ago";

        return $"Receipt · {relTime}";
    }

    public static string BuildGreeting(int hour, string householdName)
    {
        var salutation = hour switch
        {
            >= 5 and < 12 => "Good morning",
            >= 12 and < 17 => "Good afternoon",
            >= 17 and < 21 => "Good evening",
            _ => "Good night",
        };

        return string.IsNullOrWhiteSpace(householdName)
            ? $"{salutation}."
            : $"{salutation}, {householdName}.";
    }
}
