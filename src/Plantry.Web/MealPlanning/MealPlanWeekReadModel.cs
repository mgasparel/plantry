using Plantry.Infrastructure.Tenancy;
using Npgsql;
using Plantry.Recipes.Application;
using Plantry.SharedKernel.Domain;
using Plantry.SharedKernel.Tenancy;

namespace Plantry.Web.MealPlanning;

/// <summary>
/// Contract for the page-wide cross-schema read model for the Meal Planner week page (ADR-021).
/// Extracted as an interface so the test harness can replace the real SQL implementation with
/// an in-memory fake without spawning a live database connection.
/// </summary>
public interface IMealPlanWeekReadModel
{
    /// <inheritdoc cref="MealPlanWeekReadModel.LoadAsync"/>
    Task<WeekBag> LoadAsync(
        IReadOnlyList<Guid> recipeIds,
        IReadOnlyList<Guid> productIds,
        CancellationToken ct = default);
}

/// <summary>
/// Page-wide cross-schema read model for the Meal Planner week page (ADR-021).
///
/// Loads all raw inputs for a week's meals in a small, flat set of queries whose count is
/// independent of meal / dish / ingredient count — single-digit to low-teens regardless of
/// page size. Cross-schema SQL uses fully-qualified schema names. Runs on an RLS-armed
/// connection so Postgres RLS policies (ADR-008) isolate every table regardless of owning
/// context, bypassing per-context EF HasQueryFilter by design.
///
/// Read-only and one-directional: never writes. Only the page depends on the producing-context
/// tables — never the reverse. Output shape mirrors what API composition would return
/// post-split (gather ids + compose), so the eventual extraction fallback is a mechanical
/// refactor (ADR-021 §splittability).
///
/// Lives in Plantry.Web (the composition root) — the one project that legitimately references
/// every context (ADR-021 rule 3).
///
/// <para><paramref name="onCommandExecuting"/> is a test-only diagnostic hook (always null in
/// production — the composition root never passes it): raw <c>NpgsqlConnection</c> usage here has
/// no EF-style <c>DbCommandInterceptor</c> seam, so this is the query-count verification point
/// <c>MealPlanWeekReadModelQueryCountTests</c> uses to prove ADR-021's guarantee — query count stays
/// flat regardless of meal/dish/ingredient count — "not just by eye". Invoked once, with a short
/// label, immediately after every <c>conn.CreateCommand()</c> call in this file (one call per actual
/// round-trip), so a future change that reintroduces a per-recipe/per-ingredient query loop fails
/// that test instead of silently regressing the ADR.</para>
/// </summary>
public sealed class MealPlanWeekReadModel(
    string connectionString,
    ITenantContext tenant,
    IClock clock,
    Action<string>? onCommandExecuting = null) : IMealPlanWeekReadModel
{
    /// <summary>
    /// Loads the full week's raw inputs for a given set of recipe and product ids gathered
    /// from the already-loaded planned meals. Returns a <see cref="WeekBag"/> keyed for O(1)
    /// lookup by the domain services.
    ///
    /// The caller is responsible for providing the recipe and product ids drawn from the week's
    /// planned dishes; this method loads the supporting data for those ids in bulk.
    /// </summary>
    /// <param name="recipeIds">All distinct recipe ids referenced by any planned dish this week.</param>
    /// <param name="productIds">All distinct product ids referenced by any planned dish this week (for product-type dishes).</param>
    /// <param name="ct">Cancellation token.</param>
    public async Task<WeekBag> LoadAsync(
        IReadOnlyList<Guid> recipeIds,
        IReadOnlyList<Guid> productIds,
        CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);


        // Arm RLS on this connection so every table is household-isolated via Postgres policy.
        // Mirrors the HouseholdRlsConnectionInterceptor (ADR-008): always set the GUC — even when
        // there is no tenant, write an empty string so a pooled connection can never inherit a
        // previous tenant's app.household_id. Uses parameterized set_config (no string interpolation).
        await using var armCmd = conn.CreateCommand();
        onCommandExecuting?.Invoke("ArmRls");
        armCmd.CommandText = "SELECT set_config('app.household_id', @household_id, false)";
        var hidParam = armCmd.CreateParameter();
        hidParam.ParameterName = "household_id";
        hidParam.Value = tenant.HouseholdId?.ToString() ?? string.Empty;
        armCmd.Parameters.Add(hidParam);
        await armCmd.ExecuteNonQueryAsync(ct);

        // ── Query 1: Week meals + dishes (mealplanning) ─────────────────────────
        // Loaded by the caller (MealPlanRepository) via EF — the plan aggregate is already
        // in-hand before this method is called. This read model supplies the enrichment inputs;
        // the planned meals themselves are loaded through the domain aggregate path.

        // ── Query 1b: Inclusion closure (cross-schema: recipes, plantry-yqse) ────
        // A recipe on the page may include a sub-recipe (recipe-composition.md D4), and that sub may
        // itself include another — the transitive closure. One recursive query walks recipe_inclusion
        // from the week's recipe ids to every reachable sub-recipe id, with a per-path visited guard so
        // a defensive cycle (N4 should prevent this at save) terminates instead of recursing forever.
        // The closure ids are folded into the recipe id set BEFORE Query 2 runs, so every sub-recipe's
        // own ingredients/products/stock/prices/conversions load through the exact same downstream
        // queries the week's own recipes already use — no second, parallel loading path (ADR-021 rule 1:
        // SQL fetches data, C# — WeekBagEnricher, via RecipeExpansionService — keeps the math).
        var inclusionsByRecipe = new Dictionary<Guid, List<InclusionFact>>();
        var recipeIdsWithClosure = recipeIds;

        if (recipeIds.Count > 0)
        {
            var closureIds = new HashSet<Guid>(recipeIds);
            await LoadInclusionClosureAsync(conn, recipeIds, closureIds, inclusionsByRecipe, ct);
            recipeIdsWithClosure = closureIds.ToList();
        }

        // ── Query 2: Recipes + ingredients (cross-schema: recipes) ───────────────
        // One query loads all recipe rows and their ingredient children for every recipe on
        // the page — widened to the inclusion closure above, so a sub-recipe's own ingredients load
        // too. Uses fully-qualified schema names per ADR-021.
        var recipes = new Dictionary<Guid, RecipeFact>();
        var ingredientsByRecipe = new Dictionary<Guid, List<IngredientFact>>();

        if (recipeIdsWithClosure.Count > 0)
        {
            await LoadRecipesAsync(conn, recipeIdsWithClosure, recipes, ingredientsByRecipe, ct);
        }

        // Collect all product ids from recipe ingredients (union with explicit product dishes).
        var allProductIds = new HashSet<Guid>(productIds);
        foreach (var ing in ingredientsByRecipe.Values.SelectMany(x => x))
            allProductIds.Add(ing.ProductId);

        // ── Query 2b: Substitution edges (recipes, plantry-aqpa.2) ───────────────
        // One batch query for edges whose TARGET is one of this week's ingredient/dish product ids —
        // mirrors FulfillmentService.ResolveCatalogAndStockAsync's fulfillment-direction read
        // (src/Plantry.Core/Recipes/Domain/FulfillmentService.cs). Every distinct substitute product id is
        // folded into allProductIds BEFORE Query 3 runs, so LoadProductsAsync's existing two-pass
        // parent/variant expansion also covers a substitute that is itself a parent product (DM-19
        // rollup, factor 1.0 — not a second substitution hop), and Query 5/3b (stock/conversions)
        // naturally pick up the substitute + its variants via the same downstream unions they already
        // compute over allProductIdList/products.
        var substitutionsByTarget = new Dictionary<Guid, List<SubstitutionEdge>>();

        if (allProductIds.Count > 0)
        {
            await LoadSubstitutionsAsync(conn, allProductIds.ToList(), substitutionsByTarget, ct);
            foreach (var edge in substitutionsByTarget.Values.SelectMany(x => x))
                allProductIds.Add(edge.SubstituteProductId);
        }

        var allProductIdList = allProductIds.ToList();

        // ── Query 3: Products (catalog) ───────────────────────────────────────────
        // Loads product facts (name, track_stock, default_unit_id, parent/variant tree).
        var products = new Dictionary<Guid, ProductFact>();

        if (allProductIdList.Count > 0)
        {
            await LoadProductsAsync(conn, allProductIdList, products, ct);
        }

        // ── Query 4: Units (catalog) ─────────────────────────────────────────────
        // Cacheable: all units for this household. One query regardless of ingredient count.
        var units = new Dictionary<Guid, UnitFact>();
        await LoadUnitsAsync(conn, units, ct);

        // ── Query 5: Stock by product (inventory) ────────────────────────────────
        // Batched: one query loads all active lots for all tracked product ids, aggregating
        // soonest expiry in SQL and summing quantity per product per unit in the app layer.
        // Variant product ids (children of parent products) must be included so DM-19 rollup works.
        var variantProductIds = CollectVariantIds(allProductIdList, products);
        var stockProductIds = allProductIds.Union(variantProductIds).ToList();
        var stockByProduct = new Dictionary<Guid, StockFact>();

        if (stockProductIds.Count > 0)
        {
            await LoadStockAsync(conn, stockProductIds, stockByProduct, ct);
        }

        // ── Query 3b: Conversions (catalog) ───────────────────────────────────────
        // Widened to the variant-inclusive stockProductIds (not just allProductIdList) — a parent-
        // referenced ingredient's priced variant may own a cross-dimension (density) conversion
        // bridge that only the variant's own product id carries. Loading only the ingredient/parent
        // ids left those variant-owned bridges out of ConversionsByProduct, so the costing rollup's
        // converter(variantId, …) call (DM-19, plantry-daal) would silently fail to find them —
        // pricing correctly on Recipe Details (which reads product_conversions directly) but not in
        // the week grid. Same fix benefits FulfillmentService's variant-aware stock rollup, which
        // shares this same ConversionsByProduct bag. Run after stockProductIds is computed, so it
        // must follow Query 5 (plantry-xnt5).
        var conversionsByProduct = new Dictionary<Guid, List<ConversionFact>>();

        if (stockProductIds.Count > 0)
        {
            await LoadConversionsAsync(conn, stockProductIds, conversionsByProduct, ct);
        }

        // ── Query 6: Effective, costable price per product (pricing) ────────────
        // Batched parity with PricingQueries.EffectiveCostablePriceAsync (P5-9b, DJ6; plantry-pxjp):
        // cheapest active-today, usable-unit Deal, else latest live Purchase|Manual. See LoadLatestPricesAsync.
        // Widened to the same allProductIds ∪ variantProductIds union Query 5 (stock) computes
        // (stockProductIds) — a parent product is never itself priced, so CostingService's DM-19
        // cheapest-variant rollup needs its variant children's prices in this bag too (plantry-daal).
        var latestPriceByProduct = new Dictionary<Guid, PriceFact>();

        if (stockProductIds.Count > 0)
        {
            var today = DateOnly.FromDateTime(clock.UtcNow.UtcDateTime);
            await LoadLatestPricesAsync(conn, stockProductIds, today, latestPriceByProduct, ct);
        }

        // Cast the mutable accumulation dictionaries to the read-only bag shape.
        // No copy — the inner lists are already complete; the Dictionary<K, List<V>> is
        // compatible with IReadOnlyDictionary<K, IReadOnlyList<V>> via covariant casts.
        return new WeekBag(
            recipes,
            ingredientsByRecipe.ToDictionary(
                kvp => kvp.Key,
                kvp => (IReadOnlyList<IngredientFact>)kvp.Value),
            products,
            conversionsByProduct.ToDictionary(
                kvp => kvp.Key,
                kvp => (IReadOnlyList<ConversionFact>)kvp.Value),
            units,
            stockByProduct,
            latestPriceByProduct,
            substitutionsByTarget.ToDictionary(
                kvp => kvp.Key,
                kvp => (IReadOnlyList<SubstitutionEdge>)kvp.Value),
            inclusionsByRecipe.ToDictionary(
                kvp => kvp.Key,
                kvp => (IReadOnlyList<InclusionFact>)kvp.Value));
    }

    // ── private loaders ──────────────────────────────────────────────────────────────────────────

    private async Task LoadRecipesAsync(
        NpgsqlConnection conn,
        IReadOnlyList<Guid> recipeIds,
        Dictionary<Guid, RecipeFact> recipes,
        Dictionary<Guid, List<IngredientFact>> ingredientsByRecipe,
        CancellationToken ct)
    {
        // One query: JOIN recipe with its ingredient children for the given recipe ids.
        // LEFT JOIN so recipes with zero ingredients are still returned (name display).
        // Uses fully-qualified schema names (ADR-021).
        await using var cmd = conn.CreateCommand();
        onCommandExecuting?.Invoke("LoadRecipesAsync");
        cmd.CommandText = """
            SELECT
                r.recipe_id,
                r.name,
                r.default_servings,
                EXISTS (SELECT 1 FROM recipes.recipe_photo p WHERE p.recipe_id = r.recipe_id) AS has_photo,
                i.ingredient_id,
                i.product_id       AS ing_product_id,
                i.quantity         AS ing_quantity,
                i.unit_id          AS ing_unit_id,
                i.ordinal          AS ing_ordinal
            FROM recipes.recipe r
            LEFT JOIN recipes.recipe_ingredient i ON i.recipe_id = r.recipe_id
            WHERE r.recipe_id = ANY(@ids)
              AND r.archived_at IS NULL
            ORDER BY r.recipe_id, i.ordinal
            """;
        var param = cmd.CreateParameter();
        param.ParameterName = "ids";
        param.Value = recipeIds.ToArray();
        cmd.Parameters.Add(param);

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var recipeId = reader.GetGuid(0);

            if (!recipes.ContainsKey(recipeId))
            {
                recipes[recipeId] = new RecipeFact(
                    recipeId,
                    reader.GetString(1),
                    reader.GetInt32(2),
                    reader.GetBoolean(3));
            }

            // ingredient_id is null for recipes with no ingredients (LEFT JOIN).
            if (!reader.IsDBNull(4))
            {
                var ingredientId = reader.GetGuid(4);
                var productId = reader.GetGuid(5);
                var quantity = reader.IsDBNull(6) ? (decimal?)null : reader.GetDecimal(6);
                var unitId = reader.IsDBNull(7) ? (Guid?)null : reader.GetGuid(7);
                var ordinal = reader.GetInt32(8);

                if (!ingredientsByRecipe.TryGetValue(recipeId, out var list))
                {
                    list = [];
                    ingredientsByRecipe[recipeId] = list;
                }

                list.Add(new IngredientFact(ingredientId, recipeId, productId, quantity, unitId, ordinal));
            }
        }
    }

    /// <summary>
    /// One recursive round-trip that walks <c>recipes.recipe_inclusion</c> from
    /// <paramref name="rootRecipeIds"/> to every transitively-reachable sub-recipe id
    /// (recipe-composition.md D4/N4, plantry-yqse). Adds every recipe id touched — both sides of every
    /// edge — into <paramref name="closureIds"/>, and every edge row (grouped by owning recipe id) into
    /// <paramref name="inclusionsByRecipe"/>, ordinal-ordered per recipe.
    ///
    /// The <c>visited</c> array carries the recipe ids already walked on the CURRENT path; a candidate
    /// edge whose owning recipe id is already in that array is dropped rather than followed — a
    /// defensive guard against a cyclic inclusion (N4 should prevent this at save; RecipeExpansionService
    /// carries the identical per-branch guard for the in-memory walk this closure feeds). Stays one query
    /// regardless of tree depth or width (ADR-021's flat-query-count guarantee).
    /// </summary>
    private async Task LoadInclusionClosureAsync(
        NpgsqlConnection conn,
        IReadOnlyList<Guid> rootRecipeIds,
        HashSet<Guid> closureIds,
        Dictionary<Guid, List<InclusionFact>> inclusionsByRecipe,
        CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        onCommandExecuting?.Invoke("LoadInclusionClosureAsync");
        cmd.CommandText = """
            WITH RECURSIVE inclusion_closure AS (
                SELECT
                    ri.inclusion_id, ri.recipe_id, ri.sub_recipe_id, ri.servings, ri.group_heading, ri.ordinal,
                    ARRAY[ri.recipe_id] AS visited
                FROM recipes.recipe_inclusion ri
                WHERE ri.recipe_id = ANY(@ids)
              UNION ALL
                SELECT
                    ri.inclusion_id, ri.recipe_id, ri.sub_recipe_id, ri.servings, ri.group_heading, ri.ordinal,
                    ic.visited || ri.recipe_id
                FROM recipes.recipe_inclusion ri
                JOIN inclusion_closure ic ON ri.recipe_id = ic.sub_recipe_id
                WHERE NOT (ri.recipe_id = ANY(ic.visited))
            )
            SELECT DISTINCT inclusion_id, recipe_id, sub_recipe_id, servings, group_heading, ordinal
            FROM inclusion_closure
            """;
        var param = cmd.CreateParameter();
        param.ParameterName = "ids";
        param.Value = rootRecipeIds.ToArray();
        cmd.Parameters.Add(param);

        // Belt-and-braces: the SELECT DISTINCT above already collapses the per-path duplicate rows a
        // recipe reachable via two closure paths would otherwise emit (the recursive CTE fans out once
        // per DFS path, not once per distinct edge), but a second guard on the C# side means a future
        // change to the SQL projection (e.g. adding a column that breaks DISTINCT's dedup) fails safe
        // instead of silently double-counting a sub-recipe's cost/fulfillment — the exact regression
        // class this ticket exists to fix.
        var seenInclusionIds = new HashSet<Guid>();

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var inclusionId = reader.GetGuid(0);
            var recipeId = reader.GetGuid(1);
            var subRecipeId = reader.GetGuid(2);
            var servings = reader.GetDecimal(3);
            var groupHeading = reader.IsDBNull(4) ? null : reader.GetString(4);
            var ordinal = reader.GetInt32(5);

            closureIds.Add(recipeId);
            closureIds.Add(subRecipeId);

            if (!seenInclusionIds.Add(inclusionId))
                continue;

            if (!inclusionsByRecipe.TryGetValue(recipeId, out var list))
            {
                list = [];
                inclusionsByRecipe[recipeId] = list;
            }
            list.Add(new InclusionFact(inclusionId, recipeId, subRecipeId, servings, groupHeading, ordinal));
        }

        foreach (var list in inclusionsByRecipe.Values)
            list.Sort((a, b) => a.Ordinal.CompareTo(b.Ordinal));
    }

    private async Task LoadProductsAsync(
        NpgsqlConnection conn,
        IReadOnlyList<Guid> productIds,
        Dictionary<Guid, ProductFact> products,
        CancellationToken ct)
    {
        // Load products + depth-1 parent/variant tree for the given ids.
        // Two passes: (1) load the requested ids; (2) load variant children of any parent products.
        // This matches the DM-19 rollup pattern in FulfillmentService.
        await using var cmd = conn.CreateCommand();
        onCommandExecuting?.Invoke("LoadProductsAsync");
        cmd.CommandText = """
            SELECT
                p.id,
                p.name,
                p.track_stock,
                p.default_unit_id,
                p.parent_product_id,
                p.has_variants,
                p.archived_at
            FROM catalog.products p
            WHERE p.id = ANY(@ids)
            """;
        var param = cmd.CreateParameter();
        param.ParameterName = "ids";
        param.Value = productIds.ToArray();
        cmd.Parameters.Add(param);

        var parentIds = new List<Guid>();

        await using (var reader = await cmd.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                var id = reader.GetGuid(0);
                var name = reader.GetString(1);
                var trackStock = reader.GetBoolean(2);
                var defaultUnitId = reader.GetGuid(3);
                var parentProductId = reader.IsDBNull(4) ? (Guid?)null : reader.GetGuid(4);
                var hasVariants = reader.GetBoolean(5);
                var archived = !reader.IsDBNull(6);

                products[id] = new ProductFact(
                    id, name, trackStock, defaultUnitId,
                    parentProductId, hasVariants, Archived: archived,
                    VariantProductIds: []);

                if (hasVariants)
                    parentIds.Add(id);
            }
        }

        // Load variant children for parent products so DM-19 rollup can sum across them.
        if (parentIds.Count > 0)
        {
            await using var varCmd = conn.CreateCommand();
            onCommandExecuting?.Invoke("LoadProductsAsync.Variants");
            varCmd.CommandText = """
                SELECT
                    p.id,
                    p.name,
                    p.track_stock,
                    p.default_unit_id,
                    p.parent_product_id,
                    p.has_variants,
                    p.archived_at
                FROM catalog.products p
                WHERE p.parent_product_id = ANY(@parentIds)
                  AND p.archived_at IS NULL
                """;
            var varParam = varCmd.CreateParameter();
            varParam.ParameterName = "parentIds";
            varParam.Value = parentIds.ToArray();
            varCmd.Parameters.Add(varParam);

            var variantsByParent = new Dictionary<Guid, List<Guid>>();
            await using (var varReader = await varCmd.ExecuteReaderAsync(ct))
            {
                while (await varReader.ReadAsync(ct))
                {
                    var variantId = varReader.GetGuid(0);
                    var variantName = varReader.GetString(1);
                    var variantTrackStock = varReader.GetBoolean(2);
                    var variantDefaultUnitId = varReader.GetGuid(3);
                    var variantParentId = varReader.IsDBNull(4) ? (Guid?)null : varReader.GetGuid(4);
                    var variantHasVariants = varReader.GetBoolean(5);
                    var variantArchived = !varReader.IsDBNull(6);

                    if (!products.ContainsKey(variantId))
                    {
                        products[variantId] = new ProductFact(
                            variantId, variantName, variantTrackStock, variantDefaultUnitId,
                            variantParentId, variantHasVariants, Archived: variantArchived,
                            VariantProductIds: []);
                    }

                    if (variantParentId.HasValue)
                    {
                        if (!variantsByParent.TryGetValue(variantParentId.Value, out var siblings))
                        {
                            siblings = [];
                            variantsByParent[variantParentId.Value] = siblings;
                        }
                        siblings.Add(variantId);
                    }
                }
            }

            // Patch variant ids into parent product facts.
            foreach (var (parentId, variantIds) in variantsByParent)
            {
                if (products.TryGetValue(parentId, out var parent))
                    products[parentId] = parent with { VariantProductIds = variantIds };
            }
        }
    }

    private async Task LoadConversionsAsync(
        NpgsqlConnection conn,
        IReadOnlyList<Guid> productIds,
        Dictionary<Guid, List<ConversionFact>> conversionsByProduct,
        CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        onCommandExecuting?.Invoke("LoadConversionsAsync");
        cmd.CommandText = """
            SELECT
                c.product_id,
                c.from_unit_id,
                c.to_unit_id,
                c.factor
            FROM catalog.product_conversions c
            WHERE c.product_id = ANY(@ids)
            """;
        var param = cmd.CreateParameter();
        param.ParameterName = "ids";
        param.Value = productIds.ToArray();
        cmd.Parameters.Add(param);

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var productId = reader.GetGuid(0);
            var fromUnitId = reader.GetGuid(1);
            var toUnitId = reader.GetGuid(2);
            var factor = reader.GetDecimal(3);

            if (!conversionsByProduct.TryGetValue(productId, out var list))
            {
                list = [];
                conversionsByProduct[productId] = list;
            }

            list.Add(new ConversionFact(productId, fromUnitId, toUnitId, factor));
        }
    }

    private async Task LoadSubstitutionsAsync(
        NpgsqlConnection conn,
        IReadOnlyList<Guid> targetProductIds,
        Dictionary<Guid, List<SubstitutionEdge>> substitutionsByTarget,
        CancellationToken ct)
    {
        // One batch query: every edge whose TARGET is one of this week's product ids — the
        // fulfillment direction (plantry-aqpa.1's ISubstitutionReader.ListByTargetProductIdsAsync,
        // mirrored here as raw SQL per this read model's ADR-021 cross-schema convention). RLS
        // (armed above) scopes this to the current household — no explicit household_id filter needed,
        // matching every other query in this file.
        await using var cmd = conn.CreateCommand();
        onCommandExecuting?.Invoke("LoadSubstitutionsAsync");
        cmd.CommandText = """
            SELECT
                s.substitution_id,
                s.target_product_id,
                s.target_quantity,
                s.target_unit_id,
                s.substitute_product_id,
                s.substitute_quantity,
                s.substitute_unit_id
            FROM recipes.substitution s
            WHERE s.target_product_id = ANY(@ids)
            """;
        var param = cmd.CreateParameter();
        param.ParameterName = "ids";
        param.Value = targetProductIds.ToArray();
        cmd.Parameters.Add(param);

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var targetProductId = reader.GetGuid(1);
            var edge = new SubstitutionEdge(
                reader.GetGuid(0),
                targetProductId,
                reader.GetDecimal(2),
                reader.GetGuid(3),
                reader.GetGuid(4),
                reader.GetDecimal(5),
                reader.GetGuid(6));

            if (!substitutionsByTarget.TryGetValue(targetProductId, out var list))
            {
                list = [];
                substitutionsByTarget[targetProductId] = list;
            }

            list.Add(edge);
        }
    }

    private async Task LoadUnitsAsync(
        NpgsqlConnection conn,
        Dictionary<Guid, UnitFact> units,
        CancellationToken ct)
    {
        // Load all units for this household — cacheable; small row count.
        await using var cmd = conn.CreateCommand();
        onCommandExecuting?.Invoke("LoadUnitsAsync");
        cmd.CommandText = """
            SELECT
                u.id,
                u.symbol,
                u.name,
                u.dimension,
                u.factor_to_base,
                u.is_base
            FROM catalog.units u
            """;

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var id = reader.GetGuid(0);
            var code = reader.GetString(1);
            var name = reader.GetString(2);
            var dimension = reader.GetString(3);
            var factorToBase = reader.IsDBNull(4) ? (decimal?)null : reader.GetDecimal(4);
            var isBase = reader.GetBoolean(5);

            units[id] = new UnitFact(id, code, name, dimension, factorToBase, isBase);
        }
    }

    private async Task LoadStockAsync(
        NpgsqlConnection conn,
        IReadOnlyList<Guid> productIds,
        Dictionary<Guid, StockFact> stockByProduct,
        CancellationToken ct)
    {
        // One query: aggregate active lots (depleted_at IS NULL) per product.
        // Returns total quantity per (product_id, unit_id) and soonest expiry across lots.
        // The domain services (FulfillmentService) convert across units using the loaded
        // conversions — SQL only aggregates, never converts.
        await using var cmd = conn.CreateCommand();
        onCommandExecuting?.Invoke("LoadStockAsync");
        cmd.CommandText = """
            SELECT
                e.product_id,
                e.unit_id,
                SUM(e.quantity)                   AS total_qty,
                MIN(e.expiry_date)                AS soonest_expiry
            FROM inventory.lot e
            WHERE e.household_id = @household_id AND e.product_id = ANY(@ids)
              AND e.depleted_at IS NULL
              AND e.quantity > 0
            GROUP BY e.product_id, e.unit_id
            """;
        var param = cmd.CreateParameter();
        param.ParameterName = "ids";
        param.Value = productIds.ToArray();
        cmd.Parameters.Add(param);

        cmd.Parameters.AddWithValue("household_id", tenant.HouseholdId ?? Guid.Empty);

        // Accumulate: a product may have lots in multiple units — gather all (unit → qty) pairs
        // for each product. The domain converter then handles unit unification.
        var lotsByProduct = new Dictionary<Guid, List<StockLotFact>>();
        var soonestByProduct = new Dictionary<Guid, DateOnly?>();

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var productId = reader.GetGuid(0);
            var unitId = reader.GetGuid(1);
            var totalQty = reader.GetDecimal(2);
            DateOnly? soonestExpiry = reader.IsDBNull(3)
                ? null
                : DateOnly.FromDateTime(reader.GetDateTime(3));

            if (!lotsByProduct.TryGetValue(productId, out var lots))
            {
                lots = [];
                lotsByProduct[productId] = lots;
            }

            lots.Add(new StockLotFact(productId, unitId, totalQty));

            // Track soonest expiry across all unit-groups for this product.
            if (!soonestByProduct.TryGetValue(productId, out var current))
                soonestByProduct[productId] = soonestExpiry;
            else if (soonestExpiry.HasValue && (!current.HasValue || soonestExpiry.Value < current.Value))
                soonestByProduct[productId] = soonestExpiry;
        }

        foreach (var (productId, lots) in lotsByProduct)
        {
            soonestByProduct.TryGetValue(productId, out var soonest);
            stockByProduct[productId] = new StockFact(productId, lots, soonest);
        }
    }

    private async Task LoadLatestPricesAsync(
        NpgsqlConnection conn,
        IReadOnlyList<Guid> productIds,
        DateOnly today,
        Dictionary<Guid, PriceFact> latestPriceByProduct,
        CancellationToken ct)
    {
        // Batched parity with PricingQueries.EffectiveCostablePriceAsync (P5-9b, DJ6; plantry-pxjp):
        // cheapest active-today Deal with a usable unit wins for a product; otherwise its latest live
        // Purchase|Manual observation. A deal recorded without a pack size (DM-17: unit_id =
        // '00000000-0000-0000-0000-000000000000', unit_price NULL) is excluded from leg 2 below — it has
        // no conversion basis for costing, so it must never shadow a costable purchase (unlike the
        // display/sales-callout read model, PricingQueries.EffectivePriceAsync, which still surfaces it).
        // Two simple DISTINCT ON legs, merged in memory — not one query — because
        // the two legs order by different keys (observed_at DESC vs unit_price/price ASC) and
        // filter on different source sets; folding them into one query would need a window
        // function partitioned by a synthetic priority column, losing the direct correspondence
        // to CheapestActiveDealForProductAsync/LatestForProductAsync this batching mirrors.

        // Leg 1 (baseline): latest live Purchase|Manual observation per product — mirrors
        // IPriceObservationRepository.LatestForProductAsync, batched for all products at once.
        // DISTINCT ON (product_id) — Postgres extension: one row per product, latest by observed_at.
        // Includes the superseded_by_id IS NULL filter (ADR-023 A7 — an amending row copies the
        // original's observed_at, so without this filter DISTINCT ON's arbitrary tie-break can surface
        // an amended-away row, and for any row superseded by a later-observed live row this always would).
        await using var baselineCmd = conn.CreateCommand();
        onCommandExecuting?.Invoke("LoadLatestPricesAsync.Baseline");
        baselineCmd.CommandText = """
            SELECT DISTINCT ON (p.product_id)
                p.product_id,
                p.price,
                p.quantity,
                p.unit_id,
                p.unit_price,
                p.observed_at
            FROM pricing.price_observation p
            WHERE p.household_id = @household_id AND p.product_id = ANY(@ids)
                AND p.source IN ('Purchase', 'Manual')
                AND p.superseded_by_id IS NULL
                AND NOT EXISTS (
                    SELECT FROM intake.import_line l
                    WHERE l.household_id = p.household_id AND l.price_observation_id = p.observation_id
                      AND l.association_flagged
                )
            ORDER BY p.product_id, p.observed_at DESC
            """;
        baselineCmd.Parameters.AddWithValue("household_id", tenant.HouseholdId ?? Guid.Empty);
        var baselineParam = baselineCmd.CreateParameter();
        baselineParam.ParameterName = "ids";
        baselineParam.Value = productIds.ToArray();
        baselineCmd.Parameters.Add(baselineParam);

        await using (var reader = await baselineCmd.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                var productId = reader.GetGuid(0);
                var price = reader.GetDecimal(1);
                var quantity = reader.GetDecimal(2);
                var unitId = reader.GetGuid(3);
                var unitPrice = reader.IsDBNull(4) ? (decimal?)null : reader.GetDecimal(4);
                var observedAt = reader.GetDateTime(5);

                latestPriceByProduct[productId] = new PriceFact(
                    productId, price, quantity, unitId, unitPrice, observedAt);
            }
        }

        // Leg 2 (deals): cheapest active-today, usable-unit Deal per product — mirrors
        // IPriceObservationRepository.CheapestActiveDealForProductAsync, batched, plus the
        // plantry-pxjp costable filter: a deal confirmed without a pack size (DM-17) writes
        // unit_id = the empty guid and a NULL unit_price, and has no conversion basis for costing,
        // so it is excluded here — it must fall through to leg 1's purchase instead of shadowing it.
        // A leg-2 row always wins over leg 1 for its product (EffectiveCostablePriceAsync's
        // precedence), so this overwrite runs after leg 1 unconditionally.
        await using var dealCmd = conn.CreateCommand();
        onCommandExecuting?.Invoke("LoadLatestPricesAsync.Deal");
        dealCmd.CommandText = """
            SELECT DISTINCT ON (p.product_id)
                p.product_id,
                p.price,
                p.quantity,
                p.unit_id,
                p.unit_price,
                p.observed_at
            FROM pricing.price_observation p
            WHERE p.household_id = @household_id AND p.product_id = ANY(@ids)
                AND p.source = 'Deal'
                AND p.valid_from <= @today
                AND p.valid_to >= @today
                AND p.superseded_by_id IS NULL
                AND p.unit_id <> '00000000-0000-0000-0000-000000000000'
                AND p.unit_price IS NOT NULL
            ORDER BY p.product_id, p.unit_price, p.price
            """;
        dealCmd.Parameters.AddWithValue("household_id", tenant.HouseholdId ?? Guid.Empty);
        var dealIdsParam = dealCmd.CreateParameter();
        dealIdsParam.ParameterName = "ids";
        dealIdsParam.Value = productIds.ToArray();
        dealCmd.Parameters.Add(dealIdsParam);
        var dealTodayParam = dealCmd.CreateParameter();
        dealTodayParam.ParameterName = "today";
        dealTodayParam.Value = today.ToDateTime(TimeOnly.MinValue);
        dealCmd.Parameters.Add(dealTodayParam);

        await using (var reader = await dealCmd.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                var productId = reader.GetGuid(0);
                var price = reader.GetDecimal(1);
                var quantity = reader.GetDecimal(2);
                var unitId = reader.GetGuid(3);
                var unitPrice = reader.IsDBNull(4) ? (decimal?)null : reader.GetDecimal(4);
                var observedAt = reader.GetDateTime(5);

                latestPriceByProduct[productId] = new PriceFact(
                    productId, price, quantity, unitId, unitPrice, observedAt);
            }
        }
    }

    // ── private helpers ──────────────────────────────────────────────────────────────────────────

    private static IEnumerable<Guid> CollectVariantIds(
        IReadOnlyList<Guid> productIds,
        IReadOnlyDictionary<Guid, ProductFact> products)
    {
        foreach (var id in productIds)
        {
            if (products.TryGetValue(id, out var p) && p.HasVariants)
            {
                foreach (var variantId in p.VariantProductIds)
                    yield return variantId;
            }
        }
    }
}

