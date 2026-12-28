using Microsoft.Extensions.Logging;
using Plantry.Intake.Application;
using Plantry.Pantry.Application;
using Plantry.Pantry.Domain;
using Plantry.SharedKernel;
using Plantry.SharedKernel.Domain;
using Plantry.SharedKernel.Tenancy;

namespace Plantry.Intake.Services;

public sealed class IntakeAddStockService(
    IProductStockRepository stocks,
    ICatalogReadFacade catalog,
    IClock clock,
    ITenantContext tenant,
    ILogger<AddStockCommand> logger) : IAddStockPort
{
    public async Task<Guid> AddStockAsync(
        Guid productId, Guid? skuId, decimal quantity, Guid unitId, Guid locationId,
        DateOnly? expiryDate, DateOnly? purchasedAt, Guid userId, Guid? sourceRef = null, CancellationToken ct = default, Guid? purchaseAllocationId = null)
    {
        var command = new AddStockCommand(
            productId, quantity, unitId, locationId, userId,
            skuId: skuId, expiryDate: expiryDate, purchasedAt: purchasedAt,
            stocks, catalog, clock, tenant, StockSourceType.Intake, logger,
            sourceRef: sourceRef, purchaseAllocationId: purchaseAllocationId);

        try
        {
            var result = await command.ExecuteAsync(ct);
            if (result.IsFailure)
                throw new InvalidOperationException($"Add stock failed ({result.Error.Code}): {result.Error.Description}");

            return result.Value.Value;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Intake stock failed for product {ProductId}, line {LineId}.", productId, sourceRef);
            throw;
        }
    }
}
