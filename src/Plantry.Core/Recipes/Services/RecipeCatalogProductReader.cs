using Plantry.Pantry.Domain;
using Plantry.Recipes.Application;
using Plantry.SharedKernel;

namespace Plantry.Recipes.Services;

public sealed class RecipeCatalogProductReader(
    IProductRepository products,
    IUnitRepository units,
    ICategoryRepository categories)
    : ICatalogProductReader
{
    private IReadOnlyList<Unit>? _units;

    private async Task<IReadOnlyList<Unit>> UnitsAsync(CancellationToken ct) =>
        _units ??= await units.ListAsync(ct);

    public async Task<CatalogProduct?> FindAsync(Guid productId, CancellationToken ct = default)
    {
        var product = await products.FindAsync(ProductId.From(productId), ct);
        if (product is null) return null;

        // Parent/variant tree (DM-10/DM-19): when this product is a parent, expose its live variants
        // for fulfillment rollup; ListVariantsAsync returns archived variants too, so filter them out.
        IReadOnlyList<Guid> variantIds = product.IsParent
            ? (await products.ListVariantsAsync(product.Id, ct))
                .Where(v => !v.IsArchived)
                .Select(v => v.Id.Value)
                .ToList()
            : [];

        return new CatalogProduct(
            product.Id.Value,
            product.Name,
            product.TrackStock,
            product.DefaultUnitId.Value,
            product.ParentProductId?.Value,
            product.IsParent,
            variantIds);
    }

    public async Task<IReadOnlyList<CatalogProductCandidate>> SearchAsync(string nameQuery, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(nameQuery)) return [];

        var active = await products.ListActiveAsync(ct);

        // Build a name→product map for lookup after ranking (names are unique within a household catalog).
        var byName = active.ToDictionary(p => p.Name);

        // Rank via the shared ProductNameMatcher (same algorithm as TakeStockReaderAdapter,
        // so results are consistent wherever the _ProductSearchCreateSheet is used).
        var hits = ProductNameMatcher.Rank(
            active.Select(p => (p.Id.Value, p.Name)),
            nameQuery.Trim());

        return hits
            .Select(h =>
            {
                var p = byName[h.Name];
                return new CatalogProductCandidate(p.Id.Value, p.Name, p.TrackStock, p.DefaultUnitId.Value, h.Score);
            })
            .ToList();
    }

    public async Task<IReadOnlyDictionary<Guid, CatalogProductSummary>> ResolveSummariesAsync(
        IReadOnlyList<Guid> productIds, CancellationToken ct = default)
    {
        if (productIds.Count == 0) return EmptySummaries;

        // Single batched query (no per-row N+1); the variant tree is intentionally not loaded here.
        var found = await products.ListByIdsAsync(productIds.Distinct().Select(ProductId.From), ct);
        return found.ToDictionary(
            p => p.Id.Value,
            p => new CatalogProductSummary(p.Id.Value, p.Name, p.TrackStock, p.IsProduced));
    }

    public async Task<IReadOnlyDictionary<Guid, CatalogProduct>> FindManyWithVariantsAsync(
        IReadOnlyList<Guid> productIds, CancellationToken ct = default)
    {
        if (productIds.Count == 0) return EmptyProducts;

        var distinctIds = productIds.Distinct().ToList();

        // One query for the requested products plus every variant child of any requested parent
        // (DM-19), instead of a FindAsync-per-product N+1. The variant tree is rebuilt in memory below.
        var loaded = await products.ListWithVariantsAsync(distinctIds.Select(ProductId.From).ToList(), ct);

        var byId = loaded.ToDictionary(p => p.Id.Value);

        // Live (non-archived) variants grouped by parent id — mirrors FindAsync, which filters archived
        // variants out of the rollup tree.
        var liveVariantsByParent = loaded
            .Where(p => p.ParentProductId is not null && !p.IsArchived)
            .GroupBy(p => p.ParentProductId!.Value.Value)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<Guid>)g.Select(v => v.Id.Value).ToList());

        var unitsByParent = loaded.Where(v => v.ParentProductId.HasValue)
            .GroupBy(v => v.ParentProductId!.Value.Value)
            .ToDictionary(g => g.Key, g => g.ToDictionary(v => v.Id.Value, v => v.DefaultUnitId.Value));
        var result = new Dictionary<Guid, CatalogProduct>(distinctIds.Count);
        foreach (var id in distinctIds)
        {
            if (!byId.TryGetValue(id, out var product)) continue;
            IReadOnlyList<Guid> variantIds = product.IsParent
                ? liveVariantsByParent.GetValueOrDefault(id, [])
                : [];
            result[id] = new CatalogProduct(
                product.Id.Value,
                product.Name,
                product.TrackStock,
                product.DefaultUnitId.Value,
                product.ParentProductId?.Value,
                product.IsParent,
                variantIds,
                unitsByParent.GetValueOrDefault(id, []));
        }
        return result;
    }

    public async Task<IReadOnlyDictionary<Guid, CatalogProductLookup>> FindManyAsync(
        IReadOnlyList<Guid> productIds, CancellationToken ct = default)
    {
        if (productIds.Count == 0) return EmptyLookups;

        // Single batched query (no per-row N+1). ListByIdsAsync is RLS-scoped and returns
        // archived products too — matching FindAsync's existence semantics for the select path. The
        // parent/variant tree is intentionally not loaded (the authoring select path never reads it).
        var found = await products.ListByIdsAsync(productIds.Distinct().Select(ProductId.From), ct);
        return found.ToDictionary(
            p => p.Id.Value,
            p => new CatalogProductLookup(p.Id.Value, p.Name, p.TrackStock, p.DefaultUnitId.Value));
    }

    public async Task<IReadOnlyDictionary<Guid, string>> ResolveUnitCodesAsync(
        IReadOnlyList<Guid> unitIds, CancellationToken ct = default)
    {
        if (unitIds.Count == 0) return EmptyCodes;

        // Units are small household reference data; one ListAsync, filtered to the requested ids
        // (mirrors CatalogReadFacade.GetUnitCodesAsync).
        var wanted = unitIds.ToHashSet();
        var all = await UnitsAsync(ct);
        return all
            .Where(u => wanted.Contains(u.Id.Value))
            .ToDictionary(u => u.Id.Value, u => u.Code);
    }

    public async Task<IReadOnlyDictionary<Guid, bool>> ResolveUnitDisplayStylesAsync(
        IReadOnlyList<Guid> unitIds, CancellationToken ct = default)
    {
        if (unitIds.Count == 0) return EmptyStyles;

        // Units are small household reference data; one ListAsync, filtered to the requested ids
        // (mirrors ResolveUnitCodesAsync above).
        var wanted = unitIds.ToHashSet();
        var all = await UnitsAsync(ct);
        return all
            .Where(u => wanted.Contains(u.Id.Value))
            .ToDictionary(u => u.Id.Value, u => u.DisplayStyle == DisplayStyle.Fraction);
    }

    public async Task<IReadOnlyList<CatalogUnitOption>> ListUnitsAsync(CancellationToken ct = default)
    {
        var all = await UnitsAsync(ct);
        return all
            .OrderBy(u => u.Code)
            .Select(u => new CatalogUnitOption(u.Id.Value, u.Code, u.Dimension.ToDbValue(), u.FactorToBase))
            .ToList();
    }

    public async Task<IReadOnlyList<CatalogGroupOption>> ListGroupsAsync(CancellationToken ct = default)
    {
        var active = await products.ListActiveAsync(ct);
        return active
            .Where(p => p.IsParent)
            .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .Select(p => new CatalogGroupOption(p.Id.Value, p.Name))
            .ToList();
    }

    public async Task<IReadOnlyList<CatalogCategoryOption>> ListCategoriesAsync(CancellationToken ct = default)
    {
        var activeCategories = await categories.ListActiveAsync(ct);
        return activeCategories
            .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .Select(c => new CatalogCategoryOption(c.Id.Value, c.Name))
            .ToList();
    }

    private static readonly IReadOnlyDictionary<Guid, CatalogProductSummary> EmptySummaries =
        new Dictionary<Guid, CatalogProductSummary>();
    private static readonly IReadOnlyDictionary<Guid, CatalogProductLookup> EmptyLookups =
        new Dictionary<Guid, CatalogProductLookup>();
    private static readonly IReadOnlyDictionary<Guid, CatalogProduct> EmptyProducts =
        new Dictionary<Guid, CatalogProduct>();
    private static readonly IReadOnlyDictionary<Guid, string> EmptyCodes = new Dictionary<Guid, string>();
    private static readonly IReadOnlyDictionary<Guid, bool> EmptyStyles = new Dictionary<Guid, bool>();
}
