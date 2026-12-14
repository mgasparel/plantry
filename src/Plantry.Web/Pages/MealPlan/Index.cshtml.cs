using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.ViewEngines;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Mvc.Rendering;
using Plantry.Planning.Application;
using Plantry.Planning.Domain;
using System.Text.Json;
using Plantry.Web.MealPlanning;
using static Plantry.Web.MealPlanning.MealPlanService;

namespace Plantry.Web.Pages.MealPlan;

[Authorize]
public sealed class IndexModel(MealPlanService planner, ILogger<IndexModel> logger) : PageModel
{
    public MealPlanService Planner => planner;
    public string IslandHydrationJson { get; private set; } = "null";

    // ── GET ───────────────────────────────────────────────────────────────────

    public async Task<IActionResult> OnGetAsync(string? week = null, CancellationToken ct = default)
    {
        await planner.LoadWeekAsync(week, ct);
        IslandHydrationJson = BuildIslandHydrationJson();
        return Page();
    }

    private string BuildIslandHydrationJson()
    {
        var members = planner.Members.Select((m, i) => new IslandMemberVm(
            m.UserId.ToString("D"), m.DisplayName, m.Initials, i % 8)).ToList();
        var vm = new IslandHydrationVm(
            AssignUrl: "/MealPlan?handler=AssignJson",
            ClearUrl: "/MealPlan?handler=ClearJson",
            RollupUrl: "/MealPlan?handler=RollupJson",
            EditorJsonUrl: "/MealPlan?handler=EditorJson",
            SearchJsonUrl: "/MealPlan?handler=SearchJson",
            // Resolved once per request in LoadPlanningSettingsAsync (via the GET path) — the island's money()
            // formatter prefixes this glyph instead of a hardcoded dollar sign (plantry-2x6e.3).
            CurrencySymbol: MoneyDisplay.Symbol(planner.CurrentDisplayCurrency),
            Members: members);
        return JsonSerializer.Serialize(vm, MealPlanHydrationJson.Options);
    }


    public async Task<IActionResult> OnGetGridAsync(string? week = null, CancellationToken ct = default)
    {
        await planner.LoadWeekAsync(week, ct);
        return Partial("_GridWithBarNav", new GridWithBarNavVm(planner, BuildPlanBarNavVm(Oob: true)));
    }

    public async Task<IActionResult> OnPostMoveAsync(Guid mealId, string toDate, Guid toSlotId, CancellationToken ct)
    {
        if (!DateOnly.TryParse(toDate, out var date)) return BadRequest();
        await planner.MoveAsync(mealId, date, toSlotId, ct);
        return await OnGetGridAsync(toDate, ct);
    }

    public async Task<IActionResult> OnPostGenerateAsync(string? week, string? scope, CancellationToken ct)
    {
        DateOnly? date = scope == "today" ? DateOnly.TryParse(week, out var parsed) ? parsed : planner.Today : null;
        await planner.GenerateAsync(planner.WeekOf(week), date, null, ct);
        return await OnGetGridAsync(week, ct);
    }

    public async Task<IActionResult> OnPostAcceptAllAsync(string? week, CancellationToken ct)
    {
        await planner.AcceptAsync(planner.WeekOf(week), null, ct);
        return await OnGetGridAsync(week, ct);
    }

    public async Task<IActionResult> OnPostDiscardAsync(string? week, CancellationToken ct)
    {
        await planner.RejectAsync(planner.WeekOf(week), null, ct);
        return await OnGetGridAsync(week, ct);
    }

    public async Task<IActionResult> OnPostAcceptCellAsync(string date, Guid slotId, CancellationToken ct)
    {
        if (!DateOnly.TryParse(date, out var parsed)) return BadRequest();
        await planner.AcceptAsync(parsed, slotId, ct);
        return await OnGetGridAsync(date, ct);
    }

    public async Task<IActionResult> OnPostRejectCellAsync(string date, Guid slotId, CancellationToken ct)
    {
        if (!DateOnly.TryParse(date, out var parsed)) return BadRequest();
        await planner.RejectAsync(parsed, slotId, ct);
        return await OnGetGridAsync(date, ct);
    }

