using Microsoft.Extensions.Logging;
using Plantry.Pantry.Domain;
using Plantry.SharedKernel;
using Plantry.SharedKernel.Tenancy;

namespace Plantry.Pantry.Application;

/// <summary>A catalog product with its active inventory entries, including never-stocked products.</summary>
public sealed record ProductLots(Guid ProductId, Guid DefaultUnitId, IReadOnlyList<StockEntry> Entries);

public interface IProductLotReader
{
    Task<IReadOnlyList<ProductLots>> LoadAsync(HouseholdId household, IReadOnlyCollection<Guid> ids, CancellationToken ct);
}

public sealed record ProductAvailability(Guid ProductId, Guid DefaultUnitId, decimal Quantity,
    DateOnly? SoonestExpiry, IReadOnlyList<StockEntry> Lots);

/// <summary>Shared direct-product calculation for recipe and planning reads.
/// Only recipe lines subsequently consider substitutions.</summary>
public sealed class ProductAvailabilityQuery(
    IProductLotReader reader, IProductConversionProvider conversions, ITenantContext tenant,
    ILogger<ProductAvailabilityQuery> logger)
{
    public async Task<IReadOnlyList<ProductAvailability>> LoadAsync(
        IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        if (ids.Count == 0 || tenant.HouseholdId is not { } household) return [];
        var products = await reader.LoadAsync(HouseholdId.From(household), ids, ct);
        var active = products.Where(p => p.Entries.Count > 0).Select(p => p.ProductId).ToList();
        var converters = active.Count == 0
            ? new Dictionary<Guid, IQuantityConverter>()
            : await conversions.ForProductsAsync(active, ct);
        var result = new List<ProductAvailability>(products.Count);
        foreach (var product in products)
        {
            var lots = ProductStock.OrderFefo(product.Entries).ToList();
            decimal total = 0;
            HashSet<Guid>? failedUnits = null;
            foreach (var lot in lots)
            {
                var converted = converters[product.ProductId].Convert(lot.Quantity, lot.UnitId, product.DefaultUnitId);
                if (converted.IsSuccess)
                    total += converted.Value;
                else if ((failedUnits ??= []).Add(lot.UnitId))
                    logger.LogWarning(
                        "Excluding unconvertible stock for product {ProductId} from availability. Conversion from {FromUnitId} to {ToUnitId} failed with {ErrorCode}.",
                        product.ProductId, lot.UnitId, product.DefaultUnitId, converted.Error.Code);
            }
            result.Add(new ProductAvailability(product.ProductId, product.DefaultUnitId,
                total, lots.Min(l => l.ExpiryDate), lots));
        }
        return result;
    }
}
