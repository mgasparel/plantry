using Plantry.Pantry.Application;
using Plantry.Planning.Application;
using Plantry.Recipes.Domain;
using Plantry.SharedKernel.Tenancy;

namespace Plantry.Planning.Services;

public sealed class MealPlanCookStatusReader(
    ICookEventRepository cookEvents,
    IJournalEntriesBySourceRefReader journal,
    ITenantContext tenant) : IMealPlanCookStatusReader
{
    public async Task<IReadOnlyDictionary<Guid, DishCookStatus>> GetStatusesAsync(
        IReadOnlyCollection<Guid> plannedDishIds, CancellationToken ct = default)
    {
        var result = new Dictionary<Guid, DishCookStatus>();
        if (plannedDishIds.Count == 0 || tenant.HouseholdId is null)
            return result;

        // Recipe dishes: a CookEvent whose PlannedDishId matches — done at CookedAt.
        var cookedAtByDish = await cookEvents.GetLatestCookedAtByPlannedDishIdsAsync(plannedDishIds, ct);
        foreach (var (dishId, cookedAt) in cookedAtByDish)
            result[dishId] = new DishCookStatus(cookedAt);

        // Product dishes: net the journal movements keyed by SourceRef = the plan dish id. A negative
        // net (consume not fully offset by a compensating undo ADD) means the dish is eaten, timestamped
        // at the most recent consuming movement — so a later re-eat (after an undo) reports its own time,
        // not the original eat's. Today, before plantry-zcbx lands, no writer ever stamps this SourceRef,
        // so every dish resolves to nothing here — the shape simply tolerates that absence.
        var movementsByDish = await journal.ListBySourceRefsAsync(plannedDishIds, ct);
        foreach (var (dishId, movements) in movementsByDish)
        {
            var net = movements.Sum(m => m.Delta);
            if (net >= 0)
                continue; // fully undone, or never net-consumed — still pending

            var latestConsumeAt = movements.Where(m => m.Delta < 0).Max(m => m.OccurredAt);

            // plantry-vqa7: the done row displays what was ACTUALLY eaten, derived from this same
            // netting — but only when every movement shares one unit (-net is then a displayable
            // magnitude); a dish whose movements span more than one unit (a multi-lot eat/undo, each
            // lot in its own unit — see MealPlanEatWriter's doc comment) renders no quantity
            // at all rather than a number that could be wrong.
            var distinctUnitIds = movements.Select(m => m.UnitId).Distinct().ToList();
            decimal? consumedQuantity = null;
            Guid? consumedUnitId = null;
            if (distinctUnitIds.Count == 1)
            {
                consumedQuantity = -net;
                consumedUnitId = distinctUnitIds[0];
            }

            result[dishId] = new DishCookStatus(latestConsumeAt, consumedQuantity, consumedUnitId);
        }

        return result;
    }
}
