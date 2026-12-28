namespace Plantry.Intake.Application;

public sealed record CatalogHints(
    IReadOnlyList<ProductHint> Products,
    IReadOnlyDictionary<string, ReviewUnitDimension> UnitDimensions)
{
    public bool IsMeasuredSale(string code, bool hasEstimate)
    {
        if (UnitDimensions.TryGetValue(code, out var dimension))
            return dimension == ReviewUnitDimension.Mass;

        // Keep unresolved receipt weights for review. Pricing must skip an unknown unit
        // rather than fall back to a count price. The parser can supply kg/lb without a match.
        return hasEstimate || code.ToLowerInvariant() is "kg" or "lb";
    }
}

public interface ICatalogHintProvider
{
    Task<CatalogHints> GetHintsAsync(CancellationToken ct = default);
}
