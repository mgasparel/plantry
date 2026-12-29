using Plantry.Pantry.Domain;
using Plantry.SharedKernel;
using Plantry.SharedKernel.Domain;

namespace Plantry.Intake.Domain;

/// <summary>
/// AI-ranked alternative product candidate for an ambiguous receipt line. Set once at parse time,
/// never overwritten. Ordered best-first by the AI (index 0 = highest confidence).
/// </summary>
public sealed record AlternativeCandidate(
    Guid? ProductId,
    string ProductName,
    decimal Confidence);

/// <summary>Omission preserves an existing answer. An explicit null clears it.</summary>
public sealed record CaseFormat(int? UnitsPerCase);

/// <summary>
/// Child entity of <see cref="ImportSession"/>. AI-populated fields are set once at creation and
/// never overwritten (ACL invariant on <see cref="RawParse"/>). User-resolved fields are mutable
/// until the line is committed.
/// </summary>
public sealed class ImportLine : Entity<ImportLineId>
{
    /// <summary>Minimum number of catalog-resolved candidates required to show the "Did you mean" strip.</summary>
    public const int MinAlternativesForSuggestion = 2;

    // Set once by AI — never overwritten
    public ImportSessionId SessionId { get; private set; }
    public HouseholdId HouseholdId { get; private set; }
    public int LineNo { get; private set; }
    public string ReceiptText { get; private set; } = string.Empty;
    // Manual display labels and pre-evidence rows have no observed retailer item.
    public string? ObservedDescription { get; private set; }
    public string? ItemIdentifier { get; private set; }
    public int? ObservedCases { get; private set; }
    public int? PrintedPerCase { get; private set; }

    // A household may approve a product without supplying a format, or correct a printed size.
    public bool? StoreItemApproved { get; private set; }
    public int? ApprovedPerCase { get; private set; }
    public ReceiptMatch? Match { get; private set; }
    public Guid? ProposedProductId => Match?.ProductId ?? SuggestedProductId;

    internal void SaveMatch(ReceiptMatch match)
    {
        if (Status != LineStatus.Committed)
            Match = match;
    }

    public SuggestedConfidence SuggestedConfidence { get; private set; }
    public string? RawParse { get; private set; }
    public Guid? SuggestedProductId { get; private set; }
    public string? SuggestedProductName { get; private set; }
    public decimal? SuggestedQuantity { get; private set; }
    public string? SuggestedUnitLabel { get; private set; }
    public decimal? SuggestedPrice { get; private set; }

    // ── Weight→each ground truth (plantry-1mu) — set once at parse, never overwritten by Confirm ──

    /// <summary>
    /// Measured sale quantity, independent of the product match and any estimated count.
    /// </summary>
    public decimal? ReceiptWeight { get; private set; }

    /// <summary>The unit label ("lb" / "kg") the receipt weight was priced in. Null when no receipt weight.</summary>
    public string? ReceiptWeightUnitLabel { get; private set; }

    /// <summary>Resolved at commitment. Keeps same-unit weight amendments independent of later label changes.</summary>
    public Guid? ReceiptWeightUnitId { get; private set; }

    /// <summary>
    /// The original AI estimate. A saved household suggestion takes priority during review.
    /// </summary>
    public decimal? EstimatedEachCount { get; private set; }

    /// <summary>The model's confidence in <see cref="EstimatedEachCount"/>. Null when there is no estimate.</summary>
    public SuggestedConfidence? EstimatedEachConfidence { get; private set; }

    /// <summary>True when this line carries a weight→each estimate the drawer should surface.</summary>
    public bool HasEachEstimate => EstimatedEachCount is not null && ReceiptWeight is not null;

    public MeasuredCount? CountSuggestion { get; private set; }
    public bool AssociationFlagged { get; private set; }
    public bool CountCorrected { get; private set; }

