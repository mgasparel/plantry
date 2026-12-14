using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Plantry.Pantry.Domain;
using Plantry.Pantry.Application;
using Plantry.SharedKernel;
using Plantry.SharedKernel.Domain;
using Plantry.SharedKernel.Tenancy;
using Plantry.Tests.Web.Infrastructure;
using CatalogUnit = Plantry.Pantry.Domain.Unit;

namespace Plantry.Tests.Web.TakeStock;

public static class TakeStockFixture
{
    public static readonly Guid HouseholdAId  = Guid.Parse("eeeeeeee-0000-0000-0000-000000000001");
    public static readonly HouseholdId Household = HouseholdId.From(HouseholdAId);

    public static readonly Guid PantryLocId   = Guid.Parse("11111111-0000-0000-0000-100000000001");
    public static readonly Guid FridgeLocId   = Guid.Parse("11111111-0000-0000-0000-100000000002");
    public static readonly Guid FlourId       = Guid.Parse("22222222-0000-0000-0000-200000000001");
    public static readonly Guid GramUnitId    = Guid.Parse("33333333-0000-0000-0000-300000000001");
    public static readonly Guid KgUnitId      = Guid.Parse("33333333-0000-0000-0000-300000000002");
    public static readonly Guid LotAId        = Guid.Parse("44444444-0000-0000-0000-400000000001");
    public static readonly Guid LotBId        = Guid.Parse("44444444-0000-0000-0000-400000000002");

    public static TakeStockLocationRow PantryRow =>
        new(PantryLocId, "Pantry");

    public static TakeStockLocationRow FridgeRow =>
        new(FridgeLocId, "Fridge");

    public static TakeStockLocationProductRow FlourRow =>
        new(FlourId, "Flour", "g", 500m, HasActiveStock: true, DisplayUnitId: GramUnitId);

    public static TakeStockNoLocationRow OrphanRow =>
        new(FlourId, "Orphan Product", "g", 0m, GramUnitId);
}

public sealed class TakeStockFragmentFactory : WebApplicationFactory<Program>
{
    /// <summary>
    /// The shared fake stock repository — exposed so L4 SaveLots tests can read seeded lot IDs.
    /// </summary>
    public FakeTsStockRepository StockRepository { get; } = new FakeTsStockRepository();

    /// <summary>
    /// The shared fake catalog writer — exposed so L4 inline-add tests can inspect create calls.
    /// </summary>
    public FakeTsCatalogWriter CatalogWriter { get; } = new FakeTsCatalogWriter();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureTestServices(services =>
            RegisterFakes(services, StockRepository, CatalogWriter, hasNoLocationProducts: false));
    }

    internal static void RegisterFakes(
        IServiceCollection services,
        FakeTsStockRepository? stockRepo = null,
        FakeTsCatalogWriter? catalogWriter = null,
        bool hasNoLocationProducts = false,
        DateTimeOffset? pantryLastCountedAt = null)
    {
        services.AddAuthentication(opts =>
            {
                opts.DefaultScheme = TestAuthHandler.SchemeName;
                opts.DefaultAuthenticateScheme = TestAuthHandler.SchemeName;
                opts.DefaultChallengeScheme = TestAuthHandler.SchemeName;
            })
            .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.SchemeName, _ => { });

        services.RemoveAll<ITakeStockReader>();
        services.AddSingleton<ITakeStockReader>(new FakeTakeStockReader(hasNoLocationProducts, pantryLastCountedAt));

        services.RemoveAll<IProductStockRepository>();
        services.AddSingleton<IProductStockRepository>(stockRepo ?? new FakeTsStockRepository());

        services.RemoveAll<IProductConversionProvider>();
        services.AddSingleton<IProductConversionProvider, FakeTsConversionProvider>();

        // P4-7 inline-add fakes.
        services.RemoveAll<ITakeStockCatalogWriter>();
        services.AddSingleton<ITakeStockCatalogWriter>(catalogWriter ?? new FakeTsCatalogWriter());

        services.RemoveAll<IUnitRepository>();
        services.AddSingleton<IUnitRepository, FakeTsUnitRepository>();

        // plantry-40n6: group combobox — WalkModel now resolves IProductRepository to load group options.
        services.RemoveAll<IProductRepository>();
        services.AddSingleton<IProductRepository, FakeTsProductRepository>();

        // plantry-y53t: Defaults collapsible — WalkModel now resolves ICategoryRepository to load category options.
        services.RemoveAll<ICategoryRepository>();
        services.AddSingleton<ICategoryRepository, FakeCategoryRepository>();
    }

    /// <summary>Creates an authenticated HTTP client for the given household.</summary>
    public HttpClient CreateAuthClient(Guid householdId)
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.HouseholdHeader, householdId.ToString());
        return client;
    }
}