    public async Task<IActionResult> OnPostSetPlanningSettingsAsync(
        string? week, [FromForm] decimal? budget, [FromForm] int? wasteWeight,
        [FromForm] int? costWeight, [FromForm] int? varietyWeight, CancellationToken ct)
    {
        PlanningWeights? weights = null;
        if (wasteWeight.HasValue && costWeight.HasValue && varietyWeight.HasValue)
        {
            try { weights = new PlanningWeights(wasteWeight.Value, costWeight.Value, varietyWeight.Value); }
            catch (ArgumentException ex) { logger.LogWarning(ex, "Ignoring invalid week weights."); }
        }
        await planner.TuneAsync(planner.WeekOf(week), budget, weights, ct);
        return await OnGetGridAsync(week, ct);
    }

    public Task<IActionResult> OnPostEatAsync(Guid plannedDishId, string date, Guid slotId, CancellationToken ct) =>
        EatAsync(plannedDishId, date, slotId, null, false, ct);

    public Task<IActionResult> OnPostEatConfirmAsync(Guid plannedDishId, string date, Guid slotId, decimal quantity, CancellationToken ct) =>
        EatAsync(plannedDishId, date, slotId, quantity, false, ct);

    public Task<IActionResult> OnPostUndoEatAsync(Guid plannedDishId, string date, Guid slotId, CancellationToken ct) =>
        EatAsync(plannedDishId, date, slotId, null, true, ct);

    private async Task<IActionResult> EatAsync(Guid dishId, string date, Guid slotId, decimal? quantity, bool undo, CancellationToken ct)
    {
        if (!DateOnly.TryParse(date, out var parsed)) return BadRequest();
        await planner.LoadWeekAsync(date, ct);
        var result = await planner.EatAsync(parsed, slotId, dishId, quantity, undo, ct);
        if (!result.Valid) return BadRequest();
        return await CellAsync(parsed, slotId, null, result.Warning, quantity.HasValue, false, ct);
    }

    public async Task<IActionResult> OnGetEatSheetAsync(Guid plannedDishId, string date, Guid slotId, string? week, CancellationToken ct)
    {
        if (!DateOnly.TryParse(date, out var parsed)) return BadRequest();
        await planner.LoadWeekAsync(date, ct);
        var vm = await planner.EatSheetAsync(parsed, slotId, plannedDishId, ct);
        return vm is null ? BadRequest() : Partial("_EatSheet", vm with { Week = week });
    }

    public Task<IActionResult> OnPostRegenerateCellAsync(string date, Guid slotId, CancellationToken ct) =>
        OnPostGenerateCellAsync(date, slotId, ct);

    public async Task<IActionResult> OnPostGenerateCellAsync(string date, Guid slotId, CancellationToken ct)
    {
        if (!DateOnly.TryParse(date, out var parsed)) return BadRequest();
        await planner.GenerateAsync(planner.WeekOf(date), parsed, slotId, ct);
        return await CellAsync(parsed, slotId, null, null, false, false, ct);
    }

    public async Task<IActionResult> OnPostShopAsync([FromForm] string? week, CancellationToken ct) =>
        new JsonResult(await planner.ShopAsync(planner.WeekOf(week), ct));

