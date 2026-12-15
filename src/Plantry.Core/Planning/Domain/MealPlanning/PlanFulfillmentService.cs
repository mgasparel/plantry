using Plantry.Planning.Application;
using Plantry.SharedKernel;

namespace Plantry.Planning.Domain;

/// <summary>
/// Domain service that rolls up fulfillment for a planned meal or a full week (domain-model §7).
/// Stateless. Borrows Recipes' FulfillmentResult via <see cref="IRecipeReadModel.GetEnrichmentsAsync"/>
/// for recipe dishes; resolves product-dish fulfillment from <see cref="IMealPlanStockReader"/>
/// directly. Note-meals contribute nothing.
///
/// MealPlanning owns no fulfillment engine — it rolls up what Recipes already computes (domain-model §1).
/// The plan-level "Use soon" threshold is the single per-household Inventory horizon, read through
/// <see cref="Plantry.Pantry.Application.IExpiringSoonHorizon"/> (plantry-5yhd), so the roll-up agrees with the Recipes
/// per-cell fulfillment and Inventory's Today widget by construction. The horizon is read once at the
/// IO boundary of each roll-up and threaded into the pure per-dish comparison (ADR-021).
/// </summary>
public sealed class PlanFulfillmentService(
    IRecipeReadModel recipeReader,
    IMealPlanStockReader stockReader,
    Plantry.Pantry.Application.IExpiringSoonHorizon horizonReader,
    Plantry.Recipes.Application.IUnitConverter? unitConverter = null)
{
    /// <summary>
    /// Computes the rolled-up fulfillment for a single <see cref="PlannedMeal"/>.
    /// Note-meals return <see cref="MealFulfillment.None"/>.
    /// </summary>
    public async Task<MealFulfillment> RollUpMealAsync(
        PlannedMeal meal,
        DateOnly today,
        CancellationToken ct = default)
    {
        var result = await RollUpMealsAsync([meal], today, ct);
        return result[meal];
    }

    public async Task<IReadOnlyDictionary<PlannedMeal, MealFulfillment>> RollUpMealsAsync(
        IReadOnlyList<PlannedMeal> meals, DateOnly today, CancellationToken ct)
    {
        var parts = await EvaluateAsync(meals, today, ct);
        return meals.ToDictionary(m => m, m => m.Note is null
            ? Aggregate(m.PlannedDishes.Select(d => parts[d]).ToList())
            : MealFulfillment.None);
    }

    public async Task<MealFulfillment> RollUpWeekAsync(MealPlan plan, DateOnly today, CancellationToken ct = default)
        => Aggregate((await EvaluateAsync(plan.PlannedMeals, today, ct)).Values.ToList());

    private async Task<Dictionary<PlannedDish, MealFulfillment>> EvaluateAsync(
        IEnumerable<PlannedMeal> meals, DateOnly today, CancellationToken ct)
    {
        var dishes = meals.Where(m => m.Note is null).SelectMany(m => m.PlannedDishes).ToList();
        var result = new Dictionary<PlannedDish, MealFulfillment>();
        if (dishes.Count == 0) return result;

        var days = await horizonReader.GetDaysAsync(ct);
        var recipes = await recipeReader.GetEnrichmentsAsync(dishes.Where(d => d.RecipeId.HasValue)
            .Select(d => (d.RecipeId!.Value, d.Servings ?? 0)), today, ct);
        var ids = dishes.Where(d => d.ProductId.HasValue).Select(d => d.ProductId!.Value).Distinct().ToList();
        var stocks = await stockReader.FindManyAsync(ids, ct);
        var converter = unitConverter?.ForProducts(ids);
        foreach (var dish in dishes)
        {
            if (dish.RecipeId is { } id)
            {
                var enrichment = recipes.GetValueOrDefault((id, dish.Servings ?? 0));
                result[dish] = enrichment is null ? MealFulfillment.None
                    : new MealFulfillment(enrichment.FulfillmentPercent, enrichment.HasExpiringIngredients);
            }
            else
            {
                result[dish] = await ProductAsync(dish, stocks, converter, today, days, ct);
            }
        }
        return result;
    }

    public static async Task<MealFulfillment> ProductAsync(PlannedDish dish,
        IReadOnlyDictionary<Guid, MealPlanProductStock> stocks, Plantry.Recipes.Application.IUnitConverter? unitConverter,
        DateOnly today, int expiringSoonDays, CancellationToken ct)
    {
        if (dish.ProductId is not { } productId) return MealFulfillment.None;
        var stock = stocks.GetValueOrDefault(productId);
        if (stock is null)
            return new MealFulfillment(0, false); // not tracked → 0% (missing)

        var plannedQuantity = dish.Quantity;
        if (dish.UnitId is not { } plannedUnit || plannedUnit == Guid.Empty || plannedQuantity is not > 0m)
            return new MealFulfillment(0, false);
        var available = stock.AvailableQuantity;
        if (plannedUnit != stock.DefaultUnitId)
        {
            var converted = unitConverter is null
                ? Result<decimal>.Failure(Error.Custom("MealPlanning.ConversionUnavailable", "No unit converter is configured."))
                : await unitConverter.ConvertAsync(
                    productId, available, stock.DefaultUnitId, plannedUnit, ct);
            if (converted.IsFailure)
                available = 0m;
            else
                available = converted.Value;
        }

        bool inStock = plannedQuantity is > 0m && available >= plannedQuantity.Value;
        bool useSoon = stock.SoonestExpiry.HasValue &&
                       (stock.SoonestExpiry.Value.DayNumber - today.DayNumber) <= expiringSoonDays;

        return new MealFulfillment(inStock ? 100 : 0, useSoon);
    }

    private static MealFulfillment Aggregate(IReadOnlyList<MealFulfillment> dishes)
    {
        if (dishes.Count == 0)
            return MealFulfillment.None;

        var avgPct = (int)Math.Round(dishes.Average(d => d.FulfillmentPercent));
        var hasSoon = dishes.Any(d => d.HasExpiringIngredients);

        return new MealFulfillment(avgPct, hasSoon);
    }
}

// ── Value objects ────────────────────────────────────────────────────────────────────────────────

/// <summary>
/// Rolled-up fulfillment for a planned meal or a full week (computed read model — never persisted).
/// </summary>
/// <param name="FulfillmentPercent">
/// 0–100 average across all tracked dishes in the scope.
/// 100 = every dish's ingredients are fully in stock at the planned servings.
/// </param>
/// <param name="HasExpiringIngredients">
/// True when any recipe ingredient or product has stock expiring within the household's
/// per-household "expiring soon" horizon (owned by Inventory, read via
/// <see cref="Plantry.Pantry.Application.IExpiringSoonHorizon"/>).
/// </param>
public sealed record MealFulfillment(int FulfillmentPercent, bool HasExpiringIngredients)
{
    /// <summary>Sentinel returned for note-meals and meals with no dishes.</summary>
    public static readonly MealFulfillment None = new(0, false);
}