    internal void SaveCountSuggestion(MeasuredCount? suggestion)
    {
        if (ReceiptWeight is not null && Status != LineStatus.Committed)
            CountSuggestion = suggestion;
    }

    public Result FlagAssociation()
    {
        if (Status != LineStatus.Committed)
            return Error.Custom("Intake.LineNotCommitted", "Only committed purchases can be flagged.");
        AssociationFlagged = true;
        return Result.Success();
    }

    /// <summary>
    /// AI-ranked alternative product candidates for ambiguous lines — stored once at parse time in
    /// <c>suggested_alternatives</c> jsonb. Null when the parser returned only one match or no match.
    /// Only rendered in the review drawer when there are two or more credible candidates.
    /// </summary>
    public IReadOnlyList<AlternativeCandidate>? SuggestedAlternatives { get; private set; }

    // User-resolved fields
    public Guid? ProductId { get; private set; }
    public Guid? SkuId { get; private set; }
    public decimal? Quantity { get; private set; }

    /// <summary>Was the measured line's stocking quantity entered during review? Null for unknown
    /// legacy provenance or unreviewed/unmeasured lines. Only a count unit can supply count evidence.</summary>
    public bool? QuantityEntered { get; private set; }
    public Guid? UnitId { get; private set; }
    public Guid? LocationId { get; private set; }
    public DateOnly? ExpiryDate { get; private set; }
    public decimal? Price { get; private set; }

    // New-product intent (ADR-010 create-at-commit): when the user resolves an unmatched line to a
    // brand-new product, ProductId stays null and the product is created by CommitSessionCommand — so no
    // orphan product is left behind if the session is never committed. Product defaults are independent
    // from the purchased-lot fields below.
    public string? NewProductName { get; private set; }
    public Guid? NewProductCategoryId { get; private set; }
    public Guid? NewProductDefaultUnitId { get; private set; }
    public Guid? NewProductDefaultLocationId { get; private set; }

    /// <summary>
    /// Session-scoped staged-product identity.  Several lines may point at the same value while the
    /// review is open; the Catalog product is materialized once at commit.  The legacy name/category
    /// fields above remain populated for compatibility with older sessions and read projections.
    /// </summary>
    public Guid? StagedProductId { get; private set; }

    /// <summary>A confirmed line whose product does not yet exist — created at commit time.</summary>
    public bool IsNewProduct =>
        ProductId is null && (StagedProductId is not null || NewProductName is not null);

    /// <summary>
    /// Backfills the staged identity for a legacy line created before staged aliases were introduced.
    /// This is an internal migration-on-read used by the commit path; it does not alter any user-resolved
    /// values and therefore preserves the old create-at-commit behaviour for existing sessions.
    /// </summary>
    internal Result AttachStagedProduct(StagedProduct staged)
    {
        if (ProductId is not null || string.IsNullOrWhiteSpace(NewProductName))
            return Error.Custom("Intake.InvalidStagedProduct", "Only a new-product line can attach a staged product.");
        if (!staged.Matches(NewProductName, NewProductCategoryId, NewProductDefaultUnitId ?? Guid.Empty, NewProductDefaultLocationId))
            return Error.Custom("Intake.StagedProductMismatch", "The staged product does not match the line's new-product intent.");

        StagedProductId = staged.Id;
        return Result.Success();
    }

    public LineStatus Status { get; private set; }

    private readonly List<PurchaseAllocation> _allocations = [];
    public IReadOnlyList<PurchaseAllocation> Allocations => _allocations.AsReadOnly();
    public StockAmendmentRestriction? StockRestriction { get; private set; }

    public PurchaseBreakdown? Breakdown { get; private set; }

