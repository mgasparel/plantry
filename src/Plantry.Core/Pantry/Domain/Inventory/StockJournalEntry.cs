using Plantry.SharedKernel;
using Plantry.SharedKernel.Domain;

namespace Plantry.Pantry.Domain;

/// <summary>Immutable evidence about a lot, grouped by the originating action when known.</summary>
public abstract class StockJournalEntry : Entity<JournalId>
{
    public HouseholdId HouseholdId { get; private set; }
    public Guid ProductId { get; private set; }
    public StockEntryId StockEntryId { get; private set; }
    public StockSourceType? SourceType { get; private set; }
    public Guid? SourceRef { get; private set; }
    public Guid? SourceLineRef { get; private set; }
    public DateTimeOffset OccurredAt { get; private set; }
    public Guid UserId { get; private set; }

    protected StockJournalEntry() { } // EF

    protected StockJournalEntry(
        HouseholdId householdId, Guid productId, StockEntryId stockEntryId,
        StockSourceType? sourceType, Guid? sourceRef, Guid? sourceLineRef,
        DateTimeOffset occurredAt, Guid userId)
    {
        Id = JournalId.New();
        HouseholdId = householdId;
        ProductId = productId;
        StockEntryId = stockEntryId;
        SourceType = sourceType;
        SourceRef = sourceRef;
        SourceLineRef = sourceLineRef;
        OccurredAt = occurredAt;
        UserId = userId;
    }
}
