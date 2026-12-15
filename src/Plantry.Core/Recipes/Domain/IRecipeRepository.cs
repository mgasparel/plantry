using Plantry.SharedKernel;

namespace Plantry.Recipes.Domain;

public interface IRecipeRepository
{
    /// <summary>Read only the requested roots and their transitive inclusion graph.</summary>
    async Task<IReadOnlyDictionary<RecipeId, Recipe>> LoadGraphAsync(
        IEnumerable<RecipeId> roots, CancellationToken ct)
    {
        var seen = new HashSet<RecipeId>();
        var pending = new Queue<RecipeId>(roots);
        var result = new Dictionary<RecipeId, Recipe>();
        while (pending.TryDequeue(out var id))
        {
            if (!seen.Add(id) || await GetByIdAsync(id, ct) is not { } recipe) continue;
            result.Add(id, recipe);
            foreach (var inclusion in recipe.Inclusions) pending.Enqueue(inclusion.SubRecipeId);
        }
        return result;
    }

    Task AddAsync(Recipe recipe, CancellationToken ct = default);

    /// <summary>
    /// Loads the recipe with its ingredients, tag memberships, and photo.
    /// Returns null if not found (or filtered by household RLS/query-filter).
    /// </summary>
    Task<Recipe?> GetByIdAsync(RecipeId id, CancellationToken ct = default);

    /// <summary>
    /// Resolves which of the given recipe ids exist in the household — the sub-recipe existence check
    /// <c>AuthorRecipe</c> runs for each inclusion (recipe-composition.md N4), in a single round-trip
    /// instead of an await-per-id <see cref="GetByIdAsync"/> loop (plantry-xgmb). Existence semantics
    /// match <see cref="GetByIdAsync"/>: RLS/query-filter scoped, archived recipes included; no
    /// navigation properties are loaded (PK projection only).
    ///
    /// <para>The default implementation falls back to a per-id <see cref="GetByIdAsync"/> loop so test
    /// doubles need not reimplement it; the production repository overrides it with one batched query.</para>
    /// </summary>
    async Task<IReadOnlySet<RecipeId>> ResolveExistingIdsAsync(IReadOnlyList<RecipeId> ids, CancellationToken ct = default)
    {
        var found = new HashSet<RecipeId>();
        foreach (var id in ids)
            if (await GetByIdAsync(id, ct) is not null)
                found.Add(id);
        return found;
    }

    Task SaveChangesAsync(CancellationToken ct = default);

    /// <summary>
    /// Returns true if a recipe with the given name already exists for this household.
    /// Used by the application layer to enforce R1 (name uniqueness).
    /// </summary>
    Task<bool> NameExistsAsync(HouseholdId householdId, string name, CancellationToken ct = default);

    /// <summary>
    /// Lists all non-archived household recipes for the Browse page (J1/J2, recipes.md resolved call 6).
    /// Loads ingredients and tag memberships but NOT the recipe_photo (resolved call 3 — photo is
    /// loaded lazily via a separate image endpoint when gallery view requests the thumbnail).
    /// Ordered by name for a stable default query; final sort is applied in the application layer.
    /// </summary>
    Task<IReadOnlyList<Recipe>> ListForBrowseAsync(CancellationToken ct = default);

    /// <summary>
    /// Returns the set of recipe ids that have a stored photo, scoped to the current household by
    /// the RLS query filter. Selects only the PK column — no photo bytes are loaded.
    /// Used by <see cref="BrowseRecipesQuery"/> to populate <c>HasPhoto</c> without an eager Include
    /// that would drag the <c>bytea</c> column into the browse query (resolved call 3).
    /// </summary>
    Task<IReadOnlySet<RecipeId>> ListRecipeIdsWithPhotoAsync(CancellationToken ct = default);

    /// <summary>
    /// Returns true if the household has at least one non-archived recipe — used for the
    /// Today-page cold-start check to avoid materializing the full browse list.
    /// </summary>
    Task<bool> AnyForHouseholdAsync(HouseholdId householdId, CancellationToken ct = default);

