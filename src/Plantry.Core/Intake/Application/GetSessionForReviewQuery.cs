using Microsoft.Extensions.Logging;
using Plantry.Intake.Domain;
using Plantry.SharedKernel;
using Plantry.SharedKernel.Tenancy;

namespace Plantry.Intake.Application;

/// <summary>
/// A single ranked alternative candidate for the "Did you mean" suggestion block in the review drawer.
/// Carries the resolved product id (null when the parser named a product not found in the catalog) and
/// the real AI confidence score (0-1) so the drawer renders "best" / actual percentage rather than mocked values.
/// </summary>
public sealed record ReviewAlternativeView(
    Guid? ProductId,
    string ProductName,
    decimal Confidence);

public sealed record ReviewLineView(
    Guid LineId,
    int LineNo,
    string ReceiptText,
    SuggestedConfidence SuggestedConfidence,
    LineStatus Status,
    Guid? ProductId,
    Guid? SkuId,
    decimal? Quantity,
    Guid? UnitId,
    Guid? LocationId,
    DateOnly? ExpiryDate,
    decimal? Price,
    bool IsNewProduct,
    string? NewProductName,
    Guid? NewProductCategoryId,
    Guid? SuggestedProductId,
    string? SuggestedProductName,
    decimal? SuggestedQuantity,
    string? SuggestedUnitLabel,
    decimal? SuggestedPrice,
    /// <summary>Ranked alternative candidates (best-first). Null when fewer than two credible candidates.</summary>
    IReadOnlyList<ReviewAlternativeView>? SuggestedAlternatives = null,
    // ── Weight→each estimate (plantry-1mu) — ground-truth weight + the LLM's each-count estimate ──
    decimal? ReceiptWeight = null,
    string? ReceiptWeightUnitLabel = null,
    decimal? EstimatedEachCount = null,
    SuggestedConfidence? EstimatedEachConfidence = null,
    Guid? StagedProductId = null)
{
    public Guid? NewProductDefaultUnitId { get; init; }
    public Guid? NewProductDefaultLocationId { get; init; }
    public MeasuredCount? CountSuggestion { get; init; }
    public bool? QuantityEntered { get; init; }
    public string? ObservedDescription { get; init; }
    public string? ItemIdentifier { get; init; }
    public int? ObservedCases { get; init; }
    public int? PrintedPerCase { get; init; }
    public bool? StoreItemApproved { get; init; }
    public int? ApprovedPerCase { get; init; }
    public ReceiptMatch? Match { get; init; }
    public PurchaseBreakdown? Breakdown { get; init; }
    public Guid? ProposedProductId => Match?.ProductId ?? SuggestedProductId;
    public PackSuggestion? ReviewPack => IsNewProduct ? null : Match?.PackForReview(ProductId, UnitId);

    /// <summary>
    /// Projects a domain <see cref="ImportLine"/> onto its read view — the single mapping point shared by
    /// <see cref="GetSessionForReviewQuery"/> (the review hydration builder) and
    /// <see cref="ConfirmLinesCommand"/> (the bulk-confirm predicate), so both feed the prefill chain
    /// (<see cref="ReviewPrefill.ComputePrefill"/>) the exact same shape. Alternatives are surfaced only
    /// when there are two or more credible candidates.
    /// </summary>
    public static ReviewLineView FromDomain(ImportLine l)
    {
        var alternatives = l.SuggestedAlternatives is { Count: >= ImportLine.MinAlternativesForSuggestion }
            ? l.SuggestedAlternatives
                .Select(a => new ReviewAlternativeView(a.ProductId, a.ProductName, a.Confidence))
                .ToList()
            : null;

        return new ReviewLineView(
            l.Id.Value,
            l.LineNo,
            l.ReceiptText,
            l.SuggestedConfidence,
            l.Status,
            l.ProductId,
            l.SkuId,
            l.Quantity,
            l.UnitId,
            l.LocationId,
            l.ExpiryDate,
            l.Price,
            l.IsNewProduct,
            l.NewProductName,
            l.NewProductCategoryId,
            l.SuggestedProductId,
            l.SuggestedProductName,
            l.SuggestedQuantity,
            l.SuggestedUnitLabel,
            l.SuggestedPrice,
            alternatives,
            l.ReceiptWeight,
            l.ReceiptWeightUnitLabel,
            l.EstimatedEachCount,
            l.EstimatedEachConfidence,
            l.StagedProductId)
        {
            NewProductDefaultUnitId = l.NewProductDefaultUnitId,
            NewProductDefaultLocationId = l.NewProductDefaultLocationId,
            CountSuggestion = l.CountSuggestion,
            QuantityEntered = l.QuantityEntered,
            ObservedDescription = l.ObservedDescription,
            ItemIdentifier = l.ItemIdentifier,
            ObservedCases = l.ObservedCases,
            PrintedPerCase = l.PrintedPerCase,
            StoreItemApproved = l.StoreItemApproved,
            ApprovedPerCase = l.ApprovedPerCase,
            Breakdown = l.Breakdown,
            Match = l.Match
        };
    }
}

