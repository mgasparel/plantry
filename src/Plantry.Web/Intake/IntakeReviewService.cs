using Plantry.Identity.Services;
using System.Globalization;
using Plantry.Intake.Application;
using Plantry.Intake.Domain;
using Plantry.Market.Application;
using Plantry.Market.Domain;
using Plantry.SharedKernel;
using Plantry.SharedKernel.Domain;
using Plantry.SharedKernel.Tenancy;

namespace Plantry.Web.Intake;

public sealed class IntakeLineEdit
{
    public Guid? ReviewToken { get; set; }
    public Guid LineId { get; set; }
    public bool? ApproveStoreItem { get; set; }
    public bool CreateNew { get; set; }
    public Guid? ProductId { get; set; }
    public Guid? SkuId { get; set; }
    public string? NewProductName { get; set; }
    public Guid? NewProductCategoryId { get; set; }
    public Guid? NewProductDefaultUnitId { get; set; }
    public Guid? NewProductDefaultLocationId { get; set; }
    public Guid? StagedProductId { get; set; }
    public decimal? Quantity { get; set; }
    public bool QuantityEntered { get; set; }
    public CaseFormat? Format { get; set; }
    public PurchaseBreakdown? Breakdown { get; set; }
    public string? BasisToken { get; set; }
    public Guid? UnitId { get; set; }
    public Guid? LocationId { get; set; }
    public DateOnly? ExpiryDate { get; set; }
    public decimal? Price { get; set; }
}

public sealed class IntakeBulkEdit
{
    public Guid? ReviewToken { get; set; }
    public List<Guid> LineIds { get; set; } = [];
}

public sealed class IntakeHeaderEdit
{
    public Guid? ReviewToken { get; set; }
    public string? MerchantText { get; set; }
    public Guid? SelectedStoreId { get; set; }
    public string? PurchaseDate { get; set; }
    public string? PurchaseTime { get; set; }
}

public sealed record ReviewPriceStat(Guid LineId, decimal? PriceDeltaPercent, bool DealHit);
public sealed record SavedIntakeLine(Guid LineId, string Status, bool IsNewProduct, string? NewProductName,
    Guid? ProductId, string? ProductName, Guid? StagedProductId, ReviewStagedProductView? StagedProduct,
    decimal? Price, decimal? PriceDeltaPercent, bool DealHit);
public sealed record BulkConfirmation(IReadOnlyList<Guid> ConfirmedLineIds, IReadOnlyList<ReviewPriceStat> Lines, string Status);
public sealed record SavedIntakeHeader(string? MerchantText, Guid? SelectedStoreId, string? PurchaseDate,
    string? PurchaseTime, string? PurchaseDateRaw, string? PurchaseTimeRaw, IReadOnlyList<ReviewPriceStat> Lines);

