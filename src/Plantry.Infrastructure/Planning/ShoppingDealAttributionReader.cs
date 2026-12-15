using Microsoft.EntityFrameworkCore;
using Plantry.Infrastructure;
using Plantry.Market.Domain;
using Plantry.Planning.Application;

namespace Plantry.Planning.Infrastructure;

public sealed class ShoppingDealAttributionReader(PlantryDbContext db) : IShoppingDealAttributionReader
{
    private sealed record StoreRow(Guid Id, string Name);

    public async Task<IReadOnlyDictionary<Guid, string>> GetDealStoreNamesAsync(
        IReadOnlyList<Guid> dealIds, CancellationToken ct = default)
    {
        if (dealIds.Count == 0) return new Dictionary<Guid, string>();
        var ids = dealIds.Distinct().Select(DealId.From).ToArray();
        // The deal stores a scalar UUID and catalog uses a strongly typed StoreId.
        // Project the UUID directly so the join uses the same CLR type on both sides.
        var stores = db.Database.SqlQuery<StoreRow>($"""
            SELECT id AS "Id", name AS "Name" FROM catalog.stores
            WHERE household_id = {db.CurrentHouseholdId}
            """);
        var rows = from deal in db.Deals.AsNoTracking()
                   join store in stores on deal.StoreId equals store.Id
                   where ids.Contains(deal.Id)
                   select new { deal.Id, store.Name };
        return await rows.ToDictionaryAsync(row => row.Id.Value, row => row.Name, ct);
    }
}
