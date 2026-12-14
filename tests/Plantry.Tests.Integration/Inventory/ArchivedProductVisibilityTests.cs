using Plantry.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Plantry.Pantry.Domain;
using Plantry.Pantry.Infrastructure;
using Plantry.Pantry.Application;
using Plantry.SharedKernel;
using Plantry.SharedKernel.Domain;
using Plantry.SharedKernel.Tenancy;
using Plantry.Tests.Integration.Infrastructure;
using Plantry.Web.Inventory;
using Xunit;
using CatalogProduct = Plantry.Pantry.Domain.Product;
using InventoryProductStock = Plantry.Pantry.Domain.ProductStock;
using CatalogCategoryRepository = Plantry.Pantry.Infrastructure.CategoryRepository;
using CatalogLocationRepository = Plantry.Pantry.Infrastructure.LocationRepository;

namespace Plantry.Tests.Integration.Inventory;

/// <summary>
/// L3 integration tests for plantry-lxm2's Gap 2 fix — proving end-to-end against a real Postgres
/// schema that archiving a product no longer hides its still-on-hand stock: <c>ProductRepository</c>'s
/// new <see cref="IProductRepository.ListArchivedAsync"/> query, <c>CatalogReadFacade</c>'s new
/// <see cref="ICatalogReadFacade.ListArchivedProductsAsync"/> projection, and
/// <see cref="InventoryQueryService.ListPantryAsync"/>/<see cref="InventoryQueryService.CountInStockAsync"/>
/// all wired together for real, rather than through the unit-test fakes.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class ArchivedProductVisibilityTests(PostgresFixture db) : IAsyncLifetime
{
    private static readonly IClock Clock = SystemClock.Instance;
    private HouseholdId _household;
    private readonly Guid _userId = Guid.CreateVersion7();
    private readonly Guid _locationId = Guid.CreateVersion7();
    private Guid _productId;
    private Guid _unitId;

    public async Task InitializeAsync()
    {
        await db.ResetAsync();
        _household = HouseholdId.New();

        await using var catalogDb = NewCatalogDb();
        var grams = Unit.Create(_household, "g", "grams", Dimension.Mass, 1m, isBase: true);
        await catalogDb.Units.AddAsync(grams);
        var product = CatalogProduct.Create(_household, "Instant espresso", grams.Id, Clock);
        product.Archive(Clock); // archived BEFORE any stock is added — mirrors the real user flow
        await catalogDb.Products.AddAsync(product);
        await catalogDb.SaveChangesAsync();

        _unitId = grams.Id.Value;
        _productId = product.Id.Value;
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact(DisplayName = "plantry-lxm2: ListPantryAsync still resolves and renders an archived product's active stock")]
    public async Task ListPantry_Resolves_Archived_Product_With_Active_Stock()
    {
        await using (var invDb = NewInventoryDb())
        {
            var stock = InventoryProductStock.Start(_household, _productId, Clock);
            stock.AddStock(250m, _unitId, _locationId, _userId, Clock);
            await invDb.ProductStocks.AddAsync(stock);
            await invDb.SaveChangesAsync();
        }

        var pantry = await BuildQueryService().ListPantryAsync();

        var item = Assert.Single(pantry);
        Assert.Equal("Instant espresso", item.Name);
        Assert.Equal(250m, item.TotalQuantity);
        Assert.True(item.IsStocked);
        Assert.True(item.IsArchived);
    }

    [Fact(DisplayName = "plantry-lxm2: CountInStockAsync agrees with ListPantryAsync for a real archived-with-stock product")]
    public async Task CountInStock_Agrees_With_ListPantry_For_Archived_Product()
    {
        await using (var invDb = NewInventoryDb())
        {
            var stock = InventoryProductStock.Start(_household, _productId, Clock);
            stock.AddStock(250m, _unitId, _locationId, _userId, Clock);
            await invDb.ProductStocks.AddAsync(stock);
            await invDb.SaveChangesAsync();
        }

        var service = BuildQueryService();
        var pantry = await service.ListPantryAsync();
        var count = await service.CountInStockAsync();

        Assert.Equal(pantry.Count, count);
        Assert.Equal(1, count);
    }

    [Fact(DisplayName = "plantry-lxm2: a genuinely unknown product (never in the catalog) is still skipped, not rendered as \"?\"")]
    public async Task ListPantry_Still_Skips_A_Product_Absent_From_The_Catalog_Entirely()
    {
        var orphanProductId = Guid.CreateVersion7();
        await using (var invDb = NewInventoryDb())
        {
            var stock = InventoryProductStock.Start(_household, orphanProductId, Clock);
            stock.AddStock(10m, _unitId, _locationId, _userId, Clock);
            await invDb.ProductStocks.AddAsync(stock);
            await invDb.SaveChangesAsync();
        }

        var pantry = await BuildQueryService().ListPantryAsync();

        Assert.Empty(pantry);
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private InventoryQueryService BuildQueryService()
    {
        var catalogDb = NewCatalogDb();
        var productRepo = new Plantry.Pantry.Infrastructure.ProductRepository(catalogDb);
        var unitRepo = new Plantry.Pantry.Infrastructure.UnitRepository(catalogDb);
        var categoryRepo = new CatalogCategoryRepository(catalogDb);
        var locationRepo = new CatalogLocationRepository(catalogDb);
        var catalog = new CatalogReadFacade(productRepo, new UnitCodesAccessor(unitRepo), categoryRepo, locationRepo, new FakeHouseholdExpiryDefaultsReader());
        var conversions = new CatalogConversionProvider(productRepo, unitRepo);
        var stocks = new ProductStockRepository(NewInventoryDb());
        var rules = new LowStockRuleRepository(NewInventoryDb());
        var tenant = new TestTenant(_household.Value);
        var rollup = new OnHandRollupQuery(stocks, catalog, conversions, tenant);

        return new InventoryQueryService(stocks, rules, catalog, conversions, new FixedHorizon(), Clock, tenant, rollup);
    }

    private PlantryDbContext NewInventoryDb()
    {
        var ctx = new PlantryDbContext(
            new DbContextOptionsBuilder<PlantryDbContext>().UseNpgsql(db.ConnectionString).Options);
        ctx.SetHouseholdId(_household.Value);
        return ctx;
    }

    private PlantryDbContext NewCatalogDb()
    {
        var ctx = new PlantryDbContext(
            new DbContextOptionsBuilder<PlantryDbContext>().UseNpgsql(db.ConnectionString).Options);
        ctx.SetHouseholdId(_household.Value);
        return ctx;
    }

    private sealed class TestTenant(Guid household) : ITenantContext
    {
        public Guid? HouseholdId { get; } = household;
    }

    private sealed class FixedHorizon : IExpiringSoonHorizon
    {
        public Task<int> GetDaysAsync(CancellationToken ct = default) =>
            Task.FromResult(HouseholdInventorySettings.DefaultExpiringSoonDays);
    }
}
