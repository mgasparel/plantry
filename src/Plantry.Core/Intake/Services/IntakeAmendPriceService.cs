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