    public async Task<IActionResult> OnGetEditorJsonAsync(string date, Guid slotId, Guid? mealId, CancellationToken ct)
    {
        if (!DateOnly.TryParse(date, out var parsedDate)) return BadRequest();
        var vm = await planner.EditorAsync(parsedDate, slotId, mealId, ct);
        if (vm is null) return NotFound();
        var defaultAtt = vm.SlotDefaultAttendees;
        var currentAtt = vm.AttendeesOverride ?? defaultAtt;
        var isOverridden = vm.AttendeesOverride is not null;
        var isNote = vm.Note is not null;

        // Build server-rendered initial rollup HTML (only for existing dish meals)
        string? initialRollupHtml = null;
        if (!isNote && vm.Dishes.Count > 0 && vm.InitialFulfillmentPercent.HasValue)
        {
            var rollupVm = new EditorRollupVm(
                IsNote: false, HasDishes: true,
                FulfillmentPercent: vm.InitialFulfillmentPercent,
                TotalCost: vm.InitialTotalCost,
                CostIsPartial: vm.InitialCostIsPartial,
                DisplayCurrency: planner.CurrentDisplayCurrency);
            initialRollupHtml = await RenderPartialToStringAsync("_EditorRollup", rollupVm, ct);
        }
        else if (isNote)
        {
            var rollupVm = new EditorRollupVm(IsNote: true, HasDishes: false, DisplayCurrency: planner.CurrentDisplayCurrency);
            initialRollupHtml = await RenderPartialToStringAsync("_EditorRollup", rollupVm, ct);
        }

        var today2 = planner.Today;
        var dow = parsedDate.DayOfWeek.ToString()[..3];
        var monthDay = parsedDate.ToString("MMM d");

        var dishHydration = vm.Dishes
            .Select(d => new EditorDishHydrationVm(
                d.Kind.ToString().ToLowerInvariant(),
                d.ItemId.ToString("D"),
                d.Name,
                d.Servings,
                d.FulfillmentPercent,
                d.CostPerServing,
                d.HasPhoto,
                d.UnitCode,
                d.Quantity,
                d.UnitId?.ToString("D"),
                d.UnitOptions,
                d.Dimension))
            .ToList();

        var payload = new MealEditorHydrationVm(
            DateStr: date,
            SlotIdStr: slotId.ToString("D"),
            SlotLabel: vm.SlotLabel,
            MealId: vm.MealId?.ToString("D"),
            IsEditing: vm.IsEditing,
            Mode: isNote ? "note" : "dishes",
            Note: vm.Note ?? "",
            Dishes: dishHydration,
            Att: currentAtt.Select(x => x.ToString("D")).ToList(),
            DefaultAtt: defaultAtt.Select(x => x.ToString("D")).ToList(),
            AttOverridden: isOverridden,
            InitialRollupHtml: initialRollupHtml,
            DateDowLabel: dow,
            DateMonthDay: monthDay,
            IsToday: parsedDate == today2);

        return new JsonResult(payload, MealPlanHydrationJson.Options);
    }

    private async Task<T?> ReadAsync<T>(CancellationToken ct) where T : class
    {
        try { return await Request.ReadFromJsonAsync<T>(ct); }
        catch (JsonException ex)
        {
            logger.LogWarning(ex, "Malformed meal editor request.");
            return null;
        }
    }

    private JsonResult Invalid(string message = "Invalid request body.") =>
        new(new { error = message }) { StatusCode = 400 };

    public async Task<IActionResult> OnPostAssignJsonAsync(CancellationToken ct)
    {
        var input = await ReadAsync<AssignJsonInput>(ct);
        if (input is null || !DateOnly.TryParse(input.Date, out var date)) return Invalid();
        string? warning;
        try { warning = await planner.AssignAsync(date, input, ct); }
        catch (InvalidOperationException ex)
        {
            logger.LogWarning(ex, "Rejected meal assignment for slot {SlotId}.", input.SlotId);
            return Invalid(ex.Message);
        }
        return await CellAsync(date, input.SlotId, warning, null, false, true, ct);
    }

    public async Task<IActionResult> OnPostClearJsonAsync(CancellationToken ct)
    {
        var input = await ReadAsync<ClearJsonInput>(ct);
        if (input is null || !DateOnly.TryParse(input.Date, out var date)) return Invalid();
        await planner.ClearAsync(date, input.MealId, ct);
        return await CellAsync(date, input.SlotId, null, null, false, true, ct);
    }

    public async Task<IActionResult> OnPostRollupJsonAsync(CancellationToken ct)
    {
        var input = await ReadAsync<RollupJsonInput>(ct);
        if (input is null) return Invalid();
        try
        {
            var rollup = await planner.PreviewAsync(input, ct);
            return new JsonResult(new { html = await RenderPartialToStringAsync("_EditorRollup", rollup, ct) });
        }
        catch (InvalidOperationException ex)
        {
            logger.LogWarning(ex, "Rejected meal preview.");
            return Invalid(ex.Message);
        }
    }

