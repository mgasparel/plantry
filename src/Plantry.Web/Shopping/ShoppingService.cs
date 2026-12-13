using Plantry.Pantry.Domain;
using Plantry.Planning.Application;
using Plantry.Planning.Domain;
using Plantry.SharedKernel;
using Plantry.SharedKernel.Domain;
using Plantry.SharedKernel.Tenancy;
using Plantry.Web.Pages.Shared;

namespace Plantry.Web.Shopping;

public sealed record ShoppingBoardData(
    ShoppingListView? List,
    string DisplayCurrency,
    IReadOnlyList<PantrySuggestion> Suggestions,
    IReadOnlyList<ShoppingUnitOption> Units,
    IReadOnlyList<ShoppingCategoryOption> Categories);

public sealed record ShoppingProductSearchHit(
    Guid ProductId,
    string Name,
    bool IsParent,
    string? RankLabel,
    bool HasStockRecord,
    decimal? OnHand,
    string? UnitCode,
    bool IsLow);

/// <summary>
/// Shared Web-layer Shopping facade backing both the legacy Razor <c>Pages/Shopping/Index</c>
/// and <c>/api/v1/shopping/*</c> Minimal APIs without duplicating family dedup, search ranking,
/// or command orchestration.
/// </summary>
public sealed class ShoppingService(
    ShoppingListQueryService queryService,
    PantrySuggestionService suggestionService,
    IShoppingCatalogReader catalog,
    IShoppingPantryReader pantry,
    IShoppingListRepository repository,
    DisplayCurrencyAccessor displayCurrency,
    IClock clock,
    ITenantContext tenant,
    ILogger<AddItemCommand> addItemLogger,
    ILogger<CheckOffCommand> checkOffLogger,
    ILogger<UncheckItemCommand> uncheckLogger,
    ILogger<DeleteItemCommand> deleteLogger,
    ILogger<EditQuantityCommand> editQuantityLogger,
    ILogger<SetNoteCommand> setNoteLogger,
    ILogger<SetCategoryCommand> setCategoryLogger,
    ILogger<ClearCheckedCommand> clearCheckedLogger)
{
    public async Task<ShoppingBoardData> GetBoardAsync(CancellationToken ct = default)
    {
        var list = await queryService.GetListAsync(ct);
        var currency = await displayCurrency.GetAsync(ct);
        var suggestions = await LoadSuggestionsAsync(list, ct);
        var units = await catalog.ListUnitsAsync(ct);
        var categories = await catalog.ListCategoriesAsync(ct);

        return new ShoppingBoardData(list, currency, suggestions, units, categories);
    }

    /// <summary>
    /// Builds the "Running low in your pantry" suggestion list with parent/variant family dedup.
    /// Checked items remain excluded until cleared or deleted.
    /// </summary>
    public async Task<IReadOnlyList<PantrySuggestion>> LoadSuggestionsAsync(
        ShoppingListView? list,
        CancellationToken ct = default)
    {
        HashSet<Guid> onListProductIds = list is null
            ? []
            : list.Groups.SelectMany(g => g.Items)
                .Concat(list.UncategorizedItems)
                .Concat(list.CheckedItems)
                .Where(i => i.ProductId.HasValue)
                .Select(i => i.ProductId!.Value)
                .ToHashSet();

        var expanded = await ExpandFamilyAsync(onListProductIds, ct);
        return await suggestionService.GetSuggestionsAsync(expanded, ct);
    }

    /// <summary>
    /// Expands on-list product IDs to cover their entire parent/variant family so a variant on the list
    /// suppresses its parent (and a parent suppresses its variants).
    /// </summary>
    public async Task<IReadOnlySet<Guid>> ExpandFamilyAsync(
        IReadOnlySet<Guid> onListProductIds,
        CancellationToken ct = default)
    {
        if (onListProductIds.Count == 0)
            return onListProductIds;

        var families = await catalog.ResolveFamilyAsync(onListProductIds.ToList(), ct);

        var expanded = new HashSet<Guid>(onListProductIds);
        foreach (var id in onListProductIds)
        {
            if (!families.TryGetValue(id, out var family))
                continue;

            if (family.ParentId is { } parentId)
                expanded.Add(parentId);

            foreach (var variant in family.Variants)
                expanded.Add(variant.ProductId);
        }

        return expanded;
    }

    public async Task<IReadOnlyList<ShoppingProductSearchHit>> SearchProductsAsync(
        string? q,
        int limit = 20,
        CancellationToken ct = default)
    {
        var boundedLimit = Math.Clamp(limit, 1, 50);
        var candidates = await catalog.ListProductsAsync(ct);
        var isParentById = candidates.ToDictionary(p => p.ProductId, p => p.IsParent);

        List<(Guid ProductId, string Name, string? RankLabel)> matches;
        if (string.IsNullOrWhiteSpace(q))
        {
            matches = candidates
                .Take(boundedLimit)
                .Select(p => (p.ProductId, p.Name, (string?)null))
                .ToList();
        }
        else
        {
            var ranked = ProductNameMatcher.Rank(
                candidates.Select(p => (p.ProductId, p.Name)),
                q.Trim());
            matches = ranked
                .Take(boundedLimit)
                .Select((m, i) => (m.Id, m.Name, (string?)ProductNameMatcher.RankLabel(m.Score, isTopHit: i == 0)))
                .ToList();
        }

        var productIds = matches.Select(m => m.ProductId).ToList();
        var stockLevels = productIds.Count > 0
            ? await pantry.GetStockLevelsAsync(productIds, ct)
            : (IReadOnlyDictionary<Guid, ShoppingPantryStockLevel>)new Dictionary<Guid, ShoppingPantryStockLevel>();

        return matches
            .Select(m =>
            {
                var hasStock = stockLevels.TryGetValue(m.ProductId, out var stock);
                return new ShoppingProductSearchHit(
                    m.ProductId,
                    m.Name,
                    isParentById.GetValueOrDefault(m.ProductId),
                    m.RankLabel,
                    hasStock,
                    hasStock ? stock!.OnHand : null,
                    hasStock ? stock!.UnitCode : null,
                    hasStock && stock!.IsLow);
            })
            .ToList();
    }

    public async Task<ShoppingListId?> ResolveHouseholdListIdAsync(CancellationToken ct = default)
    {
        if (tenant.HouseholdId is not { } householdId)
            return null;

        var list = await repository.GetForHouseholdAsync(HouseholdId.From(householdId), ct);
        return list?.Id;
    }

    public async Task<Result<ShoppingListItemId>> AddItemAsync(
        Guid? productId,
        string? freeText,
        decimal? quantity,
        Guid? unitId,
        string? note,
        CancellationToken ct = default)
    {
        var hasProduct = productId.HasValue && productId.Value != Guid.Empty;
        var hasFreeText = !string.IsNullOrWhiteSpace(freeText);

        if (!hasProduct && !hasFreeText)
            return Error.Custom("Shopping.MissingTarget", "Choose a product or enter an item name.");

        if (quantity is <= 0)
            return Error.Custom("Shopping.InvalidQuantity", "Quantity must be greater than zero.");

        var normalizedFreeText = hasProduct ? null : freeText!.Trim();
        if (normalizedFreeText is { Length: > 200 })
            return Error.Custom("Shopping.FreeTextTooLong", "Item name must be 200 characters or fewer.");

        var normalizedNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        if (normalizedNote is { Length: > 500 })
            return Error.Custom("Shopping.NoteTooLong", "Note must be 500 characters or fewer.");

        var cmd = new AddItemCommand(
            productId: hasProduct ? productId : null,
            freeText: normalizedFreeText,
            quantity: quantity,
            unitId: unitId is { } uid && uid != Guid.Empty ? uid : null,
            note: normalizedNote,
            source: ItemSource.Manual,
            sourceRef: null,
            intentionalDuplicate: false,
            repository: repository,
            catalogReader: catalog,
            clock: clock,
            tenant: tenant,
            logger: addItemLogger);

        return await cmd.ExecuteAsync(ct);
    }

    public Task<Result> CheckOffAsync(Guid listId, Guid itemId, Guid userId, CancellationToken ct = default) =>
        new CheckOffCommand(
            ShoppingListId.From(listId),
            ShoppingListItemId.From(itemId),
            userId,
            repository,
            clock,
            tenant,
            checkOffLogger).ExecuteAsync(ct);

    public Task<Result> UncheckItemAsync(Guid listId, Guid itemId, CancellationToken ct = default) =>
        new UncheckItemCommand(
            ShoppingListId.From(listId),
            ShoppingListItemId.From(itemId),
            repository,
            clock,
            tenant,
            uncheckLogger).ExecuteAsync(ct);

    public Task<Result> DeleteItemAsync(Guid listId, Guid itemId, CancellationToken ct = default) =>
        new DeleteItemCommand(
            ShoppingListId.From(listId),
            ShoppingListItemId.From(itemId),
            repository,
            clock,
            tenant,
            deleteLogger).ExecuteAsync(ct);

    public Task<Result> EditQuantityAsync(
        Guid listId,
        Guid itemId,
        decimal? quantity,
        Guid? unitId,
        CancellationToken ct = default) =>
        new EditQuantityCommand(
            ShoppingListId.From(listId),
            ShoppingListItemId.From(itemId),
            quantity,
            unitId is { } uid && uid != Guid.Empty ? uid : null,
            repository,
            clock,
            tenant,
            editQuantityLogger).ExecuteAsync(ct);

    public Task<Result> SetNoteAsync(
        Guid listId,
        Guid itemId,
        string? note,
        CancellationToken ct = default) =>
        new SetNoteCommand(
            ShoppingListId.From(listId),
            ShoppingListItemId.From(itemId),
            note,
            repository,
            clock,
            tenant,
            setNoteLogger).ExecuteAsync(ct);

    public Task<Result> SetCategoryAsync(
        Guid listId,
        Guid itemId,
        Guid? categoryId,
        CancellationToken ct = default) =>
        new SetCategoryCommand(
            ShoppingListId.From(listId),
            ShoppingListItemId.From(itemId),
            categoryId is { } cid && cid != Guid.Empty ? cid : null,
            repository,
            clock,
            tenant,
            setCategoryLogger).ExecuteAsync(ct);

    public Task<Result<int>> ClearCheckedAsync(CancellationToken ct = default) =>
        new ClearCheckedCommand(
            repository,
            clock,
            tenant,
            clearCheckedLogger).ExecuteAsync(ct);
}
