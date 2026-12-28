using Microsoft.Extensions.Logging;
using Plantry.Pantry.Domain;
using Plantry.SharedKernel;
using Plantry.SharedKernel.Domain;
using Plantry.SharedKernel.Tenancy;

namespace Plantry.Pantry.Application;

// ─── Result types ─────────────────────────────────────────────────────────────

/// <summary>
/// The direction of the reconciling delta applied by <see cref="RecordCountCommand"/>.
/// <c>Up</c> means stock was added (counted &gt; recorded); <c>Down</c> means stock was consumed
/// (counted &lt; recorded); <c>NoOp</c> means the counted value matched the recorded value and no
/// journal row was written (TS-7 idempotency: a re-drive of an already-applied item yields NoOp).
/// </summary>
public enum CountDirection { Up, Down, NoOp }

/// <summary>
/// The outcome returned by <see cref="RecordCountCommand"/>. Reports the direction taken and the
/// magnitude of the applied delta (in the counted unit). On <see cref="CountDirection.Down"/>
/// when stock is insufficient, <see cref="Shortfall"/> is positive (the demand that could not be
/// satisfied from in-Location lots — the consume did not over-deduct).
/// </summary>
public sealed record RecordCountOutcome(
    CountDirection Direction,
    decimal AppliedDelta,
    decimal Shortfall);

/// <summary>
/// The per-item result within a <see cref="SaveCountsCommand"/> batch. Either succeeded with a
/// <see cref="Outcome"/> or failed with an <see cref="Error"/>. The UI uses this to surface
/// per-row success/failure so the user can retry individual failures without re-saving the rest.
/// </summary>
public sealed record CountItemResult(
    Guid ProductId,
    Guid LocationId,
    bool IsSuccess,
    RecordCountOutcome? Outcome,
    Error? FailureReason)
{
    public static CountItemResult Ok(Guid productId, Guid locationId, RecordCountOutcome outcome) =>
        new(productId, locationId, true, outcome, null);

    public static CountItemResult Fail(Guid productId, Guid locationId, Error error) =>
        new(productId, locationId, false, null, error);
}

// ─── Scalar count item (P4-4a; escape-hatch payload is P4-5) ─────────────────

/// <summary>
/// One item in a <see cref="SaveCountsCommand"/> batch — the scalar set-to-N form.
/// The escape-hatch payload (per-lot adjustments) is P4-5 and extends this type.
/// </summary>
public sealed record CountItem(
    Guid ProductId,
    Guid LocationId,
    decimal CountedValue,
    Guid CountedUnitId,
    StockReason Reason = StockReason.Correction,
    /// <summary>
    /// Optional expiry for the opening-balance lot minted when this count is an increase
    /// (plantry-4onl). Ignored when the resulting delta is zero or negative — nothing is added,
    /// so nothing to stamp. Blank/null means blank: Take Stock does NOT fall back to the
    /// product's DefaultDueDays (decision 1 — deliberately differs from the Add Stock sheet).
    /// </summary>
    DateOnly? ExpiryDate = null);

// ─── Lot escape-hatch (P4-5) ──────────────────────────────────────────────────