    public async Task<IActionResult> OnGetSearchJsonAsync(string q, CancellationToken ct) =>
        new JsonResult(new
        {
            hits = (await planner.SearchAsync(q, ct)).Select(hit =>
                hit.HasPhoto ? hit with { PhotoUrl = $"/Recipes/{hit.ItemId}?handler=Photo" } : hit)
        });

    private async Task<IActionResult> CellAsync(DateOnly date, Guid slotId, string? warning, string? eatWarning,
        bool closeSheet, bool json, CancellationToken ct)
    {
        await planner.LoadWeekAsync(date.ToString("yyyy-MM-dd"), ct);
        var sid = MealSlotId.From(slotId);
        var key = CellKey(date, sid);
        var pending = planner.PendingProposals.GetValueOrDefault(key);
        var cellVm = new CellFragmentVm(date, sid, planner.Slots.Find(s => s.Id == sid)?.Label ?? "",
            planner.MealsByCell.GetValueOrDefault(key) ?? [], planner.WeekStart, planner.Members, warning, pending,
            pending?.Dishes.OrderBy(d => d.Ordinal).Select(d => planner.RecipeName(d.RecipeId)).ToList(),
            planner.GhostEnrichments.GetValueOrDefault(key), planner.ConflictCells.ContainsKey(key),
            planner.UnfulfillableCells.GetValueOrDefault(key), planner.CurrentDisplayCurrency, eatWarning);
        var railVm = new PlanRailVm(planner.Insights, planner.PendingCount, Oob: !json,
            ConfirmedWeekCost: planner.WeekTotalCost, ConfirmedCostIsPartial: planner.WeekCostIsPartial,
            ProjectedWeekCost: planner.ProjectedWeekCost, ProjectedCostIsPartial: planner.ProjectedWeekCostIsPartial,
            IsHistoricalWeek: planner.IsHistoricalWeek, DisplayCurrency: planner.CurrentDisplayCurrency);
        var barNavVm = BuildPlanBarNavVm(Oob: !json);
        var shop = new ShopButtonVm(planner.WeekStart, Oob: !json, planner.CanShop);
        if (!json)
            return Partial("_CellWithRail", new CellWithRailVm(cellVm, railVm, barNavVm, shop, planner, closeSheet));

        var cellHtml = await RenderPartialToStringAsync("_MealCell", cellVm, ct);
        var railHtml = await RenderPartialToStringAsync("_PlanRail", railVm, ct);
        var barNavHtml = await RenderPartialToStringAsync("_PlanBarNav", barNavVm, ct)
            + await RenderPartialToStringAsync("_ShopButton", shop, ct)
            + await RenderPartialToStringAsync("_PendingBar", planner, ct);
        return new JsonResult(new { cellHtml, railHtml, barNavHtml, error = (string?)null });
    }

    /// <summary>
    /// Renders a Razor partial view to a string. Used by the island JSON endpoints to encode
    /// HTML fragments in JSON. The fragments are applied to the live DOM by the island.
    /// </summary>
    private async Task<string> RenderPartialToStringAsync<TModel>(
        string viewName, TModel model, CancellationToken ct = default)
    {
        var serviceProvider = HttpContext.RequestServices;
        var viewEngine = serviceProvider.GetRequiredService<ICompositeViewEngine>();
        var tempDataProvider = serviceProvider.GetRequiredService<ITempDataProvider>();

        var actionContext = new Microsoft.AspNetCore.Mvc.ActionContext(
            HttpContext,
            RouteData,
            PageContext.ActionDescriptor,
            ModelState);

        var viewResult = viewEngine.FindView(actionContext, viewName, isMainPage: false);
        if (!viewResult.Success)
            throw new InvalidOperationException($"Could not find partial view '{viewName}'.");

        var viewData = new ViewDataDictionary<TModel>(
            new EmptyModelMetadataProvider(), ModelState)
        {
            Model = model
        };
        var tempData = new TempDataDictionary(HttpContext, tempDataProvider);

        await using var writer = new System.IO.StringWriter();
        var viewContext = new ViewContext(
            actionContext,
            viewResult.View,
            viewData,
            tempData,
            writer,
            new HtmlHelperOptions());

        await viewResult.View.RenderAsync(viewContext);
        return writer.ToString();
    }

