using Microsoft.Extensions.Logging;
using Plantry.Recipes.Domain;

namespace Plantry.Recipes.Application;

/// <summary>One request's expanded recipes and calculation inputs. Distinct serving sizes
/// scale the same loaded facts without reading more inventory or prices.</summary>
public sealed class RecipeEvaluation
{
    private readonly Dictionary<RecipeId, IReadOnlyList<EffectiveIngredient>> _lines;
    private readonly FulfillmentService.Evaluate _fulfill;
    private readonly CostingService.Evaluate _cost;

    private RecipeEvaluation(Dictionary<RecipeId, IReadOnlyList<EffectiveIngredient>> lines,
        FulfillmentService.Evaluate fulfill, CostingService.Evaluate cost)
        => (_lines, _fulfill, _cost) = (lines, fulfill, cost);

    public static async Task<RecipeEvaluation> LoadAsync(
        IEnumerable<Recipe> roots, IReadOnlyDictionary<RecipeId, Recipe> graph,
        RecipeExpansionService expansion, FulfillmentService fulfillment,
        CostingService costing, DateOnly today, ILogger logger, CancellationToken ct)
    {
        var lines = new Dictionary<RecipeId, IReadOnlyList<EffectiveIngredient>>();
        foreach (var recipe in roots)
        {
            var expanded = await expansion.ExpandAsync(recipe.Id, graph, ct);
            if (expanded.IsFailure)
                logger.LogWarning(
                    "Expansion failed for recipe {RecipeId} with {ErrorCode}. Using direct ingredients only.",
                    recipe.Id.Value, expanded.Error.Code);
            // A broken inclusion affects only its root. Keep direct ingredients separate
            // in the fallback, including duplicate products, just like flat computation.
            lines[recipe.Id] = expanded.IsSuccess
                ? expanded.Value.AggregateByProductAndUnit()
                : recipe.Ingredients.Select(i => new EffectiveIngredient(i.ProductId, i.Quantity, i.UnitId)).ToList();
        }

        var inputs = lines.Values.SelectMany(l => l).DistinctBy(l => (l.ProductId, l.UnitId)).ToList();
        return new RecipeEvaluation(lines,
            await fulfillment.PrepareAsync(inputs, today, ct),
            await costing.PrepareAsync(inputs, ct));
    }

    public (ExpandedFulfillmentResult Fulfillment, CostPerServing Cost) For(Recipe recipe, int servings)
    {
        var lines = _lines[recipe.Id];
        return (_fulfill(lines, recipe.DefaultServings, servings), _cost(lines, recipe.DefaultServings, servings));
    }
}
