using Plantry.Planning.Application;
using Plantry.Planning.Domain;
using Plantry.Web.MealPlanning;
using static Plantry.Web.MealPlanning.MealPlanService;

namespace Plantry.Web.Api;

internal static class MealPlanEndpoints
{
    public static void MapMealPlanEndpoints(this RouteGroupBuilder v1)
    {
        var planner = v1.MapGroup("/meal-plan").WithTags("Meal Plan").RequireAuthorization();
        planner.MapGet("/search", (string q, MealPlanService service, CancellationToken ct) =>
            service.SearchAsync(q, ct));
        var week = planner.MapGroup("/weeks/{weekStart}");
        week.AddEndpointFilter(async (context, next) =>
        {
            var input = context.HttpContext.Request.RouteValues["weekStart"]?.ToString();
            if (input != "current" && (!DateOnly.TryParseExact(input, "yyyy-MM-dd", out var date)
                || date.Year is 1 or 9999))
                return Invalid("Choose a valid week.");
            return await next(context);
        });

        week.MapGet("", ReadAsync);
        week.MapGet("/editor", EditorAsync).Produces<MealEditorVm>().ProducesProblem(404);
        week.MapPost("/rollup-preview", PreviewAsync).Produces<EditorRollupVm>().ProducesProblem(422);
        week.MapPost("/meals", (string weekStart, AssignJsonInput input, MealPlanService service,
            ILogger<MealPlanService> logger, CancellationToken ct) =>
            SaveAsync(weekStart, null, input, service, logger, ct)).Produces<PlannerWeek>().ProducesProblem(422);
        week.MapPut("/meals/{mealId:guid}", (string weekStart, Guid mealId, AssignJsonInput input,
            MealPlanService service, ILogger<MealPlanService> logger, CancellationToken ct) =>
            SaveAsync(weekStart, mealId, input, service, logger, ct)).Produces<PlannerWeek>().ProducesProblem(422);
        week.MapDelete("/meals/{mealId:guid}", ClearAsync).Produces<PlannerWeek>().ProducesProblem(404);
        week.MapPost("/meals/{mealId:guid}/move", MoveAsync).Produces<PlannerWeek>().ProducesProblem(404);
        var dish = week.MapGroup("/meals/{mealId:guid}/dishes/{dishId:guid}/eat");
        dish.MapGet("", EatSheetAsync).Produces<PlannerEatSheet>().ProducesProblem(404);
        dish.MapPost("", (string weekStart, Guid mealId, Guid dishId, PlannerEatRequest? input,
            MealPlanService service, CancellationToken ct) =>
            EatAsync(weekStart, mealId, dishId, input?.Quantity, false, service, ct)).Produces<PlannerWeek>().ProducesProblem(422);
        dish.MapDelete("", (string weekStart, Guid mealId, Guid dishId, MealPlanService service, CancellationToken ct) =>
            EatAsync(weekStart, mealId, dishId, null, true, service, ct)).Produces<PlannerWeek>().ProducesProblem(422);

        week.MapPost("/proposals/generate", GenerateAsync).Produces<PlannerWeek>().ProducesProblem(422);
        week.MapPost("/proposals/accept", (string weekStart, PlannerCell cell, MealPlanService service, CancellationToken ct) =>
            DecideAsync(weekStart, cell, true, service, ct)).Produces<PlannerWeek>();
        week.MapPost("/proposals/reject", (string weekStart, PlannerCell cell, MealPlanService service, CancellationToken ct) =>
            DecideAsync(weekStart, cell, false, service, ct)).Produces<PlannerWeek>();
        week.MapPost("/proposals/accept-all", (string weekStart, MealPlanService service, CancellationToken ct) =>
            DecideAsync(weekStart, null, true, service, ct)).Produces<PlannerWeek>();
        week.MapPost("/proposals/discard", (string weekStart, MealPlanService service, CancellationToken ct) =>
            DecideAsync(weekStart, null, false, service, ct)).Produces<PlannerWeek>();
        week.MapPut("/settings", TuneAsync).Produces<PlannerWeek>().ProducesProblem(422);
        week.MapDelete("/settings", async (string weekStart, MealPlanService service, CancellationToken ct) =>
        {
            await service.TuneAsync(service.WeekOf(weekStart), null, null, ct);
            return await ReadAsync(weekStart, service, ct);
        });
        week.MapPost("/shop", ShopAsync).Produces<ShopForWeekResult>().ProducesProblem(422);
    }