    private PlanBarNavVm BuildPlanBarNavVm(bool Oob) => new(
        planner.WeekStart, planner.PrevWeekStart, planner.NextWeekStart, planner.ThisWeekStart,
        planner.WeekLabel, planner.HasEmptyCells, planner.WeekTotalCost, planner.WeekCostIsPartial, Oob,
        ProjectedWeekCost: planner.ProjectedWeekCost,
        ProjectedWeekCostIsPartial: planner.ProjectedWeekCostIsPartial,
        PendingCount: planner.PendingCount,
        WeekBudgetTarget: planner.WeekBudgetTarget,
        ConfirmedOverBudget: planner.WeekBudgetTarget.HasValue && planner.WeekTotalCost > planner.WeekBudgetTarget,
        ProjectedOverBudget: planner.WeekBudgetTarget.HasValue && planner.ProjectedWeekCost > planner.WeekBudgetTarget,
        DisplayCurrency: planner.CurrentDisplayCurrency,
        BudgetCurrency: planner.WeekBudgetCurrency,
        WeekPlanningWeights: planner.WeekPlanningWeights,
        HasWeekPlanningWeightsOverride: planner.HasWeekPlanningWeightsOverride);

    public sealed record CellFragmentVm(
        DateOnly Date,
        MealSlotId SlotId,
        string SlotLabel,
        List<MealCellVm> Meals,
        DateOnly WeekStart,
        List<HouseholdMember> Members,
        string? HardStanceWarning = null,
        ProposedMeal? PendingProposal = null,
        IReadOnlyList<string>? GhostDishNames = null,
        MealFulfillmentVm? GhostEnrichment = null,
        /// <summary>
        /// True when this cell was flagged as an irreconcilable hard-stance conflict (C6) during
        /// the current generate pass. Renders the full actionable in-cell UI with dual CTAs:
        /// "Add a dish by hand" + "Adjust who's attending". Only populated during a generate response.
        /// </summary>
        bool IsHardConflict = false,
        /// <summary>
        /// Non-null when this cell was flagged as unfulfillable during the current generate pass —
        /// an attendee's Required tag has ZERO recipes in the full corpus. Carries the tag name for
        /// the actionable "Add a [tag] recipe" CTA. Only populated during a generate response.
        /// </summary>
        UnfulfillableCell? UnfulfillableCellInfo = null,
        /// <summary>Household display currency for the cell's per-meal / ghost cost figures (plantry-2x6e.2).</summary>
        string DisplayCurrency = "USD",
        /// <summary>
        /// Non-null immediately after a product-dish Eat/Eat-confirm POST that consumed nothing because
        /// the product has no stock on hand at all (plantry-ljng). Renders as a dismissible inline
        /// banner, same treatment as <see cref="HardStanceWarning"/> — distinct field because the two
        /// are semantically unrelated (dietary conflict vs. inventory shortfall) and could in principle
        /// both be present on the same cell.
        /// </summary>
        string? EatWarning = null);

    /// <summary>
    /// View model for the advisory insights rail (P3-5). Rendered inline inside <c>_WeekGrid</c>
    /// on a full grid swap, and out-of-band (<paramref name="Oob"/> = true) alongside a cell
    /// fragment so the rail recomputes on EVERY plan change — see <c>_PlanRail.cshtml</c>.
    /// </summary>
    /// <param name="ConfirmedWeekCost">Confirmed week cost (plantry-5lp — shown in the rail toggle callout).</param>
    /// <param name="ConfirmedCostIsPartial">True when the confirmed figure is a partial estimate.</param>
    /// <param name="ProjectedWeekCost">Confirmed + pending ghost costs (plantry-5lp — shown in the rail toggle callout).</param>
    /// <param name="ProjectedCostIsPartial">True when the projected figure is a partial estimate.</param>
    /// <param name="IsHistoricalWeek">True when the viewed week is in the past. Insights are suppressed for historical weeks (plantry-lb9t).</param>
    /// <param name="DisplayCurrency">Household display currency for the rail's cost figures (plantry-2x6e.2).</param>
    public sealed record PlanRailVm(
        IReadOnlyList<InsightCallout> Insights,
        int PendingCount,
        bool Oob = false,
        decimal? ConfirmedWeekCost = null,
        bool ConfirmedCostIsPartial = false,
        decimal? ProjectedWeekCost = null,
        bool ProjectedCostIsPartial = false,
        bool IsHistoricalWeek = false,
        string DisplayCurrency = "USD");

