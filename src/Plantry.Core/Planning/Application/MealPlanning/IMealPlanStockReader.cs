namespace Plantry.Planning.Application;

public interface IMealPlanStockReader
{
    /// <summary>
    /// Returns stock snapshot (available quantity in the product's default unit and soonest expiry)
    /// for a single product. Null when the product has no stock record.
    /// </summary>
    Task<MealPlanProductStock?> FindStockAsync(Guid productId, CancellationToken ct = default);
}

public sealed record MealPlanProductStock(
    Guid ProductId,
    decimal AvailableQuantity,
    Guid DefaultUnitId,
    DateOnly? SoonestExpiry);
