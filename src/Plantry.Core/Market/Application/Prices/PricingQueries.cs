using Plantry.Market.Domain;

namespace Plantry.Market.Application;

/// <summary>
/// Read-model projections over the append-only <see cref="PriceObservation"/> log (ADR-010: all price
/// read models live in Pricing; no other context reads the table). "Today" is supplied by the caller
/// (from its clock) so the active-deal window is evaluated deterministically.
/// </summary>
public sealed class PricingQueries(IPriceObservationRepository repository)
{
    public Task<PriceObservation?> LatestPurchasePriceAsync(Guid productId, CancellationToken ct = default) =>
        repository.LatestForProductAsync(productId, ct);

    public Task<PriceObservation?> LatestSkuPriceAsync(Guid skuId, CancellationToken ct = default) =>
        repository.LatestForSkuAsync(skuId, ct);

    /// <summary>Cheapest active deal for a product (DM-17): the in-window <c>source='deal'</c>
    /// observation with the lowest <c>unit_price</c>, evaluated against <paramref name="today"/>.
    /// Null when no deal is active.</summary>
    public Task<PriceObservation?> CheapestActiveDealAsync(Guid productId, DateOnly today, CancellationToken ct = default) =>
        repository.CheapestActiveDealForProductAsync(productId, today, ct);

    public Task<IReadOnlyDictionary<Guid, PriceObservation>> CheapestActiveDealsAsync(
        IEnumerable<Guid> productIds, DateOnly today, CancellationToken ct) =>
        repository.CheapestActiveDealsForProductsAsync(productIds, today, ct);

    /// <summary>Effective price for a product (for deal-aware costing, P5-9b): the cheapest active deal
    /// if one exists, otherwise the latest purchase. Null when neither exists.</summary>
    public async Task<PriceObservation?> EffectivePriceAsync(Guid productId, DateOnly today, CancellationToken ct = default) =>
        await repository.CheapestActiveDealForProductAsync(productId, today, ct)
            ?? await repository.LatestForProductAsync(productId, ct);

    /// <summary>Effective price for <b>costing</b> callers only (plantry-pxjp): same precedence as
    /// <see cref="EffectivePriceAsync"/> — cheapest active deal, else latest purchase — except a deal
    /// recorded without a pack size (<see cref="PriceObservation.UnitId"/> == <see cref="Guid.Empty"/> or
    /// <see cref="PriceObservation.UnitPrice"/> null, DM-17's "confirmed without a pack size" soft-fail) is
    /// never returned: it has no usable unit for <see cref="Recipes.Domain.CostingService"/>'s unit
    /// conversion, so surfacing it here shadows a perfectly costable purchase observation and reads as
    /// "unpriced" instead. Falls back to the latest purchase in that case — never to a default unit
    /// (a default would mis-price, e.g. salmon fillets priced by weight vs salmon portions priced per-ea).
    /// Display/sales-callout surfaces (product detail, shopping list) must keep calling
    /// <see cref="EffectivePriceAsync"/>/<see cref="CheapestActiveDealAsync"/> — a unitless deal is still a
    /// real, worth-surfacing deal there; only costing needs a usable unit to convert against.</summary>
    public async Task<PriceObservation?> EffectiveCostablePriceAsync(Guid productId, DateOnly today, CancellationToken ct = default)
    {
        var deal = await repository.CheapestActiveDealForProductAsync(productId, today, ct);
        if (deal is not null && IsCostable(deal))
            return deal;

        return await repository.LatestForProductAsync(productId, ct);
    }

    /// <summary>A deal is usable for costing only when it carries both a real unit and a derived unit
    /// price (DM-17: a pack-sizeless deal confirmation writes <c>unitId = Guid.Empty</c> and a null
    /// <c>unit_price</c> soft-fail, by design — those rows have no conversion basis).</summary>
    private static bool IsCostable(PriceObservation observation) =>
        observation.UnitId != Guid.Empty && observation.UnitPrice.HasValue;

    /// <summary>Full unit-normalized price history for a product (plantry-fuej price sparkline + median):
    /// live (<c>superseded_by_id IS NULL</c>, ADR-023 A7) Purchase/Manual observations — a deal price never
    /// contaminates "what you pay" history, same source filter as <see cref="LatestPurchasePriceAsync"/> —
    /// filtered to those with a usable <see cref="PriceObservation.UnitPrice"/> (a soft-failed normalization
    /// can't be plotted or averaged), ordered oldest-first.</summary>
    public async Task<IReadOnlyList<PriceHistoryPoint>> PriceHistoryAsync(Guid productId, CancellationToken ct = default)
    {
        var observations = await repository.HistoryForProductAsync(productId, ct);
        return observations
            .Where(o => o.UnitPrice.HasValue)
            .OrderBy(o => o.ObservedAt)
            .Select(o => new PriceHistoryPoint(DateOnly.FromDateTime(o.ObservedAt.UtcDateTime), o.UnitPrice!.Value))
            .ToList();
    }