    private static IResult Invalid(string message) => ApiProblem.Create(422, "Invalid meal plan", message, "invalid_meal_plan");
    private static IResult Missing() => ApiProblem.Create(404, "Not found", "This planner item is unavailable.", "not_found");

    private static async Task<PlannerWeek> ReadAsync(string weekStart, MealPlanService service, CancellationToken ct)
    {
        await service.LoadWeekAsync(weekStart, ct);
        return PlannerWeek.From(service);
    }

    private static async Task<IResult> EditorAsync(string weekStart, DateOnly date, Guid slotId, Guid? mealId,
        MealPlanService service, CancellationToken ct)
    {
        if (!InWeek(service.WeekOf(weekStart), date)) return Invalid("Choose a day in this week.");
        var editor = await service.EditorAsync(date, slotId, mealId, ct);
        return editor is null ? Missing() : TypedResults.Ok(editor);
    }

    private static async Task<IResult> PreviewAsync(RollupJsonInput input, MealPlanService service,
        ILogger<MealPlanService> logger, CancellationToken ct)
    {
        if (input.Mode is not ("dishes" or "note")
            || input.Dishes?.Any(d => d is null || d.Kind is not ("product" or "recipe")) == true)
            return Invalid("Choose a recipe or a product.");
        if (!await service.RecipesExistAsync(input.Dishes, ct)) return Missing();
        try
        {
            return TypedResults.Ok(await service.PreviewAsync(input, ct));
        }
        catch (InvalidOperationException ex)
        {
            logger.LogWarning(ex, "Rejected meal plan preview.");
            return Invalid(ex.Message);
        }
    }

    private static bool InWeek(DateOnly week, DateOnly date) => date >= week && date < week.AddDays(7);

    private static async Task<IResult> SaveAsync(string weekStart, Guid? mealId, AssignJsonInput input,
        MealPlanService service, ILogger<MealPlanService> logger, CancellationToken ct)
    {
        if (!DateOnly.TryParseExact(input.Date, "yyyy-MM-dd", out var date) || !InWeek(service.WeekOf(weekStart), date))
            return Invalid("Choose a day in this week.");
        if (input.Mode is not ("dishes" or "note") || input.MealId.HasValue && input.MealId != mealId)
            return Invalid("Invalid meal type or identifier.");
        if (input.Dishes?.Any(d => d is null || d.Kind is not ("product" or "recipe")) == true)
            return Invalid("Choose a recipe or a product.");
        var week = await ReadAsync(weekStart, service, ct);
        var cell = week.Cells.FirstOrDefault(c => c.Date == date && c.SlotId == input.SlotId);
        if (cell is null || mealId.HasValue && !cell.Meals.Any(m => m.MealId == mealId)) return Missing();
        if (input.AttendeesOverridden && (input.Att is null || input.Att.Except(week.Members.Select(m => m.UserId)).Any()))
            return Invalid("Choose household members for this meal.");
        if (input.Mode == "dishes" && !await service.RecipesExistAsync(input.Dishes, ct)) return Missing();
        input.MealId = mealId;
        input.Att = input.Att?.Distinct().ToList();
        string? warning;
        try
        {
            warning = await service.AssignAsync(date, input, ct);
        }
        catch (InvalidOperationException ex)
        {
            logger.LogWarning(ex, "Meal rejected for slot {SlotId}.", input.SlotId);
            return Invalid(ex.Message);
        }
        var updated = await ReadAsync(weekStart, service, ct);
        return TypedResults.Ok(updated with { Warning = warning });
    }

