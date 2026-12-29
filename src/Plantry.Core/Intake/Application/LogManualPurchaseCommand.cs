using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Plantry.Intake.Domain;
using Plantry.Pantry.Domain;
using Plantry.SharedKernel;
using Plantry.SharedKernel.Domain;
using Plantry.SharedKernel.Tenancy;

namespace Plantry.Intake.Application;

/// <summary>
/// One line of a typed manual purchase (plantry-45ba.2): resolves to either an existing Catalog product
/// (<see cref="ProductId"/>) or a brand-new one (<see cref="NewProductName"/> + <see cref="NewProductCategoryId"/>),
/// never both, never neither — enforced only here: the domain's <see cref="ImportLine.Confirm"/> /
/// <see cref="ImportLine.ConfirmAsNew"/> guard line status and a blank new-product name, but neither guards the
/// either/or product choice, the quantity, or the price. Checked up front so the whole submission fails
/// atomically before any line is added to the session. <see cref="Price"/> is optional — a blank price commits
/// stock only (<see cref="LineCommitDecision.DecidePriceObservation"/> already returns <c>NoPrice</c>).
/// </summary>
public sealed record ManualPurchaseLineInput(
    Guid? ProductId,
    string? NewProductName,
    Guid? NewProductCategoryId,
    Guid? NewProductDefaultUnitId,
    Guid? NewProductDefaultLocationId,
    decimal Quantity,
    Guid UnitId,
    Guid LocationId,
    decimal? Price = null,
    DateOnly? ExpiryDate = null,
    PurchaseBreakdown? Breakdown = null)
{
    public ManualPurchaseLineInput(
        Guid? ProductId,
        string? NewProductName,
        Guid? NewProductCategoryId,
        decimal Quantity,
        Guid UnitId,
        Guid LocationId,
        decimal? Price = null,
        DateOnly? ExpiryDate = null,
        PurchaseBreakdown? Breakdown = null)
        : this(ProductId, NewProductName, NewProductCategoryId, UnitId, null, Quantity, UnitId, LocationId, Price, ExpiryDate, Breakdown)
    {
    }
}