    internal Result ValidatePurchaseBreakdown()
    {
        if (Quantity is not > 0 || UnitId is not { } unit || LocationId is not { } location ||
            unit == Guid.Empty || location == Guid.Empty)
            return InvalidBreakdown;

        // Ready lines saved before purchase_breakdown existed retain their approved
        // size or the accepted suggestion. Never infer a case size from the total.
        var size = ApprovedPerCase;
        if (size is null && Match?.Pack is { Ambiguous: false } pack &&
            pack.ProductId == ProductId && pack.UnitId == unit && pack.CanUse(PrintedPerCase))
            size = pack.UnitsPerCase;

        return SaveBreakdown(Quantity.Value, unit, location, size, Breakdown);
    }

    internal void PrepareAllocations(Guid productId)
    {
        if (Status != LineStatus.Confirmed || _allocations.Count != 0)
            throw new InvalidOperationException("A confirmed line can prepare its purchase only once.");

        var portions = Breakdown?.Expand(this) ?? [new PurchasePortion(Quantity!.Value, UnitId!.Value, LocationId!.Value, ExpiryDate)];
        foreach (var portion in portions)
            _allocations.Add(new PurchaseAllocation(this, productId, portion));
    }

    private static Error InvalidBreakdown => Error.Custom("Intake.InvalidBreakdown",
        "Check the pack sizes, quantities, units and locations against the line total.");

    private Result SaveBreakdown(decimal quantity, Guid unitId, Guid locationId, int? size, PurchaseBreakdown? breakdown)
    {
        if (ObservedCases is { } cases && ReceiptWeight is null)
        {
            if (size is not > 0 || breakdown is not null &&
                (breakdown.SaleUnits != cases || breakdown.PacksPerSaleUnit != 1 || breakdown.QuantityPerPack != size))
                return InvalidBreakdown;
            breakdown ??= new(cases, 1, size);
        }

        if (breakdown is not null && (!breakdown.IsValid(quantity, unitId, locationId) ||
            ReceiptWeight is not null && breakdown.SaleUnits is not null))
            return InvalidBreakdown;

        Breakdown = breakdown;
        return Result.Success();
    }

    // Linkage written by CommitSessionCommand
    public Guid? JournalId { get; private set; }
    public Guid? PriceObservationId { get; private set; }
    public Guid? CreatedProductId { get; private set; }

    // Written by AmendCommittedLineCommand (ADR-023 A9) — Intake staging is not a ledger, so the
    // corrected quantity is a plain field here rather than a new domain event/aggregate. The receipt
    // re-display shows both the originally-entered Quantity and this amended value side by side.
    /// <summary>The corrected purchased quantity from the most recent amendment, or null if this line has
    /// never been amended. Repeats overwrite (the ledger, not this field, is the append-only audit trail —
    /// ADR-023 A3/A9).</summary>
    public decimal? AmendedQuantity { get; private set; }

    /// <summary>When the line was last amended, or null if never amended.</summary>
    public DateTimeOffset? AmendedAt { get; private set; }

    private ImportLine() { } // EF

    internal static ImportLine Create(
        ImportLineId id,
        ImportSessionId sessionId,
        HouseholdId householdId,
        int lineNo,
        string receiptText,
        SuggestedConfidence confidence,
        string? rawParse,
        Guid? suggestedProductId = null,
        string? suggestedProductName = null,
        decimal? suggestedQuantity = null,
        string? suggestedUnitLabel = null,
        decimal? suggestedPrice = null,
        IReadOnlyList<AlternativeCandidate>? suggestedAlternatives = null,
        decimal? receiptWeight = null,
        string? receiptWeightUnitLabel = null,
        decimal? estimatedEachCount = null,
        SuggestedConfidence? estimatedEachConfidence = null) =>
        new()
        {
            Id = id,
            SessionId = sessionId,
            HouseholdId = householdId,
            LineNo = lineNo,
            ReceiptText = receiptText,
            SuggestedConfidence = confidence,
            RawParse = rawParse,
            SuggestedProductId = suggestedProductId,
            SuggestedProductName = suggestedProductName,
            SuggestedQuantity = suggestedQuantity,
            SuggestedUnitLabel = suggestedUnitLabel,
            SuggestedPrice = suggestedPrice,
            SuggestedAlternatives = suggestedAlternatives,
            ReceiptWeight = receiptWeight,
            ReceiptWeightUnitLabel = receiptWeightUnitLabel,
            EstimatedEachCount = estimatedEachCount,
            EstimatedEachConfidence = estimatedEachConfidence,
            Status = LineStatus.Pending,
        };

