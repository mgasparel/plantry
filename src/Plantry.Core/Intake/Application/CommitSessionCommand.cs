using Microsoft.Extensions.Logging;
using Plantry.Intake.Domain;
using Plantry.SharedKernel;
using Plantry.SharedKernel.Domain;
using Plantry.SharedKernel.Tenancy;

namespace Plantry.Intake.Application;

/// <summary>
/// Commits all confirmed lines and the Ready session in one transaction (ADR-026).
/// Dismissed and previously committed legacy lines are skipped.
/// <para><b>Strict commit gate (ADR-010 amendment 2026-07-11, plantry-gpdb).</b> Commit requires that no
/// line is still <c>Pending</c>. The deck-flow review surface confirms every "sure thing" up front via the
/// explicit <see cref="ConfirmLinesCommand"/> bulk action and resolves every judgement call in the deck, so
/// the user has already gated each high-confidence line — there is no longer a silent commit-time
/// auto-confirm pre-pass. Any still-<c>Pending</c> line is therefore a genuinely unresolved line: it fails
/// the <em>whole</em> commit with a descriptive error naming it — never silently skipped, never
/// half-committed. So by the time the loop runs, every line is Confirmed, Dismissed, or already-Committed.</para>
///
/// <para><b>Shape.</b> <see cref="ExecuteAsync"/> is a thin phase pipeline over ports — guard/load →
/// strict-commit gate → per-line commit → finalize — mirroring the Recipes structural-health decomposition
/// (plantry-xgmb, <c>AuthorRecipe</c>). The pure per-line decisions (weight-unit resolution, price
/// observation) live in <see cref="LineCommitDecision"/> (plantry-tjl2.1); this class owns
/// only the IO orchestration and the lazy shared state carried across lines in a per-execution
/// <see cref="CommitContext"/> (reference data loaded at most once, store resolved at most once).</para>
/// </summary>
public sealed class CommitSessionCommand(
    ImportSessionId sessionId,
    IImportSessionRepository sessions,
    ICreateProductPort createProduct,
    IAddStockPort addStock,
    IRecordPricePort recordPrice,
    IEnsurePurchaseStorePort ensureStore,
    IReviewReferenceDataProvider referenceData,
    IClock clock,
    ITenantContext tenant,
    ICommandTransaction transaction,
    ILogger<CommitSessionCommand> logger,
    Guid? reviewToken = null)
{
    public async Task<Result> ExecuteAsync(CancellationToken ct = default)
    {
        // ── Guard/load phase ─────────────────────────────────────────────────────────────────────────
        if (tenant.HouseholdId is not { } householdId)
            return Error.Unauthorized;

        var committedNow = false;
        var operation = "start transaction";
        Result result;
        try
        {
            result = await transaction.RunAsync(async token =>
            {
                operation = "lock session";
                var session = await sessions.FindForCommitAsync(HouseholdId.From(householdId), sessionId, token);
                if (session is null || session.HouseholdId.Value != householdId)
                    return Error.NotFound;
                var wasReady = session.Status == ImportStatus.Ready;
                operation = "save committed session";
                var outcome = await CommitAsync(session, token);
                committedNow = wasReady && outcome.IsSuccess;
                operation = "complete transaction";
                return outcome;
            }, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Could not {Operation} for session {SessionId}: {ErrorCode}.",
                operation, sessionId.Value, "Intake.CommitFailed");
            throw;
        }
        if (committedNow)
        {
            DomainTelemetry.IntakeSessionsCommitted.Add(1);
            logger.LogInformation("Import session {SessionId} committed successfully.", sessionId.Value);
        }
        return result;
    }

    private async Task<Result> CommitAsync(ImportSession session, CancellationToken ct)
    {
        if (session.CheckReview(reviewToken) is { } stale)
        {
            logger?.LogWarning("Stale review rejected for session {SessionId}.", sessionId.Value);
            return stale;
        }
        if (session.Status == ImportStatus.Committed)
            return Result.Success();
        if (session.Status != ImportStatus.Ready)
            return Error.Custom("Intake.SessionNotReady", $"Cannot commit a session in status '{session.Status}'.");

        if (session.RequiresPurchaseReview)
        {
            logger.LogWarning("Purchase evidence requires review before committing session {SessionId}.", sessionId.Value);
            return Error.Custom("Intake.PurchaseReviewRequired", "Check the previous stock and price entries before committing this receipt.");
        }

        // Reject conflicting legacy aliases before materializing any products.
        if (session.ValidateStagedProductNames() is { } stagedNameError)
        {
            logger.LogWarning(
                "Import session {SessionId} commit blocked — staged product name conflict: {ErrorCode}.",
                sessionId.Value, stagedNameError.Code);
            return stagedNameError;
        }

        // The stock lot's dated-as value is the (possibly user-corrected) receipt purchase date — genuine
        // backdating (plantry-yobz). Falls back to commit-time only when no date is available (a receipt with
        // no date, or one the plantry-ag05 plausibility guard nulled that the user never filled in).
        var purchasedOn = session.PurchaseDate ?? DateOnly.FromDateTime(clock.UtcNow.UtcDateTime);

        // ── Strict commit gate phase (ADR-010 amendment 2026-07-11, plantry-gpdb) ──────────────────────
        if (CheckStrictCommitGate(session) is { } gateError)
            return gateError;

        if (session.ValidatePurchaseBreakdowns() is { } invalid)
        {
            logger.LogWarning("Purchase validation failed for session {SessionId}: {ErrorCode}.", sessionId.Value, invalid.Code);
            return invalid;
        }

        // ── Per-line commit phase ──────────────────────────────────────────────────────────────────────
        // The mid-batch catch wraps ONLY this phase (guards and finalize are outside it): a genuine
        // exception becomes Intake.CommitFailed, while a line's own domain-mark failure surfaces directly.
        var context = new CommitContext(purchasedOn);
        if (await CommitLinesAsync(session, context, ct) is { } commitError)
            return commitError;

        // ── Finalize phase ─────────────────────────────────────────────────────────────────────────────
        return await FinalizeAsync(session, context.PurchaseStoreId, ct);
    }

    /// <summary>
    /// Strict commit gate (ADR-010 amendment 2026-07-11, plantry-gpdb). The deck-flow review surface
    /// confirms every "sure thing" up front via the explicit ConfirmLines bulk action and resolves every
    /// judgement call in the deck, so by commit time the user has already gated each line — there is no
    /// silent commit-time auto-confirm any more. Any still-<c>Pending</c> line is a genuinely unresolved
    /// line: it fails the WHOLE commit with a descriptive error naming it — never silently skipped, never
    /// half-committed. So by the time the loop runs, every line is Confirmed, Dismissed, or already-Committed.
    /// Returns the blocking <c>Intake.UnresolvedLine</c> error (and logs the warning), or null when clear.
    /// </summary>
    private Error? CheckStrictCommitGate(ImportSession session)
    {
        var unresolved = session.Lines.FirstOrDefault(l => l.Status == LineStatus.Pending);
        if (unresolved is null)
            return null;

        logger.LogWarning(
            "Import session {SessionId} commit blocked — line {LineNo} is still unresolved (Pending).",
            sessionId.Value, unresolved.LineNo);
        return Error.Custom(
            "Intake.UnresolvedLine",
            $"Line {unresolved.LineNo} (\"{unresolved.ReceiptText}\") is still unresolved and can't be added — review it first.");
    }

    /// <summary>
    /// Process confirmed lines in order, preserving legacy committed lines.
    /// <para>The <c>try</c> wraps ONLY this loop. A genuine mid-batch exception (excluding cancellation) is
    /// wrapped as <c>Intake.CommitFailed</c>; a line's own <c>MarkCommitted</c> domain failure is returned
    /// directly from <see cref="CommitLineAsync"/> (as a value, never thrown) so it bypasses the catch and
    /// surfaces its true domain error code.</para>
    /// </summary>
    private async Task<Error?> CommitLinesAsync(ImportSession session, CommitContext context, CancellationToken ct)
    {
        try
        {
            if (session.Lines.Any(line => line.Status == LineStatus.Confirmed))
            {
                if (session.SelectedStoreId is { } selected)
                {
                    context.Reference = await referenceData.GetAsync(ct);
                    if (context.Reference.Stores.All(s => s.Id != selected))
                    {
                        logger.LogWarning("Import session {SessionId} has an unavailable selected store.", sessionId.Value);
                        return Error.Custom("Intake.UnknownStore", "Choose an active household store.");
                    }
                    context.PurchaseStoreId = selected;
                }
                else if (!string.IsNullOrWhiteSpace(session.MerchantText))
                    context.PurchaseStoreId = await ensureStore.EnsureAsync(session.MerchantText, ct);
            }

            var productIds = session.Lines.Where(l => l.Status == LineStatus.Confirmed)
                .Select(l => l.ProductId ?? (l.StagedProductId is { } stagedId
                    ? session.FindStagedProduct(stagedId)?.CreatedProductId : null))
                .OfType<Guid>();
            await transaction.LockInventoryProductsAsync(session.HouseholdId, productIds, ct);

            // EF does not guarantee collection order when materializing the aggregate. Commit receipt
            // lines in their user-visible line-number order so per-line side effects are
            // deterministic across retries and database plans.
            foreach (var line in session.Lines.OrderBy(l => l.LineNo))
            {
                if (line.Status != LineStatus.Confirmed)
                    continue; // dismissed or committed by a legacy run

                if (await CommitLineAsync(session, line, context, ct) is { } lineError)
                    return lineError;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex,
                "Import session {SessionId} commit failed mid-batch.",
                sessionId.Value);
            return Error.Custom("Intake.CommitFailed", ex.Message);
        }

        return null;
    }

    /// <summary>
    /// Resolve, purchase and price within the same transaction.
    /// </summary>
    private async Task<Error?> CommitLineAsync(
        ImportSession session, ImportLine line, CommitContext context, CancellationToken ct)
    {
        if (line.Breakdown is { } breakdown)
        {
            context.Reference ??= await referenceData.GetAsync(ct);
            if (!context.Reference.ValidOptions(line.UnitId, line.LocationId, null, null, null) ||
                breakdown.Portions?.Any(p => p is null || context.Reference.Locations.All(l => l.Id != p.LocationId)) == true)
            {
                var invalid = Error.Custom("Intake.InvalidBreakdown", "Choose a valid household unit and location for every pack or portion.");
                logger.LogWarning("Purchase destination validation failed for session {SessionId}, line {LineId}: {ErrorCode}.",
                    sessionId.Value, line.Id.Value, invalid.Code);
                return invalid;
            }
        }
        var (productId, createdProductId) = await ResolveProductAsync(session, line, ct);

        // Stock is added in the unit the user actually committed (each-count or weight — their choice).
        // sourceRef = the committing line's own id (receipt-intake-history.md H1) — stamped onto the
        // resulting journal row so the pantry history provenance reader can resolve straight back to the
        // receipt line, mirroring Cook's event-level SourceRef and Amendment's ImportLine.Id choice.
        line.PrepareAllocations(productId);

        // Keep the first lot as the legacy line checkpoint. Every creation movement
        // identifies its own allocation, including co-located packs of identical size.
        Guid? journalId = null;
        foreach (var allocation in line.Allocations)
        {
            var lot = await addStock.AddStockAsync(
                productId, line.SkuId, allocation.Quantity, allocation.UnitId, allocation.DestinationId,
                allocation.ExpiryDate, context.PurchasedOn, session.UserId, sourceRef: line.Id.Value, ct: ct,
                purchaseAllocationId: allocation.Id);
            journalId ??= lot;
        }

        // Preserve the measured pricing basis even when stock is counted in pieces.
        var weightUnitId = await ResolveWeightUnitAsync(line, context, ct);

        var priceObservationId = await ObservePriceAsync(session, line, productId, weightUnitId, context, ct);

        var mark = line.MarkCommitted(journalId!.Value, priceObservationId, createdProductId, weightUnitId);
        if (mark.IsFailure)
            return mark.Error;

        // Measured counts remain evidence on the line. A receipt never writes a Catalog conversion.
        return null;
    }

    /// <summary>
    /// Resolves the line's product, creating it first (Catalog) when the line carries a staged new-product
    /// request.  A staged alias is materialized once and its Catalog id is shared by every line in the same purchase.
    /// Returns the resolved <c>ProductId</c> and the materialized id to stamp on the committed line.
    /// </summary>
    private async Task<(Guid ProductId, Guid? CreatedProductId)> ResolveProductAsync(
        ImportSession session, ImportLine line, CancellationToken ct)
    {
        if (!line.IsNewProduct)
            return (line.ProductId!.Value, null);

        // Sessions created before staged aliases were deployed still carry the legacy name/category
        // fields. Materialize an alias within the purchase so the migration remains
        // backwards-compatible. New review writes already carry StagedProductId.
        var staged = line.StagedProductId is { } stagedId
            ? session.FindStagedProduct(stagedId)
            : null;
        if (staged is null)
        {
            var created = session.GetOrCreateStagedProduct(
                null, line.NewProductName!, line.NewProductCategoryId, line.NewProductDefaultUnitId ?? line.UnitId!.Value, line.NewProductDefaultLocationId);
            if (created.IsFailure)
                throw new InvalidOperationException(created.Error.Description);
            staged = created.Value;
            var attached = line.AttachStagedProduct(staged);
            if (attached.IsFailure)
                throw new InvalidOperationException(attached.Error.Description);
        }

        if (staged.CreatedProductId is { } existingProductId)
            return (existingProductId, existingProductId);

        var productId = await createProduct.CreateAsync(
            staged.Name, staged.CategoryId, staged.DefaultUnitId, staged.DefaultLocationId, ct);
        var materialized = staged.MarkMaterialized(productId);
        if (materialized.IsFailure)
            throw new InvalidOperationException(materialized.Error.Description);

        return (productId, productId);
    }

    /// <summary>
    /// Resolves the receipt's true weight unit for a line that carries a receipt weight + label (plantry-1mu).
    /// The household reference data is loaded lazily here — at most once per commit (cached on
    /// <paramref name="context"/>), and only for a line that actually carries a receipt weight + label. Returns
    /// the resolved <c>UnitId</c>, or null when the line carries no weight or its label does not resolve.
    /// </summary>
    private async Task<Guid?> ResolveWeightUnitAsync(ImportLine line, CommitContext context, CancellationToken ct)
    {
        if (line.ReceiptWeight is null || line.ReceiptWeightUnitLabel is not { } weightLabel)
            return null;

        context.Reference ??= await referenceData.GetAsync(ct);
        context.Lookup ??= new ReviewReferenceLookup(context.Reference);
        return context.Lookup.TryResolveWeightUnit(weightLabel, out var resolved) ? resolved : null;
    }

    /// <summary>
    /// Records the line's price observation per the pure decision (plantry-1mu / plantry-x7j0 Fix B): one of
    /// NoPrice (nothing to observe), SkipUnresolvedWeightUnit (a weight-carrying line whose receipt weight
    /// label did NOT resolve — recording would fall back to the committed unit and pollute pricing history
    /// with a wrong-unit $/each observation, worse than a missing one, so it is skipped and logged; stock add
    /// is unaffected), or Record (a weight-carrying line observes in the receipt's TRUE weight
    /// unit, a non-weight line in its committed quantity/unit). Returns the new observation id, or null.
    /// </summary>
    private async Task<Guid?> ObservePriceAsync(
        ImportSession session, ImportLine line, Guid productId, Guid? weightUnitId, CommitContext context, CancellationToken ct)
    {
        switch (LineCommitDecision.DecidePriceObservation(line, weightUnitId))
        {
            case PriceObservationDecision.SkipUnresolvedWeightUnit:
                logger.LogWarning(
                    "Import session {SessionId} line {LineNo}: receipt weight unit label '{WeightLabel}' did not resolve to a household unit; skipping price observation to avoid recording a wrong-unit price.",
                    sessionId.Value, line.LineNo, line.ReceiptWeightUnitLabel);
                return null;

            case PriceObservationDecision.Record record:
                return await recordPrice.RecordAsync(
                    productId, line.SkuId, record.Price, record.Quantity, record.UnitId,
                    session.MerchantText, context.PurchaseStoreId, session.Id.Value, clock.UtcNow, session.UserId, ct);

            default: // PriceObservationDecision.NoPrice — nothing to observe.
                return null;
        }
    }

    /// <summary>
    /// Save the session and its references before the enclosing transaction commits.
    /// Runs OUTSIDE the per-line catch — a finalize failure is not wrapped as <c>Intake.CommitFailed</c>.
    /// </summary>
    private async Task<Result> FinalizeAsync(ImportSession session, Guid? storeId, CancellationToken ct)
    {
        var sessionMark = session.MarkCommitted(clock.UtcNow, storeId);
        if (sessionMark.IsFailure)
        {
            logger.LogWarning(
                "Import session {SessionId} could not be marked committed: {ErrorCode}.",
                sessionId.Value, sessionMark.Error.Code);
            return sessionMark.Error;
        }

        await sessions.SaveChangesAsync(ct);
        return Result.Success();
    }

    /// <summary>One purchase Store for all tracked lines. Weight reference data stays lazy.</summary>
    private sealed class CommitContext(DateOnly purchasedOn)
    {
        /// <summary>The commit date stamped on every added lot (computed once per commit).</summary>
        public DateOnly PurchasedOn { get; } = purchasedOn;

        /// <summary>The household reference lookup, loaded at most once per commit; null until first needed.</summary>
        public ReviewReferenceData? Reference { get; set; }
        public ReviewReferenceLookup? Lookup { get; set; }

        public Guid? PurchaseStoreId { get; set; }
    }
}
