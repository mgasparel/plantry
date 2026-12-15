namespace Plantry.Market.Application;

/// <summary>
/// Port: normalizes a purchase price to a per-base-unit price. Returns null on any
/// resolution failure (soft-fail, pricing.md resolved-call #2). Implemented in Plantry.Web.
/// </summary>
public interface IUnitPriceCalculator
{
    /// <summary>Load reference data once before normalizing a collection of receipt lines.</summary>
    Task PrepareAsync(CancellationToken ct) => Task.CompletedTask;

    Task<decimal?> TryNormalizeAsync(decimal price, decimal quantity, Guid unitId, CancellationToken ct = default);
}