    private static async Task<IResult> ClearAsync(string weekStart, Guid mealId, MealPlanService service, CancellationToken ct)
    {
        var week = await ReadAsync(weekStart, service, ct);
        var cell = week.Cells.FirstOrDefault(c => c.Meals.Any(m => m.MealId == mealId));
        if (cell is null) return Missing();
        await service.ClearAsync(cell.Date, mealId, ct);
        return TypedResults.Ok(await ReadAsync(weekStart, service, ct));
    }

    private static async Task<IResult> MoveAsync(string weekStart, Guid mealId, PlannerCell target,
        MealPlanService service, CancellationToken ct)
    {
        var week = await ReadAsync(weekStart, service, ct);
        if (!week.Cells.Any(c => c.Meals.Any(m => m.MealId == mealId))) return Missing();
        if (!week.Cells.Any(c => c.Date == target.Date && c.SlotId == target.SlotId))
            return Invalid("Move meals to an active slot in the same week.");
        await service.MoveAsync(mealId, target.Date, target.SlotId, ct);
        return TypedResults.Ok(await ReadAsync(weekStart, service, ct));
    }

    private static async Task<IResult> EatSheetAsync(string weekStart, Guid mealId, Guid dishId, MealPlanService service, CancellationToken ct)
    {
        var week = await ReadAsync(weekStart, service, ct);
        var cell = week.FindDish(mealId, dishId);
        if (cell is null) return Missing();
        var sheet = await service.EatSheetAsync(cell.Date, cell.SlotId, dishId, ct);
        if (sheet is null) return Invalid("This dish is unavailable to eat.");
        return TypedResults.Ok(new PlannerEatSheet(sheet.ProductName, sheet.Quantity, sheet.OnHand, sheet.UnitCode));
    }

    private static async Task<IResult> EatAsync(string weekStart, Guid mealId, Guid dishId, decimal? quantity, bool undo,
        MealPlanService service, CancellationToken ct)
    {
        var week = await ReadAsync(weekStart, service, ct);
        var cell = week.FindDish(mealId, dishId);
        if (cell is null) return Missing();
        var dish = cell.Meals.Single(m => m.MealId == mealId).Dishes!.Single(d => d.DishId == dishId);
        if (undo != dish.CookedAt.HasValue) return Invalid("This dish has already changed. Refresh the week.");
        // Only explicit edits are bounded by the current stock in the planned unit.
        // One-tap Eat still consumes whatever is available, including a partial shortfall.
        if (quantity is { } amount)
        {
            if (amount < 0.001m || decimal.Round(amount, 3) != amount)
                return Invalid("Enter at least 0.001 with up to three decimal places.");
            var sheet = await service.EatSheetAsync(cell.Date, cell.SlotId, dishId, ct);
            if (sheet is null || amount > sheet.OnHand)
                return Invalid("Choose an amount within the stock on hand.");
        }
        var result = await service.EatAsync(cell.Date, cell.SlotId, dishId, quantity, undo, ct);
        if (!result.Valid) return Invalid(result.Warning ?? "Check the quantity and meal date. Undo is available only today.");
        var updated = await ReadAsync(weekStart, service, ct);
        return TypedResults.Ok(updated with { Warning = result.Warning });
    }

    private static async Task<IResult> GenerateAsync(string weekStart, PlannerGenerateRequest input,
        MealPlanService service, CancellationToken ct)
    {
        var start = service.WeekOf(weekStart);
        DateOnly? date = input.Scope switch
        {
            "week" => null,
            "today" => input.Date ?? service.Today,
            _ => input.Date,
        };
        if (input.Scope is not ("week" or "today" or "cell")
            || input.Scope == "cell" && (!date.HasValue || !input.SlotId.HasValue)
            || input.Scope != "cell" && input.SlotId.HasValue
            || date.HasValue && !InWeek(start, date.Value))
            return Invalid("Choose an auto-fill scope in this week.");
        if (input.SlotId.HasValue)
        {
            var week = await ReadAsync(weekStart, service, ct);
            var cell = week.Cells.FirstOrDefault(c => c.Date == date && c.SlotId == input.SlotId);
            if (cell is null) return Missing();
            if (cell.Meals.Count > 0) return Invalid("Only empty cells can be filled.");
        }
        await service.GenerateAsync(start, date, input.SlotId, ct);
        return TypedResults.Ok(await ReadAsync(weekStart, service, ct));
    }

