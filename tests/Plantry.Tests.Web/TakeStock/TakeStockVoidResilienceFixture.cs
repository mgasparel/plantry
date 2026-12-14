using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Plantry.Recipes.Domain;
using Plantry.Tests.Web.Infrastructure;

namespace Plantry.Tests.Web.TakeStock;

public sealed class TakeStockVoidFailureFactory : WebApplicationFactory<Program>
{
    private readonly Guid _poisonProductId;

    public PoisonCookEventRepository PoisonRepo { get; }

    public TakeStockVoidFailureFactory(Guid poisonProductId)
    {
        _poisonProductId = poisonProductId;
        PoisonRepo = new PoisonCookEventRepository(poisonProductId);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureTestServices(services =>
        {
            TakeStockFragmentFactory.RegisterFakes(services);

            // Replace the EF-backed cook-event repository with the poison fake so the real
            // VoidDeferredUnitGapLines runs against it and throws for the poison product.
            services.RemoveAll<ICookEventRepository>();
            services.AddSingleton<ICookEventRepository>(PoisonRepo);
        });
    }

    public HttpClient CreateAuthClient(Guid householdId)
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.HouseholdHeader, householdId.ToString());
        return client;
    }
}

public sealed class PoisonCookEventRepository(Guid poisonProductId) : ICookEventRepository
{
    private readonly ConcurrentQueue<Guid> _attempted = new();

    /// <summary>Every product id whose void was attempted, in order.</summary>
    public IReadOnlyList<Guid> AttemptedProductIds => _attempted.ToArray();

    public Task<IReadOnlyList<CookEvent>> ListWithDeferredUnitGapLinesForProductsAsync(
        IReadOnlyCollection<Guid> productIds, CancellationToken ct = default)
    {
        foreach (var id in productIds)
        {
            _attempted.Enqueue(id);
            if (id == poisonProductId)
                throw new InvalidOperationException(
                    "Simulated per-product void failure (e.g. DbUpdateConcurrencyException).");
        }

        return Task.FromResult<IReadOnlyList<CookEvent>>([]);
    }

    public Task AddAsync(CookEvent cookEvent, CancellationToken ct = default) => Task.CompletedTask;

    public Task<IReadOnlyList<CookEvent>> ListByRecipeAsync(RecipeId recipeId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<CookEvent>>([]);

    public Task<IReadOnlyList<CookEvent>> ListWithPendingLinesAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<CookEvent>>([]);

    public Task<IReadOnlyDictionary<Guid, RecipeId>> GetRecipeIdsByCookEventIdsAsync(
        IReadOnlyCollection<Guid> cookEventIds, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyDictionary<Guid, RecipeId>>(new Dictionary<Guid, RecipeId>());

    public Task<IReadOnlyDictionary<Guid, DateTimeOffset>> GetLatestCookedAtByPlannedDishIdsAsync(
        IReadOnlyCollection<Guid> plannedDishIds, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyDictionary<Guid, DateTimeOffset>>(new Dictionary<Guid, DateTimeOffset>());

    public Task SaveChangesAsync(CancellationToken ct = default) => Task.CompletedTask;
}
