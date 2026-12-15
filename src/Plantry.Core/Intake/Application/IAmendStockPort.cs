using Plantry.SharedKernel;

namespace Plantry.Intake.Application;

public interface IAmendStockPort
{
    /// <summary>
    /// Amends the lot's purchased quantity to <paramref name="correctedQuantity"/> (ADR-023 A2/A3),
    /// returning the signed delta applied to the lot (zero for an idempotent re-drive, A10), or the
    /// rejecting domain error (e.g. <c>Inventory.AmendBelowConsumed</c>, <c>Inventory.AmendmentClosedByCorrection</c>).
    /// </summary>
    Task<Result<decimal>> AmendAsync(
        Guid productId,
        Guid stockEntryId,
        decimal correctedQuantity,
        Guid importLineId,
        Guid userId,
        CancellationToken ct = default);
}
