using Plantry.Pantry.Application;
using Plantry.Recipes.Application;

namespace Plantry.Recipes.Services;

public sealed class InventoryStockReader(ProductAvailabilityQuery availability) : IInventoryStockReader
{
    public async Task<ProductStock?> FindStockAsync(Guid productId, CancellationToken ct = default)
        => (await FindStockBatchAsync([productId], ct)).GetValueOrDefault(productId);

    public async Task<IReadOnlyDictionary<Guid, ProductStock>> FindStockBatchAsync(
        IReadOnlyList<Guid> productIds, CancellationToken ct = default)
    {
        var products = await availability.LoadAsync(productIds, ct);
        return products.Where(p => p.Lots.Count > 0).ToDictionary(p => p.ProductId, p =>
            new ProductStock(p.ProductId, p.Quantity, p.DefaultUnitId, p.SoonestExpiry,
                p.Lots.Select(l => new ActiveStockLot(l.Quantity, l.UnitId, l.ExpiryDate)).ToList()));
    }
}
