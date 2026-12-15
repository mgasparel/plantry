using Plantry.Recipes.Application;
using Plantry.Recipes.Domain;
using Plantry.SharedKernel;
using Plantry.SharedKernel.Domain;
using Plantry.SharedKernel.Tenancy;

namespace Plantry.Tests.Unit.Recipes.Application;

internal sealed class FakeTenantContext(Guid? householdId) : ITenantContext
{
    public Guid? HouseholdId { get; } = householdId;
}

/// <summary>
/// <paramref name="zone"/> defaults to UTC (matching <see cref="IClock.Zone"/>'s own default) — pass an
/// explicit zone only when a test specifically exercises local-vs-UTC calendar-day behaviour (e.g.
/// <c>BrowseRecipesQueryTests</c>'s Today_Uses_The_Local_Calendar_Day_{West,East}_Of_Utc_* cases, plantry-l639).
/// </summary>
internal sealed class FixedClock(DateTimeOffset now, TimeZoneInfo? zone = null) : IClock
{
    public DateTimeOffset UtcNow { get; } = now;
    public TimeZoneInfo Zone { get; } = zone ?? TimeZoneInfo.Utc;
}

/// <summary>Returns a fixed "expiring soon" horizon for <c>FulfillmentService.ComputeAsync</c>.
/// Defaults to 7 (the Inventory default) so browse "use soon" behaviour matches the widget.</summary>
internal sealed class FakeExpiringSoonHorizonReader(int days = 7) : Plantry.Pantry.Application.IExpiringSoonHorizon
{
    public Task<int> GetDaysAsync(CancellationToken ct = default) => Task.FromResult(days);
}

internal sealed class FakeRecipeRepository : IRecipeRepository
{
    public List<Recipe> Items { get; } = [];
    public int SaveChangesCalls { get; private set; }

    public Task AddAsync(Recipe recipe, CancellationToken ct = default)
    {
        Items.Add(recipe);
        return Task.CompletedTask;
    }

    public Task<Recipe?> GetByIdAsync(RecipeId id, CancellationToken ct = default) =>
        Task.FromResult(Items.SingleOrDefault(r => r.Id == id));

    public Task SaveChangesAsync(CancellationToken ct = default)
    {
        SaveChangesCalls++;
        return Task.CompletedTask;
    }

    public Task<bool> NameExistsAsync(HouseholdId householdId, string name, CancellationToken ct = default) =>
        Task.FromResult(Items.Any(r =>
            r.HouseholdId == householdId && string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase)));

    public Task<IReadOnlyList<Recipe>> ListForBrowseAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<Recipe>>(Items.Where(r => r.ArchivedAt == null).OrderBy(r => r.Name).ToList());

    public Task<IReadOnlySet<RecipeId>> ListRecipeIdsWithPhotoAsync(CancellationToken ct = default)
    {
        IReadOnlySet<RecipeId> result = Items.Where(r => r.Photo is not null).Select(r => r.Id).ToHashSet();
        return Task.FromResult(result);
    }

    public Task<bool> AnyForHouseholdAsync(HouseholdId householdId, CancellationToken ct = default) =>
        Task.FromResult(Items.Any(r => r.HouseholdId == householdId && r.ArchivedAt == null));

    public Task<IReadOnlyDictionary<RecipeId, string>> GetRecipeNamesByIdAsync(
        IReadOnlyList<RecipeId> ids, CancellationToken ct = default)
    {
        var wanted = ids.ToHashSet();
        IReadOnlyDictionary<RecipeId, string> result = Items
            .Where(r => wanted.Contains(r.Id) && r.ArchivedAt == null)
            .ToDictionary(r => r.Id, r => r.Name);
        return Task.FromResult(result);
    }

    public Task<IReadOnlyList<RecipeInclusionEdge>> ListInclusionEdgesAsync(CancellationToken ct = default)
    {
        IReadOnlyList<RecipeInclusionEdge> edges = Items
            .SelectMany(r => r.Inclusions.Select(i => new RecipeInclusionEdge(r.Id, i.SubRecipeId)))
            .ToList();
        return Task.FromResult(edges);
    }

    public Task<IReadOnlySet<RecipeId>> GetIncluderIdsAsync(
        RecipeId subRecipeId, bool transitive = false, CancellationToken ct = default)
    {
        var edges = Items
            .SelectMany(r => r.Inclusions.Select(i => new RecipeInclusionEdge(r.Id, i.SubRecipeId)))
            .ToList();

        if (!transitive)
        {
            IReadOnlySet<RecipeId> direct = edges
                .Where(e => e.SubId == subRecipeId)
                .Select(e => e.ParentId)
                .ToHashSet();
            return Task.FromResult(direct);
        }

        var bySub = edges
            .GroupBy(e => e.SubId)
            .ToDictionary(g => g.Key, g => g.Select(e => e.ParentId).ToList());
        var result = new HashSet<RecipeId>();
        var queue = new Queue<RecipeId>();
        queue.Enqueue(subRecipeId);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (!bySub.TryGetValue(current, out var parents)) continue;
            foreach (var parent in parents)
                if (result.Add(parent))
                    queue.Enqueue(parent);
        }
        IReadOnlySet<RecipeId> transitiveResult = result;
        return Task.FromResult(transitiveResult);
    }
}