/// <summary>Stage the typed purchase once, then use the same locked commitment as a receipt.
/// The original submission remains available for comparison after review edits or amendments.</summary>
public sealed class LogManualPurchaseCommand(
    ImportSessionId sessionId,
    Guid userId,
    string? merchantText,
    Guid? selectedStoreId,
    DateOnly purchaseDate,
    IReadOnlyList<ManualPurchaseLineInput> lines,
    IImportSessionRepository sessions,
    ICreateProductPort createProduct,
    IAddStockPort addStock,
    IRecordPricePort recordPrice,
    IEnsurePurchaseStorePort ensureStore,
    IReviewReferenceDataProvider referenceData,
    IClock clock,
    ITenantContext tenant,
    ICommandTransaction transaction,
    ILogger<CommitSessionCommand> commitLogger,
    ILogger<LogManualPurchaseCommand>? logger = null)
{
    public async Task<Result<ImportSessionId>> ExecuteAsync(CancellationToken ct = default)
    {
        if (tenant.HouseholdId is not { } householdId)
            return Error.Unauthorized;

        var household = HouseholdId.From(householdId);
        if (sessionId.Value == Guid.Empty)
            return Error.Custom("Intake.MissingSessionId", "Start a new purchase and try again.");

        var submission = JsonSerializer.Serialize(new { merchantText, selectedStoreId, purchaseDate, lines });
        var ready = await transaction.RunAsync(token => StageAsync(household, submission, token), ct);
        if (ready.IsFailure && ready.Error.Code == "Intake.ConcurrentInsert")
        {
            // The losing insert was rolled back. The winner may already have committed.
            ready = await transaction.RunAsync(token => LoadExistingAsync(household, submission, token), ct);
        }
        if (ready.IsFailure)
            return ready.Error;

        var commitResult = await new CommitSessionCommand(
            sessionId, sessions, createProduct, addStock, recordPrice, ensureStore,
            referenceData, clock, tenant, transaction, commitLogger, ready.Value).ExecuteAsync(ct);

        if (commitResult.IsFailure)
        {
            logger?.LogWarning("Manual purchase commit failed for import session {SessionId}: {ErrorCode}.",
                sessionId.Value, commitResult.Error.Code);
            return commitResult.Error.Code == "Intake.CommitFailed"
                ? Error.Custom(commitResult.Error.Code,
                    $"{commitResult.Error.Description} No lines were committed — the session remains in Intake history.")
                : commitResult.Error;
        }

        return sessionId;
    }

    private static Error Conflict => Error.Custom("Intake.PurchaseConflict", "This purchase ID cannot be used for this submission.");

    private async Task<Result<Guid>> LoadExistingAsync(HouseholdId household, string submission, CancellationToken ct)
    {
        var existing = await sessions.FindAsync(sessionId, ct);
        return existing is null ? Conflict : Match(existing, household, submission);
    }

    private static Result<Guid> Match(ImportSession existing, HouseholdId household, string submission)
    {
        if (existing.HouseholdId != household || existing.SourceType != ImportSourceType.Manual ||
            existing.Status is not (ImportStatus.Ready or ImportStatus.Committed) ||
            existing.ReviewToken is not { } token || existing.ManualSubmission is not { } original ||
            !JsonNode.DeepEquals(JsonNode.Parse(original), JsonNode.Parse(submission)))
            return Conflict;

        return token;
    }

    private async Task<Result<Guid>> StageAsync(HouseholdId household, string submission, CancellationToken ct)
    {
        var existing = await sessions.FindAsync(sessionId, ct);
        if (existing is not null)
            return Match(existing, household, submission);

        if (ValidateLines() is { } validationError)
        {
            logger?.LogWarning("LogManualPurchase rejected — {ErrorCode}.", validationError.Code);
            return validationError;
        }

        var reference = await referenceData.GetAsync(ct);

        if (selectedStoreId is { } storeId && reference.Stores.All(s => s.Id != storeId))
        {
            logger?.LogWarning(
                "LogManualPurchase rejected — store {StoreId} is not an active store for household {HouseholdId}.",
                storeId, household.Value);
            return Error.Custom("Intake.UnknownStore", "The selected store no longer exists — pick another or create a new one.");
        }

        var productNames = reference.Products.ToDictionary(p => p.Id, p => p.Name);

        for (var i = 0; i < lines.Count; i++)
        {
            var input = lines[i];
            if (!reference.ValidOptions(input.UnitId, input.LocationId, input.NewProductDefaultUnitId,
                input.NewProductDefaultLocationId, input.NewProductCategoryId))
                return Error.Custom("Intake.InvalidLineOptions", "Choose a valid unit, location and product details from this household.");
            if (input.Breakdown?.Portions is { } portions && portions.Any(p => p is null ||
                reference.Locations.All(l => l.Id != p.LocationId)))
                return Error.Custom("Intake.InvalidBreakdown", "Choose an active household location for every portion.");
            if (input.ProductId is { } pid && !productNames.ContainsKey(pid))
            {
                logger?.LogWarning(
                    "LogManualPurchase rejected — product {ProductId} is not a stockable product for household {HouseholdId}.",
                    pid, household.Value);
                return Error.Custom(
                    "Intake.UnknownProduct",
                    $"Line {i + 1}: that product no longer exists — pick another or add it as a new product.");
            }
        }

        var session = ImportSession.StartManual(sessionId, household, userId, clock, submission);

        session.MarkReady(merchantText, clock.UtcNow, new ReceiptMetadata(PurchaseDate: purchaseDate));
        var header = session.CorrectHeader(merchantText, selectedStoreId, purchaseDate, purchaseTime: null, clock);
        if (header.IsFailure)
        {
            logger?.LogWarning(
                "LogManualPurchase failed to set the session header for {SessionId}: {ErrorCode}.",
                session.Id.Value, header.Error.Code);
            return header.Error;
        }

        var lineNo = 1;
        foreach (var input in lines)
        {
            var isNewProduct = input.ProductId is null;
            var label = isNewProduct ? input.NewProductName! : productNames[input.ProductId!.Value];

            var line = session.AddLine(lineNo, label, SuggestedConfidence.None, rawPayload: null);
            var confirm = isNewProduct
                ? line.ConfirmAsNew(
                    input.NewProductName!, input.NewProductCategoryId, input.NewProductDefaultLocationId, input.Quantity,
                    input.NewProductDefaultUnitId ?? input.UnitId, input.UnitId, input.LocationId, input.ExpiryDate, input.Price, breakdown: input.Breakdown)
                : line.Confirm(
                    input.ProductId!.Value, skuId: null, input.Quantity, input.UnitId, input.LocationId,
                    input.ExpiryDate, input.Price, breakdown: input.Breakdown);

            if (confirm.IsFailure)
            {
                logger?.LogWarning(
                    "LogManualPurchase failed to confirm line {LineNo} for session {SessionId}: {ErrorCode}.",
                    lineNo, session.Id.Value, confirm.Error.Code);
                return confirm.Error;
            }

            lineNo++;
        }

        if (!await sessions.TryInsertManualAsync(session, ct))
            return Error.Custom("Intake.ConcurrentInsert", "The purchase was saved concurrently.");
        return session.ReviewToken!.Value;
    }

    /// <summary>
    /// Validates the typed-purchase invariants up front, atomically — before a single line is added to
    /// the session — so a bad submission fails whole, with no half-built session: a real purchase date
    /// (not the unset <c>default</c> a page-level guard failing to run would let through — the web layer
    /// has its own guard too, but this is the load-bearing one for any caller); at least one line;
    /// quantity &gt; 0; a supplied price &gt;= 0; and each line resolves to either an existing product or a
    /// new-product request, never both (an id AND a name), never neither.
    /// </summary>
    private Error? ValidateLines()
    {
        if (purchaseDate == default)
            return Error.Custom("Intake.MissingPurchaseDate", "Enter the purchase date.");

        if (lines.Count == 0)
            return Error.Custom("Intake.NoLines", "Enter at least one line.");

        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var lineNo = i + 1;

            if (ProductStock.PostedQuantity(line.Quantity) <= 0m)
                return Error.Custom("Intake.InvalidQuantity", $"Line {lineNo}: quantity must be greater than zero.");
            if (line.Price is < 0m)
                return Error.Custom("Intake.InvalidPrice", $"Line {lineNo}: price can't be negative.");

            var isExisting = line.ProductId is not null;
            var isNew = !string.IsNullOrWhiteSpace(line.NewProductName);
            if (isExisting == isNew)
                return Error.Custom(
                    "Intake.InvalidLineProduct",
                    $"Line {lineNo}: must name either an existing product or a new product, not both or neither.");
            if (isNew && (line.NewProductDefaultUnitId is not { } defaultUnitId || defaultUnitId == Guid.Empty))
                return Error.Custom("Intake.MissingProductDefaultUnit", $"Line {lineNo}: choose a default unit for the new product.");
            if (isNew && line.NewProductDefaultLocationId is { } locationId && locationId == Guid.Empty)
                return Error.Custom("Intake.InvalidDefaultLocation", $"Line {lineNo}: choose a valid default location.");
        }

        return null;
    }
}