// ── Data bag ─────────────────────────────────────────────────────────────────────────────────────

/// <summary>
/// Flat in-memory bag of raw inputs for one meal-plan week's enrichment computation.
/// All dictionaries are keyed for O(1) lookup by the domain services.
///
/// Read-only after construction — no mutation, no writes. The domain services
/// (FulfillmentService / CostingService) run the math over this bag without issuing
/// any further round-trips (ADR-021 rule 1).
/// </summary>
public sealed class WeekBag(
    IReadOnlyDictionary<Guid, RecipeFact> recipes,
    IReadOnlyDictionary<Guid, IReadOnlyList<IngredientFact>> ingredientsByRecipe,
    IReadOnlyDictionary<Guid, ProductFact> products,
    IReadOnlyDictionary<Guid, IReadOnlyList<ConversionFact>> conversionsByProduct,
    IReadOnlyDictionary<Guid, UnitFact> units,
    IReadOnlyDictionary<Guid, StockFact> stockByProduct,
    IReadOnlyDictionary<Guid, PriceFact> latestPriceByProduct,
    IReadOnlyDictionary<Guid, IReadOnlyList<SubstitutionEdge>>? substitutionsByTargetProduct = null,
    IReadOnlyDictionary<Guid, IReadOnlyList<InclusionFact>>? inclusionsByRecipe = null)
{
    /// <summary>Recipes loaded this week, keyed by recipe_id.</summary>
    public IReadOnlyDictionary<Guid, RecipeFact> Recipes { get; } = recipes;

    /// <summary>Ingredients per recipe, in ordinal order, keyed by recipe_id.</summary>
    public IReadOnlyDictionary<Guid, IReadOnlyList<IngredientFact>> IngredientsByRecipe { get; } = ingredientsByRecipe;

    /// <summary>Product facts (catalog) for every product referenced by any ingredient or dish, keyed by product_id.</summary>
    public IReadOnlyDictionary<Guid, ProductFact> Products { get; } = products;

    /// <summary>Per-product unit conversions (catalog), keyed by product_id.</summary>
    public IReadOnlyDictionary<Guid, IReadOnlyList<ConversionFact>> ConversionsByProduct { get; } = conversionsByProduct;

    /// <summary>All household units (catalog), keyed by unit_id. Cacheable: one query per request.</summary>
    public IReadOnlyDictionary<Guid, UnitFact> Units { get; } = units;

    /// <summary>Aggregated stock snapshot per product (inventory), keyed by product_id. Only includes products with active lots.</summary>
    public IReadOnlyDictionary<Guid, StockFact> StockByProduct { get; } = stockByProduct;

    /// <summary>Latest purchase-price observation per product (pricing), keyed by product_id.</summary>
    public IReadOnlyDictionary<Guid, PriceFact> LatestPriceByProduct { get; } = latestPriceByProduct;

    /// <summary>
    /// One-hop substitution edges (recipes, plantry-aqpa.1/aqpa.2) keyed by TARGET product id — a
    /// product id absent from this dictionary has no substitutes. Optional constructor parameter
    /// (defaults to empty) so existing direct <see cref="WeekBag"/> construction in tests is
    /// unaffected; <see cref="MealPlanWeekReadModel.LoadAsync"/> always supplies the real batch-loaded
    /// set.
    /// </summary>
    public IReadOnlyDictionary<Guid, IReadOnlyList<SubstitutionEdge>> SubstitutionsByTargetProduct { get; } =
        substitutionsByTargetProduct ?? new Dictionary<Guid, IReadOnlyList<SubstitutionEdge>>();

    /// <summary>
    /// Inclusion edges (recipe-composition.md D4, plantry-yqse) keyed by the OWNING (parent) recipe id —
    /// a recipe id absent from this dictionary declares no inclusions. Covers the FULL transitive closure
    /// reachable from the week's own recipes (<see cref="MealPlanWeekReadModel.LoadInclusionClosureAsync"/>),
    /// so a sub-recipe's own inclusions (a sub that itself includes another sub) are present too — not just
    /// the week's top-level recipes'. Optional constructor parameter (defaults to empty) so existing direct
    /// <see cref="WeekBag"/> construction in tests is unaffected; <see cref="MealPlanWeekReadModel.LoadAsync"/>
    /// always supplies the real batch-loaded set.
    /// </summary>
    public IReadOnlyDictionary<Guid, IReadOnlyList<InclusionFact>> InclusionsByRecipe { get; } =
        inclusionsByRecipe ?? new Dictionary<Guid, IReadOnlyList<InclusionFact>>();

    // ── O(1) lookup helpers ──────────────────────────────────────────────────────────────────────

    /// <summary>Returns the recipe fact, or null when the recipe is not in this bag.</summary>
    public RecipeFact? GetRecipe(Guid recipeId) =>
        Recipes.TryGetValue(recipeId, out var r) ? r : null;

    /// <summary>Returns ingredients for a recipe, or an empty list when none are loaded.</summary>
    public IReadOnlyList<IngredientFact> GetIngredients(Guid recipeId) =>
        IngredientsByRecipe.TryGetValue(recipeId, out var list) ? list : [];

    /// <summary>Returns inclusion edges owned by a recipe, or an empty list when it declares none.</summary>
    public IReadOnlyList<InclusionFact> GetInclusions(Guid recipeId) =>
        InclusionsByRecipe.TryGetValue(recipeId, out var list) ? list : [];

    /// <summary>Returns the product fact, or null when the product is not in this bag.</summary>
    public ProductFact? GetProduct(Guid productId) =>
        Products.TryGetValue(productId, out var p) ? p : null;

    /// <summary>Returns conversions for a product, or an empty list when none are loaded.</summary>
    public IReadOnlyList<ConversionFact> GetConversions(Guid productId) =>
        ConversionsByProduct.TryGetValue(productId, out var list) ? list : [];

    /// <summary>Returns the unit fact, or null when the unit is not in this bag.</summary>
    public UnitFact? GetUnit(Guid unitId) =>
        Units.TryGetValue(unitId, out var u) ? u : null;

    /// <summary>Returns the stock snapshot for a product, or null when there is no stock on hand.</summary>
    public StockFact? GetStock(Guid productId) =>
        StockByProduct.TryGetValue(productId, out var s) ? s : null;

    /// <summary>Returns the latest price observation for a product, or null when no price history exists.</summary>
    public PriceFact? GetLatestPrice(Guid productId) =>
        LatestPriceByProduct.TryGetValue(productId, out var p) ? p : null;
}

