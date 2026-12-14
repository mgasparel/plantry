namespace Plantry.Planning.Application;

public interface IShoppingDealAttributionReader
{
    /// <summary>
    /// Resolves the store display name for a set of deal ids in one batch call. Deal ids not found in
    /// the household (deleted or foreign), or whose store cannot be resolved, are silently omitted from
    /// the result dictionary so the caller can fall back to a plain "on sale" label.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, string>> GetDealStoreNamesAsync(
        IReadOnlyList<Guid> dealIds,
        CancellationToken ct = default);
}