/// <summary>A session-scoped new-product decision available to every line in the review island.</summary>
public sealed record ReviewStagedProductView(
    Guid Id,
    string Name,
    Guid? CategoryId,
    Guid DefaultUnitId,
    Guid? DefaultLocationId = null);

/// <summary>
/// The session header plus its lines and the Catalog reference data (dropdown options) needed to render
/// the review form in one shot — so the page makes a single application call.
/// </summary>
public sealed record SessionReviewView(
    Guid SessionId,
    ImportStatus Status,
    string? MerchantText,
    string? ParseError,
    DateTimeOffset CreatedAt,
    IReadOnlyList<ReviewLineView> Lines,
    ReviewReferenceData ReferenceData,
    // ── Receipt-header metadata (AI-parsed display data; each field null when absent) ──
    ImportSourceType SourceType = ImportSourceType.Receipt,
    string? StoreBranch = null,
    DateOnly? PurchaseDate = null,
    TimeOnly? PurchaseTime = null,
    /// <summary>The user-picked catalog store id (plantry-yobz), null when the merchant is still an
    /// AI value or a typed "create new" name resolved from <see cref="MerchantText"/> at commit.</summary>
    Guid? SelectedStoreId = null,
    decimal? Subtotal = null,
    decimal? Tax = null,
    decimal? Total = null,
    string? PaymentDescriptor = null,
    string? ReceiptNumber = null,
    IReadOnlyList<ReviewStagedProductView>? StagedProducts = null,
    string? OriginalMerchantText = null,
    Guid? EffectiveStoreId = null,
    Guid? ReviewToken = null);

/// <summary>
/// Read query (SPEC §2e): loads a <see cref="ImportSession"/> with its lines and the household's Catalog
/// reference data for the review form. Tenant-scoped via <see cref="ITenantContext"/>; reference data is
/// sourced through <see cref="IReviewReferenceDataProvider"/> rather than a direct Catalog dependency
/// (the Intake context stays decoupled from Catalog, per the bounded-context boundary).
/// </summary>
public sealed class GetSessionForReviewQuery(
    ImportSessionId sessionId,
    IImportSessionRepository sessions,
    IReviewReferenceDataProvider referenceData,
    ITenantContext tenant,
    ILogger<GetSessionForReviewQuery>? logger = null)
{
    public async Task<Result<SessionReviewView>> ExecuteAsync(CancellationToken ct = default)
    {
        try
        {
            var result = await LoadAsync(ct);
            if (result.IsFailure)
                logger?.LogWarning("Review rejected for session {SessionId}. Error: {ErrorCode}.",
                    sessionId.Value, result.Error.Code);
            return result;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger?.LogError(ex, "Review failed for session {SessionId}.", sessionId.Value);
            throw;
        }
    }

    private async Task<Result<SessionReviewView>> LoadAsync(CancellationToken ct)
    {
        if (tenant.HouseholdId is null)
            return Error.Unauthorized;

        var session = await sessions.FindAsync(sessionId, ct);
        if (session is null)
            return Error.NotFound;

        var reference = await referenceData.GetAsync(ct);
        var store = session.Status == ImportStatus.Ready
            ? reference.MatchStore(session.MerchantText, session.SelectedStoreId)
            : session.EffectiveStoreId;
        // A pre-token review may already contain household decisions. Prepare its pending
        // lines once and retain the original answers and any saved measured-count basis.
        if (session.Status == ImportStatus.Ready && session.ReviewToken is null)
        {
            await ReceiptReview.PrepareAsync(session, sessions, store, ct);
            session.AdvanceReview();
            var saved = await sessions.SaveReviewAsync(ct);
            if (saved.IsFailure)
                return saved.Error;
        }

        var lines = session.Lines
            .OrderBy(l => l.LineNo)
            .Select(ReviewLineView.FromDomain)
            .ToList();

        return new SessionReviewView(
            session.Id.Value,
            session.Status,
            session.MerchantText,
            session.ParseError,
            session.CreatedAt,
            lines,
            reference,
            session.SourceType,
            session.StoreBranch,
            session.PurchaseDate,
            session.PurchaseTime,
            session.SelectedStoreId,
            session.Subtotal,
            session.Tax,
            session.Total,
            session.PaymentDescriptor,
            session.ReceiptNumber,
            session.StagedProducts
                .Select(p => new ReviewStagedProductView(p.Id, p.Name, p.CategoryId, p.DefaultUnitId, p.DefaultLocationId))
                .ToList(),
            session.OriginalMerchantText,
            store,
            session.ReviewToken);
    }
}