    /// <summary>
    /// Resolves recipe names for the given set of recipe ids (plantry-26g, Shopping→Recipes ACL).
    /// Returns a dictionary of id → name for non-archived recipes whose id is in <paramref name="ids"/>.
    /// Ids not found in the household (deleted or not accessible via RLS) are silently omitted.
    /// No navigation properties are loaded — this is a lightweight name-projection query only.
    /// </summary>
    Task<IReadOnlyDictionary<RecipeId, string>> GetRecipeNamesByIdAsync(IReadOnlyList<RecipeId> ids, CancellationToken ct = default);

    /// <summary>
    /// Batched sub-recipe display resolution for the inclusion preview rows on the Recipe Details and
    /// Cook pages (recipe-composition.md §5/§6, ADR-024 read-layer companion to ADR-021) — the name and
    /// <see cref="RecipeSummary.DefaultServings"/> each inclusion group heading needs, in one round-trip
    /// instead of an await-per-sub-recipe <see cref="GetByIdAsync"/> loop. Unlike
    /// <see cref="GetRecipeNamesByIdAsync"/> this does NOT filter archived recipes — an inclusion may
    /// reference a sub-recipe that was archived after being included (matches
    /// <see cref="GetByIdAsync"/>'s existence semantics: RLS-scoped, archived included). No navigation
    /// properties are loaded — this is a lightweight name+servings projection only.
    ///
    /// <para>The default implementation falls back to a per-id <see cref="GetByIdAsync"/> loop so test
    /// doubles need not reimplement it; the production repository overrides it with one batched query.</para>
    /// </summary>
    async Task<IReadOnlyDictionary<RecipeId, RecipeSummary>> GetSummariesByIdsAsync(
        IReadOnlyList<RecipeId> ids, CancellationToken ct = default)
    {
        var result = new Dictionary<RecipeId, RecipeSummary>();
        foreach (var id in ids.Distinct())
        {
            var recipe = await GetByIdAsync(id, ct);
            if (recipe is not null)
                result[id] = new RecipeSummary(recipe.Id, recipe.Name, recipe.DefaultServings);
        }
        return result;
    }

    /// <summary>
    /// Returns every inclusion edge (parent → sub) in the current household (recipe-composition.md N4/D5).
    /// The application layer walks this graph at save to reject cycles (N4); household recipe counts make
    /// the full-edge load trivially cheap. Household-scoped by the RLS query filter (ADR-008).
    /// </summary>
    Task<IReadOnlyList<RecipeInclusionEdge>> ListInclusionEdgesAsync(CancellationToken ct = default);

    /// <summary>
    /// Batched inclusion-row lookup for a set of PARENT recipe ids — every <see cref="Inclusion"/>
    /// (id, sub-recipe id, servings) each parent directly declares, keyed by parent id, in one
    /// round-trip. Lets a breadth-first tree walk (e.g. the Cook page's inclusion-group metadata,
    /// recipe-composition.md §6) resolve one WHOLE LEVEL of the inclusion tree per call instead of
    /// materializing a full <see cref="Recipe"/> aggregate (ingredients, tags, photo) per node via
    /// <see cref="GetByIdAsync"/> — query count then scales with tree DEPTH, not node count. Mirrors
    /// <see cref="ListInclusionEdgesAsync"/>'s no-aggregate-materialization discipline, narrowed to a
    /// caller-supplied id set. A parent id with no inclusions (or not found) is simply OMITTED from
    /// the result — same "absent means unresolved" convention as <see cref="GetSummariesByIdsAsync"/>.
    /// Household-scoped by the RLS query filter (ADR-008).
    ///
    /// <para>The default implementation falls back to a per-parent <see cref="GetByIdAsync"/> loop so
    /// test doubles need not reimplement it; the production repository overrides it with one batched
    /// projection query.</para>
    /// </summary>
    async Task<IReadOnlyDictionary<RecipeId, IReadOnlyList<RecipeInclusionRow>>> GetInclusionsByParentIdsAsync(
        IReadOnlyList<RecipeId> parentIds, CancellationToken ct = default)
    {
        var result = new Dictionary<RecipeId, IReadOnlyList<RecipeInclusionRow>>();
        foreach (var parentId in parentIds.Distinct())
        {
            var recipe = await GetByIdAsync(parentId, ct);
            if (recipe is null || recipe.Inclusions.Count == 0) continue;
            result[parentId] = recipe.Inclusions
                .Select(i => new RecipeInclusionRow(i.Id, i.SubRecipeId, i.Servings))
                .ToList();
        }
        return result;
    }

