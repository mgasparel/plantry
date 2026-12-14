using Microsoft.Extensions.Logging;
using Plantry.Recipes.Domain;
using Plantry.SharedKernel.Tenancy;

namespace Plantry.Recipes.Application;

public sealed class VoidDeferredUnitGapLines(
    ICookEventRepository cookEvents,
    ITenantContext tenant,
    ILogger<VoidDeferredUnitGapLines> logger)
{
    /// <summary>
    /// Voids every outstanding <see cref="CookConsumeLineStatus.DeferredUnitGap"/> line for
    /// <paramref name="productId"/> in the current household, transitioning each to
    /// <see cref="CookConsumeLineStatus.SupersededByCount"/>. Returns the number of lines voided. No-op
    /// when there is no tenant or nothing deferred for the product.
    /// </summary>
    public async Task<int> ExecuteAsync(Guid productId, CancellationToken ct = default)
    {
        if (tenant.HouseholdId is null)
            return 0;

        var events = await cookEvents.ListWithDeferredUnitGapLinesForProductsAsync([productId], ct);
        if (events.Count == 0)
            return 0;

        var voidedCount = 0;
        foreach (var cookEvent in events)
        {
            var deferredLines = cookEvent.ConsumeLines
                .Where(l => l.Status == CookConsumeLineStatus.DeferredUnitGap && l.ProductId == productId)
                .ToList();

            if (deferredLines.Count == 0)
                continue;

            foreach (var line in deferredLines)
            {
                line.MarkSupersededByCount();
                voidedCount++;
            }

            await cookEvents.SaveChangesAsync(ct);
        }

        if (voidedCount > 0)
            logger.LogInformation(
                "VoidDeferredUnitGapLines superseded {VoidedCount} deferred consume line(s) for product {ProductId} after an absolute count.",
                voidedCount, productId);

        return voidedCount;
    }
}