public sealed class TakeStockConversionFactory : WebApplicationFactory<Program>
{
    public FakeTsStockRepository StockRepository { get; } = new FakeTsStockRepository();
    /// <summary>Exposed so AddItem gate tests (plantry-bxzh) can inspect create/conversion calls.</summary>
    public FakeTsCatalogWriter CatalogWriter { get; } = new FakeTsCatalogWriter();
    public Guid FlourProductId { get; }
    public Guid CupUnitId { get; }

    private readonly FakeTsProductRepository _productRepo = new();
    private readonly FakeTsUnitRepository _unitRepo = new();

    public TakeStockConversionFactory()
    {
        var clock = Plantry.SharedKernel.Domain.SystemClock.Instance;

        var flour = Product.Create(
            TakeStockFixture.Household, "Flour Conv", UnitId.From(TakeStockFixture.GramUnitId), clock);
        FlourProductId = flour.Id.Value;
        _productRepo.AddAsync(flour).GetAwaiter().GetResult();

        var cup = CatalogUnit.Create(
            TakeStockFixture.Household, "cup", "cup", Dimension.Volume, factorToBase: 1m, isBase: true);
        CupUnitId = cup.Id.Value;
        _unitRepo.AddAsync(cup).GetAwaiter().GetResult();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureTestServices(services =>
        {
            services.AddFakeExpiringSoonHorizon();
            TakeStockFragmentFactory.RegisterFakes(services, stockRepo: StockRepository, catalogWriter: CatalogWriter);

            services.RemoveAll<IProductRepository>();
            services.AddSingleton<IProductRepository>(_productRepo);

            services.RemoveAll<IUnitRepository>();
            services.AddSingleton<IUnitRepository>(_unitRepo);

            services.RemoveAll<IProductConversionProvider>();
            services.AddSingleton<IProductConversionProvider, FailingConversionProvider>();
        });
    }

    public HttpClient CreateAuthClient(Guid householdId)
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.HouseholdHeader, householdId.ToString());
        return client;
    }
}

public sealed class FakeTakeStockReader(bool hasNoLocationProducts = false, DateTimeOffset? pantryLastCountedAt = null) : ITakeStockReader
{
    public Task<IReadOnlyList<TakeStockLocationRow>> ListLocationsAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<TakeStockLocationRow>>(
        [
            // pantryLastCountedAt lets freshness tests (plantry-hp67) exercise the "Counted N
            // days/weeks ago" branch; defaults to null ("Never counted") for every other test.
            TakeStockFixture.PantryRow with { LastCountedAt = pantryLastCountedAt },
            TakeStockFixture.FridgeRow,
        ]);

    public Task<IReadOnlyList<TakeStockLocationProductRow>> ListLocationRowsAsync(
        Guid locationId, CancellationToken ct = default)
    {
        IReadOnlyList<TakeStockLocationProductRow> rows = locationId == TakeStockFixture.PantryLocId
            ? [TakeStockFixture.FlourRow]
            : [];
        return Task.FromResult(rows);
    }

    public Task<IReadOnlyList<TakeStockNoLocationRow>> ListNoLocationRowsAsync(CancellationToken ct = default)
    {
        IReadOnlyList<TakeStockNoLocationRow> rows = hasNoLocationProducts
            ? [TakeStockFixture.OrphanRow]
            : [];
        return Task.FromResult(rows);
    }

