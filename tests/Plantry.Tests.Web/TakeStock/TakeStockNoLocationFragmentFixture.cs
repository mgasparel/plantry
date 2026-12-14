using Plantry.Tests.Web.Infrastructure;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Plantry.Pantry.Application;
using Plantry.Pantry.Domain;
using Plantry.SharedKernel;
using Plantry.SharedKernel.Domain;

namespace Plantry.Tests.Web.TakeStock;

public sealed class TakeStockNoLocationZeroCountFactory : WebApplicationFactory<Program>
{
    /// <summary>Empty stock repo — no pre-seeded lots.</summary>
    public FakeTsEmptyStockRepository StockRepository { get; } = new FakeTsEmptyStockRepository();

    /// <summary>Tracking catalog writer.</summary>
    public FakeTsNoLocationCatalogWriter CatalogWriter { get; } = new FakeTsNoLocationCatalogWriter();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureTestServices(services =>
        {
            services.AddFakeExpiringSoonHorizon();
            TakeStockFragmentFactory.RegisterFakes(services, hasNoLocationProducts: true);

            services.RemoveAll<IProductStockRepository>();
            services.AddSingleton<IProductStockRepository>(StockRepository);

            services.RemoveAll<ITakeStockCatalogWriter>();
            services.AddSingleton<ITakeStockCatalogWriter>(CatalogWriter);
        });
    }

    public HttpClient CreateAuthClient(Guid householdId)
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Add(
            Infrastructure.TestAuthHandler.HouseholdHeader, householdId.ToString());
        return client;
    }
}

public sealed class FakeTsNoLocationCatalogWriter : ITakeStockCatalogWriter
{
    public int    SetLocationCalls   { get; private set; }
    public Guid   LastSetProductId   { get; private set; }
    public Guid   LastSetLocationId  { get; private set; }

    public Task<Guid> CreateTrackedProductAsync(
        string name, Guid defaultUnitId, Guid? categoryId, Guid? defaultLocationId, CancellationToken ct = default) =>
        Task.FromResult(Guid.NewGuid());

    public Task<Guid> CreateTrackedVariantAsync(
        Guid parentGroupId, string variantName,
        Guid? unitOverride, Guid? categoryOverride, Guid? locationOverride,
        CancellationToken ct = default) =>
        Task.FromResult(Guid.NewGuid());

    public Task<Guid> CreateTrackedGroupedProductAsync(
        string groupName, string variantName,
        Guid defaultUnitId, Guid? categoryId, Guid? defaultLocationId,
        CancellationToken ct = default) =>
        Task.FromResult(Guid.NewGuid());

    public Task SetDefaultLocationAsync(Guid productId, Guid locationId, CancellationToken ct = default)
    {
        SetLocationCalls++;
        LastSetProductId  = productId;
        LastSetLocationId = locationId;
        return Task.CompletedTask;
    }

    public Task AddConversionAsync(
        Guid productId, Guid fromUnitId, Guid toUnitId, decimal factor, CancellationToken ct = default) =>
        Task.CompletedTask;

    public Task MarkLocationCountedAsync(Guid locationId, CancellationToken ct = default) =>
        Task.CompletedTask;
}

public sealed class FakeTsEmptyStockRepository : IProductStockRepository
{
    private readonly List<ProductStock> _stocks = [];

    public IReadOnlyList<ProductStock> Items => _stocks;

    public Task<ProductStock?> FindAsync(HouseholdId householdId, Guid productId, CancellationToken ct = default) =>
        Task.FromResult<ProductStock?>(_stocks.SingleOrDefault(s => s.HouseholdId == householdId && s.ProductId == productId));

    public Task<ProductStock?> FindForUpdateAsync(HouseholdId householdId, Guid productId, CancellationToken ct = default) =>
        FindAsync(householdId, productId, ct);

    public Task<ProductStock?> FindWithHistoryAsync(HouseholdId householdId, Guid productId, CancellationToken ct = default) =>
        FindAsync(householdId, productId, ct);

    public Task<List<ProductStock>> ListForHouseholdAsync(HouseholdId householdId, CancellationToken ct = default) =>
        Task.FromResult(_stocks.Where(s => s.HouseholdId == householdId).ToList());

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
        Func<CancellationToken, Task<T>> work, CancellationToken ct = default)
    {
        return await work(ct);
    }
}
