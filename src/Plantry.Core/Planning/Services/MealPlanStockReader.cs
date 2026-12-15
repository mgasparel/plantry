using Plantry.Pantry.Application;
using Plantry.Planning.Application;

namespace Plantry.Planning.Services;

public sealed class MealPlanStockReader(ProductAvailabilityQuery availability) : IMealPlanStockReader
{
    public async Task<MealPlanProductStock?> FindStockAsync(Guid productId, CancellationToken ct = default)
        => (await FindManyAsync([productId], ct)).GetValueOrDefault(productId);

    public async Task<IReadOnlyDictionary<Guid, MealPlanProductStock>> FindManyAsync(
        IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        // Keep a zero quantity for never-stocked products. Shop for Week needs
        // the catalog unit to express the full shortfall.
        var products = await availability.LoadAsync(ids, ct);
        return products.ToDictionary(p => p.ProductId,
            p => new MealPlanProductStock(p.ProductId, p.Quantity, p.DefaultUnitId, p.SoonestExpiry));
    }
}
