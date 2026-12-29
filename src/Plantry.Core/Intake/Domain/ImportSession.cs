using Plantry.SharedKernel;
using Plantry.SharedKernel.Domain;

namespace Plantry.Intake.Domain;

/// <summary>
/// Aggregate root for the AI receipt intake flow. Lifecycle: Parsing → Ready → Committed (happy),
/// or Parsing → Failed, or * → Discarded. Each state transition is validated; invalid transitions
/// return an <see cref="Error"/> rather than throwing.
/// </summary>
public sealed class ImportSession : AggregateRoot<ImportSessionId>
{
    public HouseholdId HouseholdId { get; private set; }
    public ImportSourceType SourceType { get; private set; }
    public Guid UserId { get; private set; }
    public ImportStatus Status { get; private set; }
    public bool RequiresPurchaseReview { get; private set; }
    public string? OriginalMerchantText { get; private set; }
    public string? MerchantText { get; private set; }
    public Guid? EffectiveStoreId { get; private set; }
    public Guid? ReviewToken { get; private set; }
    public string? ManualSubmission { get; private set; }

    internal static ImportSession StartManual(ImportSessionId id, HouseholdId household, Guid userId,
        IClock clock, string submission)
    {
        var session = Start(household, ImportSourceType.Manual, userId, clock);
        session.Id = id;
        session.ManualSubmission = submission;
        return session;
    }

    internal void AdvanceReview() => ReviewToken = Guid.NewGuid();

    public static Error StaleReview => Error.Custom("Intake.StaleReview", "The receipt changed. Reload it and review your changes.");

    internal Error? CheckReview(Guid? token)
    {
        if (ReviewToken is null && Status is not (ImportStatus.Ready or ImportStatus.Committed))
            return null;
        return token is null || token != ReviewToken ? StaleReview : null;
    }

    /// <summary>
    /// The Catalog <c>store_id</c> the user explicitly picked in review (plantry-yobz), held as a bare
    /// cross-context id (Gate 2: IDs only, never an embedded entity — Intake stays free of Catalog's
    /// <c>StoreId</c> type). When set, commit resolves the purchase store to this id directly instead of
    /// find-or-creating one from <see cref="MerchantText"/>. Null means "no explicit pick" — commit falls
    /// back to the <see cref="MerchantText"/> find-or-create path (covers both the untouched-AI value and a
    /// user-typed "create new" name).
    /// </summary>
    public Guid? SelectedStoreId { get; private set; }

