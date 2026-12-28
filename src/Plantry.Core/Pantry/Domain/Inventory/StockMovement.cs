using Plantry.SharedKernel;
using Plantry.SharedKernel.Domain;

namespace Plantry.Pantry.Domain;

/// <summary>A signed posting in the lot's unit. Historical zero postings remain movements.</summary>
public sealed class StockMovement : StockJournalEntry
{
    public decimal Delta { get; private set; }
    public Guid UnitId { get; private set; }
    public StockReason Reason { get; private set; }
    public Guid? PurchaseAllocationId { get; private set; }
    /// <summary>Coverage of a tokenized deduction before rounding. Null for historical or untokenized rows.</summary>
    public bool? RequestCovered { get; private set; }
    public JournalId? ReversesJournalEntryId { get; private set; }

    private StockMovement() { } // EF

    private StockMovement(
        HouseholdId householdId, Guid productId, StockEntryId stockEntryId, decimal delta,
        Guid unitId, StockReason reason, StockSourceType? sourceType, Guid? sourceRef,
        Guid? sourceLineRef, DateTimeOffset occurredAt, Guid userId, Guid? purchaseAllocationId, bool? requestCovered)
        : base(householdId, productId, stockEntryId, sourceType, sourceRef, sourceLineRef, occurredAt, userId)
    {
        Delta = delta;
        UnitId = unitId;
        Reason = reason;
        PurchaseAllocationId = purchaseAllocationId;
        RequestCovered = requestCovered;
    }

    internal static StockMovement Record(
        HouseholdId householdId, Guid productId, StockEntryId stockEntryId, decimal delta,
        Guid unitId, StockReason reason, StockSourceType? sourceType, Guid? sourceRef,
        Guid? sourceLineRef, DateTimeOffset occurredAt, Guid userId, Guid? purchaseAllocationId = null,
        bool? requestCovered = null) =>
        new(householdId, productId, stockEntryId, delta, unitId, reason, sourceType, sourceRef,
            sourceLineRef, occurredAt, userId, purchaseAllocationId, requestCovered);
}
