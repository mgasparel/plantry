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
    ITenantContext tenant) : IAddStockPort
{
    public async Task<Guid> AddStockAsync(
        Guid productId, Guid? skuId, decimal quantity, Guid unitId, Guid locationId,
        DateOnly? expiryDate, DateOnly? purchasedAt, Guid userId, Guid? sourceRef = null, CancellationToken ct = default, Guid? purchaseAllocationId = null)
    {
        var command = new AddStockCommand(
            productId, quantity, unitId, locationId, userId,
            skuId: skuId, expiryDate: expiryDate, purchasedAt: purchasedAt,
            stocks, catalog, clock, tenant, StockSourceType.Intake, sourceRef: sourceRef, purchaseAllocationId: purchaseAllocationId);

        var result = await command.ExecuteAsync(ct);
        if (result.IsFailure)
            throw new InvalidOperationException($"Add stock failed ({result.Error.Code}): {result.Error.Description}");

        return result.Value.Value;
    }
}
