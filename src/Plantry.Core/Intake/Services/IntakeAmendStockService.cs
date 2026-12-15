using Microsoft.Extensions.Logging;
using Plantry.Intake.Application;
using Plantry.Pantry.Application;
using Plantry.Pantry.Domain;
using Plantry.SharedKernel;
using Plantry.SharedKernel.Domain;
using Plantry.SharedKernel.Tenancy;

namespace Plantry.Intake.Services;

public sealed class IntakeAmendStockService(
    IProductStockRepository stocks,
    IClock clock,
    ITenantContext tenant,
    ILogger<AmendPurchaseCommand> logger) : IAmendStockPort
{
    public Task<Result<decimal>> AmendAsync(
        Guid productId, Guid stockEntryId, decimal correctedQuantity, Guid importLineId, Guid userId,
        CancellationToken ct = default)
    {
        var command = new AmendPurchaseCommand(
            productId, stockEntryId, correctedQuantity, importLineId, userId, stocks, clock, tenant, logger);

        return command.ExecuteAsync(ct);
    }
}
