using Plantry.SharedKernel;

namespace Plantry.Intake.Application;

public interface IAmendPricePort
{
    /// <summary>Resolves the live observation in <paramref name="originalObservationId"/>'s chain,
    /// re-derives it for <paramref name="correctedQuantity"/> and supersedes it (or no-ops if the live row
    /// already matches), returning the id of the live observation afterward — the new amending row, or the
    /// same row when no-op'd.</summary>
    Task<Result<Guid>> AmendAsync(
        Guid originalObservationId,
        decimal correctedQuantity,
        Guid userId,
        CancellationToken ct = default);
}
