using Plantry.Pantry.Domain;
using Plantry.Planning.Application;
using Plantry.SharedKernel;
using Plantry.SharedKernel.Tenancy;

namespace Plantry.Planning.Services;

public sealed class MealPlanExpiringStockReader(
    IProductStockRepository stocks,
    ITenantContext tenant) : IMealPlanExpiringStockReader
{
    public async Task<IReadOnlyList<Guid>> GetExpiringProductIdsAsync(
        DateOnly today,
        int withinDays,
        CancellationToken ct = default)
    {
        if (tenant.HouseholdId is not { } householdGuid)
            return [];

        var householdId = HouseholdId.From(householdGuid);
        var allStock = await stocks.ListForHouseholdAsync(householdId, ct);

        var cutoff = today.AddDays(withinDays);
        var expiringProductIds = new List<Guid>();

        foreach (var stock in allStock)
        {
            var activeLots = stock.ActiveLotsFefo().ToList();
            if (activeLots.Count == 0) continue;

            // A product is "expiring soon" when its soonest-expiry lot falls within the window.
            var soonest = activeLots
                .Where(l => l.ExpiryDate.HasValue)
                .Select(l => l.ExpiryDate!.Value)
                .Cast<DateOnly?>()
                .DefaultIfEmpty(null)
                .Min();

            if (soonest.HasValue && soonest.Value >= today && soonest.Value <= cutoff)
                expiringProductIds.Add(stock.ProductId);
        }

        return expiringProductIds;
    }
}
