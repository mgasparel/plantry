using Plantry.Web.Pages.Shared;
using Plantry.Web.Today;

namespace Plantry.Web.Api;

internal static class TodayEndpoints
{
    public static RouteGroupBuilder MapTodayEndpoints(this RouteGroupBuilder v1)
    {
        var group = v1.MapGroup("/today")
            .WithTags("Today")
            .RequireAuthorization();

        group.MapGet("/", GetTodayAsync)
            .WithName("GetToday")
            .Produces<TodayResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        return group;
    }

    private static async Task<IResult> GetTodayAsync(
        TodayDashboardQuery dashboardQuery,
        CancellationToken ct)
    {
        var data = await dashboardQuery.LoadAsync(ct);

        var memberLookup = data.Members
            .Select((m, idx) => (Member: m, ColorIndex: idx % 8))
            .ToDictionary(x => x.Member.UserId, x => x);

        var banners = data.PendingReviewBanners
            .Select(b => new TodayReviewBannerDto(
                b.Kind, b.SessionId, b.Title, b.Sub, b.ActionUrl, b.CreatedAt))
            .ToList();

        var meals = data.PlannedMealsToday
            .Select(slot =>
            {
                var attendees = slot.EffectiveAttendees
                    .Select(id => memberLookup.TryGetValue(id, out var entry)
                        ? new TodayAttendeeDto(entry.Member.UserId, entry.Member.DisplayName, entry.Member.Initials, entry.ColorIndex)
                        : null)
                    .Where(a => a is not null)
                    .Select(a => a!)
                    .ToList();

                var dishes = slot.Dishes
                    .Select(d => new TodayPlannedDishDto(
                        d.Name,
                        d.Kind.ToString(),
                        d.Servings,
                        d.Quantity,
                        d.UnitCode,
                        TodayDashboardQuery.FormatDishQuantity(d)))
                    .ToList();

                return new TodayMealSlotDto(
                    slot.SlotId.Value,
                    slot.SlotLabel,
                    slot.IsPlanned,
                    slot.MealId == Guid.Empty ? null : slot.MealId,
                    slot.RecipeId,
                    slot.RecipeName,
                    slot.HasPhoto,
                    slot.HasPhoto && slot.RecipeId is { } rid ? $"/Recipes/Details/{rid}?handler=Photo" : null,
                    dishes,
                    slot.Note,
                    slot.CookTimeMinutes,
                    attendees,
                    slot.IsFullyCookable,
                    slot.HasExpiringIngredients,
                    slot.IsCooked);
            })
            .ToList();

        var expiring = data.ExpiringSoon
            .Select(item =>
            {
                var (label, tier) = ExpiryDisplay.Format(item.SoonestExpiry, data.TodayUtc);
                return new TodayExpiringItemDto(
                    item.ProductId,
                    item.Name,
                    item.TotalQuantity,
                    item.DisplayUnitCode,
                    item.LocationDisplay,
                    item.SoonestExpiry.ToString("yyyy-MM-dd"),
                    item.DaysLeft,
                    item.IsExpired,
                    label,
                    tier);
            })
            .ToList();

        TodayStatsDto? stats = data.TodayStats is { } s
            ? new TodayStatsDto(
                s.RotatingFactText,
                s.StreakChips.Select(c => new TodayStreakChipDto(c.Icon, c.Value, c.Label)).ToList())
            : null;

        return TypedResults.Ok(new TodayResponse(
            data.Greeting,
            data.HouseholdName,
            data.DateDisplay,
            data.TodayUtc.ToString("yyyy-MM-dd"),
            data.ExpiringSoonDays,
            data.IsColdStart,
            data.ShowTakeStockCta,
            banners,
            meals,
            data.AllMealsPlanned,
            expiring,
            data.ExpiringUrgent,
            stats));
    }
}

public sealed record TodayResponse(
    string Greeting,
    string HouseholdName,
    string DateDisplay,
    string Today,
    int ExpiringSoonDays,
    bool IsColdStart,
    bool ShowTakeStockCta,
    IReadOnlyList<TodayReviewBannerDto> PendingReviewBanners,
    IReadOnlyList<TodayMealSlotDto> PlannedMealsToday,
    bool AllMealsPlanned,
    IReadOnlyList<TodayExpiringItemDto> ExpiringSoon,
    bool ExpiringUrgent,
    TodayStatsDto? Stats);

public sealed record TodayReviewBannerDto(
    string Kind,
    string SessionId,
    string Title,
    string Sub,
    string ActionUrl,
    DateTimeOffset CreatedAt);

public sealed record TodayAttendeeDto(
    Guid UserId,
    string DisplayName,
    string Initials,
    int ColorIndex);

public sealed record TodayPlannedDishDto(
    string Name,
    string Kind,
    int Servings,
    decimal? Quantity,
    string? UnitCode,
    string FormattedQuantity);

public sealed record TodayMealSlotDto(
    Guid SlotId,
    string SlotLabel,
    bool IsPlanned,
    Guid? MealId,
    Guid? RecipeId,
    string? RecipeName,
    bool HasPhoto,
    string? PhotoUrl,
    IReadOnlyList<TodayPlannedDishDto> Dishes,
    string? Note,
    int? CookTimeMinutes,
    IReadOnlyList<TodayAttendeeDto> EffectiveAttendees,
    bool IsFullyCookable,
    bool HasExpiringIngredients,
    bool IsCooked);

public sealed record TodayExpiringItemDto(
    Guid ProductId,
    string Name,
    decimal TotalQuantity,
    string DisplayUnitCode,
    string? LocationDisplay,
    string SoonestExpiry,
    int DaysLeft,
    bool IsExpired,
    string ExpiryLabel,
    string ExpiryTier);

public sealed record TodayStatsDto(
    string RotatingFactText,
    IReadOnlyList<TodayStreakChipDto> StreakChips);

public sealed record TodayStreakChipDto(string Icon, string Value, string Label);