    private static async Task<IResult> DecideAsync(string weekStart, PlannerCell? cell, bool accept,
        MealPlanService service, CancellationToken ct)
    {
        var date = cell?.Date ?? service.WeekOf(weekStart);
        if (cell is not null)
        {
            var current = await ReadAsync(weekStart, service, ct);
            if (!current.Cells.Any(c => c.Date == date && c.SlotId == cell.SlotId && c.Proposal is not null))
                return Missing();
        }
        if (accept) await service.AcceptAsync(date, cell?.SlotId, ct);
        else await service.RejectAsync(date, cell?.SlotId, ct);
        return TypedResults.Ok(await ReadAsync(weekStart, service, ct));
    }

    private static async Task<IResult> TuneAsync(string weekStart, PlannerSettingsRequest input,
        MealPlanService service, CancellationToken ct)
    {
        var (budget, waste, cost, variety) = input;
        if (budget is < 0 or > (long.MaxValue / 100m) || waste is < 0 or > 100 || cost is < 0 or > 100
            || variety is < 0 or > 100 || waste + cost + variety != 100)
            return Invalid("Enter a non-negative budget and weights totaling 100.");
        await service.TuneAsync(service.WeekOf(weekStart), budget, new PlanningWeights(waste, cost, variety), ct);
        return TypedResults.Ok(await ReadAsync(weekStart, service, ct));
    }

    private static async Task<IResult> ShopAsync(string weekStart, MealPlanService service,
        ILogger<MealPlanService> logger, CancellationToken ct)
    {
        try
        {
            return TypedResults.Ok(await service.ShopAsync(service.WeekOf(weekStart), ct));
        }
        catch (InvalidOperationException ex)
        {
            logger.LogWarning(ex, "Unable to combine shopping quantities for week {Week}.", weekStart);
            return ApiProblem.Create(422, "Unable to shop", "Check product units and add any missing conversions.", "unit_incompatible");
        }
    }
}

public sealed record PlannerGenerateRequest(string Scope, DateOnly? Date, Guid? SlotId);
public sealed record PlannerSettingsRequest(decimal? Budget, int Waste, int Cost, int Variety);
public sealed record PlannerCell(DateOnly Date, Guid SlotId);
public sealed record PlannerEatRequest(decimal? Quantity);
public sealed record PlannerEatSheet(string ProductName, decimal Quantity, decimal OnHand, string UnitCode);
public sealed record PlannerSlot(Guid Id, string Label, IReadOnlyList<Guid> DefaultAttendees);
public sealed record PlannerRejection(DateOnly Date, string SlotLabel, string Reason);
public sealed record PlannerSuggestedDish(Guid RecipeId, string Name, int Servings,
    decimal? WasteContribution, decimal? CostContribution, decimal? VarietyContribution,
    string? CostCompleteness, IReadOnlyList<string> MetadataGaps);
public sealed record PlannerSuggestion(string? Reasoning, IReadOnlyList<PlannerSuggestedDish> Dishes, MealFulfillmentVm? Enrichment);
public sealed record PlannerWeekCell(DateOnly Date, Guid SlotId, IReadOnlyList<MealCellVm> Meals,
    PlannerSuggestion? Proposal, bool HardConflict, bool Unfulfillable, string? MissingTag);
