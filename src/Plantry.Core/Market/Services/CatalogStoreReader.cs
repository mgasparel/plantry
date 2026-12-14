using Plantry.Pantry.Domain;
using Plantry.Market.Application;

namespace Plantry.Market.Services;

public sealed class CatalogStoreReader(IStoreRepository stores) : ICatalogStoreReader
{
    public async Task<CatalogStoreInfo?> FindAsync(Guid storeId, CancellationToken ct = default)
    {
        var store = await stores.FindAsync(StoreId.From(storeId), ct);
        return store is null ? null : new CatalogStoreInfo(store.Id.Value, store.Name, store.ExternalRef);
    }

    public async Task<IReadOnlyDictionary<Guid, string>> ResolveNamesAsync(
        IReadOnlyList<Guid> storeIds, CancellationToken ct = default)
    {
        if (storeIds.Count == 0) return new Dictionary<Guid, string>();

        var wanted = storeIds.ToHashSet();
        // ListAsync includes archived stores, so an unsubscribed/archived merchant still resolves a name.
        var all = await stores.ListAsync(ct);
        return all
            .Where(s => wanted.Contains(s.Id.Value))
            .ToDictionary(s => s.Id.Value, s => s.Name);
    }
}