// ── Fact records ─────────────────────────────────────────────────────────────────────────────────

/// <summary>Recipe display facts loaded from <c>recipes.recipe</c>.</summary>
/// <param name="HasPhoto">
/// True when a row exists in <c>recipes.recipe_photo</c> for this recipe (plantry-tyvg) — used to
/// render the real recipe photo on meal plan tiles instead of the gradient placeholder.
/// </param>
public sealed record RecipeFact(
    Guid RecipeId,
    string Name,
    int DefaultServings,
    bool HasPhoto = false);

/// <summary>
/// One ingredient row from <c>recipes.recipe_ingredient</c>.
/// Null Quantity/UnitId means "to taste" (untracked staple, C12).
/// </summary>
public sealed record IngredientFact(
    Guid IngredientId,
    Guid RecipeId,
    Guid ProductId,
    decimal? Quantity,
    Guid? UnitId,
    int Ordinal);

/// <summary>
/// One inclusion (included sub-recipe) edge from <c>recipes.recipe_inclusion</c> (recipe-composition.md
/// D4, plantry-yqse). <see cref="RecipeId"/> is the OWNING (parent) recipe; <see cref="SubRecipeId"/> is
/// the included sub-recipe. Mirrors the domain <c>Inclusion</c> entity's shape, flattened for the ADR-021
/// cross-schema bag.
/// </summary>
public sealed record InclusionFact(
    Guid InclusionId,
    Guid RecipeId,
    Guid SubRecipeId,
    decimal Servings,
    string? GroupHeading,
    int Ordinal);