/// <summary>
/// One per-lot adjustment in a <see cref="SaveLotAdjustmentsCommand"/> batch (P4-5, J3).
/// Two shapes:
/// <list type="bullet">
/// <item><b>Reduce</b> — targeted <see cref="ProductStock.Consume"/> on an existing lot identified
/// by <see cref="EntryId"/>. <see cref="Amount"/> and <see cref="UnitId"/> are the quantity to
/// remove in the given unit. <see cref="Reason"/> must be a removal reason; use
/// <see cref="StockReason.Discarded"/> for the "spoiled" toggle (TS-4 / C9).</item>
/// <item><b>FoundStock</b> — <see cref="ProductStock.AddStock"/> with
/// <see cref="StockReason.Correction"/> (upward Correction per TS-4). <see cref="EntryId"/> is
/// null; <see cref="ExpiryDate"/> is the optional expiry supplied by the user.</item>
/// </list>
/// Both shapes target one (product, location) pair and run inside the same transaction as the
/// <see cref="SaveLotAdjustmentsCommand"/> for that product.
/// </summary>
public sealed record LotAdjustItem(
    /// <summary>The lot to reduce (null for found-stock additions).</summary>
    Guid? EntryId,
    /// <summary>
    /// Amount to remove (Reduce) or add (FoundStock). Must be positive; the direction is inferred
    /// from whether <see cref="EntryId"/> is null.
    /// </summary>
    decimal Amount,
    Guid UnitId,
    /// <summary>
    /// Removal reason for the Reduce shape (ignored for FoundStock). Defaults to
    /// <see cref="StockReason.Correction"/> (inventory discrepancy fix). Pass
    /// <see cref="StockReason.Discarded"/> for the spoiled toggle.
    /// </summary>
    StockReason Reason = StockReason.Correction,
    /// <summary>
    /// Optional expiry date for found-stock additions, or the corrected expiry for a Reduce item
    /// when <see cref="SetExpiry"/> is true (plantry-fyvr). Ignored for a plain Reduce
    /// (<see cref="SetExpiry"/> false).
    /// </summary>
    DateOnly? ExpiryDate = null,
    /// <summary>
    /// True when this Reduce item (<see cref="EntryId"/> set) also carries a manual expiry
    /// correction for the named lot (plantry-fyvr — the Take Stock lot panel's expiry editor).
    /// Lets a save combine a quantity reduction and an expiry fix on the same lot in one round trip;
    /// with <see cref="Amount"/> 0 it is an expiry-only correction (no quantity change). Ignored for
    /// FoundStock, where <see cref="ExpiryDate"/> is always applied.
    /// </summary>
    bool SetExpiry = false)
{
    /// <summary>True when this is a found-stock addition (no target lot); false for a lot reduce.</summary>
    public bool IsFoundStock => EntryId is null;
}

/// <summary>
/// The outcome returned for one <see cref="LotAdjustItem"/> within a
/// <see cref="SaveLotAdjustmentsCommand"/>. Either succeeded or failed with a reason.
/// </summary>
public sealed record LotAdjustResult(
    Guid? EntryId,
    bool IsSuccess,
    Error? FailureReason)
{
    public static LotAdjustResult Ok(Guid? entryId) => new(entryId, true, null);
    public static LotAdjustResult Fail(Guid? entryId, Error error) => new(entryId, false, error);
}

/// <summary>
/// The outcome of a <see cref="SaveLotAdjustmentsCommand"/> execution — whether it succeeded at
/// the product level, plus per-adjustment results for the UI to surface inline.
/// </summary>
public sealed record SaveLotAdjustmentsOutcome(
    bool IsSuccess,
    IReadOnlyList<LotAdjustResult> Results,
    Error? FailureReason = null)
{
    public static SaveLotAdjustmentsOutcome Ok(IReadOnlyList<LotAdjustResult> results) =>
        new(true, results);

    public static SaveLotAdjustmentsOutcome Fail(Error error) =>
        new(false, [], error);
}

