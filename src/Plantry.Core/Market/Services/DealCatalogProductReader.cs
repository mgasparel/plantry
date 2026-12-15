using Plantry.Pantry.Domain;
using Plantry.Market.Application;

namespace Plantry.Market.Services;

public sealed class DealCatalogProductReader(
    IProductRepository products, ICategoryRepository categories) : ICatalogProductReader
{
    public async Task<bool> ExistsAsync(Guid productId, CancellationToken ct = default)
    {
        var product = await products.FindAsync(ProductId.From(productId), ct);
        return product is not null && !product.IsArchived;
    }

    public async Task<IReadOnlyList<ProductCandidate>> ListCandidatesAsync(CancellationToken ct = default)
    {
        // Active products, parents included (plantry-oh27.6): a deal may now resolve to a parent — the
        // fan-out to every live variant happens at confirm (ConfirmDeal), never here. The CanHoldStock
        // filter that used to exclude parents (mirroring Intake's CatalogHintProvider, which never
        // resolves a leaf-only ingredient line to a parent) is dropped for Deals specifically.
        var active = await products.ListActiveAsync(ct);
        return active
            .Select(p => new ProductCandidate(p.Id.Value, p.Name, IsParent: p.IsParent))
            .ToList();
    }

    public async Task<IReadOnlyDictionary<Guid, DealProductInfo>> ForProductsAsync(
        IReadOnlyList<Guid> productIds, CancellationToken ct = default)
    {
        if (productIds.Count == 0)
            return new Dictionary<Guid, DealProductInfo>();

        // Resolve archived products as well as active ones. A parent with no live
        // variants has an empty set, so no per-parent fallback query is needed.
        var wanted = productIds.ToHashSet();
        var all = (await products.ListWithVariantsAsync(wanted.Select(ProductId.From).ToList(), ct))
            .DistinctBy(p => p.Id).ToList();
        var matched = all.Where(p => wanted.Contains(p.Id.Value));
        var variantsByParent = all
            .Where(p => p.ParentProductId is not null && !p.IsArchived)
            .GroupBy(p => p.ParentProductId!.Value.Value)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<Guid>)g.Select(p => p.Id.Value).ToList());

        var categoryNames = (await categories.ListAsync(ct))
            .ToDictionary(c => c.Id, c => c.Name);

        var result = new Dictionary<Guid, DealProductInfo>();
        foreach (var p in matched)
        {
            IReadOnlyList<Guid> liveVariantIds = p.IsParent
                ? variantsByParent.GetValueOrDefault(p.Id.Value, [])
                : [];

            result[p.Id.Value] = new DealProductInfo(
                p.Id.Value,
                p.Name,
                p.CategoryId is { } cid && categoryNames.TryGetValue(cid, out var name) ? name : null,
                p.DefaultUnitId.Value,
                IsParent: p.IsParent,
                liveVariantIds: liveVariantIds);
        }
        return result;
    }
}