    internal void CaptureReceiptItem(string? itemIdentifier, int? cases, int? printedPerCase)
    {
        ObservedDescription = string.IsNullOrWhiteSpace(ReceiptText) ? null : ReceiptText;
        ItemIdentifier = string.IsNullOrWhiteSpace(itemIdentifier) ? null : itemIdentifier;
        ObservedCases = cases is > 0 ? cases : null;
        PrintedPerCase = printedPerCase is > 0 ? printedPerCase : null;
    }

    internal void InvalidateStoreApproval()
    {
        if (StoreItemApproved == true)
            StoreItemApproved = false;
    }

    // A clear is an incomplete review, even if history still supplies a size.
    internal Result ClearPack(Guid productId, Guid? skuId, Guid unitId, Guid? locationId,
        DateOnly? expiryDate, decimal? price, bool? approveStoreItem)
    {
        if (Status is not (LineStatus.Pending or LineStatus.Confirmed)
            || Match?.Pack is not { } pack || pack.ProductId != productId || pack.UnitId != unitId)
            return Error.Custom("Intake.InvalidFormat", "Choose the matching product and stocking unit.");
        var changedProduct = productId != ProductId;
        var approved = approveStoreItem ?? (changedProduct
            ? Match.Approved && Match.ProductId == productId
            : StoreItemApproved);
        Match = Match with { Pack = pack with { Cleared = true } };
        ProductId = productId;
        SkuId = skuId;
        UnitId = unitId;
        LocationId = locationId;
        ExpiryDate = expiryDate;
        Price = price;
        ApprovedPerCase = null;
        Breakdown = null;
        Quantity = null;
        QuantityEntered = null;
        if (ObservedDescription is not null)
            StoreItemApproved = approved;
        NewProductName = null;
        NewProductCategoryId = null;
        NewProductDefaultUnitId = null;
        NewProductDefaultLocationId = null;
        StagedProductId = null;
        Status = LineStatus.Pending;
        return Result.Success();
    }

