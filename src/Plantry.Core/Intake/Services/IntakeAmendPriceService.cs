using Microsoft.Extensions.Logging;
using Plantry.Intake.Application;
using Plantry.Market.Application;
using Plantry.Market.Domain;
using Plantry.SharedKernel;
using Plantry.SharedKernel.Tenancy;

namespace Plantry.Intake.Services;

public sealed class IntakeAmendPriceService(
    IPriceObservationRepository repository,
    IUnitPriceCalculator calculator,
    ITenantContext tenant,
    ILogger<RecordAmendedObservationCommand> logger) : IAmendPricePort
{
    public async Task<Result<Guid>> ResolveForAmendmentAsync(
        Guid observationId, Guid sessionId, Guid productId, Guid unitId, CancellationToken ct)
    {
        var visited = new HashSet<Guid>();
        while (visited.Add(observationId))
        {
            var observation = await repository.FindAsync(PriceObservationId.From(observationId), ct);
            if (observation is null)
                return RecordAmendedObservationCommand.OriginalNotFound;
            if (observation.Source != PriceSource.Purchase || observation.SourceRef != sessionId
                || observation.ProductId != productId || observation.UnitId != unitId)
                break;
            if (observation.SupersededById is not { } next)
                return observationId;
            observationId = next.Value;
        }

        return Error.Custom("Intake.UnprovenPriceBasis", "The linked price does not match this receipt, product or purchase unit.");
    }

    public async Task<Result<Guid>> AmendAsync(
        Guid liveObservationId, decimal correctedQuantity, Guid userId, CancellationToken ct = default)
    {
        var live = await repository.FindAsync(PriceObservationId.From(liveObservationId), ct);
        if (live is null)
            return RecordAmendedObservationCommand.OriginalNotFound;

        // Idempotent re-drive (A10): a prior attempt's price leg already landed at this corrected quantity.
        if (live.Quantity == correctedQuantity)
            return live.Id.Value;

        var command = new RecordAmendedObservationCommand(
            live.Id, correctedQuantity, userId, repository, calculator, tenant, logger);

        var result = await command.ExecuteAsync(ct);
        return result.IsFailure ? result.Error : result.Value.Value;
    }
}
