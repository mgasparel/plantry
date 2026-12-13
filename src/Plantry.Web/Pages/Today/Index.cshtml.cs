using System.Globalization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Plantry.Market.Application;
using Plantry.Identity.Domain;
using Plantry.Intake.Application;
using Plantry.Pantry.Application;
using Plantry.Pantry.Domain;
using Plantry.Intake.Domain;
using Plantry.Planning.Application;
using Plantry.Planning.Domain;
using Plantry.Recipes.Domain;
using Plantry.SharedKernel;
using Plantry.SharedKernel.Domain;
using Plantry.SharedKernel.Tenancy;
using Plantry.Web.Today;

namespace Plantry.Web.Pages.Today;

/// <summary>
/// A single review banner to surface on the Today page.
///
/// The <see cref="Kind"/> discriminator is the extension point: new banner types (e.g. "deal"
/// for Phase-5, plantry-bpw) add a new kind value and a corresponding icon/colour variant in
/// <c>_ReviewBannerStack.cshtml</c> — no structural change to this record or to <see cref="IndexModel"/>
/// is needed.
/// </summary>
/// <param name="Kind">Banner category — "intake" (Ready intake session) or "deal" (Phase-5 deal-review, plantry-bpw).</param>
/// <param name="SessionId">Stable dismiss/DOM key — the intake session ID for an intake banner, or the fixed
///   "deal-review" sentinel for the (single) deal banner.</param>
/// <param name="Title">Primary banner text, e.g. "7 items from Whole Foods are ready to review".</param>
/// <param name="Sub">Secondary text, e.g. "Forwarded by email · 2 hours ago".</param>
/// <param name="ActionUrl">URL the Review button navigates to, e.g. "/Intake/Review/{id}" or "/Deals/Review".</param>
/// <param name="CreatedAt">When the session was created — used to format the relative timestamp.</param>
public sealed record ReviewBannerItem(
    string Kind,
    string SessionId,
    string Title,
    string Sub,
    string ActionUrl,
    DateTimeOffset CreatedAt);

/// <summary>
/// Per-dish data for a planned meal in the Today band (plantry-nlg4) — mirrors the fields
/// MealPlan's <c>MealCardDishVm</c> (MealPlan/Index.cshtml.cs) carries for name/quantity/unit
/// fidelity: name, kind, servings, and a nullable unit code. Deliberately excludes MealPlan's
/// Cook-strip-only fields (<c>CookedAt</c>, <c>HasPhoto</c> per dish) — porting cook-strip state
/// onto Today is the redesign ticket's (plantry-5oaa) territory, not this one.
/// </summary>
/// <param name="Kind">
/// The authoritative discriminator for display formatting (plantry-r2yf AC6) — <see cref="FormatDishQuantity"/>
/// branches on this, not on <see cref="UnitCode"/> nullness, so a product dish always renders its
/// unit code (or the unresolved-unit placeholder) even if constructed without one.
/// </param>
/// <param name="UnitCode">
/// The product's default unit's display code — left at its null default for a recipe dish;
/// "?" (<see cref="DishDisplayPlaceholders.UnresolvedUnitCode"/>) when a product dish's unit could
/// not be resolved. Mirrors the convention MealPlan's <c>MealCardDishVm.UnitCode</c> established
/// (plantry-ri26).
/// </param>
public sealed record PlannedMealDishVm(string Name, DishKind Kind, int Servings, string? UnitCode = null, decimal? Quantity = null);

