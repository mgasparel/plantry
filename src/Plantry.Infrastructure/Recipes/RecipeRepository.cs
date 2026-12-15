using Plantry.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Plantry.Recipes.Domain;
using Plantry.SharedKernel;

namespace Plantry.Recipes.Infrastructure;

public sealed class RecipeRepository(PlantryDbContext db) : IRecipeRepository
{
    public async Task<IReadOnlyDictionary<RecipeId, Recipe>> LoadGraphAsync(
        IEnumerable<RecipeId> roots, CancellationToken ct)
    {
        var ids = roots.Select(r => r.Value).Distinct().ToArray();
        if (ids.Length == 0) return new Dictionary<RecipeId, Recipe>();

        // UNION terminates even for a corrupt cycle. Keep the edge rows for the domain
        // expander to detect the cycle and apply the caller's normal flat fallback.
        var household = db.CurrentHouseholdId;
        var closure = await db.Database.SqlQuery<Guid>($"""
            WITH RECURSIVE graph(id) AS (
                SELECT recipe_id FROM recipes.recipe
                WHERE household_id = {household} AND recipe_id = ANY({ids})
                UNION
                SELECT i.sub_recipe_id FROM recipes.recipe_inclusion i
                JOIN graph g ON g.id = i.recipe_id
                WHERE i.household_id = {household}
            )
            SELECT id AS "Value" FROM graph
            """).ToListAsync(ct);

        var keys = closure.Select(RecipeId.From).ToArray();
        return await db.Recipes.AsNoTracking().Where(r => keys.Contains(r.Id))
            .Include(r => r.Ingredients).Include(r => r.Inclusions)
            .AsSplitQuery().ToDictionaryAsync(r => r.Id, ct);
    }

    public async Task AddAsync(Recipe recipe, CancellationToken ct = default) =>
        await db.Recipes.AddAsync(recipe, ct);

    public Task<Recipe?> GetByIdAsync(RecipeId id, CancellationToken ct = default) =>
        db.Recipes
            .Include(r => r.Ingredients)
            .Include(r => r.Inclusions)
            .Include(r => r.Tags)
            .Include(r => r.Photo)
            .FirstOrDefaultAsync(r => r.Id == id, ct);

    public async Task<IReadOnlySet<RecipeId>> ResolveExistingIdsAsync(IReadOnlyList<RecipeId> ids, CancellationToken ct = default)
    {
        if (ids.Count == 0) return new HashSet<RecipeId>();
        var wanted = ids.ToHashSet();
        // Existence check mirrors GetByIdAsync — RLS-scoped, archived recipes included; PK projection only
        // (no Ingredients/Inclusions/Tags/Photo includes). EF translates Contains to a SQL IN (...) clause.
        var found = await db.Recipes.Where(r => wanted.Contains(r.Id)).Select(r => r.Id).ToListAsync(ct);
        return found.ToHashSet();
    }

    public Task SaveChangesAsync(CancellationToken ct = default) =>
        db.SaveChangesAsync(ct);

    public Task<bool> NameExistsAsync(HouseholdId householdId, string name, CancellationToken ct = default) =>
        db.Recipes.AnyAsync(r => r.HouseholdId == householdId && r.Name == name, ct);

    public async Task<IReadOnlyList<Recipe>> ListForBrowseAsync(CancellationToken ct = default) =>
        await db.Recipes.AsNoTracking().AsSplitQuery()
            .Include(r => r.Ingredients)
            .Include(r => r.Inclusions)
            .Include(r => r.Tags)
            .Where(r => r.ArchivedAt == null)
            .OrderBy(r => r.Name)
            .ToListAsync(ct);

    public async Task<IReadOnlySet<RecipeId>> ListRecipeIdsWithPhotoAsync(CancellationToken ct = default)
    {
        // Select only the PK column (recipe_id) from recipe_photo — no bytea loaded.
        // RLS query filter on RecipePhoto scopes to the current household automatically.
        var ids = await db.RecipePhotos
            .Select(p => p.Id)
            .ToListAsync(ct);
        return ids.ToHashSet();
    }

    public Task<bool> AnyForHouseholdAsync(HouseholdId householdId, CancellationToken ct = default) =>
        db.Recipes.AnyAsync(r => r.HouseholdId == householdId && r.ArchivedAt == null, ct);

    public async Task<IReadOnlyDictionary<RecipeId, string>> GetRecipeNamesByIdAsync(
        IReadOnlyList<RecipeId> ids,
        CancellationToken ct = default)
    {
        if (ids.Count == 0)
            return new Dictionary<RecipeId, string>();

        // Lightweight name-projection query with no navigation includes (no Ingredients/Tags/Photo).
        // The RLS interceptor scopes the query to the current household automatically (ADR-008).
        // EF translates the Contains against the value-converted Id column as a SQL IN (...) clause.
        var wanted = ids.ToHashSet();
        var results = await db.Recipes
            .Where(r => wanted.Contains(r.Id) && r.ArchivedAt == null)
            .Select(r => new { r.Id, r.Name })
            .ToListAsync(ct);

        return results.ToDictionary(r => r.Id, r => r.Name);
    }

