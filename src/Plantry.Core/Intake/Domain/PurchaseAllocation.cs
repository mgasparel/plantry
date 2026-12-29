using Plantry.Pantry.Domain;
using Plantry.SharedKernel;
using Plantry.SharedKernel.Domain;

namespace Plantry.Intake.Domain;

/// <summary>Intended stock at purchase. The creation movement identifies the actual lot.</summary>
public sealed class PurchaseAllocation : Entity<Guid>
{
    public HouseholdId HouseholdId { get; private set; }
    public ImportLineId LineId { get; private set; }
    public Guid ProductId { get; private set; }
    public decimal Quantity { get; private set; }
    public Guid UnitId { get; private set; }
    public Guid DestinationId { get; private set; }
    public DateOnly? ExpiryDate { get; private set; }
    public ExpiryBasis ExpiryBasis { get; private set; }
    public int? ExpiryDays { get; private set; }
    public AcquisitionCondition AcquisitionCondition { get; private set; }

    private PurchaseAllocation() { } // EF

    internal PurchaseAllocation(ImportLine line, Guid productId, PurchasePortion portion)
    {
        Id = Guid.CreateVersion7();
        HouseholdId = line.HouseholdId;
        LineId = line.Id;
        ProductId = productId;
        Quantity = portion.Quantity;
        UnitId = portion.UnitId;
        DestinationId = portion.LocationId;
        ExpiryDate = portion.ExpiryDate;
    }
}

public enum StockAmendmentRestriction
{
    LegacyCorrection,
    UnprovenPurchase,
    UnprovenConversion,
    MultipleLots,
}