/// <summary>
/// View model for a single meal slot in the Today planned-meals band (plantry-zp7).
/// Represents either a planned meal or an empty slot for the current date.
/// </summary>
/// <param name="SlotId">The meal slot's stable ID.</param>
/// <param name="SlotLabel">Display label, e.g. "Breakfast".</param>
/// <param name="IsPlanned">True when the slot has at least one planned meal today.</param>
/// <param name="RecipeId">Primary recipe id when the first (or only) dish is a recipe; null for note meals or product-only meals.</param>
/// <param name="RecipeName">Display name of the primary recipe; null when not a recipe meal.</param>
/// <param name="HasPhoto">True when the primary recipe has a stored photo.</param>
/// <param name="Dishes">Every dish in the meal, each with its own name/kind/servings/unit (plantry-nlg4); empty for note meals.</param>
/// <param name="Note">Free-text note when the meal is note-based; null otherwise.</param>
/// <param name="CookTimeMinutes">Cook time for the primary recipe; null when unknown or no recipe.</param>
/// <param name="EffectiveAttendees">Resolved attendee user IDs (override ?? slot default).</param>
/// <param name="IsFullyCookable">True when fulfillment pct == 100 (all ingredients in stock).</param>
/// <param name="MealId">The planned meal's ID (for linking to the planner).</param>
/// <param name="HasExpiringIngredients">True when any ingredient has stock expiring within 4 days ("Use soon" flag).</param>
/// <param name="IsCooked">
/// True when the meal has at least one dish and every one of its <c>PlannedDish</c>es is present in
/// the <see cref="IMealPlanCookStatusReader.GetStatusesAsync"/> result (plantry-ohmb) — a recipe dish
/// via a matching <c>CookEvent</c>, a product dish via net-consumed journal movements (AC7). A
/// partially-cooked multi-dish meal stays <see langword="false"/> (AC2); always <see langword="false"/>
/// for note meals and empty slots (AC5), regardless of dish count.
/// </param>
public sealed record PlannedMealSlotVm(
    MealSlotId SlotId,
    string SlotLabel,
    bool IsPlanned,
    Guid? RecipeId,
    string? RecipeName,
    bool HasPhoto,
    IReadOnlyList<PlannedMealDishVm> Dishes,
    string? Note,
    int? CookTimeMinutes,
    IReadOnlyList<Guid> EffectiveAttendees,
    bool IsFullyCookable,
    Guid MealId,
    bool HasExpiringIngredients,
    bool IsCooked);

[Authorize]
public sealed class IndexModel(TodayDashboardQuery dashboardQuery) : PageModel
{
    /// <summary>The greeting text, e.g. "Good morning, Rivera household."</summary>
    public string Greeting { get; private set; } = string.Empty;

    /// <summary>Household name for the date line, e.g. "Rivera household".</summary>
    public string HouseholdName { get; private set; } = string.Empty;

    /// <summary>Formatted date string for the date line, e.g. "Thursday, June 18".</summary>
    public string DateDisplay { get; private set; } = string.Empty;

    /// <summary>
    /// True when the household has no stock, no recipes, and no pending intake sessions —
    /// triggers the Welcome hero instead of empty widget placeholders.
    /// </summary>
    public bool IsColdStart { get; private set; }

    /// <summary>
    /// True when the household has no tracked stock — surfaces the Take Stock CTA so
    /// the user is guided to /pantry/take-stock to populate the pantry (J6).
    /// Recedes once any stock exists; independent of IsColdStart so the CTA is shown
    /// even when the household has recipes but an empty pantry.
    /// </summary>
    public bool ShowTakeStockCta { get; private set; }

    /// <summary>
    /// Products expiring within the household's configured "expiring soon" horizon
    /// (or already expired), ordered soonest-first. Empty when <see cref="IsColdStart"/> is true
    /// or the household has no stock nearing expiry.
    /// </summary>
    public IReadOnlyList<ExpiringSoonItem> ExpiringSoon { get; private set; } = [];

    /// <summary>
    /// Today's date on the same UTC basis the inventory read model uses to compute
    /// <see cref="ExpiringSoonItem.SoonestExpiry"/> — so <c>_ExpiringWidget</c> can drive the shared
    /// <see cref="Plantry.Web.Pages.Shared.ExpiryDisplay"/> wording (e.g. "Expired 3d ago") from each item's
    /// date without re-deriving "today" and risking a one-day drift against the read model (plantry-fdoq).
    /// </summary>
    public DateOnly Today { get; private set; }

