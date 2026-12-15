using Microsoft.Extensions.Logging;
using Plantry.Pantry.Domain;
using Plantry.Intake.Application;
using Plantry.SharedKernel.Domain;

namespace Plantry.Intake.Services;

public sealed class IntakeSeedConversionService(
    IProductRepository products,
    IClock clock,
    ILogger<IntakeSeedConversionService> logger) : ISeedConversionPort
{
    public async Task SeedAsync(Guid productId, Guid fromUnitId, Guid toUnitId, decimal factor, CancellationToken ct = default)
    {
        if (factor <= 0m || fromUnitId == toUnitId)
        {
            logger.LogWarning(
                "Skipping weight→each conversion seed for product {ProductId}: invalid factor {Factor} or identical units.",
                productId, factor);
            return;
        }

        var pid = ProductId.From(productId);
        var loaded = await products.ListWithConversionsAsync([pid], ct);
        var product = loaded.SingleOrDefault(p => p.Id == pid);
        if (product is null)
        {
            logger.LogWarning(
                "Skipping weight→each conversion seed: product {ProductId} not found.", productId);
            return;
        }

        product.AddConversion(UnitId.From(fromUnitId), UnitId.From(toUnitId), factor, clock, ConversionSource.AiSuggested);
        await products.SaveChangesAsync(ct);

        products.AfterCommit(() => logger.LogInformation(
            "Seeded AI-suggested weight→each conversion for product {ProductId}: {FromUnit}→{ToUnit} factor {Factor}.",
            productId, fromUnitId, toUnitId, factor));
    }
}
