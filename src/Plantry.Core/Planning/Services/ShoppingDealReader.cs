using Plantry.Pantry.Domain;
using Plantry.Market.Application;
using Plantry.Planning.Application;

namespace Plantry.Planning.Services;

public sealed class ShoppingDealReader(PricingQueries pricing, IStoreRepository stores)
    : IShoppingDealReader
{
    public async Task<IReadOnlyDictionary<Guid, ShoppingActiveDeal>> GetActiveDealsAsync(
        IReadOnlyList<Guid> productIds,
        DateOnly today,
        CancellationToken ct = default)
    {
        if (productIds.Count == 0)
            return new Dictionary<Guid, ShoppingActiveDeal>();

        // Resolve the cheapest active deal per distinct product from Pricing's read model.
        var found = new Dictionary<Guid, (Guid DealId, Guid? StoreId)>();
        var observations = await pricing.CheapestActiveDealsAsync(productIds, today, ct);
        foreach (var (productId, observation) in observations)
            found[productId] = (observation.SourceRef ?? Guid.Empty, observation.StoreId);

        if (found.Count == 0)
            return new Dictionary<Guid, ShoppingActiveDeal>();

        // Batch-resolve merchant display names over Catalog (incl. archived, so an unsubscribed store still
        // renders a name). Deals with no store_id skip the lookup and fall back to the storeless badge.
        var storeIds = found.Values
            .Where(v => v.StoreId.HasValue)
            .Select(v => v.StoreId!.Value)
            .Distinct()
            .ToHashSet();

        IReadOnlyDictionary<Guid, string> storeNames = new Dictionary<Guid, string>();
        if (storeIds.Count > 0)
        {
            var allStores = await stores.ListAsync(ct);
            storeNames = allStores
                .Where(s => storeIds.Contains(s.Id.Value))
                .ToDictionary(s => s.Id.Value, s => s.Name);
        }

        return found.ToDictionary(
            kv => kv.Key,
            kv => new ShoppingActiveDeal(
                ProductId: kv.Key,
                DealId: kv.Value.DealId,
                StoreId: kv.Value.StoreId,
                StoreName: kv.Value.StoreId is { } sid && storeNames.TryGetValue(sid, out var name)
                    ? name
                    : null));
    }
}