    /// <summary>
    /// Today's planned meal slots (one per active slot, in ordinal order) for the
    /// Phase-3 meals band (SPEC Page 0 §0c, plantry-zp7). Each slot is either planned
    /// (with recipe/dish/note info + fulfillment hint) or empty (showing a "Plan a meal" affordance).
    /// Empty list when <see cref="IsColdStart"/> is true or the household has no active meal slots.
    /// </summary>
    public IReadOnlyList<PlannedMealSlotVm> PlannedMealsToday { get; private set; } = [];

    /// <summary>
    /// True when every active meal slot has a planned meal today — triggers the
    /// "Every meal's planned" summary card in the meals band.
    /// </summary>
    public bool AllMealsPlanned => PlannedMealsToday.Count > 0 && PlannedMealsToday.All(s => s.IsPlanned);

    /// <summary>
    /// Household members for attendee avatar rendering in the meals band.
    /// Loaded once during <see cref="OnGetAsync"/> and consumed by <c>_PlannedMealsBand.cshtml</c>.
    /// Uses the <c>pl-av</c> avatar pattern (plenish.css §attendees) — each avatar gets a stable
    /// colour slot by index mod 8 so the same member always renders in the same hue.
    /// </summary>
    public List<HouseholdMember> Members { get; private set; } = [];

    /// <summary>
    /// The Today page review-banner stack (SPEC Page 0 §0b) — the kind-keyed set of pending-review
    /// prompts. Holds the <c>intake</c> banners (one per <c>Ready</c> intake session, plantry-yb6,
    /// newest first) followed, additively, by the single <c>deal</c> banner (Phase-5, plantry-bpw)
    /// when the household has any deal pending review in-window. Empty when <see cref="IsColdStart"/>
    /// is true or nothing is pending. The <see cref="ReviewBannerItem.Kind"/> field is the extensibility
    /// hook — the deal banner drops in as a new kind without restructuring this list or the partial.
    /// </summary>
    public IReadOnlyList<ReviewBannerItem> PendingReviewBanners { get; private set; } = [];

    /// <summary>
    /// True when the expiring-soon badge should render in the urgent tone (at least one item
    /// with 0 or 1 day remaining, including expired lots).
    /// </summary>
    public bool ExpiringUrgent => ExpiringSoon.Any(x => x.DaysLeft <= 1);

    /// <summary>
    /// The Today stats widget's rotating fact + streak chips (plantry-h9z9, stats-page-prototype.html
    /// appendix "Today" injection point). Null only when <see cref="IsColdStart"/> is true — Index.cshtml
    /// only renders <c>_StatsWidget</c> inside the same <c>!IsColdStart</c> block every other right-rail
    /// widget lives in, so the partial can safely dereference this with <c>!</c>.
    /// </summary>
    public TodayStatsVm? TodayStats { get; private set; }

    public async Task OnGetAsync(CancellationToken ct = default)
    {
        var data = await dashboardQuery.LoadAsync(ct);
        DateDisplay = data.DateDisplay;
        Today = data.TodayUtc;
        HouseholdName = data.HouseholdName;
        Greeting = data.Greeting;
        IsColdStart = data.IsColdStart;
        ShowTakeStockCta = data.ShowTakeStockCta;
        ExpiringSoon = data.ExpiringSoon;
        Members = data.Members;
        PlannedMealsToday = data.PlannedMealsToday;
        TodayStats = data.TodayStats;
        PendingReviewBanners = data.PendingReviewBanners;
    }

    internal static string FormatDishQuantity(PlannedMealDishVm dish) =>
        TodayDashboardQuery.FormatDishQuantity(dish);

    internal static string BuildBannerSub(PendingReviewRow row, DateTimeOffset now) =>
        TodayDashboardQuery.BuildBannerSub(row, now);

    internal static string BuildGreeting(int hour, string householdName) =>
        TodayDashboardQuery.BuildGreeting(hour, householdName);
}
