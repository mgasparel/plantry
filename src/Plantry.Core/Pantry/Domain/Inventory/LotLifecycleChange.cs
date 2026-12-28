using Plantry.SharedKernel;
using Plantry.SharedKernel.Domain;

namespace Plantry.Pantry.Domain;

public enum LifecycleAction
{
    Opened,
    OpeningReversed,
    Frozen,
    Thawed,
    ExpiryCorrected,
}

/// <summary>The effective dates may be equal or unknown. A lifecycle change carries no quantity.</summary>
public sealed class LotLifecycleChange : StockJournalEntry
{
    public LifecycleAction LifecycleAction { get; private set; }
    public DateOnly? PreviousExpiryDate { get; private set; }
    public DateOnly? ResultingExpiryDate { get; private set; }

    private LotLifecycleChange() { } // EF

    public LotLifecycleChange(
        StockEntry lot, LifecycleAction action, DateOnly? previousExpiryDate,
        StockSourceType sourceType, Guid? sourceRef, Guid? sourceLineRef,
        DateTimeOffset occurredAt, Guid userId)
        : base(lot.HouseholdId, lot.ProductId, lot.Id, sourceType, sourceRef, sourceLineRef, occurredAt, userId)
    {
        LifecycleAction = action;
        PreviousExpiryDate = previousExpiryDate;
        ResultingExpiryDate = lot.ExpiryDate;
    }
}