    public Result Confirm(
        Guid productId, Guid? skuId, decimal quantity, Guid unitId, Guid locationId,
        DateOnly? expiryDate, decimal? price, bool quantityEntered = false, CaseFormat? format = null,
        bool? approveStoreItem = null, PurchaseBreakdown? breakdown = null)
    {
        if (Status == LineStatus.Dismissed)
            return Error.Custom("Intake.LineAlreadyDismissed", "Cannot confirm a dismissed line.");
        if (Status == LineStatus.Committed)
            return Error.Custom("Intake.LineAlreadyCommitted", "Cannot re-confirm an already committed line.");

        quantity = ProductStock.PostedQuantity(quantity);
        if (quantity <= 0m)
            return Error.Custom("Intake.InvalidQuantity", "Quantity must be greater than zero.");

        if (format?.UnitsPerCase is <= 0)
            return Error.Custom("Intake.InvalidFormat", "Enter a positive number of units per case.");

        var changedMatch = ProductId != productId;
        var selectedDifferentProduct = productId != (ProductId ?? ProposedProductId);
        var acceptedSize = format?.UnitsPerCase ?? (!changedMatch && UnitId == unitId && SkuId == skuId ? ApprovedPerCase : null);
        if (Match?.Pack is { } pack && pack.ProductId == productId && ObservedCases is { } cases)
        {
            if (unitId != pack.UnitId)
                return Error.Custom("Intake.InvalidFormat", "Use the product’s stocking unit for this case.");
            if (format is { UnitsPerCase: null })
                return Error.Custom("Intake.InvalidFormat", "Choose the case size before confirming.");
            var savedSize = !changedMatch && UnitId == unitId && SkuId == skuId ? ApprovedPerCase : null;
            var suggestedSize = pack.CanUse(PrintedPerCase) ? pack.UnitsPerCase : null;
            var size = format?.UnitsPerCase ?? (format is null ? savedSize : null) ?? suggestedSize;
            if (size is null || quantity != (decimal)cases * size)
                return Error.Custom("Intake.InvalidFormat", "Choose the case size and check the stocking quantity.");
            acceptedSize = size;
            // Re-entering an unchanged prefill does not create a fresh size observation.
            if (savedSize is null && size == suggestedSize)
                format = null;
        }
        if (Status == LineStatus.Pending && Match is { Approved: false, Source: not ItemSource.Unfamiliar }
            && !selectedDifferentProduct && StoreItemApproved != true && approveStoreItem != true)
            return Error.Custom("Intake.UnapprovedItem", "Confirm the product for this receipt wording and item number.");
        var reviewed = SaveBreakdown(quantity, unitId, locationId, acceptedSize, breakdown);
        if (reviewed.IsFailure)
            return reviewed;
        if (Match?.Pack is { Cleared: true } cleared)
            Match = Match with { Pack = cleared with { Cleared = false } };
        if (SkuId != skuId)
            ApprovedPerCase = null;
        if (CountSuggestion?.ProductId != productId)
            CountSuggestion = null;
        ProductId = productId;
        SkuId = skuId;
        SaveItemDecision(changedMatch, unitId, format, approveStoreItem);
        SetReviewedQuantity(quantity, unitId, quantityEntered, changedMatch);
        LocationId = locationId;
        ExpiryDate = expiryDate;
        Price = price;
        // Resolving to an existing product clears any prior new-product intent.
        NewProductName = null;
        NewProductCategoryId = null;
        NewProductDefaultUnitId = null;
        NewProductDefaultLocationId = null;
        StagedProductId = null;
        Status = LineStatus.Confirmed;
        return Result.Success();
    }

    /// <summary>
    /// Confirms the line against a product that does not exist yet (the §2d unmatched create/link path).
    /// The product is created by <c>CommitSessionCommand</c>; <see cref="ProductId"/> stays null until
    /// then. The purchase <paramref name="unitId"/> becomes the new product's default unit.
    /// </summary>
    public Result ConfirmAsNew(
        string newProductName, Guid? newProductCategoryId, decimal quantity, Guid unitId, Guid locationId,
        DateOnly? expiryDate, decimal? price, Guid? stagedProductId = null) =>
        ConfirmAsNew(newProductName, newProductCategoryId, null, quantity, unitId, unitId, locationId, expiryDate, price, stagedProductId);