/// <summary>Request-scoped review operations for the versioned API.</summary>
public sealed class IntakeReviewService(
    IImportSessionRepository sessions,
    IReviewReferenceDataProvider referenceData,
    ICreateProductPort createProduct,
    IAddStockPort addStock,
    IRecordPricePort recordPrice,
    IEnsurePurchaseStorePort ensureStore,
    IPriceObservationRepository priceRepository,
    IUnitPriceCalculator priceCalculator,
    IClock clock,
    ITenantContext tenant,
    DisplayCurrencyAccessor displayCurrency,
    ICommandTransaction transaction,
    ILogger<GetSessionForReviewQuery> reviewLogger,
    ILogger<CommitSessionCommand> commitLogger,
    ILogger<DiscardSessionCommand> discardLogger,
    ILogger<DismissLineCommand> dismissLogger,
    ILogger<ResolveLineCommand> resolveLogger,
    ILogger<ConfirmLineAsNewCommand> confirmAsNewLogger,
    ILogger<RestoreLineCommand> restoreLogger,
    ILogger<ReopenLineCommand> reopenLogger,
    ILogger<ConfirmLinesCommand> confirmLinesLogger,
    ILogger<CorrectSessionHeaderCommand> correctHeaderLogger)
{
    private static readonly IntakeReviewHydrationBuilder HydrationBuilder = new();
    private SessionReviewView Session { get; set; } = null!;
    public ImportStatus? Status => Session?.Status;

    private async Task<Result> LoadAsync(Guid id, CancellationToken ct)
    {
        var result = await new GetSessionForReviewQuery(
            ImportSessionId.From(id), sessions, referenceData, tenant, reviewLogger).ExecuteAsync(ct);
        if (result.IsFailure)
            return result.Error;

        Session = result.Value;
        return Result.Success();
    }

    public async Task<Result<CountPreview>> PreviewCountAsync(Guid id, Guid lineId, Guid productId, CancellationToken ct, int? unitsPerCase = null, Guid? reviewToken = null, bool clearFormat = false)
    {
        Result<CountPreview> Reject(Error error)
        {
            resolveLogger.LogWarning("Count preview rejected session {SessionId} line {LineId}. Error: {ErrorCode}.",
                id, lineId, error.Code);
            return error;
        }

        var loaded = await LoadAsync(id, ct);
        if (loaded.IsFailure)
            return Reject(loaded.Error);
        if (Session.Status != ImportStatus.Ready)
            return Reject(Error.Custom("Intake.SessionNotReady", "This session is no longer awaiting review."));
        if (reviewToken is null || Session.ReviewToken != reviewToken)
            return Reject(ImportSession.StaleReview);
        var line = Session.Lines.SingleOrDefault(l => l.LineId == lineId);
        var product = Session.ReferenceData.Products.SingleOrDefault(p => p.Id == productId);
        if (line is null || product is null || line.Status is not (LineStatus.Pending or LineStatus.Confirmed))
            return Reject(Error.NotFound);
        var household = HouseholdId.From(tenant.HouseholdId!.Value);
        if (line.ObservedCases is { } cases && line.ReceiptWeight is null)
        {
            if (unitsPerCase is <= 0)
                return Reject(Error.Custom("Intake.InvalidFormat", "Enter a positive number of units per case."));
            var pack = line.Match?.Pack?.ProductId == productId
                ? line.Match.Pack
                : await ReceiptReview.PreviewPackAsync(sessions, household, productId, ct, ImportSessionId.From(id), resolveLogger);
            if (clearFormat && pack is not null)
                pack = pack with { Cleared = true };
            var size = clearFormat ? null : unitsPerCase ??
                (pack?.CanUse(line.PrintedPerCase) == true ? pack.UnitsPerCase : null);
            return new CountPreview(size is null ? null : (decimal)cases * size, pack?.UnitId ?? product.DefaultUnitId, null,
                Pack: IntakeReviewHydrationBuilder.PackFor(line, pack));
        }
        if (line.ReceiptWeight is not { } mass || line.ReceiptWeightUnitLabel is not { } label)
            return Reject(Error.NotFound);

        var suggestion = line.CountSuggestion;
        if (productId != (line.ProductId ?? line.ProposedProductId))
        {
            var sale = new MeasuredSale(lineId, productId, mass, label, null);
            suggestion = await ReceiptReview.PreviewCountAsync(sessions, household, sale,
                ImportSessionId.From(id), resolveLogger, ct);
        }
        if (suggestion is not null)
            return new CountPreview(suggestion.Count, suggestion.UnitId,
                IntakeReviewHydrationBuilder.EstimateFor(line, suggestion), suggestion.BasisToken(lineId));
        var units = new ReviewReferenceLookup(Session.ReferenceData);
        return units.TryResolveWeightUnit(label, out var unitId)
            ? new CountPreview(mass, unitId, null)
            : new CountPreview(null, product.DefaultUnitId, null);
    }

    public async Task<Result<SessionHydration>> GetAsync(Guid id, CancellationToken ct)
    {
        var loaded = await LoadAsync(id, ct);
        if (loaded.IsFailure)
            return loaded.Error;
        if (Session.Status != ImportStatus.Ready)
            return Error.Custom("Intake.SessionNotReady", "This session is no longer awaiting review.");

        var today = DateOnly.FromDateTime(clock.UtcNow.UtcDateTime);
        var currencySymbol = MoneyDisplay.Symbol(await displayCurrency.GetAsync(ct));
        var (priceDeltas, dealHits) = await ComputePriceStatsAsync(Session.Lines, ct);
        var trailingAverageBasket = tenant.HouseholdId is { } householdGuid
            ? await new GetTrailingAverageBasketQuery(sessions).ExecuteAsync(HouseholdId.From(householdGuid), ct)
            : null;
        return HydrationBuilder.Build(
            Session, today, clock.UtcNow, clock.Zone, currencySymbol,
            priceDeltas, trailingAverageBasket, dealHits);
    }

    private static readonly Dictionary<Guid, decimal> EmptyUnitPrices = [];
    private static readonly HashSet<Guid> EmptyDealHitLineIds = [];

    /// <summary>
    /// Computes both intake-review trip-context stats that key off each line's own normalized unit price
    /// (plantry-bb7p): the per-line unit-price delta vs the product's last purchase ("▲ 12% vs last time")
    /// and the "you got the deal" marker (once plantry-j9q4's deal-hit stamp landed, its confirmed-deal
    /// query is reused here for the review-time preview). Both are impure by necessity — a cross-context
    /// read into Market pricing plus the unit-normalization port — so they stay here rather than in the
    /// pure <see cref="IntakeReviewHydrationBuilder"/>; the delta's pure combination logic itself lives in
    /// <see cref="IntakeLinePriceDeltas"/>.
    ///
    /// <para>Only Confirmed lines with a resolved product, positive quantity, unit and price are
    /// considered — the same fields <see cref="CommitSessionCommand"/> requires to record a purchase.
    /// Each line's own unit price is normalized exactly once and shared between the delta and deal-hit
    /// passes (a second <see cref="IUnitPriceCalculator.TryNormalizeAsync"/> loop would double the
    /// per-line unit lookups for no reason). <paramref name="lines"/> lets a caller scope the work to a
    /// single just-saved line (<see cref="SaveLineAsync"/>) instead of the whole session — resolving
    /// one row must not cost the whole receipt's worth of price/unit lookups.</para>
    /// </summary>
    private async Task<(IReadOnlyDictionary<Guid, decimal> Deltas, IReadOnlySet<Guid> DealHits)> ComputePriceStatsAsync(
        IReadOnlyList<ReviewLineView> lines, CancellationToken ct)
    {
        var confirmed = lines
            .Where(l => l.Status == LineStatus.Confirmed && l.ProductId is not null &&
                        l.Quantity is > 0m && l.UnitId is not null && l.Price is not null)
            .ToList();
        if (confirmed.Count == 0)
            return (IntakeLinePriceDeltas.Compute(lines, EmptyUnitPrices, EmptyUnitPrices), EmptyDealHitLineIds);

        var productIds = confirmed.Select(l => l.ProductId!.Value).Distinct().ToList();
        var lastObservations = await priceRepository.LatestForProductsAsync(productIds, ct);
        var lastUnitPriceByProductId = lastObservations
            .Where(kv => kv.Value.UnitPrice is > 0m)
            .ToDictionary(kv => kv.Key, kv => kv.Value.UnitPrice!.Value);

        if (confirmed.Count > 1) await priceCalculator.PrepareAsync(ct);
        var currentUnitPriceByLineId = new Dictionary<Guid, decimal>();
        var units = new ReviewReferenceLookup(Session.ReferenceData);
        foreach (var line in confirmed)
        {
            Guid? weightUnit = line.ReceiptWeightUnitLabel is { } label && units.TryResolveWeightUnit(label, out var id)
                ? id : null;
            if (LineCommitDecision.PriceBasis(line.Quantity!.Value, line.UnitId!.Value,
                line.ReceiptWeight, weightUnit) is not { } basis)
                continue;
            var normalized = await priceCalculator.TryNormalizeAsync(
                line.Price!.Value, basis.Quantity, basis.UnitId, ct);
            if (normalized is { } price && price > 0m)
                currentUnitPriceByLineId[line.LineId] = price;
        }

        var deltas = IntakeLinePriceDeltas.Compute(lines, currentUnitPriceByLineId, lastUnitPriceByProductId);
        var dealHits = await ComputeDealHitsAsync(confirmed, currentUnitPriceByLineId, ct);
        return (deltas, dealHits);
    }

    /// <summary>
    /// "You got the deal" preview (plantry-bb7p, deferred half of the injection appendix — now unblocked
    /// since plantry-j9q4's confirmed-deal query landed on this epic branch): for each Confirmed line whose
    /// own unit price normalized, checks whether an active Confirmed deal at the session's store covers
    /// the (possibly corrected) purchase date at-or-below that price, using the same qualification
    /// predicate and tolerance <see cref="DealHitMatcher"/> uses at commit time (batched into one round trip
    /// via <see cref="IPriceObservationRepository.ProductIdsWithQualifyingDealAsync"/>) — so a line that
    /// previews as a hit here is guaranteed to actually stamp as one at commit. The store is the explicit
    /// CorrectHeader pick when there is one, else a read-only name match of the AI-parsed merchant text
    /// against the household's existing stores (see the store-resolution comment in the body). Returns
    /// empty when neither resolves a store, or the session has no purchase date yet — an unknown-merchant
    /// or undated session can't know which store's deals apply.
    /// </summary>
    private async Task<IReadOnlySet<Guid>> ComputeDealHitsAsync(
        IReadOnlyList<ReviewLineView> confirmedLines,
        IReadOnlyDictionary<Guid, decimal> currentUnitPriceByLineId,
        CancellationToken ct)
    {
        var storeId = Session.EffectiveStoreId;
        if (storeId is not { } resolvedStoreId || Session.PurchaseDate is not { } purchaseDate)
            return EmptyDealHitLineIds;

        // One batch read for the whole receipt (same convention as the LatestForProductsAsync call above —
        // a resolved 40-line receipt must not cost 40 sequential deal queries to paint one page). When two
        // lines resolve to the same product (two pack sizes, routine), the DEAREST line's unit price is the
        // one checked: if it qualifies, every cheaper sibling line qualifies a fortiori, and if it doesn't,
        // no line previews as a hit — keeping the guarantee that a previewed hit always stamps at commit
        // (a cheaper sibling that would have stamped merely misses the preview chip, never the stamp).
        var candidateLines = confirmedLines
            .Where(l => l.ProductId is not null && currentUnitPriceByLineId.ContainsKey(l.LineId))
            .ToList();
        if (candidateLines.Count == 0)
            return EmptyDealHitLineIds;

        var unitPriceByProductId = candidateLines
            .GroupBy(l => l.ProductId!.Value)
            .ToDictionary(g => g.Key, g => g.Max(l => currentUnitPriceByLineId[l.LineId]));

        var qualifyingProductIds = await priceRepository.ProductIdsWithQualifyingDealAsync(
            unitPriceByProductId, resolvedStoreId, purchaseDate, DealHitMatcher.DealHitTolerance, ct);

        return candidateLines
            .Where(l => qualifyingProductIds.Contains(l.ProductId!.Value))
            .Select(l => l.LineId)
            .ToHashSet();
    }

    public async Task<Result<SavedIntakeLine>> SaveLineAsync(Guid id, IntakeLineEdit edit, CancellationToken ct)
    {
        var loaded = await LoadAsync(id, ct);
        if (loaded.IsFailure)
            return loaded.Error;
        if (edit.ReviewToken is null || edit.ReviewToken != Session.ReviewToken)
        {
            resolveLogger.LogWarning("Review save rejected for session {SessionId}. Error: {ErrorCode}.",
                id, ImportSession.StaleReview.Code);
            return ImportSession.StaleReview;
        }
        if (edit.Price is < 0)
            return Error.Custom("Intake.InvalidPrice", "Price cannot be negative.");

        var lineId = ImportLineId.From(edit.LineId);

        var pending = Session.Lines.FirstOrDefault(l => l.LineId == edit.LineId);
        var clear = !edit.CreateNew && pending?.ObservedCases is not null &&
            (edit.Format is { UnitsPerCase: null } || pending.Match?.Pack?.Cleared == true
                && edit.Format is null && edit.Quantity is null);
        if (!clear && edit.Quantity is not > 0)
            return Error.Custom("validation_failed", "Enter a quantity greater than zero.");
        if (edit.UnitId is not { } unitId)
            return Error.Custom("validation_failed", "Choose a unit.");
        if (!clear && edit.LocationId is null)
            return Error.Custom("validation_failed", "Choose a location.");

        Result result;
        if (edit.CreateNew)
        {
            if (string.IsNullOrWhiteSpace(edit.NewProductName) || edit.NewProductDefaultUnitId is not { } defaultUnitId)
                return Error.Custom("validation_failed", "A new product needs a name and a default unit.");

            result = await new ConfirmLineAsNewCommand(
                ImportSessionId.From(id), lineId,
                edit.NewProductName!, edit.NewProductCategoryId, defaultUnitId, edit.NewProductDefaultLocationId,
                edit.Quantity!.Value, unitId, edit.LocationId!.Value,
                edit.ExpiryDate, edit.Price,
                sessions, tenant, confirmAsNewLogger,
                stagedProductId: edit.StagedProductId, quantityEntered: edit.QuantityEntered,
                format: edit.Format, reviewToken: edit.ReviewToken, breakdown: edit.Breakdown).ExecuteAsync(ct);
        }
        else
        {
            if (edit.ProductId is null)
                return Error.Custom("validation_failed", "Choose a product, or switch to creating a new one.");

            result = await new ResolveLineCommand(
                ImportSessionId.From(id), lineId,
                edit.ProductId!.Value, skuId: edit.SkuId,
                edit.Quantity, unitId, edit.LocationId,
                edit.ExpiryDate, edit.Price,
                sessions, tenant, resolveLogger, quantityEntered: edit.QuantityEntered,
                basisToken: edit.BasisToken, format: edit.Format, reviewToken: edit.ReviewToken,
                approveStoreItem: edit.ApproveStoreItem, breakdown: edit.Breakdown,
                stockingUnitId: Session.ReferenceData.Products.SingleOrDefault(p => p.Id == edit.ProductId)?.DefaultUnitId)
                .ExecuteAsync(ct);
        }

        if (result.IsFailure)
            return result.Error;

        // Reload to get the updated line state
        loaded = await LoadAsync(id, ct);
        if (loaded.IsFailure)
            return loaded.Error;
        var updated = Session.Lines.FirstOrDefault(l => l.LineId == lineId.Value);
        if (updated is null)
            return Error.Custom("validation_failed", "Line not found after save.");

        // Price-delta / deal-hit chips (plantry-bb7p): SaveLine is the row-resolve path the deck/drawer
        // flow uses, so it — not just the initial page GET — must carry the just-confirmed line's stats,
        // or the chips would only ever appear after a full page reload. Scoped to just this one line (not
        // the whole session) so resolving a single row costs one price query + one unit lookup, not one
        // per Confirmed line in the receipt.
        var (priceDeltas, dealHits) = await ComputePriceStatsAsync([updated], ct);
        var priceDeltaPercent = priceDeltas.TryGetValue(updated.LineId, out var delta) ? (decimal?)delta : null;

        return new SavedIntakeLine(updated.LineId, updated.Status.ToString(), updated.IsNewProduct,
            updated.NewProductName, updated.ProductId,
            Session.ReferenceData.Products.FirstOrDefault(p => p.Id == updated.ProductId)?.Name,
            updated.StagedProductId, Session.StagedProducts?.FirstOrDefault(p => p.Id == updated.StagedProductId),
            updated.Price ?? updated.SuggestedPrice, priceDeltaPercent, dealHits.Contains(updated.LineId));
    }

    public Task<Result> DismissAsync(Guid id, Guid lineId, CancellationToken ct, Guid? reviewToken = null) =>
        new DismissLineCommand(ImportSessionId.From(id), ImportLineId.From(lineId),
            sessions, tenant, dismissLogger, reviewToken).ExecuteAsync(ct);

    public Task<Result> RestoreAsync(Guid id, Guid lineId, CancellationToken ct, Guid? reviewToken = null) =>
        new RestoreLineCommand(ImportSessionId.From(id), ImportLineId.From(lineId),
            sessions, tenant, restoreLogger, reviewToken).ExecuteAsync(ct);

    public Task<Result> ReopenAsync(Guid id, Guid lineId, CancellationToken ct, Guid? reviewToken = null) =>
        new ReopenLineCommand(ImportSessionId.From(id), ImportLineId.From(lineId),
            sessions, tenant, reopenLogger, reviewToken).ExecuteAsync(ct);

    private async Task<IReadOnlyList<ReviewPriceStat>> StatsAsync(IReadOnlyList<ReviewLineView> lines, CancellationToken ct)
    {
        var (deltas, hits) = await ComputePriceStatsAsync(lines, ct);
        return lines.Select(l => new ReviewPriceStat(l.LineId,
            deltas.TryGetValue(l.LineId, out var delta) ? delta : null, hits.Contains(l.LineId))).ToList();
    }

    public async Task<Result<BulkConfirmation>> ConfirmAsync(Guid id, IntakeBulkEdit input, CancellationToken ct)
    {
        var lineIds = (input.LineIds ?? []).Distinct().Select(ImportLineId.From).ToList();
        var result = await new ConfirmLinesCommand(
            ImportSessionId.From(id), lineIds, sessions, referenceData, clock, tenant, confirmLinesLogger, input.ReviewToken)
            .ExecuteAsync(ct);
        if (result.IsFailure)
            return result.Error;

        var loaded = await LoadAsync(id, ct);
        if (loaded.IsFailure)
            return loaded.Error;
        var confirmedIds = result.Value.ToHashSet();
        var confirmedViews = Session.Lines.Where(l => confirmedIds.Contains(l.LineId)).ToList();
        return new BulkConfirmation(result.Value, await StatsAsync(confirmedViews, ct), nameof(LineStatus.Confirmed));
    }

    public async Task<Result<SavedIntakeHeader>> CorrectHeaderAsync(Guid id, IntakeHeaderEdit input, CancellationToken ct)
    {
        DateOnly? purchaseDate = null;
        if (!string.IsNullOrWhiteSpace(input.PurchaseDate))
        {
            if (!DateOnly.TryParse(input.PurchaseDate, CultureInfo.InvariantCulture, out var parsedDate))
                return Error.Custom("invalid_purchase_date", "Enter a valid purchase date.");
            purchaseDate = parsedDate;
        }

        TimeOnly? purchaseTime = null;
        if (!string.IsNullOrWhiteSpace(input.PurchaseTime))
        {
            if (!TimeOnly.TryParse(input.PurchaseTime, CultureInfo.InvariantCulture, out var parsedTime))
                return Error.Custom("invalid_purchase_time", "Enter a valid purchase time.");
            purchaseTime = parsedTime;
        }

        var result = await new CorrectSessionHeaderCommand(
            ImportSessionId.From(id), input.MerchantText, input.SelectedStoreId, purchaseDate, purchaseTime,
            sessions, referenceData, clock, tenant, correctHeaderLogger, input.ReviewToken).ExecuteAsync(ct);

        if (result.IsFailure)
            return result.Error;

        var loaded = await LoadAsync(id, ct);
        if (loaded.IsFailure)
            return loaded.Error;

        // Changing store or date can clear a previously qualifying deal on any line.
        return new SavedIntakeHeader(Session.MerchantText, Session.SelectedStoreId,
            Session.PurchaseDate?.ToString("ddd MMM d, yyyy", CultureInfo.CurrentCulture),
            Session.PurchaseTime?.ToString("h:mm tt", CultureInfo.CurrentCulture),
            Session.PurchaseDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            Session.PurchaseTime?.ToString("HH:mm", CultureInfo.InvariantCulture),
            await StatsAsync(Session.Lines, ct));
    }

    public Task<Result> CommitAsync(Guid id, CancellationToken ct, Guid? reviewToken = null) =>
        new CommitSessionCommand(ImportSessionId.From(id), sessions, createProduct, addStock, recordPrice,
            ensureStore, referenceData, clock, tenant, transaction, commitLogger, reviewToken).ExecuteAsync(ct);

    public Task<Result> DiscardAsync(Guid id, CancellationToken ct, Guid? reviewToken = null) =>
        new DiscardSessionCommand(ImportSessionId.From(id), sessions, tenant, discardLogger, reviewToken).ExecuteAsync(ct);
}