internal sealed class FakeRecipeRatingRepository : IRecipeRatingRepository
{
    public List<RecipeRating> Items { get; } = [];
    public int SaveChangesCalls { get; private set; }

    public Task AddAsync(RecipeRating rating, CancellationToken ct = default)
    {
        Items.Add(rating);
        return Task.CompletedTask;
    }

    public void Remove(RecipeRating rating) => Items.Remove(rating);

    public Task<RecipeRating?> FindAsync(RecipeId recipeId, Guid userId, CancellationToken ct = default) =>
        Task.FromResult(Items.SingleOrDefault(r => r.RecipeId == recipeId && r.UserId == userId));

    public Task<IReadOnlyList<RecipeRating>> ListByRecipeAsync(RecipeId recipeId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<RecipeRating>>(Items.Where(r => r.RecipeId == recipeId).ToList());

    public Task<IReadOnlyList<RecipeRating>> ListByRecipeIdsAsync(
        IReadOnlyList<RecipeId> recipeIds, CancellationToken ct = default)
    {
        var wanted = recipeIds.ToHashSet();
        return Task.FromResult<IReadOnlyList<RecipeRating>>(Items.Where(r => wanted.Contains(r.RecipeId)).ToList());
    }

    public Task SaveChangesAsync(CancellationToken ct = default)
    {
        SaveChangesCalls++;
        return Task.CompletedTask;
    }
}

internal sealed class FakeSubstitutionRepository : ISubstitutionRepository
{
    public List<Substitution> Items { get; } = [];
    public int SaveChangesCalls { get; private set; }

    public Task AddAsync(Substitution substitution, CancellationToken ct = default)
    {
        Items.Add(substitution);
        return Task.CompletedTask;
    }

    public void Remove(Substitution substitution) => Items.Remove(substitution);

    public Task<Substitution?> GetByIdAsync(SubstitutionId id, CancellationToken ct = default) =>
        Task.FromResult(Items.SingleOrDefault(s => s.Id == id));

    public Task<Substitution?> FindByPairAsync(
        Guid substituteProductId, Guid targetProductId, CancellationToken ct = default) =>
        Task.FromResult(Items.SingleOrDefault(s =>
            s.SubstituteProductId == substituteProductId && s.TargetProductId == targetProductId));

    public Task SaveChangesAsync(CancellationToken ct = default)
    {
        SaveChangesCalls++;
        return Task.CompletedTask;
    }
}

/// <summary>
/// Substitution-edge read-side fake for <c>FulfillmentService</c> (plantry-aqpa.2). Empty by default —
/// every existing test predates substitution and must keep behaving identically; call
/// <see cref="Add"/> to opt a specific test into substitution edges.
/// </summary>
internal sealed class FakeSubstitutionReader : ISubstitutionReader
{
    private readonly Dictionary<Guid, List<SubstitutionEdge>> _byTarget = [];