    public Result ConfirmAsNew(
        string newProductName, Guid? newProductCategoryId, Guid? newProductDefaultLocationId, decimal quantity, Guid defaultUnitId, Guid unitId, Guid locationId,
        DateOnly? expiryDate, decimal? price, Guid? stagedProductId = null, bool quantityEntered = false,
        CaseFormat? format = null, PurchaseBreakdown? breakdown = null)
    {
        if (Status == LineStatus.Dismissed)
            return Error.Custom("Intake.LineAlreadyDismissed", "Cannot confirm a dismissed line.");
        if (Status == LineStatus.Committed)
            return Error.Custom("Intake.LineAlreadyCommitted", "Cannot re-confirm an already committed line.");
        if (string.IsNullOrWhiteSpace(newProductName))
            return Error.Custom("Intake.MissingProductName", "A new product needs a name.");

        quantity = ProductStock.PostedQuantity(quantity);
        if (quantity <= 0m)
            return Error.Custom("Intake.InvalidQuantity", "Quantity must be greater than zero.");

        if (format?.UnitsPerCase is <= 0)
            return Error.Custom("Intake.InvalidFormat", "Enter a positive number of units per case.");

        // An explicit staged alias has already passed the session's identity and defaults check.
        // Its normalized spelling may change without invalidating the reviewed case size.
        var sameName = NewProductName == newProductName.Trim() ||
            stagedProductId.HasValue && NewProductName is not null &&
            StagedProduct.NormalizeNameKey(NewProductName) == StagedProduct.NormalizeNameKey(newProductName);
        var changedMatch = !IsNewProduct || StagedProductId != stagedProductId || !sameName;
        var reviewed = SaveBreakdown(quantity, unitId, locationId,
            format?.UnitsPerCase ?? (!changedMatch && UnitId == unitId ? ApprovedPerCase : null), breakdown);
        if (reviewed.IsFailure)
            return reviewed;
        CountSuggestion = null;
        if (Match is not null)
            Match = Match with { Pack = null };
        ProductId = null;
        SkuId = null;
        NewProductName = newProductName.Trim();
        NewProductCategoryId = newProductCategoryId;
        NewProductDefaultUnitId = defaultUnitId;
        NewProductDefaultLocationId = newProductDefaultLocationId;
        StagedProductId = stagedProductId;
        SaveItemDecision(changedMatch, unitId, format);
        SetReviewedQuantity(quantity, unitId, quantityEntered, changedMatch);
        LocationId = locationId;
        ExpiryDate = expiryDate;
        Price = price;
        Status = LineStatus.Confirmed;
        return Result.Success();
    }

    private void SaveItemDecision(bool changedMatch, Guid unitId, CaseFormat? format, bool? approveStoreItem = null)
    {
        // A price or location edit must not reapprove a match invalidated by a Store correction.
        if (ObservedDescription is not null && (changedMatch || Status == LineStatus.Pending || approveStoreItem is not null))
            StoreItemApproved = approveStoreItem ?? true;
        if (changedMatch || UnitId != unitId || format is not null)
            ApprovedPerCase = format?.UnitsPerCase;
    }

    private void SetReviewedQuantity(decimal quantity, Guid unitId, bool entered, bool changedMatch)
    {
        // Re-saving a location or price must not change how we learned the quantity.
        if (ReceiptWeight is not null && (changedMatch || Quantity != quantity || UnitId != unitId))
        {
            var acceptedEstimate = CountSuggestion is { } suggestion
                ? suggestion.UnitId == unitId && suggestion.Count == quantity
                : SuggestedProductId == ProductId && SuggestedProductId is not null && EstimatedEachCount == quantity;
            QuantityEntered = entered && !acceptedEstimate;
        }
        Quantity = quantity;
        UnitId = unitId;
    }

    public Result Dismiss()
    {
        if (Status == LineStatus.Committed)
            return Error.Custom("Intake.LineAlreadyCommitted", "Cannot dismiss an already committed line.");

        InvalidateStoreApproval();
        Status = LineStatus.Dismissed;
        return Result.Success();
    }

    /// <summary>
    /// Restores a dismissed line back to <see cref="LineStatus.Pending"/> (the SPEC §2e "Add anyway" action),
    /// so the user can resolve it again. Only a dismissed line can be restored — an already-committed line is
    /// final, and confirming/pending lines have nothing to restore.
    /// </summary>
    public Result Restore()
    {
        if (Status != LineStatus.Dismissed)
            return Error.Custom("Intake.LineNotDismissed", "Only a dismissed line can be restored.");

        Status = LineStatus.Pending;
        return Result.Success();
    }