/// <summary>
/// Product facts from <c>catalog.products</c>.
/// Includes the depth-1 parent/variant tree so FulfillmentService can roll up variant stock (DM-19).
/// </summary>
public sealed record ProductFact(
    Guid ProductId,
    string Name,
    bool TrackStock,
    Guid DefaultUnitId,
    Guid? ParentProductId,
    bool HasVariants,
    bool Archived,
    IReadOnlyList<Guid> VariantProductIds);

/// <summary>One unit conversion from <c>catalog.product_conversions</c>.</summary>
public sealed record ConversionFact(
    Guid ProductId,
    Guid FromUnitId,
    Guid ToUnitId,
    decimal Factor);

/// <summary>Unit display facts from <c>catalog.units</c>.</summary>
public sealed record UnitFact(
    Guid UnitId,
    string Code,
    string Name,
    string Dimension,
    decimal? FactorToBase,
    bool IsBase);

/// <summary>
/// Aggregated stock snapshot for one product from <c>inventory.lot</c>.
/// Lots may be expressed in different units — the domain converter handles unification (DM-19).
/// </summary>
public sealed record StockFact(
    Guid ProductId,
    IReadOnlyList<StockLotFact> Lots,
    DateOnly? SoonestExpiry)
{
    /// <summary>True when any active lot exists for this product.</summary>
    public bool HasStock => Lots.Count > 0;
}

/// <summary>One aggregated lot group (product + unit) from the inventory stock query.</summary>
public sealed record StockLotFact(
    Guid ProductId,
    Guid UnitId,
    decimal TotalQuantity);

/// <summary>
/// Latest purchase-price observation for one product from <c>pricing.price_observation</c>.
/// Mirrors <see cref="Plantry.Recipes.Application.PricePoint"/> — a separate flat
/// record per ADR-021 (no port dependency in this read model).
/// </summary>
public sealed record PriceFact(
    Guid ProductId,
    decimal Price,
    decimal Quantity,
    Guid UnitId,
    decimal? UnitPrice,
    DateTime ObservedAt);
