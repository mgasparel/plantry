using Plantry.SharedKernel;

namespace Plantry.Market.Domain;

public interface IPriceObservationRepository : ICommitNotifications
{
    Task AddAsync(PriceObservation observation, CancellationToken ct = default);
    Task SaveChangesAsync(CancellationToken ct = default);

    /// <summary>Single observation by id — used to look up the live row being amended (ADR-023 A7). Returns
    /// the row regardless of its <c>superseded_by_id</c> state (unlike every other read below) so that a
    /// caller mistakenly passing an already-superseded id still gets a row back, and
    /// <see cref="PriceObservation.Supersede"/> can throw its own guard rather than the lookup silently
    /// returning null.</summary>
    Task<PriceObservation?> FindAsync(PriceObservationId id, CancellationToken ct = default);

    /// <summary>Purchase observations awaiting store resolution (DM-16 backfill): <c>source = Purchase</c>,
    /// <c>store_id IS NULL</c>, and a non-blank <c>merchant_text</c>. Household-scoped by the EF query
    /// filter + RLS; entities are tracked so <see cref="PriceObservation.ResolveStore"/> mutations persist
    /// on the next <see cref="SaveChangesAsync"/>. Blank-merchant rows are excluded — they have no name to
    /// resolve a store from. Deliberately stays <c>Purchase</c>-only — <see cref="PriceSource.Manual"/> rows
    /// have no merchant to resolve a store from and are never eligible for this sweep (plantry-3fqm).
    /// Also filters <c>superseded_by_id IS NULL</c> (ADR-023 A7) — an amended-away row is dead history, not
    /// a candidate for store resolution.</summary>
    Task<IReadOnlyList<PriceObservation>> ListPurchasesAwaitingStoreAsync(CancellationToken ct = default);

    /// <summary>Latest <c>purchase</c> or <c>manual</c> observation for a product (source-filtered —
    /// a deal row never contaminates purchase costing). A household-entered <see cref="PriceSource.Manual"/>
    /// estimate is treated the same as a purchase here (plantry-3fqm) — either is superseded the moment a
    /// newer observation of either kind lands, since both compete purely on <c>observed_at</c>. Also filters
    /// <c>superseded_by_id IS NULL</c> (ADR-023 A7) — a row replaced by a purchase-entry amendment is never
    /// "latest", regardless of its <c>observed_at</c>.</summary>
    Task<PriceObservation?> LatestForProductAsync(Guid productId, CancellationToken ct = default);

    /// <summary>Latest <c>purchase</c> or <c>manual</c> observation for a SKU (source-filtered). Also filters
    /// <c>superseded_by_id IS NULL</c> (ADR-023 A7).</summary>
    Task<PriceObservation?> LatestForSkuAsync(Guid skuId, CancellationToken ct = default);

    /// <summary>Cheapest active deal for a product: <c>source='deal'</c> whose validity window
    /// contains <paramref name="today"/>, lowest <c>unit_price</c> (DM-17 read model). Null when no
    /// deal is active. Also filters <c>superseded_by_id IS NULL</c> (ADR-023 A7) — a superseded deal
    /// observation never competes for cheapest-active.</summary>
    Task<PriceObservation?> CheapestActiveDealForProductAsync(Guid productId, DateOnly today, CancellationToken ct = default);

    /// <summary>Deal-hit match candidate for a purchase (plantry-j9q4): the cheapest <c>source='deal'</c>
    /// observation for <paramref name="productId"/> at <paramref name="storeId"/> whose validity window
    /// covers <paramref name="observedDate"/>. Store-scoped — unlike <see cref="CheapestActiveDealForProductAsync"/>,
    /// which is deliberately store-agnostic for the "is anything on sale" read model, a purchase can only
    /// have hit a deal actually offered at the store it was bought from. Only a <b>Confirmed</b> deal ever
    /// projects a <c>source='deal'</c> row (<c>ConfirmDeal.RecordDealObservationAsync</c>) — a Pending or
    /// Rejected deal has no row here and can never match, by construction. Also filters
    /// <c>superseded_by_id IS NULL</c> (ADR-023 A7). Returns the cheapest deal whose unit price
    /// <b>qualifies</b> the purchase (<c>unit_price * (1 + tolerance) &gt;= purchaseUnitPrice</c>) — the
    /// qualification lives in the query, not the caller, so that when several confirmed deals are active
    /// at the same store/window (routine: one flyer line per pack size resolved to the same catalog
    /// product) a purchase made at a dearer-but-qualifying deal's price still matches instead of being
    /// compared against the cheapest deal it never claimed. Null when no qualifying deal is active at
    /// that store for that product/date.</summary>
    Task<PriceObservation?> ActiveDealForPurchaseAsync(Guid productId, Guid storeId, DateOnly observedDate, decimal purchaseUnitPrice, decimal tolerance, CancellationToken ct = default);

    /// <summary>Full purchase/manual observation history for a product (plantry-fuej price sparkline +
    /// median), ordered oldest-first. Same source filter as <see cref="LatestForProductAsync"/> — a deal
    /// price never contaminates "what you pay" history — and the same superseded filter as every other
    /// read here (ADR-023 A7). The caller (<c>PricingQueries.PriceHistoryAsync</c>) further filters to
    /// observations with a usable <see cref="PriceObservation.UnitPrice"/> before plotting/averaging.</summary>
    Task<IReadOnlyList<PriceObservation>> HistoryForProductAsync(Guid productId, CancellationToken ct = default);