/// <summary>
/// Applies a set of per-lot adjustments to one product's stock in one Location (P4-5, J3).
/// Runs inside a single <c>FOR UPDATE</c> transaction so all lot mutations are atomic per product.
///
/// Each <see cref="LotAdjustItem"/> is either:
/// <list type="bullet">
/// <item>A <b>Reduce</b> — targeted <see cref="ProductStock.Consume"/> on the named lot
/// (<see cref="LotAdjustItem.EntryId"/> set). Reason: Correction / Consumed / Discarded (C9).
/// Optionally paired with a manual expiry correction via <see cref="ProductStock.SetLotExpiry"/>
/// when <see cref="LotAdjustItem.SetExpiry"/> is set (plantry-fyvr); with <see cref="LotAdjustItem.Amount"/>
/// 0 it is an expiry-only correction — no quantity change at all.</item>
/// <item>A <b>FoundStock</b> addition — <see cref="ProductStock.AddStock"/> with
/// <see cref="StockReason.Correction"/> and the user-supplied optional expiry (TS-4).</item>
/// </list>
///
/// Items are processed in order; a single item failure is recorded in the result vector but does
/// not abort the remaining items. The transaction is committed after all items are processed.
/// <c>source_type = Manual</c>.
/// </summary>
public sealed class SaveLotAdjustmentsCommand(
    Guid productId,
    Guid locationId,
    IReadOnlyList<LotAdjustItem> adjustments,
    Guid userId,
    IProductStockRepository stocks,
    IProductConversionProvider conversions,
    IClock clock,
    ITenantContext tenant,
    ILogger<SaveLotAdjustmentsCommand>? logger = null)
{
    public async Task<Result<SaveLotAdjustmentsOutcome>> ExecuteAsync(CancellationToken ct = default)
    {
        if (tenant.HouseholdId is not { } householdId)
            return Error.Unauthorized;

        if (adjustments.Count == 0)
            return SaveLotAdjustmentsOutcome.Ok([]);

        var converter = await conversions.ForProductAsync(productId, ct);
        var household = HouseholdId.From(householdId);

        return await stocks.ExecuteInTransactionAsync(async innerCt =>
        {
            var stock = await stocks.FindForUpdateAsync(household, productId, innerCt);
            if (stock is null)
                return Result<SaveLotAdjustmentsOutcome>.Success(
                    SaveLotAdjustmentsOutcome.Fail(
                        Error.Custom("Inventory.NoStock", "There is no stock for this product.")));

            var results = new List<LotAdjustResult>(adjustments.Count);

            foreach (var item in adjustments)
            {
                if (item.IsFoundStock)
                {
                    // FoundStock: AddStock with Correction reason and optional expiry (TS-4).
                    if (ProductStock.PostedQuantity(item.Amount) <= 0m)
                    {
                        logger?.LogWarning("Invalid found-stock amount for product {ProductId}.", productId);
                        results.Add(LotAdjustResult.Fail(null,
                            Error.Custom("Inventory.InvalidLotAmount", "Found-stock quantity must be positive at stock precision.")));
                        continue;
                    }

                    stock.AddStock(
                        item.Amount, item.UnitId, locationId, userId, clock,
                        expiryDate: item.ExpiryDate,
                        sourceType: StockSourceType.Manual,
                        reason: StockReason.Correction);

                    results.Add(LotAdjustResult.Ok(null));
                }
                else
                {
                    // Reduce: targeted Consume on the named lot (C9), optionally paired with a
                    // manual expiry correction on the same lot (plantry-fyvr). Amount 0 is only
                    // valid when SetExpiry carries the whole item (an expiry-only correction) —
                    // otherwise there is nothing for this item to do.
                    if (item.Amount <= 0m && !item.SetExpiry)
                    {
                        results.Add(LotAdjustResult.Fail(item.EntryId,
                            Error.Custom("Inventory.InvalidLotAmount", "Reduce quantity must be positive.")));
                        continue;
                    }

                    // Expiry correction runs BEFORE the quantity Consume (plantry-fyvr FIX pass 1):
                    // Consume can deplete the lot (IsActive requires Quantity > 0), and a depleted
                    // lot fails SetLotExpiry's active-lot guard. Running SetExpiry first means an
                    // expiry failure short-circuits before any quantity change, and a downstream
                    // Consume failure leaves only the user's explicit (and idempotently
                    // re-postable) date correction applied — never a silently-committed reduce
                    // reported back to the client as a failure.
                    if (item.SetExpiry)
                    {
                        var expiryResult = stock.SetLotExpiry(
                            StockEntryId.From(item.EntryId!.Value), item.ExpiryDate, clock);

                        if (expiryResult.IsFailure)
                        {
                            logger?.LogWarning(
                                "SaveLotAdjustments expiry correction rejected for product {ProductId}, entry {EntryId}. Error: {ErrorCode}.",
                                productId, item.EntryId, expiryResult.Error.Code);
                            results.Add(LotAdjustResult.Fail(item.EntryId, expiryResult.Error));
                            continue;
                        }
                    }

                    if (item.Amount > 0m)
                    {
                        var consumeReason = item.Reason.IsRemoval() ? item.Reason : StockReason.Correction;
                        var outcome = stock.Consume(
                            item.Amount, item.UnitId, consumeReason, converter, userId, clock,
                            sourceType: StockSourceType.Manual,
                            targetEntry: StockEntryId.From(item.EntryId!.Value));

                        if (outcome.IsFailure)
                        {
                            logger?.LogWarning(
                                "SaveLotAdjustments reduce rejected for product {ProductId}, entry {EntryId}. Error: {ErrorCode}.",
                                productId, item.EntryId, outcome.Error.Code);
                            results.Add(LotAdjustResult.Fail(item.EntryId, outcome.Error));
                            continue;
                        }
                    }

                    results.Add(LotAdjustResult.Ok(item.EntryId));
                }
            }

            await stocks.SaveChangesAsync(innerCt);

            logger?.LogInformation(
                "SaveLotAdjustments applied {SuccessCount} of {ItemCount} lot adjustments for product {ProductId} at location {LocationId} ({ExpiryCorrectionCount} expiry corrections).",
                results.Count(r => r.IsSuccess), adjustments.Count, productId, locationId,
                adjustments.Count(a => !a.IsFoundStock && a.SetExpiry));

            return Result<SaveLotAdjustmentsOutcome>.Success(SaveLotAdjustmentsOutcome.Ok(results));
        }, ct);
    }
}

