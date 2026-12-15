using Microsoft.Extensions.Logging;
using Plantry.Pantry.Domain;
using Plantry.Pantry.Application;
using Plantry.Recipes.Application;
using Plantry.SharedKernel;
using Plantry.SharedKernel.Domain;
using Plantry.SharedKernel.Tenancy;

namespace Plantry.Recipes.Services;

public sealed class InventoryProducer(
    IProductStockRepository stocks,
    ICatalogReadFacade catalog,
    ILocationRepository locations,
    IHouseholdDefaultLocationReader householdDefaultLocation,
    IClock clock,
    ITenantContext tenant,
    ILogger<AddStockCommand> addLogger,
    ILogger<InventoryProducer> logger) : IInventoryProducer
{
    public async Task ProduceAsync(
        Guid productId,
        decimal quantity,
        Guid unitId,
        DateOnly? expiryDate,
        ProduceReason reason,
        Guid cookEventId,
        Guid userId,
        Guid sourceLineRef,
        CancellationToken ct = default)
    {
        // Map the narrow produce reason to Inventory's addition reason (plantry-a45c). StockReason.Cook
        // distinguishes a yield-on-cook add from an actual purchase in stock history; the
        // StockSourceType.Cook stamp (below) separately carries the machine-readable provenance
        // (cook event id) for waste/provenance analysis.
        var stockReason = reason switch
        {
            ProduceReason.Recipe => StockReason.Cook,
            _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "Unknown ProduceReason."),
        };

        var activeLocations = await locations.ListActiveAsync(ct);
        if (activeLocations.Count == 0)
            throw new YieldRejectedException(
                "Cannot store cooked yield — the household has no active storage location.");

        // Three-rung fallback chain (plantry-iypo): product default → household default → alphabetically-
        // first active location. Each default is honored only when it still resolves to an active
        // location; a default pointing at a since-archived location is skipped (with a warning) rather
        // than silently used, since AddStockCommand would otherwise store stock somewhere no longer meant
        // to receive it.
        var productInfo = await catalog.FindProductAsync(productId, ct);
        var productDefaultLocationId = productInfo?.DefaultLocationId;
        Guid locationId;
        if (productDefaultLocationId is { } productDefault && activeLocations.Any(l => l.Id.Value == productDefault))
        {
            locationId = productDefault;
        }
        else
        {
            if (productDefaultLocationId is { } staleProductDefault)
                logger.LogWarning(
                    "Produce {ProductId}: configured product default location {LocationId} is not active; " +
                    "checking the household default next.", productId, staleProductDefault);

            var householdDefaultLocationId = await householdDefaultLocation.GetDefaultLocationIdAsync(ct);
            if (householdDefaultLocationId is { } householdDefault && activeLocations.Any(l => l.Id.Value == householdDefault))
            {
                locationId = householdDefault;
            }
            else
            {
                if (householdDefaultLocationId is { } staleHouseholdDefault)
                    logger.LogWarning(
                        "Produce {ProductId}: configured household default location {LocationId} is not " +
                        "active; falling back to the first active location {FallbackLocationId}.",
                        productId, staleHouseholdDefault, activeLocations[0].Id.Value);
                locationId = activeLocations[0].Id.Value;
            }
        }

        var command = new AddStockCommand(
            productId,
            quantity,
            unitId,
            locationId,
            userId,
            skuId: null,
            expiryDate: expiryDate,
            purchasedAt: null,
            stocks,
            catalog,
            clock,
            tenant,
            sourceType: StockSourceType.Cook,
            logger: addLogger,
            sourceRef: cookEventId,
            sourceLineRef: sourceLineRef,
            reason: stockReason);

        var result = await command.ExecuteAsync(ct);
        if (result.IsFailure && result.Error.Code is "Inventory.UnknownProduct" or "Inventory.ProductCannotHoldStock")
            throw new YieldRejectedException(result.Error.Description);
        if (result.IsFailure)
            throw new InvalidOperationException(
                $"Inventory produce failed ({result.Error.Code}): {result.Error.Description}");
    }
}