    /// <summary>
    /// Combines a single cell fragment with an out-of-band rail refresh and an out-of-band
    /// plan-bar nav refresh. Every cell-targeted plan mutation returns through this (via
    /// <c>CellFragmentAsync</c>) so both the rail and the plan-bar (HasEmptyCells, budget chip)
    /// recompute on EVERY change — no per-handler wiring to forget.
    /// </summary>
    /// <param name="CloseSheet">
    /// True when the response should also emit an out-of-band <c>#sheet-host</c>-emptying fragment
    /// (plantry-yuy3) — set only by <c>OnPostEatConfirmAsync</c>, whose form targets the meal cell
    /// directly (not <c>#sheet-host</c>, which would nest the cell markup inside the sheet), so the
    /// now-stale Eat confirm sheet needs its own explicit close signal. See _CellWithRail.cshtml.
    /// </param>
    public sealed record CellWithRailVm(CellFragmentVm Cell, PlanRailVm Rail, PlanBarNavVm BarNav, ShopButtonVm Shop, MealPlanService Planner, bool CloseSheet = false);

    /// <summary>
    /// Combines the week grid with an out-of-band plan-bar nav refresh and an out-of-band Shop
    /// button refresh. Returned by any handler that swaps the full grid (Grid, Generate, AcceptAll,
    /// Discard, AcceptCell, RejectCell, Move) so the command bar (nav URLs, week label, This-week
    /// visibility, Auto-fill state, budget chip) AND the Shop control's Alpine week context update
    /// atomically with the grid swap. The Shop refresh eliminates the plantry-pl5u bug where
    /// navigating weeks via htmx left the Shop button posting the stale initial-load week; the
    /// plan-bar refresh eliminates the plan-bar staleness bug this ticket was originally filed to fix.
    /// </summary>
    public sealed record GridWithBarNavVm(MealPlanService Grid, PlanBarNavVm BarNav)
    {
        /// <summary>OOB Shop-button view model, derived from <see cref="BarNav"/>'s WeekStart so the
        /// two projections can never disagree about which week is currently viewed.</summary>
        public ShopButtonVm ShopButton => new(BarNav.WeekStart, Oob: true, Grid.CanShop);
    }

    /// <summary>
    /// View model for the Shop-for-week button partial (<c>_ShopButton.cshtml</c>). Carries only the
    /// currently-viewed week; when <paramref name="Oob"/> is true the partial renders with
    /// hx-swap-oob so htmx replaces the live Shop control (and reinitializes its Alpine weekDate)
    /// in place after any htmx grid swap. When false it renders inline on first page load.
    /// See plantry-pl5u: the button used to live outside the swapped fragment entirely and never
    /// re-hydrate, so it kept posting the initial page-load week after week navigation.
    /// </summary>
    public sealed record ShopButtonVm(DateOnly WeekStart, bool Oob, bool CanShop);