    // ── Receipt metadata (AI-parsed display data) ──
    // Most fields are display-only (ADR-007) and never read on commit; PurchaseDate is the exception since
    // plantry-yobz — the (possibly user-corrected) purchase date drives the committed stock lot's dated-as
    // value. It becomes a user-resolved typed field via CorrectHeader before it crosses the ACL.
    public string? StoreBranch { get; private set; }
    public DateOnly? PurchaseDate { get; private set; }
    public TimeOnly? PurchaseTime { get; private set; }
    public decimal? Subtotal { get; private set; }
    public decimal? Tax { get; private set; }
    public decimal? Total { get; private set; }
    public string? PaymentDescriptor { get; private set; }
    public string? ReceiptNumber { get; private set; }
    public string? ParseError { get; private set; }
    public DateTimeOffset? ParsedAt { get; private set; }
    public DateTimeOffset? CommittedAt { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    private readonly List<ImportLine> _lines = [];
    public IReadOnlyList<ImportLine> Lines => _lines.AsReadOnly();

    // Session-scoped deferred catalog decisions.  These are intentionally part of the Intake
    // aggregate rather than Catalog: abandoning a review must not leave an orphan Product behind.
    private readonly List<StagedProduct> _stagedProducts = [];
    public IReadOnlyList<StagedProduct> StagedProducts => _stagedProducts.AsReadOnly();

    private ImportSession() { } // EF

    public static ImportSession Start(HouseholdId householdId, ImportSourceType sourceType, Guid userId, IClock clock) =>
        new()
        {
            Id = ImportSessionId.New(),
            HouseholdId = householdId,
            SourceType = sourceType,
            UserId = userId,
            Status = ImportStatus.Parsing,
            CreatedAt = clock.UtcNow,
            UpdatedAt = clock.UtcNow,
        };

    public ImportLine AddLine(
        int lineNo,
        string receiptText,
        SuggestedConfidence confidence,
        string? rawPayload,
        Guid? suggestedProductId = null,
        string? suggestedProductName = null,
        decimal? suggestedQuantity = null,
        string? suggestedUnitLabel = null,
        decimal? suggestedPrice = null,
        IReadOnlyList<AlternativeCandidate>? suggestedAlternatives = null,
        decimal? receiptWeight = null,
        string? receiptWeightUnitLabel = null,
        decimal? estimatedEachCount = null,
        SuggestedConfidence? estimatedEachConfidence = null,
        string? itemIdentifier = null,
        int? cases = null,
        int? printedPerCase = null)
    {
        var line = ImportLine.Create(
            ImportLineId.New(),
            Id,
            HouseholdId,
            lineNo,
            receiptText,
            confidence,
            rawPayload,
            suggestedProductId,
            suggestedProductName,
            suggestedQuantity,
            suggestedUnitLabel,
            suggestedPrice,
            suggestedAlternatives,
            receiptWeight,
            receiptWeightUnitLabel,
            estimatedEachCount,
            estimatedEachConfidence);
        if (SourceType == ImportSourceType.Receipt)
            line.CaptureReceiptItem(itemIdentifier, cases, printedPerCase);
        _lines.Add(line);
        return line;
    }

    /// <summary>
    /// Resolves a staged product decision for a new line. Reuse is explicit through
    /// <paramref name="stagedProductId"/> when the user selects an existing option. A request without an id
    /// may reuse the one same-name alias only when its category and default unit also match; a conflicting
    /// second alias is rejected before the line is changed.
    /// </summary>
    internal Result<StagedProduct> GetOrCreateStagedProduct(
        Guid? stagedProductId,
        string name,
        Guid? categoryId,
        Guid defaultUnitId,
        Guid? defaultLocationId = null)
    {
        if (string.IsNullOrWhiteSpace(name))
            return Error.Custom("Intake.MissingProductName", "A new product needs a name.");

        if (stagedProductId is { } requestedId)
        {
            var existing = _stagedProducts.SingleOrDefault(p => p.Id == requestedId);
            if (existing is null)
                return Error.NotFound;
            // The alias's product defaults are immutable after the first line creates it. The purchase
            // line unit may differ, but the submitted product default unit must match the staged identity.
            if (!existing.MatchesIdentity(name, categoryId, defaultUnitId, defaultLocationId))
                return Error.Custom(
                    "Intake.StagedProductMismatch",
                    "The selected staged product no longer matches the supplied product identity or defaults.");
            return existing;
        }

        var sameName = _stagedProducts
            .Where(p => p.HasSameNormalizedName(name))
            .ToList();
        if (sameName.Count > 0)
        {
            // A matching no-id request is the server-side equivalent of selecting the existing staged
            // option. A category/default-unit mismatch is conflicting input, so leave the line untouched
            // and direct the user to Change match where the existing option is visible.
            if (sameName.Count == 1 && sameName[0].Matches(name, categoryId, defaultUnitId, defaultLocationId))
                return sameName[0];

            return Error.Custom(
                "Intake.StagedProductNameConflict",
                $"A staged product named '{sameName[0].Name}' already exists in this review. " +
                "Use Change match to select the existing staged option instead of creating another.");
        }

        var created = StagedProduct.Create(Id, HouseholdId, name, categoryId, defaultUnitId, defaultLocationId);
        _stagedProducts.Add(created);
        return created;
    }

    /// <summary>
    /// Defensive commit guard for sessions written before the staged-name invariant existed. It prevents
    /// legacy duplicate aliases from reaching Catalog one line at a time and leaving a partially committed batch.
    /// </summary>
    internal Error? ValidateStagedProductNames()
    {
        var duplicate = _stagedProducts
            .GroupBy(p => p.NormalizedName, StringComparer.Ordinal)
            .FirstOrDefault(group => group.Count() > 1);
        if (duplicate is not null)
            return StagedProductNameConflict(duplicate.First().Name);

        var legacyNewProducts = _lines
            .Where(line => line.Status == LineStatus.Confirmed &&
                           line.StagedProductId is null &&
                           line.IsNewProduct)
            .Select(line => new
            {
                Name = line.NewProductName!,
                NormalizedName = StagedProduct.NormalizeNameKey(line.NewProductName!),
                CategoryId = line.NewProductCategoryId,
                DefaultUnitId = line.NewProductDefaultUnitId ?? line.UnitId!.Value,
                DefaultLocationId = line.NewProductDefaultLocationId,
            })
            .ToList();

        foreach (var group in legacyNewProducts.GroupBy(line => line.NormalizedName, StringComparer.Ordinal))
        {
            if (group.Select(line => (line.CategoryId, line.DefaultUnitId)).Distinct().Count() > 1)
                return StagedProductNameConflict(group.First().Name);

            var staged = _stagedProducts.SingleOrDefault(product => product.NormalizedName == group.Key);
            if (staged is not null &&
                group.Any(line => !staged.Matches(line.Name, line.CategoryId, line.DefaultUnitId, line.DefaultLocationId)))
            {
                return StagedProductNameConflict(staged.Name);
            }
        }

        return null;
    }

    private static Error StagedProductNameConflict(string name) =>
        Error.Custom(
            "Intake.StagedProductNameConflict",
            $"A staged product named '{name}' already exists in this review. " +
            "Use Change match to select the existing staged option before committing.");

    /// <summary>Returns a staged alias by id, or null when the id is not part of this session.</summary>
    internal StagedProduct? FindStagedProduct(Guid stagedProductId) =>
        _stagedProducts.SingleOrDefault(p => p.Id == stagedProductId);

    public Result MarkParsingFailed(string error)
    {
        if (Status != ImportStatus.Parsing)
            return Error.Custom("Intake.InvalidTransition", $"Cannot mark failed from status '{Status}'.");

        ParseError = error;
        Status = ImportStatus.Failed;
        return Result.Success();
    }

    public Result MarkReady(string? merchantText, DateTimeOffset parsedAt, ReceiptMetadata? metadata = null)
    {
        if (Status != ImportStatus.Parsing)
            return Error.Custom("Intake.InvalidTransition", $"Cannot mark ready from status '{Status}'.");

        if (SourceType == ImportSourceType.Receipt)
            OriginalMerchantText = merchantText;
        MerchantText = merchantText;
        if (metadata is not null)
        {
            StoreBranch = metadata.StoreBranch;
            PurchaseDate = metadata.PurchaseDate;
            PurchaseTime = metadata.PurchaseTime;
            Subtotal = metadata.Subtotal;
            Tax = metadata.Tax;
            Total = metadata.Total;
            PaymentDescriptor = metadata.PaymentDescriptor;
            ReceiptNumber = metadata.ReceiptNumber;
        }
        ParsedAt = parsedAt;
        Status = ImportStatus.Ready;
        AdvanceReview();
        UpdatedAt = parsedAt;
        return Result.Success();
    }

    /// <summary>
    /// Applies a user correction to the parsed receipt header during review (plantry-yobz) — the intervention
    /// point for a defensible-but-wrong AI extraction (a store minted as "Store #100616", a day/month-swapped
    /// date). Gated to <see cref="ImportStatus.Ready"/>: the header is only correctable while the session is
    /// awaiting review, never after commit. Overwrites the whole header block from the review draft:
    /// <list type="bullet">
    /// <item><paramref name="merchantText"/> — the merchant display name (blank normalizes to null); retained
    /// on the purchase price observation for provenance.</item>
    /// <item><paramref name="selectedStoreId"/> — the explicitly-picked Catalog store id, or null when the user
    /// left the AI value or typed a "create new" name (both resolved from <paramref name="merchantText"/> at
    /// commit). The caller validates the id belongs to the household before passing it.</item>
    /// <item><paramref name="purchaseDate"/> — the corrected purchase date; null leaves the field empty
    /// (commit falls back to commit-time). This is the designated backstop for date misreads.</item>
    /// <item><paramref name="purchaseTime"/> — a display-only correction (no commit consumer today).</item>
    /// </list>
    /// </summary>
    public Result CorrectHeader(
        string? merchantText, Guid? selectedStoreId, DateOnly? purchaseDate, TimeOnly? purchaseTime, IClock clock,
        bool? storeChanged = null)
    {
        if (Status != ImportStatus.Ready)
            return Error.Custom("Intake.InvalidTransition", $"Cannot correct the header from status '{Status}'.");

        var reviewedName = string.IsNullOrWhiteSpace(merchantText) ? null : merchantText.Trim();
        if (storeChanged ?? (selectedStoreId != SelectedStoreId || selectedStoreId is null && MerchantText != reviewedName))
            foreach (var line in _lines)
                line.InvalidateStoreApproval();
        MerchantText = reviewedName;
        SelectedStoreId = selectedStoreId;
        PurchaseDate = purchaseDate;
        PurchaseTime = purchaseTime;
        UpdatedAt = clock.UtcNow;
        return Result.Success();
    }

    internal Error? ValidatePurchaseBreakdowns()
    {
        long remaining = PurchaseBreakdown.MaxTrackedAllocations;
        foreach (var line in _lines.Where(line => line.Status == LineStatus.Confirmed))
        {
            var validated = line.ValidatePurchaseBreakdown();
            if (validated.IsFailure)
                return validated.Error;
            remaining -= line.Breakdown?.AllocationCount ?? 1;
            if (remaining < 0)
                return Error.Custom("Intake.PurchaseTooLarge", "This purchase has too many lots to save together. Split it into smaller purchases.");
        }
        return null;
    }

    public Result MarkCommitted(DateTimeOffset committedAt, Guid? effectiveStoreId = null)
    {
        if (Status != ImportStatus.Ready)
            return Error.Custom("Intake.InvalidTransition", $"Cannot commit from status '{Status}'.");

        EffectiveStoreId = effectiveStoreId;
        if (effectiveStoreId is null)
            foreach (var line in _lines)
                line.InvalidateStoreApproval();
        CommittedAt = committedAt;
        Status = ImportStatus.Committed;
        UpdatedAt = committedAt;
        return Result.Success();
    }

    public Result Discard()
    {
        if (Status == ImportStatus.Committed)
            return Error.Custom("Intake.InvalidTransition", "Cannot discard a committed session.");

        Status = ImportStatus.Discarded;
        return Result.Success();
    }
}