    /// <summary>Batch counterpart to <see cref="HistoryForProductAsync"/> (plantry-gtgl, Deals-review
    /// purchase context): the full purchase/manual observation history for each of the given product ids, in
    /// one round trip instead of one query per product — the queue's per-card avg price needs every pending
    /// deal's suggested product's history, not just one. Same source/supersession filtering as the
    /// single-product read. Products with no history are simply absent from the result.</summary>
    async Task<IReadOnlyDictionary<Guid, IReadOnlyList<PriceObservation>>> HistoryForProductsAsync(
        IEnumerable<Guid> productIds, CancellationToken ct = default)
    {
        var result = new Dictionary<Guid, IReadOnlyList<PriceObservation>>();
        foreach (var productId in productIds.Distinct())
        {
            var history = await HistoryForProductAsync(productId, ct);
            if (history.Count > 0)
                result[productId] = history;
        }
        return result;
    }

    /// <summary>Batch existence check (Tidy Up D5, tidy-up.md §3): of the given product ids, which have at
    /// least one live (<c>superseded_by_id IS NULL</c>) price observation of any <see cref="PriceSource"/>.
    /// Lets D5 find products with zero price data in one round trip instead of a per-product query — the
    /// same batching convention D1/D2 established (plantry-4t0g). Superseded-filtered like every other read
    /// here (ADR-023 A7): a fully-amended-away observation doesn't count as "has price data."</summary>
    Task<IReadOnlySet<Guid>> ProductIdsWithAnyObservationAsync(IEnumerable<Guid> productIds, CancellationToken ct = default);

    /// <summary>Batch counterpart to <see cref="LatestForProductAsync"/> (plantry-hbol): the latest
    /// <c>purchase</c>/<c>manual</c> observation for each of the given product ids, in one round trip
    /// instead of one query per product. Products with no matching observation are simply absent from
    /// the result. Same source/supersession filtering as the single-product read.</summary>
    async Task<IReadOnlyDictionary<Guid, PriceObservation>> LatestForProductsAsync(
        IEnumerable<Guid> productIds, CancellationToken ct = default)
    {
        var result = new Dictionary<Guid, PriceObservation>();
        foreach (var productId in productIds.Distinct())
        {
            var observation = await LatestForProductAsync(productId, ct);
            if (observation is not null)
                result[productId] = observation;
        }
        return result;
    }

    /// <summary>Batch counterpart to <see cref="CheapestActiveDealForProductAsync"/> (plantry-hbol): the
    /// cheapest active deal for each of the given product ids, in one round trip instead of one query per
    /// product. Products with no active deal are simply absent from the result.</summary>
    async Task<IReadOnlyDictionary<Guid, PriceObservation>> CheapestActiveDealsForProductsAsync(
        IEnumerable<Guid> productIds, DateOnly today, CancellationToken ct = default)
    {
        var result = new Dictionary<Guid, PriceObservation>();
        foreach (var productId in productIds.Distinct())
        {
            var observation = await CheapestActiveDealForProductAsync(productId, today, ct);
            if (observation is not null)
                result[productId] = observation;
        }
        return result;
    }

    /// <summary>Every still-live (<c>superseded_by_id IS NULL</c>, ADR-023 A7) observation of
    /// <paramref name="source"/> whose <see cref="PriceObservation.SourceRef"/> equals <paramref name="sourceRef"/>
    /// (plantry-oh27.6): a parent-resolved deal's fan-out writes one <c>source='deal'</c> observation per live
    /// variant, all sharing the deal's id as <c>SourceRef</c> — this is how <c>ConfirmDeal</c> discovers which
    /// variants already have a row (resumability: skip on re-drive) and which live rows to supersede on a
    /// Correct. Tracked entities (like <see cref="ListPurchasesAwaitingStoreAsync"/>) so a caller's
    /// <see cref="PriceObservation.Supersede"/> mutation persists on the next <see cref="SaveChangesAsync"/>.
    /// No ordering guarantee; the caller groups by <see cref="PriceObservation.ProductId"/>.</summary>
    Task<IReadOnlyList<PriceObservation>> ListLiveBySourceRefAsync(
        PriceSource source, Guid sourceRef, CancellationToken ct = default);

    /// <summary>Batch counterpart to <see cref="ActiveDealForPurchaseAsync"/> (plantry-bb7p): of the given
    /// products (each paired with its purchase unit price), which have at least one active Confirmed deal at
    /// <paramref name="storeId"/> covering <paramref name="observedDate"/> that qualifies that unit price
    /// (<c>unit_price * (1 + tolerance) &gt;= purchase unit price</c>) — in one round trip instead of one
    /// query per product. Same qualification predicate and filtering as the single-product read; only the
    /// round-trip count differs. Products with no qualifying deal are simply absent from the result.</summary>
    async Task<IReadOnlySet<Guid>> ProductIdsWithQualifyingDealAsync(
        IReadOnlyDictionary<Guid, decimal> unitPriceByProductId, Guid storeId, DateOnly observedDate,
        decimal tolerance, CancellationToken ct = default)
    {
        var result = new HashSet<Guid>();
        foreach (var (productId, unitPrice) in unitPriceByProductId)
        {
            var deal = await ActiveDealForPurchaseAsync(productId, storeId, observedDate, unitPrice, tolerance, ct);
            if (deal is not null)
                result.Add(productId);
        }
        return result;
    }
}
