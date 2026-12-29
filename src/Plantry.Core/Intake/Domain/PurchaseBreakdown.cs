namespace Plantry.Intake.Domain;

/// <summary>One independently managed pack or known portion in the reviewed stock unit.</summary>
public sealed record PurchasePortion(decimal Quantity, Guid UnitId, Guid LocationId, DateOnly? ExpiryDate = null);

/// <summary>Uniform sale facts are independent of the destinations. Measured goods may have
/// known portions without any uniform pack size. Empty destinations use the line defaults.</summary>
public sealed record PurchaseBreakdown(
    int? SaleUnits = null,
    int? PacksPerSaleUnit = null,
    decimal? QuantityPerPack = null,
    IReadOnlyList<PurchasePortion>? Portions = null)
{
    // One transaction tracks allocations, Lots and journal rows together. Bound that
    // working set across the purchase, including explicit portions and unsplit lines.
    internal const int MaxTrackedAllocations = 4096;

    internal long AllocationCount => Portions?.Count ?? (long)SaleUnits.GetValueOrDefault() * PacksPerSaleUnit.GetValueOrDefault();

    internal bool IsValid(decimal total, Guid unitId, Guid locationId)
    {
        if (total <= 0 || unitId == Guid.Empty || locationId == Guid.Empty ||
            AllocationCount is <= 0 or > MaxTrackedAllocations)
            return false;

        var uniform = SaleUnits.HasValue || PacksPerSaleUnit.HasValue || QuantityPerPack.HasValue;
        if (uniform && (SaleUnits is not > 0 || PacksPerSaleUnit is not > 0 ||
            QuantityPerPack is not (> 0 and <= 999999999.999999m) ||
            decimal.Round(QuantityPerPack.Value, 6) != QuantityPerPack ||
            total != (decimal)SaleUnits.Value * PacksPerSaleUnit.Value * QuantityPerPack))
            return false;

        if (Portions is null)
            return uniform;
        if (Portions.Count == 0 || uniform && Portions.Count != (long)SaleUnits!.Value * PacksPerSaleUnit!.Value)
            return false;

        decimal remaining = total;
        foreach (var portion in Portions)
        {
            if (portion is null || portion.UnitId != unitId || portion.LocationId == Guid.Empty ||
                portion.Quantity <= 0 || portion.Quantity > remaining ||
                decimal.Round(portion.Quantity, 6) != portion.Quantity ||
                uniform && portion.Quantity != QuantityPerPack)
                return false;
            remaining -= portion.Quantity;
        }
        return remaining == 0;
    }

    internal IEnumerable<PurchasePortion> Expand(ImportLine line)
    {
        if (Portions is not null)
            return Portions;

        var portion = new PurchasePortion(QuantityPerPack!.Value, line.UnitId!.Value, line.LocationId!.Value, line.ExpiryDate);
        return Enumerable.Repeat(portion, checked(SaleUnits!.Value * PacksPerSaleUnit!.Value));
    }
}