    public FakeSubstitutionReader Add(SubstitutionEdge edge)
    {
        if (!_byTarget.TryGetValue(edge.TargetProductId, out var list))
            _byTarget[edge.TargetProductId] = list = [];
        list.Add(edge);
        return this;
    }

    public Task<IReadOnlyDictionary<Guid, IReadOnlyList<SubstitutionEdge>>> ListByTargetProductIdsAsync(
        IReadOnlyList<Guid> targetProductIds, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyDictionary<Guid, IReadOnlyList<SubstitutionEdge>>>(
            targetProductIds
                .Where(_byTarget.ContainsKey)
                .ToDictionary(id => id, id => (IReadOnlyList<SubstitutionEdge>)_byTarget[id]));

    public Task<IReadOnlyList<SubstitutionEdge>> ListTouchingProductAsync(Guid productId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<SubstitutionEdge>>([]);
}

internal sealed class FakeHouseholdMemberReader : Plantry.Identity.Application.IHouseholdMemberReader
{
    public List<Plantry.Identity.Application.HouseholdMember> Items { get; } = [];

    public Task<IReadOnlyList<Plantry.Identity.Application.HouseholdMember>> ListMembersAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<Plantry.Identity.Application.HouseholdMember>>(Items.OrderBy(m => m.DisplayName).ToList());
}

internal sealed class FakeTagRepository : ITagRepository
{
    public List<Tag> Items { get; } = [];
    public int SaveChangesCalls { get; private set; }

    /// <summary>Opt out of <see cref="ListAllAsync"/>'s name sort so a test can prove the SUT's own
    /// ordering is load-bearing (a pre-sorted fake would mask a dropped OrderBy in the SUT).</summary>
    public bool PreserveInsertionOrder { get; set; }

    public Task<Tag?> FindByNameAsync(HouseholdId householdId, string name, CancellationToken ct = default) =>
        Task.FromResult(Items.SingleOrDefault(t =>
            t.HouseholdId == householdId && string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase)));

    public Task<Tag?> GetByIdAsync(TagId id, CancellationToken ct = default) =>
        Task.FromResult(Items.SingleOrDefault(t => t.Id == id));

    public Task<IReadOnlyDictionary<TagId, string>> ResolveNamesAsync(
        IReadOnlyList<TagId> ids, CancellationToken ct = default)
    {
        // Archived tags are included intentionally so existing recipe references render.
        IReadOnlyDictionary<TagId, string> result = Items
            .Where(t => ids.Contains(t.Id))
            .ToDictionary(t => t.Id, t => t.Name);
        return Task.FromResult(result);
    }

    public Task AddAsync(Tag tag, CancellationToken ct = default)
    {
        Items.Add(tag);
        return Task.CompletedTask;
    }

    public Task SaveChangesAsync(CancellationToken ct = default)
    {
        SaveChangesCalls++;
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<Tag>> ListAllAsync(bool activeOnly = false, CancellationToken ct = default)
    {
        var query = Items.AsEnumerable();
        if (activeOnly) query = query.Where(t => !t.IsArchived);
        if (!PreserveInsertionOrder) query = query.OrderBy(t => t.Name);
        return Task.FromResult<IReadOnlyList<Tag>>(query.ToList());
    }
}

internal sealed class FakeCatalogProductReader : ICatalogProductReader
{
    private readonly Dictionary<Guid, CatalogProduct> _products = [];
    private readonly List<CatalogUnitOption> _units = [];

    /// <summary>
    /// Ids marked home-produced (<c>Product.IsProduced</c>) for <see cref="ResolveSummariesAsync"/>
    /// (plantry-4osq). Kept out-of-band because <see cref="CatalogProduct"/> — the tree-carrying record
    /// <see cref="FindAsync"/>/<see cref="FindManyWithVariantsAsync"/> return — deliberately does NOT
    /// carry IsProduced: it is not on the Recipes-side ACL at all, only <see cref="CatalogProductSummary"/>
    /// (the issue's root cause). See <see cref="MarkProduced"/>.
    /// </summary>
    private readonly HashSet<Guid> _produced = [];

    public CatalogProduct AddTracked(Guid defaultUnitId, string name = "Flour")
    {
        var p = new CatalogProduct(Guid.CreateVersion7(), name, TrackStock: true, defaultUnitId, null, false, []);
        _products[p.Id] = p;
        return p;
    }

    /// <summary>Marks an already-registered product id as home-produced (<c>Product.IsProduced</c> = true)
    /// so a subsequent <see cref="ResolveSummariesAsync"/> reports it (plantry-4osq).</summary>
    public void MarkProduced(Guid id) => _produced.Add(id);

    /// <summary>
    /// Registers a household unit so <see cref="ListUnitsAsync"/> can resolve it — used by the
    /// just-in-time yield-product creation tests (plantry-iejb), which look up the "ea" count unit.
    /// </summary>
    public void RegisterUnit(Guid id, string code, string dimension = "count") =>
        _units.Add(new CatalogUnitOption(id, code, dimension));

    public void Register(CatalogProduct product) => _products[product.Id] = product;

    /// <summary>Registers a specific product id as stock-tracked (track_stock = true).</summary>
    public void RegisterTracked(Guid id, string name = "Product") =>
        Register(new CatalogProduct(id, name, TrackStock: true, Guid.CreateVersion7(), null, false, []));

    /// <summary>Registers a specific product id as an untracked staple (track_stock = false).</summary>
    public void RegisterUntracked(Guid id, string name = "Staple") =>
        Register(new CatalogProduct(id, name, TrackStock: false, Guid.CreateVersion7(), null, false, []));

    public Task<CatalogProduct?> FindAsync(Guid productId, CancellationToken ct = default) =>
        Task.FromResult(_products.GetValueOrDefault(productId));

    public Task<IReadOnlyList<CatalogProductCandidate>> SearchAsync(string nameQuery, CancellationToken ct = default)
    {
        IReadOnlyList<CatalogProductCandidate> hits = _products.Values
            .Where(p => p.Name.Contains(nameQuery, StringComparison.OrdinalIgnoreCase))
            .Select(p => new CatalogProductCandidate(p.Id, p.Name, p.TrackStock, p.DefaultUnitId))
            .ToList();
        return Task.FromResult(hits);
    }

    public Task<IReadOnlyDictionary<Guid, CatalogProductSummary>> ResolveSummariesAsync(
        IReadOnlyList<Guid> productIds, CancellationToken ct = default)
    {
        IReadOnlyDictionary<Guid, CatalogProductSummary> result = productIds
            .Where(_products.ContainsKey)
            .Distinct()
            .ToDictionary(id => id, id => new CatalogProductSummary(
                id, _products[id].Name, _products[id].TrackStock, _produced.Contains(id)));
        return Task.FromResult(result);
    }

    public Task<IReadOnlyDictionary<Guid, string>> ResolveUnitCodesAsync(
        IReadOnlyList<Guid> unitIds, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyDictionary<Guid, string>>(new Dictionary<Guid, string>());

    public Task<IReadOnlyList<CatalogUnitOption>> ListUnitsAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<CatalogUnitOption>>(_units);

    public Task<IReadOnlyList<CatalogGroupOption>> ListGroupsAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<CatalogGroupOption>>([]);

    public Task<IReadOnlyList<CatalogCategoryOption>> ListCategoriesAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<CatalogCategoryOption>>([]);
}

/// <summary>
/// Records inline Catalog mutations for AuthorRecipe unit tests. Created products are registered into
/// the paired <see cref="FakeCatalogProductReader"/> (so a follow-up resolve sees them), and written
/// conversions are registered into the paired <see cref="FakeUnitConverter"/> (so the retry's path
/// check passes).
/// </summary>
internal sealed class FakeCatalogWriter(FakeCatalogProductReader reader, FakeUnitConverter converter) : ICatalogWriter
{
    public List<(string Name, Guid DefaultUnitId)> StaplesCreated { get; } = [];
    public List<(string Name, Guid DefaultUnitId, Guid? CategoryId, bool IsProduced)> TrackedProductsCreated { get; } = [];
    public List<(Guid ParentGroupId, string VariantName)> VariantsCreated { get; } = [];
    public List<(string GroupName, string VariantName, Guid DefaultUnitId)> GroupedProductsCreated { get; } = [];
    public List<(Guid ProductId, Guid FromUnitId, Guid ToUnitId, decimal Factor)> ConversionsAdded { get; } = [];

    /// <summary>
    /// When true, <see cref="CreateTrackedProductAsync"/> throws — simulating a rejected just-in-time
    /// yield-product creation (plantry-iejb), e.g. a duplicate-name conflict.
    /// </summary>
    public bool FailCreateTrackedProduct { get; set; }

    public Task<Guid> CreateUntrackedStapleAsync(string name, Guid defaultUnitId, CancellationToken ct = default)
    {
        StaplesCreated.Add((name, defaultUnitId));
        var staple = new CatalogProduct(Guid.CreateVersion7(), name, TrackStock: false, defaultUnitId, null, false, []);
        reader.Register(staple);
        return Task.FromResult(staple.Id);
    }

    public Task<Guid> CreateTrackedProductAsync(string name, Guid defaultUnitId, Guid? categoryId, Guid? defaultLocationId = null, bool isProduced = false, CancellationToken ct = default)
    {
        if (FailCreateTrackedProduct)
            throw new InvalidOperationException($"Create tracked product failed (simulated) for '{name}'.");

        TrackedProductsCreated.Add((name, defaultUnitId, categoryId, isProduced));
        var product = new CatalogProduct(Guid.CreateVersion7(), name, TrackStock: true, defaultUnitId, null, false, []);
        reader.Register(product);
        return Task.FromResult(product.Id);
    }

    public Task<Guid> CreateTrackedVariantAsync(Guid parentGroupId, string variantName, Guid? unitOverride, Guid? categoryOverride, Guid? locationOverride = null, CancellationToken ct = default)
    {
        VariantsCreated.Add((parentGroupId, variantName));
        // The variant has the parent's unit (simplified in the fake — unit override not tracked for simplicity).
        var defaultUnitId = unitOverride ?? Guid.CreateVersion7();
        var variant = new CatalogProduct(Guid.CreateVersion7(), variantName, TrackStock: true, defaultUnitId, parentGroupId, false, []);
        reader.Register(variant);
        return Task.FromResult(variant.Id);
    }

    public Task<Guid> CreateTrackedGroupedProductAsync(string groupName, string variantName, Guid defaultUnitId, Guid? categoryId, Guid? defaultLocationId = null, CancellationToken ct = default)
    {
        GroupedProductsCreated.Add((groupName, variantName, defaultUnitId));
        var variantId = Guid.CreateVersion7();
        var groupId = Guid.CreateVersion7();
        // Register only the variant — the group is an abstract parent and is not directly resolved.
        var variant = new CatalogProduct(variantId, variantName, TrackStock: true, defaultUnitId, groupId, false, []);
        reader.Register(variant);
        return Task.FromResult(variantId);
    }

    public Task AddConversionAsync(Guid productId, Guid fromUnitId, Guid toUnitId, decimal factor, CancellationToken ct = default)
    {
        ConversionsAdded.Add((productId, fromUnitId, toUnitId, factor));
        converter.AddPath(productId, fromUnitId, toUnitId, factor);
        return Task.CompletedTask;
    }
}

internal sealed class FakeUnitConverter : IUnitConverter
{
    private readonly Dictionary<(Guid Product, Guid From, Guid To), decimal> _paths = [];

    public void AddPath(Guid productId, Guid fromUnitId, Guid toUnitId, decimal factor) =>
        _paths[(productId, fromUnitId, toUnitId)] = factor;

    public Task<Result<decimal>> ConvertAsync(
        Guid productId, decimal amount, Guid fromUnitId, Guid toUnitId, CancellationToken ct = default)
    {
        if (fromUnitId == toUnitId)
            return Task.FromResult(Result<decimal>.Success(amount));
        if (_paths.TryGetValue((productId, fromUnitId, toUnitId), out var factor))
            return Task.FromResult(Result<decimal>.Success(amount * factor));
        return Task.FromResult(Result<decimal>.Failure(
            Error.Custom("Catalog.NoConversionPath", "No conversion path.")));
    }
}
