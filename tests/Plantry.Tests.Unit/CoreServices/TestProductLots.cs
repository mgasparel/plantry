using Plantry.Pantry.Application;
using Plantry.SharedKernel;
using Plantry.Tests.Unit.Inventory.Application;

namespace Plantry.Tests.Unit.CoreServices;

internal sealed class TestProductLots(FakeProductStockRepository stocks, FakeCatalogReadFacade catalog)
    : IProductLotReader
{
    public Task<IReadOnlyList<ProductLots>> LoadAsync(
        HouseholdId household, IReadOnlyCollection<Guid> ids, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<ProductLots>>(catalog.Products.Where(p => ids.Contains(p.Id))
            .Select(p => new ProductLots(p.Id, p.DefaultUnitId,
                stocks.Items.Where(s => s.HouseholdId == household && s.ProductId == p.Id)
                    .SelectMany(s => s.Entries).Where(e => e.IsActive).ToList())).ToList());
}