// ─── RecordCountCommand ───────────────────────────────────────────────────────

/// <summary>
/// The per-item reconcile command for a Take Stock walk (P4-4a, J2/J4). Loads the
/// <see cref="ProductStock"/> root <c>FOR UPDATE</c>, recomputes the recorded sum at
/// <paramref name="locationId"/> in the counted unit (TS-5), computes the
/// <c>delta = countedValue − recorded</c>, and dispatches <see cref="ProductStock.AddStock"/>
/// (positive delta / <see cref="CountDirection.Up"/>), <see cref="ProductStock.Consume"/>
/// (negative delta / <see cref="CountDirection.Down"/>), or a no-op
/// (<see cref="CountDirection.NoOp"/>). One aggregate, one transaction (TS-6).
///
/// Idempotent by construction (TS-7): re-driving with the same counted value recomputes
/// <c>recorded</c> against current stock, so an already-applied item yields <c>delta == 0</c>
/// (NoOp). No <c>sourceLineRef</c> token needed.
///
/// <c>source_type = Manual</c>. Depends on P4-1 (<see cref="ProductStock.AddStock"/> reason +
/// <see cref="ProductStock.Consume"/> locationId filter).
/// </summary>
public sealed class RecordCountCommand(
    Guid productId,
    Guid locationId,
    decimal countedValue,
    Guid countedUnitId,
    StockReason reason,
    Guid userId,
    IProductStockRepository stocks,
    IProductConversionProvider conversions,
    IClock clock,
    ITenantContext tenant,
    /// <summary>
    /// Optional expiry stamped on the opening-balance lot minted when the resulting delta is an
    /// increase (plantry-4onl). Unused on a Down or NoOp outcome — see <see cref="CountItem.ExpiryDate"/>.
    /// </summary>
    DateOnly? expiryDate = null,
    ILogger<RecordCountCommand>? logger = null)
{
    public async Task<Result<RecordCountOutcome>> ExecuteAsync(CancellationToken ct = default)
    {
        try
        {
            var result = await ReconcileAsync(ct);
            if (result.IsFailure)
                logger?.LogWarning("Count rejected for product {ProductId} at location {LocationId}. Error: {ErrorCode}.",
                    productId, locationId, result.Error.Code);
            else if (result.Value.Direction != CountDirection.NoOp)
                logger?.LogInformation(
                    "Count posted for product {ProductId} at location {LocationId}. Direction: {Direction}, applied: {AppliedDelta} in unit {UnitId}.",
                    productId, locationId, result.Value.Direction, result.Value.AppliedDelta, countedUnitId);
            return result;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger?.LogError(ex, "Count failed for product {ProductId} at location {LocationId}.", productId, locationId);
            throw;
        }
    }

    private async Task<Result<RecordCountOutcome>> ReconcileAsync(CancellationToken ct)
    {
        if (tenant.HouseholdId is not { } householdId)
            return Error.Unauthorized;

        if (countedValue < 0m)
            return Error.Custom("Inventory.InvalidCountedValue", "Counted value must be zero or positive.");

        // Reason must be a removal reason when the delta goes down (Correction/Consumed/Discarded)
        // OR Correction when the delta goes up. We validate up-front that it is not Purchase,
        // because Purchase is not a valid reconcile reason in any direction.
        if (reason == StockReason.Purchase)
            return Error.Custom("Inventory.InvalidCountReason", "A Take Stock count cannot use the Purchase reason; use Correction, Consumed, or Discarded.");

        var converter = await conversions.ForProductAsync(productId, ct);
        var household = HouseholdId.From(householdId);

        return await stocks.ExecuteInTransactionAsync(async innerCt =>
        {
            var stock = await stocks.FindForUpdateAsync(household, productId, innerCt);

            // First-ever stock for this product — recorded is 0. Any positive count mints the root
            // with a Correction lot regardless of the caller's reason (Up is always Correction; see
            // ApplyDeltaAsync for the same invariant on the existing-stock path). A zero count is a
            // NoOp (nothing to reconcile; no root created).
            if (stock is null)
            {
                var posted = ProductStock.PostedQuantity(countedValue);
                if (posted == 0m)
                    return new RecordCountOutcome(CountDirection.NoOp, 0m, 0m);

                stock = ProductStock.Start(household, productId, clock);
                stock.AddStock(
                    posted, countedUnitId, locationId, userId, clock,
                    expiryDate: expiryDate,
                    sourceType: StockSourceType.Manual, reason: StockReason.Correction);

                if (!await stocks.TryAddAndSaveAsync(stock, innerCt))
                {
                    // Concurrent first-ever-stock race — another request won the insert.
                    // Reload under the FOR UPDATE lock and fall through to the delta path.
                    stock = (await stocks.FindForUpdateAsync(household, productId, innerCt))!;
                    return await ApplyDeltaAsync(stock, converter, innerCt);
                }

                return new RecordCountOutcome(CountDirection.Up, posted, 0m);
            }

            return await ApplyDeltaAsync(stock, converter, innerCt);
        }, ct);
    }

    private async Task<Result<RecordCountOutcome>> ApplyDeltaAsync(
        ProductStock stock, IQuantityConverter converter, CancellationToken ct)
    {
        // TS-5: compute the recorded sum at locationId in the counted unit.
        var lots = stock.ActiveLotsFefo().Where(lot => lot.LocationId == locationId).ToList();
        var recorded = 0m;
        foreach (var lot in lots)
        {
            var inCounted = converter.Convert(lot.Quantity, lot.UnitId, countedUnitId);
            if (inCounted.IsFailure)
                return inCounted.Error;
            recorded += inCounted.Value;
        }

        // Keep a converted count at full precision until it reaches the lot unit.
        var convertedLot = lots.FirstOrDefault(lot => lot.UnitId != countedUnitId);
        var target = convertedLot is null ? ProductStock.PostedQuantity(countedValue) : countedValue;
        var delta = target - recorded;
        if (delta > 0m)
        {
            var addition = ResolveAddition(delta, convertedLot, converter);
            if (addition.IsFailure)
                return addition.Error;
            delta = addition.Value;
        }

        if (delta == 0m)
            return new RecordCountOutcome(CountDirection.NoOp, 0m, 0m);

        if (delta > 0m)
        {
            // Up — add a new opening-balance lot (TS-2/TS-4). Correction is the only valid
            // addition reason for Take Stock; ignore the caller's reason (which may be
            // Consumed/Discarded) because those are removal reasons only.
            stock.AddStock(
                delta, countedUnitId, locationId, userId, clock,
                expiryDate: expiryDate,
                sourceType: StockSourceType.Manual, reason: StockReason.Correction);
            await stocks.SaveChangesAsync(ct);
            return new RecordCountOutcome(CountDirection.Up, delta, 0m);
        }
        else
        {
            // Down — consume the absolute delta, location-scoped FEFO (TS-3).
            var consumeAmount = Math.Abs(delta);
            // Removal reason: use caller's reason (Correction/Consumed/Discarded).
            // If the caller passed a non-removal reason, fall back to Correction.
            var consumeReason = reason.IsRemoval() ? reason : StockReason.Correction;

            var outcome = stock.Consume(
                consumeAmount, countedUnitId, consumeReason, converter, userId, clock,
                sourceType: StockSourceType.Manual, locationId: locationId, countTarget: target);

            if (outcome.IsFailure)
                return outcome.Error;

            if (!outcome.Value.ConsumedStock && !outcome.Value.HasShortfall)
                return new RecordCountOutcome(CountDirection.NoOp, 0m, 0m);

            // When the final deduction depletes its lot, the next FEFO lot may
            // have a different precision. Resolve the remainder as a retry would.
            var applied = outcome.Value.AppliedAmount;
            var residual = target - (recorded - applied);
            if (residual > 0m)
            {
                var nextConverted = lots.FirstOrDefault(lot => lot.IsActive && lot.UnitId != countedUnitId);
                var remainder = ResolveAddition(residual, nextConverted, converter);
                if (remainder.IsFailure)
                    return remainder.Error;
                if (remainder.Value > 0m)
                {
                    stock.AddStock(remainder.Value, countedUnitId, locationId, userId, clock,
                        sourceType: StockSourceType.Manual, reason: StockReason.Correction);
                    applied -= remainder.Value;
                }
            }

            await stocks.SaveChangesAsync(ct);
            return new RecordCountOutcome(CountDirection.Down, applied, outcome.Value.ShortfallAmount);
        }
    }

    private Result<decimal> ResolveAddition(decimal delta, StockEntry? convertedLot, IQuantityConverter converter)
    {
        var posted = ProductStock.PostedQuantity(delta);
        if (posted == 0m || convertedLot is null)
            return posted;

        // A new counted-unit lot can lead FEFO on retry. Keep the same
        // conversion boundary even when the counted unit comes first.
        var projected = converter.Convert(delta, countedUnitId, convertedLot.UnitId);
        if (projected.IsFailure)
            return projected.Error;
        if (ProductStock.PostedQuantity(convertedLot.Quantity + projected.Value) == convertedLot.Quantity)
            return 0m;

        // Avoid an overshoot that the first converted lot could deduct.
        if (posted > delta)
        {
            var excess = converter.Convert(posted - delta, countedUnitId, convertedLot.UnitId);
            if (excess.IsFailure)
                return excess.Error;
            if (ProductStock.PostedQuantity(convertedLot.Quantity - excess.Value) < convertedLot.Quantity)
                return decimal.Round(delta, 6, MidpointRounding.ToZero);
        }

        return posted;
    }
}

