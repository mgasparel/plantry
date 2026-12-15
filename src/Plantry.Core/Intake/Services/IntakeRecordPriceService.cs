using Microsoft.Extensions.Logging;
using Plantry.Intake.Application;
using Plantry.Market.Application;
using Plantry.Market.Domain;
using Plantry.SharedKernel.Tenancy;

namespace Plantry.Intake.Services;

public sealed class IntakeRecordPriceService(
    IPriceObservationRepository repository,
    IUnitPriceCalculator calculator,
    ITenantContext tenant,
    ILogger<RecordObservationCommand> priceLogger) : IRecordPricePort
{
    public async Task<Guid> RecordAsync(
        Guid productId, Guid? skuId, decimal price, decimal quantity, Guid unitId,
        string? merchantText, Guid? storeId, Guid sourceRef, DateTimeOffset observedAt, Guid userId, CancellationToken ct = default)
    {
        var command = new RecordObservationCommand(
            productId, skuId, price, quantity, unitId, merchantText, sourceRef, observedAt, userId,
            PriceSource.Purchase, repository, calculator, tenant, priceLogger, storeId: storeId);

        var result = await command.ExecuteAsync(ct);
        if (result.IsFailure)
            throw new InvalidOperationException($"Record price failed ({result.Error.Code}): {result.Error.Description}");

        return result.Value.Value;
    }
}