    public Task<IReadOnlyList<TakeStockLotRow>> ListLotsAsync(
        Guid productId, Guid locationId, CancellationToken ct = default)
    {
        IReadOnlyList<TakeStockLotRow> rows = productId == TakeStockFixture.FlourId && locationId == TakeStockFixture.PantryLocId
            ? [
                new TakeStockLotRow(TakeStockFixture.LotAId, 300m, "g", TakeStockFixture.GramUnitId, null, false),
                new TakeStockLotRow(TakeStockFixture.LotBId, 200m, "g", TakeStockFixture.GramUnitId, new DateOnly(2026, 12, 31), false),
              ]
            : [];
        return Task.FromResult(rows);
    }

    public Task<IReadOnlyList<TakeStockProductMatch>> SearchProductsAsync(
        string query, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<TakeStockProductMatch>>([]);
}

public sealed class FakeTsStockRepository : IProductStockRepository
{
    private readonly List<ProductStock> _stocks = [];
    private static readonly IClock Clock = Plantry.SharedKernel.Domain.SystemClock.Instance;

    /// <summary>Exposes seeded stocks for assertion in L4 tests.</summary>
    public IReadOnlyList<ProductStock> Items => _stocks;

    /// <summary>
    /// The entry IDs added during seeding — used by L4 SaveLots tests to target specific lots.
    /// Index 0 = lot A (300g), index 1 = lot B (200g).
    /// </summary>
    public IReadOnlyList<Guid> FlourLotIds { get; }

    public FakeTsStockRepository()
    {
        // Seed: two Flour lots in Pantry location — matches the FakeTakeStockReader.ListLotsAsync fixture.
        var userId = Guid.Parse("00000000-0000-0000-0000-0000000000aa");
        var stock = ProductStock.Start(TakeStockFixture.Household, TakeStockFixture.FlourId, Clock);
        var lotA = stock.AddStock(300m, TakeStockFixture.GramUnitId, TakeStockFixture.PantryLocId, userId, Clock);
        var lotB = stock.AddStock(200m, TakeStockFixture.GramUnitId, TakeStockFixture.PantryLocId, userId, Clock);
        _stocks.Add(stock);
        FlourLotIds = [lotA.Id.Value, lotB.Id.Value];
    }

    public Task<List<ProductStock>> ListForHouseholdAsync(HouseholdId householdId, CancellationToken ct = default) =>
        Task.FromResult(_stocks.Where(s => s.HouseholdId == householdId).ToList());

    public Task<ProductStock?> FindAsync(HouseholdId householdId, Guid productId, CancellationToken ct = default) =>
        Task.FromResult(_stocks.SingleOrDefault(s => s.HouseholdId == householdId && s.ProductId == productId));

    public Task<ProductStock?> FindForUpdateAsync(HouseholdId householdId, Guid productId, CancellationToken ct = default) =>
        FindAsync(householdId, productId, ct);

    public Task<ProductStock?> FindWithHistoryAsync(HouseholdId householdId, Guid productId, CancellationToken ct = default) =>
        FindAsync(householdId, productId, ct);

    public Task AddAsync(ProductStock stock, CancellationToken ct = default)
    {
        _stocks.Add(stock);
        return Task.CompletedTask;
    }

    public Task<bool> TryAddAndSaveAsync(ProductStock stock, CancellationToken ct = default)
    {
        _stocks.Add(stock);
        return Task.FromResult(true);
    }

    public Task SaveChangesAsync(CancellationToken ct = default) => Task.CompletedTask;

    public Task<bool> AnyForHouseholdAsync(HouseholdId householdId, CancellationToken ct = default) =>
        Task.FromResult(_stocks.Any(s => s.HouseholdId == householdId));

