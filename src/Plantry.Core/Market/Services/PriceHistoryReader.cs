using Plantry.Market.Application;
using Plantry.SharedKernel;

namespace Plantry.Market.Services;

public sealed class PriceHistoryReader(
    PricingQueries pricingQueries,
    Plantry.Recipes.Application.ICatalogProductReader catalog,
    Plantry.Recipes.Application.IUnitConverter converter)
{
    public async Task<RolledUpPriceHistory> ForProductAsync(Guid productId, CancellationToken ct = default)
    {
        var found = await catalog.FindManyWithVariantsAsync([productId], ct);
        found.TryGetValue(productId, out var product);
        var context = PriceRollupContextBuilder.Build(productId, product);
        return await PriceHistoryRollup.ForProductAsync(pricingQueries, context, ConvertAsync, ct);
    }

    private Task<Result<decimal>> ConvertAsync(Guid productId, decimal amount, Guid from, Guid to, CancellationToken ct) =>
        converter.ConvertAsync(productId, amount, from, to, ct);
}
