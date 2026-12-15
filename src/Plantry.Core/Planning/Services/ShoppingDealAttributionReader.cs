using Plantry.Pantry.Domain;
using Plantry.Market.Domain;
using Plantry.Planning.Application;

namespace Plantry.Planning.Services;

public sealed class ShoppingDealAttributionReader(IDealRepository deals, IStoreRepository stores)
    : IShoppingDealAttributionReader
{
    public async Task<IReadOnlyDictionary<Guid, string>> GetDealStoreNamesAsync(
        IReadOnlyList<Guid> dealIds,
        CancellationToken ct = default)
    {
        if (dealIds.Count == 0)
            return new Dictionary<Guid, string>();

        // Resolve each distinct deal to its store id. A deal not found in the household (deleted/foreign)
        // is skipped, so the caller falls back to a plain "on sale" label.
        var dealToStore = new Dictionary<Guid, Guid>();
        foreach (var dealId in dealIds.Distinct())
        {
            var deal = await deals.FindAsync(DealId.From(dealId), ct);
            if (deal is not null)
                dealToStore[dealId] = deal.StoreId;
        }

        if (dealToStore.Count == 0)
            return new Dictionary<Guid, string>();

        // Batch-resolve merchant display names over Catalog (incl. archived, so an unsubscribed store still
        // resolves a name — mirrors ShoppingDealReader).
        var storeIds = dealToStore.Values.ToHashSet();
        var allStores = await stores.ListAsync(ct);
        var storeNames = allStores
            .Where(s => storeIds.Contains(s.Id.Value))
            .ToDictionary(s => s.Id.Value, s => s.Name);

        var result = new Dictionary<Guid, string>();
        foreach (var (dealId, storeId) in dealToStore)
        {
            // Omit deals whose store cannot be resolved so the caller falls back to plain "on sale".
            if (storeNames.TryGetValue(storeId, out var name))
                result[dealId] = name;
        }

        return result;
    }
}