    public async Task<T> ExecuteInTransactionAsync<T>(
        Func<CancellationToken, Task<T>> work, CancellationToken ct = default) =>
        await work(ct);
}

public sealed class FakeTsCatalogWriter(Guid? returnProductId = null, string? throwMessage = null, bool throwOnMarkCounted = false)
    : ITakeStockCatalogWriter
{
    private static readonly Guid DefaultProductId = Guid.Parse("55555555-0000-0000-0000-500000000001");

    public int CreateCalls { get; private set; }
    public string? LastName { get; private set; }
    public Guid LastUnitId { get; private set; }
    public Guid LastLocationId { get; private set; }
    /// <summary>Category id passed to the most recent <see cref="CreateTrackedProductAsync"/> call.</summary>
    public Guid? LastCategoryId { get; private set; }

    public Task<Guid> CreateTrackedProductAsync(
        string name, Guid defaultUnitId, Guid? categoryId, Guid? defaultLocationId, CancellationToken ct = default)
    {
        CreateCalls++;
        LastName = name;
        LastUnitId = defaultUnitId;
        LastLocationId = defaultLocationId ?? Guid.Empty;
        LastCategoryId = categoryId;

        if (throwMessage is not null)
            throw new InvalidOperationException(throwMessage);

        return Task.FromResult(returnProductId ?? DefaultProductId);
    }

    public Task<Guid> CreateTrackedVariantAsync(
        Guid parentGroupId, string variantName,
        Guid? unitOverride, Guid? categoryOverride, Guid? locationOverride,
        CancellationToken ct = default)
    {
        CreateCalls++;
        LastName = variantName;
        if (locationOverride.HasValue) LastLocationId = locationOverride.Value;

        if (throwMessage is not null)
            throw new InvalidOperationException(throwMessage);

        return Task.FromResult(returnProductId ?? DefaultProductId);
    }

    public Task<Guid> CreateTrackedGroupedProductAsync(
        string groupName, string variantName,
        Guid defaultUnitId, Guid? categoryId, Guid? defaultLocationId,
        CancellationToken ct = default)
    {
        CreateCalls++;
        LastName = variantName;
        LastUnitId = defaultUnitId;
        if (defaultLocationId.HasValue) LastLocationId = defaultLocationId.Value;

        if (throwMessage is not null)
            throw new InvalidOperationException(throwMessage);

        return Task.FromResult(returnProductId ?? DefaultProductId);
    }

    public Task SetDefaultLocationAsync(Guid productId, Guid locationId, CancellationToken ct = default) =>
        Task.CompletedTask;

    // ── AddConversion capture (plantry-3mwx) ──────────────────────────────────
    public int ConversionCalls { get; private set; }
    public Guid LastConversionProductId { get; private set; }
    public Guid LastConversionFromUnitId { get; private set; }
    public Guid LastConversionToUnitId { get; private set; }
    public decimal LastConversionFactor { get; private set; }

    public Task AddConversionAsync(
        Guid productId, Guid fromUnitId, Guid toUnitId, decimal factor, CancellationToken ct = default)
    {
        ConversionCalls++;
        LastConversionProductId = productId;
        LastConversionFromUnitId = fromUnitId;
        LastConversionToUnitId = toUnitId;
        LastConversionFactor = factor;

        if (throwMessage is not null)
            throw new InvalidOperationException(throwMessage);

        return Task.CompletedTask;
    }

    // ── MarkLocationCounted capture (plantry-hp67) ────────────────────────────
    public int MarkCountedCalls { get; private set; }
    public Guid? LastMarkCountedLocationId { get; private set; }

    public Task MarkLocationCountedAsync(Guid locationId, CancellationToken ct = default)
    {
        MarkCountedCalls++;
        LastMarkCountedLocationId = locationId;

        // Opt-in-only throw (plantry-hp67): throwMessage is shared with the Create/AddConversion
        // paths above, so a test proving the Save-path stamp failure is swallowed (Walk.cshtml.cs's
        // anyCountRecorded branch) needs a way to fail *only* MarkLocationCountedAsync while the
        // preceding SaveCountsCommand/AddConversion calls still succeed normally.
        if (throwOnMarkCounted)
            throw new InvalidOperationException("Mark location counted failed (Catalog.NotFound): location not found.");

        if (throwMessage is not null)
            throw new InvalidOperationException(throwMessage);

        return Task.CompletedTask;
    }
}

public sealed class FakeTsProductRepository : IProductRepository
{
    private readonly List<Product> _items = [];
    public IReadOnlyList<Product> Items => _items;

    public Task<Product?> FindAsync(ProductId id, CancellationToken ct = default) =>
        Task.FromResult(_items.SingleOrDefault(p => p.Id == id));