public sealed record PlannerWeek(
    DateOnly WeekStart, DateOnly PrevWeekStart, DateOnly NextWeekStart, DateOnly ThisWeekStart, string WeekLabel,
    IReadOnlyList<DayColumn> Days, IReadOnlyList<PlannerSlot> Slots, IReadOnlyList<Plantry.Identity.Application.HouseholdMember> Members,
    IReadOnlyList<PlannerWeekCell> Cells, bool HasEmptyCells, bool CanShop, bool IsHistoricalWeek,
    string Currency, decimal? ConfirmedCost, bool ConfirmedPartial, decimal? ProjectedCost, bool ProjectedPartial,
    decimal? Budget, string? BudgetCurrency, PlanningWeights Weights, bool HasWeightsOverride,
    IReadOnlyList<InsightCallout> Insights, int PendingCount, int AcceptedCount,
    IReadOnlyList<PlannerRejection> AcceptanceRejections, bool NoPlatedRecipesAvailable, string? Warning)
{
    public PlannerWeekCell? FindDish(Guid mealId, Guid dishId) =>
        Cells.FirstOrDefault(c => c.Meals.Any(m => m.MealId == mealId && m.Dishes?.Any(d => d.DishId == dishId) == true));

    public static PlannerWeek From(MealPlanService plan)
    {
        var cells = new List<PlannerWeekCell>();
        foreach (var day in plan.WeekDays)
            foreach (var slot in plan.Slots)
            {
                var date = DateOnly.ParseExact(day.DateIso, "yyyy-MM-dd");
                var key = CellKey(date, slot.Id);
                var pending = plan.PendingProposals.GetValueOrDefault(key);
                var proposal = pending is null ? null : new PlannerSuggestion(pending.Reasoning,
                    pending.Dishes.OrderBy(d => d.Ordinal).Select(d =>
                    {
                        var score = d.ScoreBreakdown;
                        var gaps = score?.VarietyContributions
                            .Where(f => f.Confidence != RecipeDiversityConfidence.Confirmed)
                            .Select(f => f.Confidence == RecipeDiversityConfidence.Missing
                                ? $"{f.Facet}: metadata missing"
                                : $"{f.Facet}: fallback value {string.Join(", ", f.MatchedValues)}").ToList();
                        return new PlannerSuggestedDish(d.RecipeId, plan.RecipeName(d.RecipeId), d.Servings,
                            score?.WasteContribution, score?.CostContribution, score?.VarietyContribution,
                            score?.CostCompleteness.ToString(), gaps ?? []);
                    }).ToList(), plan.GhostEnrichments.GetValueOrDefault(key));
                var missing = plan.UnfulfillableCells.GetValueOrDefault(key);
                cells.Add(new(date, slot.Id.Value, plan.MealsByCell.GetValueOrDefault(key) ?? [],
                    proposal, plan.ConflictCells.ContainsKey(key), missing is not null, missing?.TagName));
            }
        return new(plan.WeekStart, plan.PrevWeekStart, plan.NextWeekStart, plan.ThisWeekStart, plan.WeekLabel,
            plan.WeekDays, plan.Slots.Select(s => new PlannerSlot(s.Id.Value, s.Label, s.DefaultAttendees)).ToList(),
            plan.Members, cells, plan.HasEmptyCells, plan.CanShop, plan.IsHistoricalWeek, plan.CurrentDisplayCurrency,
            plan.WeekTotalCost, plan.WeekCostIsPartial, plan.ProjectedWeekCost, plan.ProjectedWeekCostIsPartial,
            plan.WeekBudgetTarget, plan.WeekBudgetCurrency, plan.WeekPlanningWeights ?? PlanningWeights.Default,
            plan.HasWeekPlanningWeightsOverride, plan.Insights, plan.PendingCount, plan.AcceptanceAcceptedCount,
            plan.AcceptanceRejections.Select(r => new PlannerRejection(r.Date, r.SlotLabel, r.Reason)).ToList(),
            plan.NoPlatedRecipesAvailable, null);
    }
}
