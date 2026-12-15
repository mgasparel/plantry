using Microsoft.EntityFrameworkCore;
using Plantry.Infrastructure;
using Plantry.Pantry.Application;
using Plantry.SharedKernel;

namespace Plantry.Pantry.Infrastructure;

public sealed class ProductLotReader(PlantryDbContext db) : IProductLotReader
{
    private sealed record ProductUnit(Guid Id, Guid DefaultUnitId);

    public async Task<IReadOnlyList<ProductLots>> LoadAsync(
        HouseholdId household, IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        if (ids.Count == 0 || household.Value != db.CurrentHouseholdId) return [];
        // The catalog key uses ProductId and the inventory reference uses Guid. Project
        // the two UUID columns directly so EF can compose the cross-schema left join.
        var keys = ids.Distinct().ToArray();
        var products = db.Database.SqlQuery<ProductUnit>($"""
            SELECT id AS "Id", default_unit_id AS "DefaultUnitId" FROM catalog.products
            WHERE household_id = {household.Value} AND id = ANY({keys})
            """);
        var active = db.StockEntries.AsNoTracking()
            .Where(e => e.HouseholdId == household && e.DepletedAt == null && e.Quantity > 0m);
        var rows = await (from product in products
                          join lot in active on product.Id equals lot.ProductId into lots
                          from lot in lots.DefaultIfEmpty()
                          select new { product.Id, product.DefaultUnitId, Lot = lot }).ToListAsync(ct);

        return rows.GroupBy(r => (r.Id, r.DefaultUnitId))
            .Select(g => new ProductLots(g.Key.Id, g.Key.DefaultUnitId,
                g.Where(r => r.Lot != null).Select(r => r.Lot!).ToList()))
            .ToList();
    }
}
