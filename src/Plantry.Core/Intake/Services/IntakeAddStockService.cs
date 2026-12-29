using Microsoft.Extensions.Logging;
using Plantry.Intake.Application;
using Plantry.Intake.Domain;
using Plantry.Pantry.Application;
using Plantry.Pantry.Domain;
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
    public async Task<Guid> AddStockAsync(IReadOnlyList<PurchaseAllocation> allocations, Guid? skuId,
        DateOnly purchasedAt, Guid userId, CancellationToken ct = default)
    {
        var first = allocations[0];
        var productId = first.ProductId;
        var sourceRef = first.LineId.Value;
        try
        {
            if (tenant.HouseholdId != first.HouseholdId.Value ||
                allocations.Any(a => a.HouseholdId != first.HouseholdId || a.ProductId != productId || a.LineId != first.LineId))
                throw new InvalidOperationException("Purchase allocations must belong to one household, product and line.");

            if (await AddStockCommand.ValidateProductAsync(catalog, productId, logger, ct) is { } error)
                throw new InvalidOperationException($"Add stock failed ({error.Code}): {error.Description}");

            // The receipt transaction already holds the ordered Catalog locks. Keep the
            // same working set for every pack, saving the new Lots and movements together.
            var stock = await stocks.FindForUpdateAsync(first.HouseholdId, productId, ct);
            var isNew = stock is null;
            stock ??= ProductStock.Start(first.HouseholdId, productId, clock);

            Guid? checkpoint = null;
            foreach (var allocation in allocations)
            {
                ct.ThrowIfCancellationRequested();
                var entry = stock.AddStock(
                    allocation.Quantity, allocation.UnitId, allocation.DestinationId, userId, clock,
                    skuId: skuId, expiryDate: allocation.ExpiryDate, purchasedAt: purchasedAt,
                    sourceType: StockSourceType.Intake, sourceRef: sourceRef, purchaseAllocationId: allocation.Id);
                checkpoint ??= entry.Id.Value;
                stocks.AfterCommit(() => logger.LogInformation(
                    "Stock added for product {ProductId}. Quantity: {Quantity}, SourceType: {SourceType}, EntryId: {EntryId}.",
                    productId, allocation.Quantity, StockSourceType.Intake, entry.Id.Value));
            }

            if (isNew)
                await stocks.AddAsync(stock, ct);
            await stocks.SaveChangesAsync(ct);
            return checkpoint!.Value;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Intake stock failed for product {ProductId}, line {LineId}.", productId, sourceRef);
            throw;
        }
    }
}
