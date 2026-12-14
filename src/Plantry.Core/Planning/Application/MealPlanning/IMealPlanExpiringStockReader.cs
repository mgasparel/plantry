namespace Plantry.Planning.Application;

public interface IMealPlanExpiringStockReader
{
    /// <summary>
    /// Returns the product IDs of every product whose active stock has at least one lot expiring
    /// within <paramref name="withinDays"/> days of <paramref name="today"/>.
    /// Returns an empty collection when no stock is expiring.
    /// </summary>
    Task<IReadOnlyList<Guid>> GetExpiringProductIdsAsync(
        DateOnly today,
        int withinDays,
        CancellationToken ct = default);
}