    /// <summary>
    /// Reopens a confirmed line back to <see cref="LineStatus.Pending"/> so it can be resolved again —
    /// the undo-of-a-resolve and the "Wrong product — review again" rematch in the exceptions-first review
    /// flow (plantry-v0wl). Only a confirmed line can be reopened: pending has nothing to undo, a dismissed
    /// line uses <see cref="Restore"/>, and a committed line is final.
    ///
    /// <para>Undo clears the resolved fields. The original receipt evidence and item proposal
    /// survive. A replacement product's pack or count cannot supply the reopened proposal.</para>
    /// </summary>
    public Result Reopen()
    {
        if (Status != LineStatus.Confirmed)
            return Error.Custom("Intake.LineNotConfirmed", "Only a confirmed line can be reopened.");

        if (CountSuggestion?.ProductId != ProposedProductId)
            CountSuggestion = null;
        if (Match?.Pack?.ProductId != ProposedProductId && Match is not null)
            Match = Match with { Pack = null };
        ProductId = null;
        SkuId = null;
        Quantity = null;
        QuantityEntered = null;
        StoreItemApproved = null;
        ApprovedPerCase = null;
        Breakdown = null;
        UnitId = null;
        LocationId = null;
        ExpiryDate = null;
        Price = null;
        NewProductName = null;
        NewProductCategoryId = null;
        StagedProductId = null;
        Status = LineStatus.Pending;
        return Result.Success();
    }

    public Result MarkCommitted(Guid journalId, Guid? priceObservationId, Guid? createdProductId = null, Guid? receiptWeightUnitId = null)
    {
        if (Status != LineStatus.Confirmed)
            return Error.Custom("Intake.LineNotConfirmed", "Only confirmed lines can be committed.");

        if (_allocations.Count > 1)
            StockRestriction = StockAmendmentRestriction.MultipleLots;
        ReceiptWeightUnitId = receiptWeightUnitId;
        JournalId = journalId;
        PriceObservationId = priceObservationId;
        CreatedProductId = createdProductId;
        Status = LineStatus.Committed;
        return Result.Success();
    }

    /// <summary>
    /// Records a purchase-entry amendment (ADR-023 A9): the correction is a plain field on the staging
    /// line, not a ledger event — the ledger itself already carries the compensating Amendment row
    /// (<c>ProductStock.AmendPurchase</c>); this is just the receipt's own record of "what it was corrected
    /// to," so re-display can show both the entered and amended values. Valid only on a <c>Committed</c>
    /// line that actually produced a purchase lot (<see cref="JournalId"/> set) — a still-<c>Pending</c> or
    /// <c>Dismissed</c> line, or one that never linked to a lot, has nothing to amend. Repeat amendments are
    /// allowed (A3): each call simply overwrites the prior corrected value with the latest one.
    /// </summary>
    /// <param name="newPriceObservationId">When the amendment superseded the price observation, the new
    /// (amending) observation's id — <see cref="PriceObservationId"/> is advanced to it so a SUBSEQUENT
    /// amendment (or a retry) chains off the correct live row rather than the stale one this line already
    /// knew about (ADR-023 A7/A10). Null when the price leg was skipped (A8: an each-count fix on a
    /// weight-priced line, or the line never carried a price observation) — <see cref="PriceObservationId"/>
    /// is left untouched in that case.</param>
    public Result MarkAmended(decimal correctedQuantity, DateTimeOffset amendedAt, Guid? newPriceObservationId = null)
    {
        if (Status != LineStatus.Committed)
            return Error.Custom("Intake.LineNotCommitted", "Only a committed line can be amended.");
        if (StockRestriction == StockAmendmentRestriction.MultipleLots)
            return Error.Custom("Intake.MultipleLots", "This purchase spans several lots and needs a whole-line correction.");
        if (JournalId is null)
            return Error.Custom("Intake.LineNotFromIntakePurchase", "This line has no linked purchase to amend.");

        if (ReceiptWeight is not null && ReceiptWeightUnitId != UnitId)
        {
            if (correctedQuantity == (AmendedQuantity ?? Quantity))
                return Result.Success();
            CountCorrected = true;
        }
        AmendedQuantity = correctedQuantity;
        AmendedAt = amendedAt;
        if (newPriceObservationId is { } newId)
            PriceObservationId = newId;
        return Result.Success();
    }
}