// ─── AddCountedItemCommand ────────────────────────────────────────────────────

/// <summary>
/// Inline-add command for the Take Stock walk (P4-7, J5, C8). Creates a new tracked product via
/// the <see cref="ITakeStockCatalogWriter"/> write port and immediately records its opening-balance
/// <see cref="StockReason.Correction"/> via <see cref="RecordCountCommand"/>.
///
/// <para>The caller is responsible for deduplication (search-first): this command is the
/// <em>no-match</em> path. If Catalog already has a product with the given name,
/// <see cref="ITakeStockCatalogWriter.CreateTrackedProductAsync"/> throws and this command
/// surfaces the error to the UI — the search-first step makes this uncommon.</para>
///
/// <para>The opening-balance count is a positive <see cref="StockReason.Correction"/> (C8).
/// A zero count skips the <see cref="RecordCountCommand"/> call and leaves the product
/// registered in Catalog but with no stock yet.</para>
/// </summary>
public sealed class AddCountedItemCommand(
    string name,
    Guid defaultUnitId,
    Guid locationId,
    decimal countedValue,
    Guid countedUnitId,
    Guid userId,
    ITakeStockCatalogWriter writer,
    IProductStockRepository stocks,
    IProductConversionProvider conversions,
    IClock clock,
    ITenantContext tenant,
    Guid? categoryId = null,
    /// <summary>Optional Catalog default location; the walk location remains the opening-lot location.</summary>
    Guid? defaultLocationId = null,
    /// <summary>Optional expiry for the opening-balance lot (plantry-4onl).</summary>
    DateOnly? expiryDate = null,
    /// <summary>
    /// Conversion factor (1 countedUnitId = factor defaultUnitId) supplied by the caller after the
    /// unit-convertibility gate in <c>OnPostAddItemAsync</c> (plantry-bxzh) reported
    /// <c>needsConversion</c> for a counted unit with no path to <paramref name="defaultUnitId"/>.
    /// Persisted via <see cref="ITakeStockCatalogWriter.AddConversionAsync"/> once the product
    /// exists, BEFORE the opening count is recorded — order matters, since
    /// <see cref="RecordCountCommand"/> needs the conversion in place to accept the counted unit.
    /// </summary>
    decimal? conversionFactor = null,
    ILogger<AddCountedItemCommand>? logger = null,
    ILogger<RecordCountCommand>? countLogger = null)
{
    /// <summary>
    /// Creates the tracked product and records the opening-balance count.
    /// Returns the new product id on success so the UI can add the item to the working set.
    /// </summary>
    public async Task<Result<Guid>> ExecuteAsync(CancellationToken ct = default)
    {
        if (tenant.HouseholdId is null)
            return Error.Unauthorized;

        // Step 1 — create the tracked product with the current walk location as default.
        Guid productId;
        try
        {
            productId = await writer.CreateTrackedProductAsync(name, defaultUnitId, categoryId, defaultLocationId, ct);
        }
        catch (InvalidOperationException ex)
        {
            // Surface the Catalog rejection inline (duplicate name, unknown unit, etc.).
            logger?.LogWarning(ex,
                "AddCountedItem create failed for product '{ProductName}' at location {LocationId}.",
                name, locationId);
            return Error.Custom("Inventory.InlineAddFailed", ex.Message);
        }

        // Step 1b — persist the user-supplied conversion factor before recording the count
        // (plantry-bxzh). Only relevant when the counted unit differs from the product's default.
        if (conversionFactor is { } factor && countedUnitId != defaultUnitId)
        {
            try
            {
                await writer.AddConversionAsync(productId, countedUnitId, defaultUnitId, factor, ct);
            }
            // ArgumentException (e.g. ProductConversion.Create's factor guard throwing
            // ArgumentOutOfRangeException) alongside the usual Catalog-rejection
            // InvalidOperationException — a caller-supplied factor can be structurally invalid in
            // ways the page-handler gate does not fully pre-validate (plantry-bxzh FIX pass 2),
            // and an uncaught exception here would surface as an unhandled 500 behind an
            // already-created product.
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            {
                logger?.LogWarning(ex,
                    "AddCountedItem conversion persist failed for product {ProductId} ({FromUnitId}→{ToUnitId}) at location {LocationId}.",
                    productId, countedUnitId, defaultUnitId, locationId);
                return Error.Custom("Inventory.InlineAddFailed", ex.Message);
            }
        }

        // Step 2 — record the opening-balance Correction for a positive count (C8).
        // A zero count is valid (register the product but don't add stock yet).
        if (countedValue > 0m)
        {
            var countCmd = new RecordCountCommand(
                productId, locationId, countedValue, countedUnitId,
                StockReason.Correction, userId, stocks, conversions, clock, tenant,
                expiryDate: expiryDate, logger: countLogger);

            var countResult = await countCmd.ExecuteAsync(ct);
            if (countResult.IsFailure)
                return countResult.Error;
        }

        return productId;
    }
}