    /// <summary>Batch counterpart to <see cref="LatestPurchasePriceAsync"/> (plantry-gtgl, Deals-review
    /// purchase context — "last bought" date): the latest purchase/manual observation for each of the given
    /// product ids, in one round trip. Products with no purchase history are absent from the result.</summary>
    public Task<IReadOnlyDictionary<Guid, PriceObservation>> LatestPurchasePricesAsync(
        IEnumerable<Guid> productIds, CancellationToken ct = default) =>
        repository.LatestForProductsAsync(productIds, ct);

    /// <summary>Batch counterpart to <see cref="PriceHistoryAsync"/> (plantry-gtgl, Deals-review "you pay $X
    /// avg" — needs every pending deal's suggested product's history in one queue render, not one query per
    /// card). Same unit-normalization filter as the single-product read.</summary>
    public async Task<IReadOnlyDictionary<Guid, IReadOnlyList<PriceHistoryPoint>>> PriceHistoryForProductsAsync(
        IEnumerable<Guid> productIds, CancellationToken ct = default)
    {
        var histories = await repository.HistoryForProductsAsync(productIds, ct);
        var result = new Dictionary<Guid, IReadOnlyList<PriceHistoryPoint>>();
        foreach (var (productId, observations) in histories)
        {
            var points = observations
                .Where(o => o.UnitPrice.HasValue)
                .OrderBy(o => o.ObservedAt)
                .Select(o => new PriceHistoryPoint(DateOnly.FromDateTime(o.ObservedAt.UtcDateTime), o.UnitPrice!.Value))
                .ToList();
            if (points.Count > 0)
                result[productId] = points;
        }
        return result;
    }

    /// <summary>Raw (un-normalized) batch counterpart to <see cref="PriceHistoryForProductsAsync"/>
    /// (plantry-oh27.5, <see cref="PriceHistoryRollup"/>): the same Purchase/Manual, live
    /// (<c>superseded_by_id IS NULL</c>) observation history, but as the raw <see cref="PriceObservation"/>
    /// rows rather than pre-mapped <see cref="PriceHistoryPoint"/>s. The rollup needs each observation's
    /// own <see cref="PriceObservation.UnitId"/>/<see cref="PriceObservation.Quantity"/> to convert it into
    /// the parent's reference unit before it can be plotted — <see cref="PriceHistoryForProductsAsync"/>
    /// already normalizes that away. Products with no history are absent from the result.</summary>
    public Task<IReadOnlyDictionary<Guid, IReadOnlyList<PriceObservation>>> RawHistoryForProductsAsync(
        IEnumerable<Guid> productIds, CancellationToken ct = default) =>
        repository.HistoryForProductsAsync(productIds, ct);

    /// <summary>Batch existence check for Tidy Up's D5 detector (tidy-up.md §3): of the given products,
    /// which have any live price observation at all, in one round trip.</summary>
    public Task<IReadOnlySet<Guid>> ProductIdsWithAnyPriceAsync(IEnumerable<Guid> productIds, CancellationToken ct = default) =>
        repository.ProductIdsWithAnyObservationAsync(productIds, ct);

    /// <summary>Batch counterpart to <see cref="EffectiveCostablePriceAsync"/> (plantry-hbol; also the
    /// shopping basket estimate's read model, plantry-e016): resolves the effective, costable (deal-aware)
    /// price for every given product in two round trips total (one for active deals, one for latest
    /// purchases) instead of two-per-product. Same precedence and the same unitless-deal exclusion as the
    /// single-product method — a deal missing a usable unit/unit-price falls through to that product's
    /// latest purchase. Products with neither a costable deal nor a purchase are simply absent from the
    /// result.</summary>
    public async Task<IReadOnlyDictionary<Guid, PriceObservation>> EffectiveCostablePricesAsync(
        IEnumerable<Guid> productIds, DateOnly today, CancellationToken ct = default)
    {
        var idList = productIds.Distinct().ToList();
        if (idList.Count == 0)
            return new Dictionary<Guid, PriceObservation>();

        var deals = await repository.CheapestActiveDealsForProductsAsync(idList, today, ct);
        var costableDealProductIds = deals
            .Where(kv => IsCostable(kv.Value))
            .Select(kv => kv.Key)
            .ToHashSet();

        var needPurchase = idList.Where(id => !costableDealProductIds.Contains(id)).ToList();
        var purchases = needPurchase.Count == 0
            ? new Dictionary<Guid, PriceObservation>()
            : await repository.LatestForProductsAsync(needPurchase, ct);

        var result = new Dictionary<Guid, PriceObservation>();
        foreach (var productId in idList)
        {
            if (costableDealProductIds.Contains(productId))
                result[productId] = deals[productId];
            else if (purchases.TryGetValue(productId, out var purchase))
                result[productId] = purchase;
        }
        return result;
    }
}
