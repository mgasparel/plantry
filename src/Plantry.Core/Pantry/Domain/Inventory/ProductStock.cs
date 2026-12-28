using Plantry.SharedKernel;
using Plantry.SharedKernel.Domain;

namespace Plantry.Pantry.Domain;

/// <summary>
/// A household product's working set of lots and movements. The repository locks the
/// catalog product before a write and each lot carries its own optimistic concurrency token.
///
/// All stock removal flows through the single <see cref="Consume"/> primitive (ADR-011); intake
/// flows through <see cref="AddStock"/>. <see cref="MarkOpened"/>/<see cref="UnmarkOpened"/>
/// (plantry-1le6) are the "opened" transitions; <see cref="Transfer"/> (plantry-6owm) is the
/// location/freeze/thaw transition.
/// </summary>
public sealed class ProductStock : AggregateRoot<ProductStockId>
{
    public HouseholdId HouseholdId { get; private set; }
    public Guid ProductId { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    // The low-stock threshold used to live here (LowStockThreshold/IsRunningLow/SetLowStockThreshold).
    // It moved to the Inventory-context LowStockRule record (plantry-oh27.1) so a threshold can target
    // a parent product without a parent ever owning a ProductStock — ProductStock remains leaf-only
    // and gains nothing.

    private readonly List<StockEntry> _entries = [];
    private readonly List<StockMovement> _journal = [];
    public IReadOnlyList<StockEntry> Entries => _entries.AsReadOnly();
    public IReadOnlyList<StockMovement> Journal => _journal.AsReadOnly();

    /// <summary>Preserve the complete journal for history, excluding reversed deductions from consumption.</summary>
    internal IEnumerable<StockMovement> UnreversedMovements()
    {
        var reversed = _journal.Where(j => j.ReversesJournalEntryId is not null)
            .Select(j => j.ReversesJournalEntryId!.Value).ToHashSet();
        return _journal.Where(j => !reversed.Contains(j.Id));
    }

    internal decimal? ConsumedFrom(StockEntry lot)
    {
        // A historical posting in another unit cannot establish an amendment floor.
        if (_journal.Any(j => j.StockEntryId == lot.Id && j.UnitId != lot.UnitId))
            return null;

        return UnreversedMovements()
            .Where(j => j.StockEntryId == lot.Id && j.Reason != StockReason.Amendment && j.Delta < 0m)
            .Sum(j => -j.Delta);
    }

    private ProductStock() { } // EF

    private ProductStock(HouseholdId householdId, Guid productId, DateTimeOffset now)
    {
        HouseholdId = householdId;
        ProductId = productId;
        Id = new ProductStockId(householdId.Value, productId);
        CreatedAt = now;
        UpdatedAt = now;
    }

    internal static decimal PostedQuantity(decimal quantity) =>
        decimal.Round(quantity, 6, MidpointRounding.AwayFromZero);

    // Legacy movements can carry the complete token without known provenance.
    // Matching a token is a write safeguard and never supplies a missing source.
    private IEnumerable<StockMovement> TokenMovements(Guid? sourceRef, Guid token, StockSourceType? sourceType) =>
        _journal.Where(j => j.SourceLineRef == token && j.SourceRef == sourceRef
            && (j.SourceType == sourceType || j.SourceType is null));

    /// <summary>Begins tracking stock for a product in a household (no lots yet).</summary>
    public static ProductStock Start(HouseholdId householdId, Guid productId, IClock clock) =>
        new(householdId, productId, clock.UtcNow);

    /// <summary>The lots that can still be consumed, in FEFO order (the order <see cref="Consume"/> uses).</summary>
    public IEnumerable<StockEntry> ActiveLotsFefo() => OrderFefo(_entries.Where(e => e.IsActive));

    /// <summary>
    /// FEFO total order (inventory.md resolved-call #3): soonest expiry first, <b>nulls last</b>
    /// (null = "no expiry", consumed last — not "unknown"), then <c>created_at</c>, then
    /// <c>entry_id</c> so the order is total and deterministic even for lots that share an expiry
    /// and creation instant (e.g. a bulk intake commit).
    /// </summary>
    internal static IEnumerable<StockEntry> OrderFefo(IEnumerable<StockEntry> lots) =>
        lots
            .OrderBy(e => e.ExpiryDate is null)          // false (0) before true (1) ⇒ nulls last
            .ThenBy(e => e.ExpiryDate ?? DateOnly.MaxValue)
            .ThenBy(e => e.CreatedAt)
            .ThenBy(e => e.Id.Value);

    /// <summary>
    /// Records intake of a new lot (DM-11/13): creates a <see cref="StockEntry"/> and appends a
    /// positive journal row. The <paramref name="reason"/> defaults to <c>Purchase</c> (normal
    /// intake) but may be <c>Correction</c> when Take Stock discovers more stock than recorded
    /// (Phase 4 / P4-1, TS-2/C8), or <c>Cook</c> (plantry-a45c) when the yield-on-cook adapter
    /// records a recipe-produced leftover. Only reasons that pass <see cref="StockReasonExtensions.IsAddition"/>
    /// are permitted; passing a removal reason throws <see cref="ArgumentException"/>.
    /// <paramref name="expiryDate"/> is already materialized by the caller (the expiry-default
    /// chain runs at the page/application boundary).
    /// </summary>
    public StockEntry AddStock(
        decimal quantity, Guid unitId, Guid locationId, Guid userId, IClock clock,
        Guid? skuId = null, DateOnly? expiryDate = null, DateOnly? purchasedAt = null,
        StockSourceType sourceType = StockSourceType.Manual, Guid? sourceRef = null,
        StockReason reason = StockReason.Purchase, Guid? sourceLineRef = null, Guid? purchaseAllocationId = null)
    {
        if (quantity <= 0m)
            throw new ArgumentOutOfRangeException(nameof(quantity), "Intake quantity must be positive.");
        if (!reason.IsAddition())
            throw new ArgumentException($"AddStock cannot record a {reason} reason; only Purchase, Correction, or Cook are addition reasons.", nameof(reason));

        // Idempotency short-circuit (yield-on-cook, plantry-854a) — the ADD counterpart to the Consume
        // guard (plantry-292a / plantry-fks). When a sourceLineRef token is supplied and any journal row
        // already carries this (sourceRef, sourceLineRef) pair, the lot was already added by the original
        // produce — return the existing lot without adding a second one. This lets ReconcilePendingCooks
        // re-drive a Pending produce line after an interrupted cook without double-adding stock. Both
        // dimensions are required: sourceLineRef alone is not unique across cooks, so sourceRef (the
        // CookEvent id) scopes the check, matching the (household_id, source_ref, source_line_ref) index.
        // Callers with no token (manual/intake add) pass null and are unaffected.
        if (sourceLineRef is { } token)
        {
            // Early cook yields could carry the Purchase reason, including zero postings.
            var priorRow = TokenMovements(sourceRef, token, sourceType)
                .FirstOrDefault(j => j.Delta >= 0m && (j.Reason == reason
                    || (reason == StockReason.Cook && j.Reason == StockReason.Purchase)));
            if (priorRow is not null)
            {
                var existing = _entries.FirstOrDefault(e => e.Id == priorRow.StockEntryId);
                if (existing is not null)
                    return existing; // no-op: this produce already added its lot
            }
        }

        if (purchaseAllocationId is not null && (reason != StockReason.Purchase || sourceType != StockSourceType.Intake || sourceRef is null))
            throw new ArgumentException("Only an Intake purchase can link an allocation.", nameof(purchaseAllocationId));

        quantity = PostedQuantity(quantity);
        if (quantity == 0m)
            throw new ArgumentOutOfRangeException(nameof(quantity), "Intake quantity is below stock precision.");
        var now = clock.UtcNow;
        var entry = StockEntry.Create(HouseholdId, ProductId, skuId, quantity, unitId, locationId, expiryDate, purchasedAt, now);
        _entries.Add(entry);
        _journal.Add(StockMovement.Record(
            HouseholdId, ProductId, entry.Id, +quantity, unitId,
            reason, sourceType, sourceRef, sourceLineRef: sourceLineRef, now, userId, purchaseAllocationId));
        UpdatedAt = now;
        return entry;
    }

    /// <summary>
    /// <para>Note: the low-stock check that used to run here against <c>IsRunningLow</c> was moved to the
    /// caller (<c>ConsumeStockCommand</c>), which now looks up a <see cref="LowStockRule"/> instead
    /// (plantry-oh27.1) — this primitive itself never touched the threshold.</para>
    /// The single consumption primitive (ADR-011). Converts <paramref name="amount"/> from
    /// <paramref name="unitId"/> into each lot's unit, deducts FEFO across lots (or only
    /// <paramref name="targetEntry"/> when set — "this carton is empty/spoiled"), writes one signed
    /// removal journal row per lot touched, and reports any <see cref="ConsumeOutcome.ShortfallAmount"/>.
    ///
    /// When <paramref name="locationId"/> is supplied, FEFO is scoped to lots in that Location only —
    /// lots in other Locations are invisible to this consume (Phase 4 / P4-1, TS-3). When null,
    /// FEFO runs across all active lots (existing behaviour).
    ///
    /// Conversion is resolved in a planning pass <b>before</b> any lot is mutated, so an unresolvable
    /// unit fails loudly with the <see cref="IQuantityConverter"/>'s <see cref="Error"/> and leaves
    /// the aggregate untouched. Never over-deducts.
    ///
    /// When <paramref name="sourceLineRef"/> is supplied alongside <paramref name="sourceRef"/>,
    /// the method first checks whether any existing journal row already carries the
    /// (<paramref name="sourceRef"/>, <paramref name="sourceLineRef"/>) pair. If so, it
    /// short-circuits to a no-op without mutating any lot or writing any journal row — this is the
    /// idempotency guarantee (plantry-292a / plantry-fks). Both dimensions are required: a
    /// <paramref name="sourceLineRef"/> alone is not unique across cooks (the same ingredient id
    /// recurs in every cook of a recipe), so <paramref name="sourceRef"/> (the CookEvent id)
    /// scopes the check to one cook. Instead of returning zero shortfall, the short-circuit
    /// recomputes the original shortfall from the matching journal rows so that
    /// <c>ReconcilePendingCooks</c> preserves real partial shortfalls on re-drive.
    ///
    /// <para><b>Auto-open (plantry-1le6 rule 5, gated to <see cref="StockReason.Consumed"/> per
    /// plantry-3gyb):</b> every lot this call deducts from without fully depleting — i.e. a partial
    /// deduction — is flipped open if it was still sealed, applying the same clamp
    /// <see cref="MarkOpened"/> uses (<paramref name="dueDaysAfterOpening"/> resolved by the caller,
    /// since Inventory must not reach into Catalog). This only fires when <paramref name="reason"/>
    /// is <see cref="StockReason.Consumed"/> — the opened-lot flag exists solely to drive
    /// after-opening expiry tracking, and only genuine consumption ("I used part of this, so the
    /// package is now open") should shorten a lot's remaining life. A <see cref="StockReason.Correction"/>
    /// (a miscount), a <see cref="StockReason.Discarded"/> (you're throwing it out — you no longer
    /// care about its expiry), or an <see cref="StockReason.Amendment"/> (retroactive purchase-qty
    /// fix) do NOT mean the package was opened, so they never auto-open. A lot deducted to zero is
    /// left alone (nothing left to expire); an already-open lot is left alone (no re-fire). This
    /// runs for every caller of this single primitive — manual consume, Cook, Meal Plan Eat, Take
    /// Stock's targeted reduce — not just the UI's Consume sheet, per ADR-011's "one primitive"
    /// discipline. Reported back via <see cref="ConsumeOutcome.AutoOpened"/>.</para>
    /// </summary>
    public Result<ConsumeOutcome> Consume(
        decimal amount, Guid unitId, StockReason reason, IQuantityConverter converter,
        Guid userId, IClock clock, Guid? sourceRef = null, StockSourceType? sourceType = null,
        StockEntryId? targetEntry = null, Guid? sourceLineRef = null, Guid? locationId = null,
        int? dueDaysAfterOpening = null, decimal? countTarget = null)
    {
        if (amount <= 0m)
            return Error.Custom("Inventory.InvalidConsumeAmount", "Consume amount must be positive.");
        if (!reason.IsRemoval())
            return Error.Custom("Inventory.InvalidConsumeReason", "Consume cannot record a Purchase; use AddStock.");

        // Idempotency short-circuit (plantry-292a / plantry-fks fix 2): if any journal row already
        // carries this (sourceRef, sourceLineRef) pair, the consume was already applied — return a
        // no-op outcome without mutating any lot. Both dimensions are required: sourceLineRef alone
        // is not unique across cooks (a recipe's ingredient appears in every cook), so we scope by
        // sourceRef (the CookEvent id) as well, matching the (household_id, source_ref,
        // source_line_ref) durable index.
        //
        // Shortfall recompute (plantry-fks fix 1): instead of returning 0, compute the shortfall the
        // original consume recorded — i.e. what was REQUESTED minus the sum of the journal rows that
        // came from that consume (summed in the request unit, which is unitId here). This preserves
        // the real partial shortfall when ReconcilePendingCooks re-drives a line whose consume
        // already committed.
        if (sourceLineRef is { } token)
        {
            var priorRows = TokenMovements(sourceRef, token, sourceType)
                .Where(j => j.Reason == reason && j.Delta <= 0m)
                .ToList();
            if (priorRows.Count > 0)
            {
                // Each prior row's Delta is in the lot's unit; convert back to the request unit to
                // reconstruct what was actually deducted. The sum of Abs(Delta) in request-unit
                // terms is the satisfied portion; shortfall = amount − satisfied.
                // If conversion is unavailable for any row the prior rows must have been in the
                // same unit (same-unit consume), so we fall back to summing the deltas directly.
                // Either way we never over-estimate the shortfall.
                var satisfied = 0m;
                foreach (var row in priorRows)
                {
                    var converted = converter.Convert(Math.Abs(row.Delta), row.UnitId, unitId);
                    satisfied += converted.IsSuccess ? converted.Value : Math.Abs(row.Delta);
                }
                // Only evidence recorded at posting distinguishes a covered rounding
                // residual from a real shortage. Keep the original calculation for legacy rows.
                var recomputedShortfall = priorRows.Any(row => row.RequestCovered == true)
                    ? 0m
                    : Math.Max(0m, amount - satisfied);
                return new ConsumeOutcome([], recomputedShortfall, unitId, [])
                {
                    ReplayedDeduction = priorRows.Any(row => row.Delta < 0m),
                    AppliedAmount = satisfied,
                };
            }
        }

        // Build the candidate set: named lot (targeted consume) → location-scoped FEFO → global FEFO.
        IEnumerable<StockEntry> activeLots = _entries.Where(e => e.IsActive);
        if (locationId is { } loc)
            activeLots = activeLots.Where(e => e.LocationId == loc);

        var candidates = targetEntry is { } target
            ? activeLots.Where(e => e.Id == target).ToList()
            : OrderFefo(activeLots).ToList();

        if (targetEntry is { } missing && candidates.Count == 0)
            return Error.Custom("Inventory.LotNotFound", $"No active lot '{missing}' to consume from.");

        // Planning pass — resolve conversions and decide the per-lot split without mutating anything.
        var plan = new List<(StockEntry Lot, decimal TakeInLotUnit, decimal TakeInRequestUnit)>();
        var remaining = amount; // in the requested unit
        for (var index = 0; index < candidates.Count && remaining > 0m; index++)
        {
            var lot = candidates[index];

            var neededInLot = converter.Convert(remaining, unitId, lot.UnitId);
            if (neededInLot.IsFailure) return neededInLot.Error;

            var coversRequest = lot.Quantity >= neededInLot.Value;
            var takeInLot = lot.Quantity;
            if (coversRequest)
            {
                takeInLot = PostedQuantity(neededInLot.Value);
                if (countTarget is { } balance)
                {
                    // Convert the absolute target for this lot. Subtracting a converted
                    // deduction from its balance can move a repeating ratio across a midpoint.
                    for (var next = index + 1; next < candidates.Count; next++)
                    {
                        var survivor = candidates[next];
                        var converted = converter.Convert(survivor.Quantity, survivor.UnitId, unitId);
                        if (converted.IsFailure) return converted.Error;
                        balance -= converted.Value;
                    }
                    var lotTarget = converter.Convert(Math.Max(0m, balance), unitId, lot.UnitId);
                    if (lotTarget.IsFailure) return lotTarget.Error;
                    takeInLot = lot.Quantity - Math.Min(lot.Quantity, PostedQuantity(lotTarget.Value));
                }
            }
            if (takeInLot == 0m)
            {
                remaining = 0m;
                break;
            }

            var takeInRequest = converter.Convert(takeInLot, lot.UnitId, unitId);
            if (takeInRequest.IsFailure) return takeInRequest.Error;

            plan.Add((lot, takeInLot, takeInRequest.Value));
            remaining = coversRequest ? 0m : remaining - takeInRequest.Value;
        }

        // Apply pass — mutate lots and append journal rows.
        var now = clock.UtcNow;
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var deductions = new List<LotDeduction>(plan.Count);
        var autoOpened = new List<MarkOpenedOutcome>();
        foreach (var (lot, takeInLot, _) in plan)
        {
            var wasSealed = !lot.IsOpen;
            lot.Deduct(takeInLot, clock);
            _journal.Add(StockMovement.Record(
                HouseholdId, ProductId, lot.Id, -takeInLot, lot.UnitId,
                reason, sourceType, sourceRef, sourceLineRef, now, userId,
                requestCovered: sourceLineRef is null ? null : remaining <= 0m));
            deductions.Add(new LotDeduction(lot.Id, takeInLot, lot.UnitId));

            // Rule 5 (gated to Consumed per plantry-3gyb): a partial deduction from a still-sealed
            // lot auto-opens it only when the reason is genuine consumption; a lot deducted to zero
            // is skipped (nothing left to expire) and an already-open lot never re-fires. Correction,
            // Discarded, and Amendment reduces never auto-open — they don't mean the package was
            // opened.
            if (wasSealed && lot.IsActive && reason == StockReason.Consumed)
            {
                lot.MarkOpen(dueDaysAfterOpening is { } days ? today.AddDays(days) : null, clock);
                autoOpened.Add(new MarkOpenedOutcome(lot.Id, lot.ExpiryDate, DefaultApplied: dueDaysAfterOpening is not null));
            }
        }

        if (plan.Count > 0) UpdatedAt = now;

        var shortfall = remaining > 0m ? remaining : 0m;
        return new ConsumeOutcome(deductions, shortfall, unitId, autoOpened)
        {
            AppliedAmount = plan.Sum(item => item.TakeInRequestUnit),
        };
    }

    /// <summary>
    /// Marks a sealed lot as opened (plantry-1le6 UI spec §1) — flips <see cref="StockEntry.IsOpen"/>
    /// and recomputes its expiry anchored at today (DM-11 materialize-at-event-time), via
    /// the lot’s opening limit. Not consumption (rule 6): writes no journal row and changes no
    /// quantity. <paramref name="dueDaysAfterOpening"/> is the product's already-resolved after-opening
    /// default (Catalog fact resolved by the caller — Inventory must not reach into Catalog); null means
    /// no default is configured anywhere, so the flag flips but the expiry is left untouched (rule 4).
    /// </summary>
    public Result<MarkOpenedOutcome> MarkOpened(StockEntryId entryId, int? dueDaysAfterOpening, IClock clock)
    {
        var lot = _entries.FirstOrDefault(e => e.Id == entryId);
        if (lot is null)
            return Error.Custom("Inventory.LotNotFound", $"No lot '{entryId}' to mark opened.");
        if (!lot.IsActive)
            return Error.Custom("Inventory.LotNotActive", "A depleted lot cannot be marked opened.");
        if (lot.IsOpen)
            return Error.Custom("Inventory.LotAlreadyOpen", "This lot is already marked opened.");

        var today = DateOnly.FromDateTime(clock.UtcNow.UtcDateTime);
        lot.MarkOpen(dueDaysAfterOpening is { } days ? today.AddDays(days) : null, clock);
        UpdatedAt = clock.UtcNow;
        return new MarkOpenedOutcome(lot.Id, lot.ExpiryDate, DefaultApplied: dueDaysAfterOpening is not null);
    }

    /// <summary>
    /// Un-marks an opened lot (plantry-1le6 UI spec §3 — corrections happen). A pure flag flip: the
    /// expiry that opening replaced is <b>not</b> restored (no history is kept), and no recompute runs.
    /// </summary>
    public Result<UnmarkOpenedOutcome> UnmarkOpened(StockEntryId entryId, IClock clock)
    {
        var lot = _entries.FirstOrDefault(e => e.Id == entryId);
        if (lot is null)
            return Error.Custom("Inventory.LotNotFound", $"No lot '{entryId}' to unmark.");
        if (!lot.IsOpen)
            return Error.Custom("Inventory.LotNotOpen", "This lot is not marked opened.");

        lot.UnmarkOpen(clock);
        UpdatedAt = clock.UtcNow;
        return new UnmarkOpenedOutcome(lot.Id, lot.ExpiryDate);
    }

    /// <summary>
    /// Manually overrides an existing lot's expiry (plantry-fyvr) — the Take Stock lot panel's
    /// escape hatch for correcting a wrong date without touching quantity (e.g. a mis-entered
    /// intake expiry). Unlike <see cref="MarkOpened"/>/<see cref="Transfer"/>, this is a direct
    /// user correction with no derivation: <paramref name="expiryDate"/> is recorded verbatim,
    /// including <c>null</c> to clear it. Requires the lot to still be active — a depleted lot has
    /// nothing left to expire, so there is nothing meaningful to correct.
    /// </summary>
    public Result<SetLotExpiryOutcome> SetLotExpiry(StockEntryId entryId, DateOnly? expiryDate, IClock clock)
    {
        var lot = _entries.FirstOrDefault(e => e.Id == entryId);
        if (lot is null)
            return Error.Custom("Inventory.LotNotFound", $"No lot '{entryId}' to correct.");
        if (!lot.IsActive)
            return Error.Custom("Inventory.LotNotActive", "A depleted lot's expiry cannot be corrected.");

        lot.SetExpiry(expiryDate, clock);
        UpdatedAt = clock.UtcNow;
        return new SetLotExpiryOutcome(lot.Id, lot.ExpiryDate);
    }

    /// <summary>
    /// Moves (all or part of) a lot to a new location. The transition kind is derived implicitly from
    /// the source/destination frozen-ness; the caller supplies an exhaustive Catalog policy for each
    /// boundary transition. A normal policy is always <see cref="ExpiryTransitionPolicy.Days"/> or
    /// <see cref="ExpiryTransitionPolicy.Never"/>.
    ///
    /// <para><b>Partial transfer splits</b> (rule 1): <paramref name="quantity"/> defaults to the full
    /// lot at the call site: an exact-quantity match moves <paramref name="entryId"/> in place
    /// (<see cref="TransferOutcome.SplitEntryId"/> is null); anything less carves the moved portion
    /// into a new lot at the destination (inheriting purchase metadata/PurchasedAt) while the source
    /// lot keeps its own location and expiry, untouched, with the reduced remainder.</para>
    ///
    /// <para>Not consumption (rule 7): writes no journal row and never touches quantity-consumed
    /// accounting — product-level on-hand totals are unchanged; stock only changes location.</para>
    /// </summary>
    public Result<TransferOutcome> Transfer(
        StockEntryId entryId, Guid destinationLocationId, bool sourceIsFrozen, bool destinationIsFrozen,
        decimal quantity, IClock clock,
        ExpiryTransitionPolicy afterFreezingPolicy,
        ExpiryTransitionPolicy afterThawingPolicy)
        => TransferCore(
            entryId, destinationLocationId, sourceIsFrozen, destinationIsFrozen, quantity, clock,
            afterFreezingPolicy, afterThawingPolicy);

    /// <summary>
    /// Explicit missing-Catalog fallback. It records the transfer and transition timestamp but leaves
    /// expiry untouched. This is intentionally a separate operation, not a third resolver policy.
    /// </summary>
    public Result<TransferOutcome> TransferWithoutCatalogProduct(
        StockEntryId entryId, Guid destinationLocationId, bool sourceIsFrozen, bool destinationIsFrozen,
        decimal quantity, IClock clock)
        => TransferCore(
            entryId, destinationLocationId, sourceIsFrozen, destinationIsFrozen, quantity, clock,
            afterFreezingPolicy: null, afterThawingPolicy: null);

    private Result<TransferOutcome> TransferCore(
        StockEntryId entryId, Guid destinationLocationId, bool sourceIsFrozen, bool destinationIsFrozen,
        decimal quantity, IClock clock,
        ExpiryTransitionPolicy? afterFreezingPolicy,
        ExpiryTransitionPolicy? afterThawingPolicy)
    {
        var lot = _entries.FirstOrDefault(e => e.Id == entryId);
        if (lot is null)
            return Error.Custom("Inventory.LotNotFound", $"No lot '{entryId}' to move.");
        if (!lot.IsActive)
            return Error.Custom("Inventory.LotNotActive", "A depleted lot cannot be moved.");
        quantity = PostedQuantity(quantity);
        if (quantity <= 0m)
            return Error.Custom("Inventory.InvalidTransferQuantity", "Quantity must be greater than zero.");
        if (quantity > lot.Quantity)
            return Error.Custom("Inventory.InvalidTransferQuantity", "Cannot move more than the lot holds.");
        if (destinationLocationId == lot.LocationId)
            return Error.Custom("Inventory.SameLocation", "Choose a different location to move to.");

        var kind = !sourceIsFrozen && destinationIsFrozen ? TransferKind.Freeze
            : sourceIsFrozen && !destinationIsFrozen ? TransferKind.Thaw
            : TransferKind.Move;

        var now = clock.UtcNow;
        var today = DateOnly.FromDateTime(now.UtcDateTime);

        var (newExpiry, expiryEffect) = kind switch
        {
            TransferKind.Freeze => MaterializeExpiry(afterFreezingPolicy, today, lot.ExpiryDate),
            TransferKind.Thaw => MaterializeExpiry(afterThawingPolicy, today, lot.ExpiryDate),
            _ => (lot.ExpiryDate, new TransferExpiryEffect.Unchanged()),
        };

        var policy = kind switch
        {
            TransferKind.Freeze => afterFreezingPolicy,
            TransferKind.Thaw => afterThawingPolicy,
            _ => null,
        };
        StockEntryId? splitEntryId = null;
        if (quantity == lot.Quantity)
        {
            lot.MoveTo(destinationLocationId, newExpiry, kind, now, policy);
        }
        else
        {
            lot.ReduceForSplit(quantity, clock);
            var newLot = StockEntry.CreateSplit(lot, quantity, destinationLocationId, newExpiry, kind, now, policy);
            _entries.Add(newLot);
            splitEntryId = newLot.Id;
        }

        UpdatedAt = now;
        return new TransferOutcome(lot.Id, splitEntryId, quantity, lot.UnitId, destinationLocationId, kind, expiryEffect, newExpiry);
    }

    private static (DateOnly? ExpiryDate, TransferExpiryEffect Effect) MaterializeExpiry(
        ExpiryTransitionPolicy? policy, DateOnly today, DateOnly? existingExpiry)
    {
        return policy switch
        {
            ExpiryTransitionPolicy.Never => (null, new TransferExpiryEffect.Never()),
            ExpiryTransitionPolicy.Days days =>
                (today.AddDays(days.Value), new TransferExpiryEffect.Days(today.AddDays(days.Value))),
            null => (existingExpiry, new TransferExpiryEffect.Unchanged()),
            _ => throw new InvalidOperationException("Unknown expiry transition policy."),
        };
    }

    /// <summary>
    /// Fixes a data-entry mistake on a purchase without breaking the append-only ledger (ADR-023,
    /// <c>docs/DomainDesign/purchase-entry-amendment.md</c>). Appends a compensating
    /// <see cref="StockReason.Amendment"/> journal row on the <b>same</b> lot — never a new one —
    /// and adjusts that lot's <see cref="StockEntry.Quantity"/> by the signed delta between
    /// <paramref name="correctedQuantity"/> and the lot's <b>effective purchased quantity</b> (the
    /// original Purchase row + every prior Amendment row on this lot, all in the lot's unit — the
    /// committed unit IS the lot unit, so no conversion is involved, unlike <see cref="Consume"/>).
    ///
    /// Guards (spec §3/A4, evaluated in this order):
    /// <list type="number">
    /// <item><paramref name="correctedQuantity"/> must be positive.</item>
    /// <item>It must be at least the total already consumed from this lot (Σ of every negative
    /// <see cref="StockMovement.Delta"/> recorded against this <see cref="StockEntryId"/>, any
    /// reason) — an amendment can never drive the lot negative
    /// (<c>Inventory.AmendBelowConsumed</c>).</item>
    /// <item>The lot must be active (not depleted) — resurrecting a depleted lot is out of scope
    /// for v1.</item>
    /// <item>The amendment must not be closed: closed once any <see cref="StockReason.Correction"/>
    /// row exists anywhere on this <b>product</b> (not just this lot — A5, deliberately
    /// conservative: a Take Stock positive true-up lands as a new lot, invisible lot-locally) dated
    /// after this lot's Purchase row (<c>Inventory.AmendmentClosedByCorrection</c>).</item>
    /// </list>
    ///
    /// A zero delta (the corrected quantity already matches the effective quantity) is a no-op
    /// success — the idempotent-re-drive guarantee for <c>AmendCommittedLineCommand</c>'s retry
    /// after a mid-sequence failure (spec A10). Returns the signed delta actually applied, for the
    /// caller's toast/UI ("+2 lb" / "−0.5 lb").
    /// </summary>
    public Result<decimal> AmendPurchase(
        StockEntryId entryId, decimal correctedQuantity, Guid importLineId, Guid userId, IClock clock)
    {
        correctedQuantity = PostedQuantity(correctedQuantity);
        if (correctedQuantity <= 0m)
            return Error.Custom("Inventory.InvalidAmendQuantity", "Corrected quantity must be greater than zero.");

        var lot = _entries.FirstOrDefault(e => e.Id == entryId);
        if (lot is null)
            return Error.Custom("Inventory.LotNotFound", $"No lot '{entryId}' to amend.");

        var purchaseRow = _journal
            .Where(j => j.StockEntryId == entryId && j.Reason == StockReason.Purchase)
            .OrderBy(j => j.OccurredAt)
            .FirstOrDefault();
        if (purchaseRow is null)
            return Error.Custom("Inventory.LotNotFromIntake", "This lot was not created by an intake purchase and cannot be amended.");

        // Only TRUE consumption counts here — Consumed/Discarded/negative-Correction removals.
        // A prior downward Amendment is a correction to the purchased quantity, not consumption,
        // so it must be excluded or a repeat downward amendment (A3 explicitly allows repeats)
        // would be wrongly rejected against its own prior compensating delta.
        var consumedTotal = ConsumedFrom(lot);
        if (consumedTotal is null)
            return Error.Custom("Inventory.UnprovenMovementUnits", "The lot has movements in a different unit.");
        if (correctedQuantity < consumedTotal)
            return Error.Custom(
                "Inventory.AmendBelowConsumed",
                $"Corrected quantity cannot be less than the {consumedTotal} already consumed from this lot.");

        if (!lot.IsActive)
            return Error.Custom("Inventory.LotNotActive", "A depleted lot cannot be amended.");

        var closedByCorrection = _journal.Any(j =>
            j.Reason == StockReason.Correction && j.OccurredAt > purchaseRow.OccurredAt);
        if (closedByCorrection)
            return Error.Custom(
                "Inventory.AmendmentClosedByCorrection",
                "This product has been recounted since the purchase; the amendment window is closed. Use a recount (Take Stock) instead.");

        var priorAmendments = _journal
            .Where(j => j.StockEntryId == entryId && j.Reason == StockReason.Amendment)
            .Sum(j => j.Delta);
        var effectiveQuantity = purchaseRow.Delta + priorAmendments;
        var delta = correctedQuantity - effectiveQuantity;
        if (delta == 0m)
            return delta; // A10: idempotent re-drive — already at the corrected quantity, nothing to do.

        var now = clock.UtcNow;
        if (delta > 0m)
            lot.Increase(delta, clock);
        else
            lot.Deduct(-delta, clock);

        _journal.Add(StockMovement.Record(
            HouseholdId, ProductId, lot.Id, delta, lot.UnitId,
            StockReason.Amendment, StockSourceType.Intake, importLineId, sourceLineRef: null, now, userId));
        UpdatedAt = now;

        return delta;
    }

    // Identity is the composite (household_id, product_id); EF maps those columns as the key and
    // does not populate the base Id on materialization, so compare on the real key properties.
    public override bool Equals(object? obj) =>
        obj is ProductStock other && HouseholdId == other.HouseholdId && ProductId == other.ProductId;

    public override int GetHashCode() => HashCode.Combine(HouseholdId, ProductId);
}