    public Task<Product?> FindByNameAsync(string name, CancellationToken ct = default) =>
        Task.FromResult(_items.SingleOrDefault(p =>
            p.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase)));

    public Task<List<Product>> ListActiveAsync(CancellationToken ct = default) =>
        Task.FromResult(_items.Where(p => p.ArchivedAt is null).ToList());

    public Task<List<Product>> ListActiveWithSkusAsync(CancellationToken ct = default) =>
        Task.FromResult(_items.Where(p => p.ArchivedAt is null).ToList());

    public Task<List<Product>> ListWithConversionsAsync(
        IEnumerable<ProductId> ids, CancellationToken ct = default) =>
        Task.FromResult(_items.Where(p => ids.Contains(p.Id)).ToList());

    public Task<List<Product>> ListVariantsAsync(ProductId parentId, CancellationToken ct = default) =>
        Task.FromResult(_items.Where(p => p.ParentProductId == parentId).ToList());

    public Task AddAsync(Product product, CancellationToken ct = default)
    {
        _items.Add(product);
        return Task.CompletedTask;
    }

    public Task SaveChangesAsync(CancellationToken ct = default) => Task.CompletedTask;
}

public sealed class FakeTsUnitRepository : IUnitRepository
{
    private readonly List<CatalogUnit> _items =
    [
        CatalogUnit.Create(HouseholdId.From(TakeStockFixture.HouseholdAId), "g", "gram",
            Dimension.Mass, factorToBase: 1m, isBase: true),
    ];

    public IReadOnlyList<CatalogUnit> Items => _items;

    public Task<CatalogUnit?> FindAsync(UnitId id, CancellationToken ct = default) =>
        Task.FromResult(_items.SingleOrDefault(u => u.Id == id));

    public Task<CatalogUnit?> FindByCodeAsync(string code, CancellationToken ct = default) =>
        Task.FromResult(_items.SingleOrDefault(u => u.Code.Equals(code, StringComparison.OrdinalIgnoreCase)));

    public Task<List<CatalogUnit>> ListAsync(CancellationToken ct = default) =>
        Task.FromResult(_items.ToList());

    public Task AddAsync(CatalogUnit unit, CancellationToken ct = default)
    {
        _items.Add(unit);
        return Task.CompletedTask;
    }

    public Task SaveChangesAsync(CancellationToken ct = default) => Task.CompletedTask;
}

public sealed class FakeTsConversionProvider : IProductConversionProvider
{
    public Task<IQuantityConverter> ForProductAsync(Guid productId, CancellationToken ct = default) =>
        Task.FromResult<IQuantityConverter>(new IdentityConverter());

    public Task<IReadOnlyDictionary<Guid, IQuantityConverter>> ForProductsAsync(
        IEnumerable<Guid> productIds, CancellationToken ct = default)
    {
        IReadOnlyDictionary<Guid, IQuantityConverter> result =
            productIds.ToDictionary(id => id, _ => (IQuantityConverter)new IdentityConverter());
        return Task.FromResult(result);
    }

    private sealed class IdentityConverter : IQuantityConverter
    {
        public Plantry.SharedKernel.Result<decimal> Convert(decimal amount, Guid fromUnitId, Guid toUnitId)
            => amount;
    }
}

public sealed class FailingConversionProvider : IProductConversionProvider
{
    public Task<IQuantityConverter> ForProductAsync(Guid productId, CancellationToken ct = default) =>
        Task.FromResult<IQuantityConverter>(new FailingConverter());

    public Task<IReadOnlyDictionary<Guid, IQuantityConverter>> ForProductsAsync(
        IEnumerable<Guid> productIds, CancellationToken ct = default)
    {
        IReadOnlyDictionary<Guid, IQuantityConverter> result =
            productIds.ToDictionary(id => id, _ => (IQuantityConverter)new FailingConverter());
        return Task.FromResult(result);
    }

    private sealed class FailingConverter : IQuantityConverter
    {
        public Result<decimal> Convert(decimal amount, Guid fromUnitId, Guid toUnitId) =>
            fromUnitId == toUnitId
                ? amount
                : Error.Custom("Units.NoConversion", "No conversion path.");
    }
}
