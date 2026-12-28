using Plantry.SharedKernel;

namespace Plantry.Intake.Application;

public interface IAmendPricePort
{
    /// <summary>Supersede the validated live observation, or return its id if the quantity already matches.</summary>
    Task<Result<Guid>> AmendAsync(
        Guid liveObservationId,
        decimal correctedQuantity,
        Guid userId,
        CancellationToken ct = default);
}
