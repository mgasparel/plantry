using Microsoft.Extensions.Logging;
using Plantry.Pantry.Application;
using Plantry.Pantry.Domain;
using Plantry.Recipes.Application;
using Plantry.SharedKernel;
using Plantry.SharedKernel.Domain;
using Plantry.SharedKernel.Tenancy;

namespace Plantry.Recipes.Services;

public sealed class InventoryConsumer(
    IProductStockRepository stocks,
    ILowStockRuleRepository rules,
    ICatalogReadFacade catalog,
    IProductConversionProvider conversions,
    IClock clock,
    ITenantContext tenant,
    ILogger<ConsumeStockCommand> consumeLogger) : IInventoryConsumer
{
    public async Task<ConsumeResult> ConsumeAsync(
        Guid productId,
        decimal quantity,
        Guid unitId,
        ConsumeReason reason,
        Guid cookEventId,
        Guid userId,
        Guid sourceLineRef,
        CancellationToken ct = default)
    {
        var stockReason = reason switch
        {
            ConsumeReason.Recipe => StockReason.Consumed,
            _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "Unknown ConsumeReason."),
        };

        var command = new ConsumeStockCommand(
            productId,
            quantity,
            unitId,
            stockReason,
            userId,
            targetEntryId: null,
            sourceRef: cookEventId,
            stocks,
            rules,
            catalog,
            conversions,
            clock,
            tenant,
            StockSourceType.Cook,
            sourceLineRef: sourceLineRef,
            logger: consumeLogger);

        var result = await command.ExecuteAsync(ct);

        if (result.IsFailure)
        {
            if (result.Error.Code == "Inventory.NoStock")
                throw new MissingStockException(result.Error.Description);
            if (result.Error.Code == "Catalog.UnresolvableConversion")
                throw new DeferredUnitGapException(
                    $"Inventory consume deferred — no conversion bridges the unit gap ({result.Error.Code}): {result.Error.Description}");

            throw new InvalidOperationException(
                $"Inventory consume failed ({result.Error.Code}): {result.Error.Description}");
        }

        var outcome = result.Value;
        return new ConsumeResult(outcome.ShortfallAmount, outcome.RequestUnitId);
    }
}