// ─── SaveCountsCommand ────────────────────────────────────────────────────────

/// <summary>
/// Batch orchestration for a Take Stock save (P4-4a, J4). Runs one
/// <see cref="RecordCountCommand"/> per item in its own independent transaction (TS-6) and
/// returns a per-item result vector. One item's failure does not roll back the others — each
/// committed count is independent truth. The UI uses the vector to surface per-row
/// success/failure for selective retry.
/// </summary>
public sealed class SaveCountsCommand(
    IReadOnlyList<CountItem> items,
    Guid userId,
    IProductStockRepository stocks,
    IProductConversionProvider conversions,
    IClock clock,
    ITenantContext tenant,
    ILogger<RecordCountCommand>? countLogger = null)
{
    public async Task<Result<IReadOnlyList<CountItemResult>>> ExecuteAsync(CancellationToken ct = default)
    {
        if (tenant.HouseholdId is null)
            return Error.Unauthorized;

        var results = new List<CountItemResult>(items.Count);

        foreach (var item in items)
        {
            var cmd = new RecordCountCommand(
                item.ProductId,
                item.LocationId,
                item.CountedValue,
                item.CountedUnitId,
                item.Reason,
                userId,
                stocks,
                conversions,
                clock,
                tenant,
                expiryDate: item.ExpiryDate, logger: countLogger);

            var result = await cmd.ExecuteAsync(ct);

            results.Add(result.IsSuccess
                ? CountItemResult.Ok(item.ProductId, item.LocationId, result.Value)
                : CountItemResult.Fail(item.ProductId, item.LocationId, result.Error));
        }

        return Result<IReadOnlyList<CountItemResult>>.Success(results);
    }
}