    public async Task<IReadOnlyDictionary<RecipeId, RecipeSummary>> GetSummariesByIdsAsync(
        IReadOnlyList<RecipeId> ids,
        CancellationToken ct = default)
    {
        if (ids.Count == 0)
            return new Dictionary<RecipeId, RecipeSummary>();

        // Lightweight name+DefaultServings projection with no navigation includes (no Ingredients/Tags/
        // Photo) — unlike GetRecipeNamesByIdAsync this does NOT filter ArchivedAt, matching GetByIdAsync's
        // existence semantics (an inclusion may reference a sub-recipe archived after being included).
        // The RLS interceptor scopes the query to the current household automatically (ADR-008).
        var wanted = ids.ToHashSet();
        var results = await db.Recipes
            .Where(r => wanted.Contains(r.Id))
            .Select(r => new { r.Id, r.Name, r.DefaultServings })
            .ToListAsync(ct);

        return results.ToDictionary(r => r.Id, r => new RecipeSummary(r.Id, r.Name, r.DefaultServings));
    }

    public async Task<IReadOnlyDictionary<RecipeId, IReadOnlyList<RecipeInclusionRow>>> GetInclusionsByParentIdsAsync(
        IReadOnlyList<RecipeId> parentIds,
        CancellationToken ct = default)
    {
        if (parentIds.Count == 0)
            return new Dictionary<RecipeId, IReadOnlyList<RecipeInclusionRow>>();

        // One projection query for every inclusion row belonging to ANY of the given parents — no
        // Recipe aggregate materialization (mirrors ListInclusionEdgesAsync's discipline, narrowed by
        // parent id). Lets a breadth-first tree walk resolve one whole level per call. The RLS query
        // filter on Inclusion scopes rows to the current household automatically (ADR-008).
        var wanted = parentIds.ToHashSet();
        var rows = await db.Inclusions
            .Where(i => wanted.Contains(i.RecipeId))
            .Select(i => new { i.RecipeId, i.Id, i.SubRecipeId, i.Servings })
            .ToListAsync(ct);

        return rows
            .GroupBy(r => r.RecipeId)
            .ToDictionary(
                g => g.Key,
                IReadOnlyList<RecipeInclusionRow> (g) => g
                    .Select(r => new RecipeInclusionRow(r.Id, r.SubRecipeId, r.Servings))
                    .ToList());
    }

    public async Task<IReadOnlyList<RecipeInclusionEdge>> ListInclusionEdgesAsync(CancellationToken ct = default)
    {
        // Project only the two id columns — no aggregate materialization. The RLS query filter on
        // Inclusion scopes the edges to the current household automatically (ADR-008).
        var edges = await db.Inclusions
            .Select(i => new { i.RecipeId, i.SubRecipeId })
            .ToListAsync(ct);
        return edges.Select(e => new RecipeInclusionEdge(e.RecipeId, e.SubRecipeId)).ToList();
    }

    public async Task<IReadOnlySet<RecipeId>> GetIncluderIdsAsync(
        RecipeId subRecipeId, bool transitive = false, CancellationToken ct = default)
    {
        if (!transitive)
        {
            // Direct includers only — one indexed query (ix_recipe_inclusion_household_sub).
            var direct = await db.Inclusions
                .Where(i => i.SubRecipeId == subRecipeId)
                .Select(i => i.RecipeId)
                .Distinct()
                .ToListAsync(ct);
            return direct.ToHashSet();
        }

        // Transitive includers — walk the reverse (sub → parent) edges in memory. Household recipe counts
        // make loading the full edge set trivially cheap (recipe-composition.md D5).
        var edges = await ListInclusionEdgesAsync(ct);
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
            {
                if (result.Add(parent))
                    queue.Enqueue(parent);
            }
        }
        return result;
    }

    /// <summary>
    /// Targeted override of the interface's default (plantry-o0r8): rather than loading every household
    /// recipe's full ingredient set via <see cref="ListForBrowseAsync"/>, this runs two lean projection
    /// queries — <c>Ingredients.ProductId</c> for consumers, <c>Recipe.YieldProductId</c> for producers —
    /// and merges the results in memory. Both queries are RLS-scoped automatically (ADR-008).
    /// </summary>
    public async Task<IReadOnlyList<ProductRecipeReference>> ListRecipesReferencingProductAsync(
        Guid productId, CancellationToken ct = default)
    {
        var consumerRecipeIds = await db.Ingredients
            .Where(i => i.ProductId == productId)
            .Select(i => i.RecipeId)
            .Distinct()
            .ToListAsync(ct);

        var consumers = consumerRecipeIds.Count == 0
            ? []
            : await db.Recipes
                .Where(r => r.ArchivedAt == null && consumerRecipeIds.Contains(r.Id))
                .Select(r => new { r.Id, r.Name })
                .ToListAsync(ct);

        var producers = await db.Recipes
            .Where(r => r.ArchivedAt == null && r.YieldProductId == productId)
            .Select(r => new { r.Id, r.Name })
            .ToListAsync(ct);

        var consumerIds = consumers.Select(c => c.Id).ToHashSet();
        var producerIds = producers.Select(p => p.Id).ToHashSet();

        return consumers.Concat(producers)
            .GroupBy(r => r.Id)
            .Select(g => new ProductRecipeReference(
                g.Key, g.First().Name, consumerIds.Contains(g.Key), producerIds.Contains(g.Key)))
            .ToList();
    }
}