    /// <summary>
    /// View model for the plan-bar nav partial (<c>_PlanBarNav.cshtml</c>). Carries the week-level
    /// derived projections that go stale after htmx grid swaps: nav button URLs, week label,
    /// This-week button visibility, Auto-fill disabled state, and the budget chip value.
    /// When <paramref name="Oob"/> is true the partial renders with hx-swap-oob so htmx replaces
    /// the live bar elements in place; when false it renders inline on first page load.
    /// </summary>
    /// <param name="ProjectedWeekCost">Confirmed + pending ghost costs (plantry-5lp).</param>
    /// <param name="ProjectedWeekCostIsPartial">True when the projected figure is a partial estimate.</param>
    /// <param name="PendingCount">Number of pending AI proposals (drives toggle rendering in the chip).</param>
    /// <param name="WeekBudgetTarget">Resolved weekly budget target (plantry-gx34 inline budget).</param>
    /// <param name="ConfirmedOverBudget">True when confirmed cost exceeds the budget target (plantry-gx34).</param>
    /// <param name="ProjectedOverBudget">True when projected cost exceeds the budget target (plantry-gx34).</param>
    /// <param name="DisplayCurrency">Household display currency for the cost figures (plantry-2x6e.2).</param>
    /// <param name="BudgetCurrency">The saved budget's own currency (plantry-2x6e.2); null when no budget set.</param>
    /// <param name="WeekPlanningWeights">Resolved planning weights for this week's auto-fill control;
    /// null means the partial must use <see cref="PlanningWeights.Default"/>.</param>
    /// <param name="HasWeekPlanningWeightsOverride">True when the displayed weights are a persisted
    /// override for this week rather than the household default.</param>
    public sealed record PlanBarNavVm(
        DateOnly WeekStart,
        DateOnly PrevWeekStart,
        DateOnly NextWeekStart,
        DateOnly ThisWeekStart,
        string WeekLabel,
        bool HasEmptyCells,
        decimal? WeekTotalCost,
        bool WeekCostIsPartial,
        bool Oob = false,
        decimal? ProjectedWeekCost = null,
        bool ProjectedWeekCostIsPartial = false,
        int PendingCount = 0,
        decimal? WeekBudgetTarget = null,
        bool ConfirmedOverBudget = false,
        bool ProjectedOverBudget = false,
        string DisplayCurrency = "USD",
        string? BudgetCurrency = null,
        PlanningWeights? WeekPlanningWeights = null,
        bool HasWeekPlanningWeightsOverride = false);
    public sealed record MealCardVm(
        MealCellVm Meal, string DateIso, MealSlotId SlotId, List<HouseholdMember> Members,
        /// <summary>
        /// Slot label ("Breakfast"/"Lunch"/"Dinner"/custom) used to contextualise the card's
        /// per-card accessible names (plantry-rhxv) — otherwise every card in a week grid announces
        /// the identical "Open meal details"/"Edit meal" name to a screen-reader user.
        /// </summary>
        string SlotLabel,
        /// <summary>
        /// 1-based position of this meal within its cell's <c>Meals</c> list (plantry-0m9h) — the
        /// _MealCard partial appends "(meal N of M)" to the accessible-name context when
        /// <see cref="MealCount"/> is greater than 1, disambiguating two meals sharing one
        /// day+date+slot (which otherwise render byte-identical accessible names).
        /// </summary>
        int MealOrdinal,
        /// <summary>Total meal count in this cell (plantry-0m9h) — the ordinal suffix is suppressed when this is 1.</summary>
        int MealCount,
        /// <summary>Household display currency for the per-meal cost figure (plantry-2x6e.2).</summary>
        string DisplayCurrency = "USD");
    /// <summary>
    /// Ghost cell (pending AI proposal). GhostEnrichment carries the server-computed
    /// rolled-up fulfillment % and estimated cost for display on the ghost cell (P3-6b, ADR-013 §4/§5).
    /// Like the editor rollup, this is a server projection — no client formula.
    /// </summary>
    public sealed record GhostCellVm(
        DateOnly Date,
        MealSlotId SlotId,
        string SlotLabel,
        ProposedMeal Proposal,
        IReadOnlyList<string> DishNames,
        MealFulfillmentVm? GhostEnrichment = null,
        /// <summary>Household display currency for the ghost cell's estimated cost figure (plantry-2x6e.2).</summary>
        string DisplayCurrency = "USD");

    /// <summary>JSON body for POST ClearJson — the island editor remove-meal action.</summary>
    public sealed class ClearJsonInput
    {
        public string Date { get; set; } = "";
        public Guid SlotId { get; set; }
        public Guid MealId { get; set; }
    }
}
