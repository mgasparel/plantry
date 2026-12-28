using Plantry.SharedKernel;

namespace Plantry.Intake.Application;

public interface IAmendPricePort
{
    /// <summary>Check the original and every supersession against the line's commercial basis before stock changes.</summary>
    Task<Result<Guid>> ResolveForAmendmentAsync(Guid observationId, Guid sessionId, Guid productId, Guid unitId, CancellationToken ct);

    /// <summary>Supersede the validated live observation, or return its id if the quantity already matches.</summary>
    Task<Result<Guid>> AmendAsync(
        Guid liveObservationId,
        decimal correctedQuantity,
        Guid userId,
        CancellationToken ct = default);
}