    /// <summary>
    /// Returns the ids of recipes that include <paramref name="subRecipeId"/> via an inclusion line
    /// (recipe-composition.md N5/D12). When <paramref name="transitive"/> is false (the default) only
    /// direct includers are returned — the set the N5 archival guard counts ("used by N recipes"); when
    /// true the reverse graph is walked to include indirect includers. Household-scoped by the RLS query
    /// filter (ADR-008).
    /// </summary>
    Task<IReadOnlySet<RecipeId>> GetIncluderIdsAsync(
        RecipeId subRecipeId, bool transitive = false, CancellationToken ct = default);

    /// <summary>
    /// Returns every non-archived household recipe that directly references <paramref name="productId"/>
    /// (plantry-o0r8) — either via an ingredient line (<see cref="ProductRecipeReference.IsConsumer"/>,
    /// "Used in") or as its declared cook yield (<see cref="ProductRecipeReference.IsProducer"/>, "Made by",
    /// <see cref="Recipe.YieldProductId"/>, recipe-composition.md §9). A recipe with both a matching
    /// ingredient line and a matching yield sets both flags on the same entry rather than appearing twice.
    ///
    /// <para>v1 scope is DIRECT references only (design decision, plantry-o0r8) — a product consumed only
    /// by a sub-recipe that some other recipe includes is NOT surfaced transitively through the inclusion
    /// graph; expanding through inclusions was deferred pending product input. Household-scoped by the RLS
    /// query filter (ADR-008).</para>
    ///
    /// <para>The default implementation falls back to <see cref="ListForBrowseAsync"/> (already loads
    /// Ingredients) so test doubles need not reimplement it; the production repository overrides it with a
    /// targeted query that avoids loading every household recipe's full ingredient set.</para>
    /// </summary>
    async Task<IReadOnlyList<ProductRecipeReference>> ListRecipesReferencingProductAsync(
        Guid productId, CancellationToken ct = default)
    {
        var all = await ListForBrowseAsync(ct);
        return all
            .Where(r => r.YieldProductId == productId || r.Ingredients.Any(i => i.ProductId == productId))
            .Select(r => new ProductRecipeReference(
                r.Id,
                r.Name,
                IsConsumer: r.Ingredients.Any(i => i.ProductId == productId),
                IsProducer: r.YieldProductId == productId))
            .ToList();
    }
}

/// <summary>One directed inclusion edge: <see cref="ParentId"/> includes <see cref="SubId"/> (N4 graph).</summary>
public readonly record struct RecipeInclusionEdge(RecipeId ParentId, RecipeId SubId);

/// <summary>
/// The display slice of a sub-recipe an inclusion group heading needs — name and default servings.
/// See <see cref="IRecipeRepository.GetSummariesByIdsAsync"/>.
/// </summary>
public readonly record struct RecipeSummary(RecipeId Id, string Name, int DefaultServings);

/// <summary>
/// One inclusion row (id, sub-recipe id, servings) belonging to some parent recipe, resolved without
/// materializing the owning <see cref="Recipe"/> aggregate. See
/// <see cref="IRecipeRepository.GetInclusionsByParentIdsAsync"/>.
/// </summary>
public readonly record struct RecipeInclusionRow(InclusionId Id, RecipeId SubRecipeId, decimal Servings);

/// <summary>
/// One recipe's direct relationship to a product — a consumer (a direct ingredient line matches), a
/// producer (the declared yield matches), or both. See
/// <see cref="IRecipeRepository.ListRecipesReferencingProductAsync"/>.
/// </summary>
public readonly record struct ProductRecipeReference(RecipeId RecipeId, string Name, bool IsConsumer, bool IsProducer);
