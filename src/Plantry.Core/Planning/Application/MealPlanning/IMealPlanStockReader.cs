namespace Plantry.Planning.Application;

public interface IMealPlanStockReader
{
    /// <summary>
    /// Returns stock snapshot (available quantity in the product's default unit and soonest expiry)
    /// for a single product. Null when the product has no stock record.
    /// </summary>
    Task<MealPlanProductStock?> FindStockAsync(Guid productId, CancellationToken ct = default);

    async Task<IReadOnlyDictionary<Guid, MealPlanProductStock>> FindManyAsync(
        IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        var result = new Dictionary<Guid, MealPlanProductStock>();
        foreach (var id in ids.Distinct())
            if (await FindStockAsync(id, ct) is { } stock) result[id] = stock;
        return result;
    }
}

public sealed record MealPlanProductStock(
    Guid ProductId,
    decimal AvailableQuantity,
    Guid DefaultUnitId,
    DateOnly? SoonestExpiry);
