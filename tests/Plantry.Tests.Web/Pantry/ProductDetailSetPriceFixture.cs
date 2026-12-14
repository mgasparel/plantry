using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Plantry.Pantry.Domain;
using Plantry.Identity.Application;
using Plantry.Pantry.Application;
using Plantry.Market.Application;
using Plantry.Market.Domain;
using Plantry.SharedKernel;
using Plantry.SharedKernel.Domain;
using Plantry.Tests.Web.Infrastructure;
using CatalogUnit = Plantry.Pantry.Domain.Unit;

namespace Plantry.Tests.Web.Pantry;

internal sealed class FakePriceObservationRepository : IPriceObservationRepository
{
    internal List<PriceObservation> Items { get; } = [];
    internal int SaveChangesCalls { get; private set; }

    public Task AddAsync(PriceObservation observation, CancellationToken ct = default)
    {
        Items.Add(observation);
        return Task.CompletedTask;
    }

    public Task SaveChangesAsync(CancellationToken ct = default)
    {
        SaveChangesCalls++;
        return Task.CompletedTask;
    }

    public Task<PriceObservation?> FindAsync(PriceObservationId id, CancellationToken ct = default) =>
        Task.FromResult(Items.FirstOrDefault(p => p.Id == id));

    public Task<IReadOnlyList<PriceObservation>> ListPurchasesAwaitingStoreAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<PriceObservation>>(Items
            .Where(p => p.Source == PriceSource.Purchase && p.StoreId is null && !string.IsNullOrWhiteSpace(p.MerchantText))
            .OrderBy(p => p.ObservedAt)
            .ToList());

    public Task<PriceObservation?> LatestForProductAsync(Guid productId, CancellationToken ct = default) =>
        Task.FromResult(Items
            .Where(p => p.ProductId == productId && (p.Source == PriceSource.Purchase || p.Source == PriceSource.Manual))
            .MaxBy(p => p.ObservedAt));

    public Task<IReadOnlyList<PriceObservation>> HistoryForProductAsync(Guid productId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<PriceObservation>>(Items
            .Where(p => p.ProductId == productId
                && (p.Source == PriceSource.Purchase || p.Source == PriceSource.Manual)
                && p.SupersededById is null)
            .OrderBy(p => p.ObservedAt)
            .ToList());

    public Task<IReadOnlyList<PriceObservation>> ListLiveBySourceRefAsync(
        PriceSource source, Guid sourceRef, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<PriceObservation>>(Items
            .Where(p => p.Source == source && p.SourceRef == sourceRef && p.SupersededById is null)
            .ToList());

    public Task<PriceObservation?> LatestForSkuAsync(Guid skuId, CancellationToken ct = default) =>
        Task.FromResult(Items
            .Where(p => p.SkuId == skuId && (p.Source == PriceSource.Purchase || p.Source == PriceSource.Manual))
            .MaxBy(p => p.ObservedAt));

    public Task<PriceObservation?> CheapestActiveDealForProductAsync(Guid productId, DateOnly today, CancellationToken ct = default) =>
        Task.FromResult(Items
            .Where(p => p.ProductId == productId && p.Source == PriceSource.Deal
                && p.ValidFrom <= today && p.ValidTo >= today)
            .OrderBy(p => p.UnitPrice)
            .ThenBy(p => p.Price)
            .FirstOrDefault());

    public Task<PriceObservation?> ActiveDealForPurchaseAsync(Guid productId, Guid storeId, DateOnly observedDate, decimal purchaseUnitPrice, decimal tolerance, CancellationToken ct = default) =>
        Task.FromResult(Items
            .Where(p => p.ProductId == productId && p.Source == PriceSource.Deal
                && p.StoreId == storeId
                && p.ValidFrom <= observedDate && p.ValidTo >= observedDate
                && p.SupersededById is null
                // Qualification predicate mirrors the production Postgres query: cheapest QUALIFYING deal.
                && p.UnitPrice.HasValue && p.UnitPrice * (1m + tolerance) >= purchaseUnitPrice)
            // Nulls-last tiebreak, matching Postgres `ORDER BY unit_price ASC` (LINQ-to-Objects would
            // otherwise sort a pack-size-less deal's null unit price first).
            .OrderBy(p => p.UnitPrice.HasValue ? 0 : 1)
            .ThenBy(p => p.UnitPrice)
            .ThenBy(p => p.Price)
            .FirstOrDefault());

    public Task<IReadOnlySet<Guid>> ProductIdsWithAnyObservationAsync(IEnumerable<Guid> productIds, CancellationToken ct = default)
    {
        var idSet = productIds.ToHashSet();
        var found = Items
            .Where(p => idSet.Contains(p.ProductId) && p.SupersededById is null)
            .Select(p => p.ProductId)
            .ToHashSet();
        return Task.FromResult<IReadOnlySet<Guid>>(found);
    }
}

internal sealed class FakeUnitPriceCalculator(decimal? returnValue) : IUnitPriceCalculator
{
    public decimal? ReturnValue { get; set; } = returnValue;

    public Task<decimal?> TryNormalizeAsync(decimal price, decimal quantity, Guid unitId, CancellationToken ct = default) =>
        Task.FromResult(ReturnValue);
}
