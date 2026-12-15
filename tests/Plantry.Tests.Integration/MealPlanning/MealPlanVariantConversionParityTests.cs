using Plantry.Recipes.Services;
using Plantry.Planning.Infrastructure;
using Plantry.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Plantry.Pantry.Domain;
using Plantry.Pantry.Infrastructure;
using Plantry.Market.Application;
using Plantry.Market.Infrastructure;
using Plantry.Recipes.Application;
using Plantry.Recipes.Domain;
using Plantry.Recipes.Infrastructure;
using Plantry.SharedKernel;
using Plantry.SharedKernel.Domain;
using Plantry.SharedKernel.Tenancy;
using Plantry.Tests.Integration.Infrastructure;
using Plantry.Web.MealPlanning;
using Plantry.Web.Recipes;
using Xunit;
using CatalogUnit = Plantry.Pantry.Domain.Unit;
using ICatalogProductReader = Plantry.Recipes.Application.ICatalogProductReader;

namespace Plantry.Tests.Integration.MealPlanning;

/// <summary>
/// L3 integration tests pinning plantry-xnt5: <see cref="MealPlanWeekReadModel.LoadAsync"/> must widen
/// its conversion load to the variant-inclusive product id set (parity with the DM-19 costing/stock
/// rollup, plantry-daal), so a parent-referencing ingredient whose priced/stocked variant needs a
/// <b>variant-owned</b> cross-dimension (density) conversion bridge to reach the recipe line's unit prices
/// and fulfills correctly in the MealPlan week grid — not just on the Recipe Details page (whose async
/// path reads <c>product_conversions</c> directly per ref and was never affected by this gap).
///
/// Scenario shared by both tests: a parent product ("Peanut Butter") with one variant ("Peanut Butter
/// Jar") stocked/priced in CUPS (volume), while the recipe's ingredient line is authored in GRAMS (mass).
/// Only a conversion owned by the VARIANT's own product id (not the parent's, and not a same-dimension
/// unit pair) bridges cups → grams — exactly the case <see cref="MealPlanWeekReadModel"/>'s old
/// <c>allProductIdList</c>-scoped conversion query missed.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed partial class MealPlanVariantConversionParityTests(PostgresFixture db) : IAsyncLifetime
{
    private static readonly IClock Clock = SystemClock.Instance;
    private HouseholdId _household;

    private Guid _gramsId;
    private Guid _cupsId;

    public async Task InitializeAsync()
    {
        await db.ResetAsync();
        _household = HouseholdId.New();

        await using var catalog = NewCatalogDb();
        var grams = CatalogUnit.Create(_household, "g", "grams", Dimension.Mass, 1m, isBase: true);
        var cups = CatalogUnit.Create(_household, "cup", "cups", Dimension.Volume, 1m, isBase: true);
        await catalog.Units.AddRangeAsync(grams, cups);
        await catalog.SaveChangesAsync();

        _gramsId = grams.Id.Value;
        _cupsId = cups.Id.Value;
    }

    public Task DisposeAsync() => Task.CompletedTask;

    // ── Fulfillment: week-grid stock rollup converts a variant-owned density bridge ────────────────

    [Fact(DisplayName = "plantry-xnt5: week-grid fulfillment converts a parent-referencing line via a variant-owned density bridge (InStock, was Missing)")]
    public async Task WeekGrid_Fulfillment_Converts_ViaVariantOwnedDensityBridge()
    {
        var (parentId, variantId) = await SeedParentVariantWithDensityBridgeAsync(
            parentName: "Peanut Butter",
            variantName: "Peanut Butter Jar",
            variantDefaultUnitId: _cupsId,
            bridgeFromUnitId: _cupsId,
            bridgeToUnitId: _gramsId,
            bridgeFactor: 240m); // 1 cup peanut butter = 240 g (density)

        // 1 cup on hand for the variant — no active lot on the parent (parents can never hold stock).
        var locationId = await SeedLocationAsync("Pantry");
        await EnsureProductStockAsync(variantId);
        await SeedStockEntryAsync(variantId, locationId, quantity: 1m, unitId: _cupsId, expiryDate: null);

        // Recipe references the PARENT, needs 200 g — less than the 240 g the variant's 1 cup converts to.
        var recipeId = await SeedFlatRecipeAsync("Peanut Butter Toast", defaultServings: 1, parentId, quantity: 200m, _gramsId);

        var rm = NewReadModel();
        var bag = await rm.LoadAsync([recipeId], []);

        // Pins the read-model fix directly: the variant's OWN conversion (not the parent's) must be loaded.
        var variantConversions = bag.GetConversions(variantId);
        var bridge = Assert.Single(variantConversions);
        Assert.Equal(_cupsId, bridge.FromUnitId);
        Assert.Equal(_gramsId, bridge.ToUnitId);
        Assert.Equal(240m, bridge.Factor);

        var enricher = new WeekBagEnricher(
            bag,
            new FulfillmentService(new NullStockReader(), new NullCatalogReader(), new NullConverter(), new NullExpiringSoonHorizonReader(), new NullSubstitutionReader()),
            new CostingService(new NullPriceReader(), new NullConverter(), new NullCatalogReader()),
            new RecipeExpansionService(new NullRecipeRepository()),
            Clock,
            expiringSoonDays: 7,
            NullLogger<WeekBagEnricher>.Instance);

        var result = await enricher.EnrichAsync(recipeId, servings: 1, DateOnly.FromDateTime(DateTime.Today));

        Assert.NotNull(result);
        // 240 g available >= 200 g required → InStock → the sole tracked line is 100% fulfilled.
        // Before the fix, the variant's density bridge was absent from ConversionsByProduct, the
        // conversion call failed, the variant contributed 0 g, and this would read 0% (Missing).
        Assert.Equal(100, result!.FulfillmentPercent);
    }

    // ── Costing: week-grid cost matches the async CostingService path (Recipe Details) ──────────────

    [Fact(DisplayName = "plantry-xnt5: week-grid cost matches the async CostingService path for a variant-owned density-bridge scenario")]
    public async Task WeekGrid_Cost_Matches_AsyncCostingServicePath_ViaVariantOwnedDensityBridge()
    {
        var (parentId, variantId) = await SeedParentVariantWithDensityBridgeAsync(
            parentName: "Olive Oil",
            variantName: "Olive Oil Tin",
            variantDefaultUnitId: _cupsId,
            bridgeFromUnitId: _cupsId,
            bridgeToUnitId: _gramsId,
            bridgeFactor: 240m); // 1 cup = 240 g (density)

        // The variant is priced at $4.80 per cup — only the variant is ever priced (DM-19), never the parent.
        await SeedPriceObservationAsync(variantId, price: 4.80m, quantity: 1m, _cupsId, unitPrice: null, DateTime.UtcNow);

        // Recipe references the PARENT, needs 200 g.
        var recipeId = await SeedFlatRecipeAsync("Roasted Vegetables", defaultServings: 1, parentId, quantity: 200m, _gramsId);

        // ── Week-grid path: MealPlanWeekReadModel.LoadAsync + WeekBagEnricher (pure Compute) ──────────
        var rm = NewReadModel();
        var bag = await rm.LoadAsync([recipeId], []);

        var enricher = new WeekBagEnricher(
            bag,
            new FulfillmentService(new NullStockReader(), new NullCatalogReader(), new NullConverter(), new NullExpiringSoonHorizonReader(), new NullSubstitutionReader()),
            new CostingService(new NullPriceReader(), new NullConverter(), new NullCatalogReader()),
            new RecipeExpansionService(new NullRecipeRepository()),
            Clock,
            expiringSoonDays: 7,
            NullLogger<WeekBagEnricher>.Instance);

        var weekGridResult = await enricher.EnrichAsync(recipeId, servings: 1, DateOnly.FromDateTime(DateTime.Today));
        Assert.NotNull(weekGridResult);

        // ── Async path: real Recipes ports wired over the real Catalog/Pricing schema — the same
        //    CostingService.ComputeAsync path RecipeReadModelAdapter (Recipe Details, J5) falls back to
        //    for a flat recipe with no inclusions (its expanded path is mathematically equivalent here). ──
        await using var catalogDb = NewCatalogDb();
        await using var pricingDb = NewPricingDb();
        await using var recipesDb = NewRecipesDb();

        var productRepo = new ProductRepository(catalogDb);
        var unitRepo = new UnitRepository(catalogDb);
        var categoryRepo = new CategoryRepository(catalogDb);

        var catalogReader = new RecipeCatalogProductReader(productRepo, unitRepo, categoryRepo);
        var unitConverter = new ProductUnitConverter(productRepo, unitRepo);
        var priceReader = new RecipePriceReader(new PricingQueries(new PriceObservationRepository(pricingDb)), Clock, catalogReader, unitConverter);
        var costingServiceAsync = new CostingService(priceReader, unitConverter, catalogReader);

        var recipeRepo = new RecipeRepository(recipesDb);
        var recipe = await recipeRepo.GetByIdAsync(RecipeId.From(recipeId));
        Assert.NotNull(recipe);

        var asyncCost = await costingServiceAsync.ComputeAsync(recipe!, desiredServings: 1);
        var asyncTotalCost = asyncCost.Amount.HasValue ? asyncCost.Amount.Value * 1 : (decimal?)null;

        // Both paths must agree — before the fix, the week grid's ConversionsByProduct lacked the
        // variant's density bridge, the candidate silently dropped out, and the week grid alone would
        // read un-priced ($null / Partial) while Recipe Details priced it correctly ($4.00).
        Assert.Equal(4.00m, asyncTotalCost);
        Assert.Equal(asyncTotalCost, weekGridResult!.TotalCost);
        Assert.False(weekGridResult.CostIsPartial);
    }

    // ── Fulfillment: week-grid substitution parity (plantry-aqpa.2) ──────────────────────────────

    [Fact(DisplayName = "plantry-aqpa.2: week-grid fulfillment applies a one-hop substitution edge the same way Recipe Details/Browse does (InStockViaSubstitute)")]
    public async Task WeekGrid_Fulfillment_Applies_Substitution_Same_As_Async_ComputeAsync()
    {
        Guid flourId, riceFlourId;
        await using (var setup = NewCatalogDb())
        {
            var flour = Product.Create(_household, "Flour", UnitId.From(_gramsId), Clock);
            var riceFlour = Product.Create(_household, "Rice Flour", UnitId.From(_gramsId), Clock);
            await setup.Products.AddRangeAsync(flour, riceFlour);
            await setup.SaveChangesAsync();
            flourId = flour.Id.Value;
            riceFlourId = riceFlour.Id.Value;
        }

        // Flour is short on its own (100 g on hand, 500 g required); Rice Flour (1:1 ratio, same unit)
        // has 1000 g on hand — combined 1100 g covers the requirement.
        var locationId = await SeedLocationAsync("Pantry");
        await SeedStockEntryAsync(flourId, locationId, quantity: 100m, unitId: _gramsId, expiryDate: null);
        await SeedStockEntryAsync(riceFlourId, locationId, quantity: 1000m, unitId: _gramsId, expiryDate: null);

        await using (var setup = NewRecipesDb())
        {
            var edge = Substitution.Create(
                _household, flourId, targetQuantity: 1m, _gramsId,
                riceFlourId, substituteQuantity: 1m, _gramsId, Clock);
            await setup.Substitutions.AddAsync(edge);
            await setup.SaveChangesAsync();
        }

        var recipeId = await SeedFlatRecipeAsync("Flatbread", defaultServings: 1, flourId, quantity: 500m, _gramsId);

        // ── Week-grid path: MealPlanWeekReadModel.LoadAsync + WeekBagEnricher (pure Compute) ──────────
        var rm = NewReadModel();
        var bag = await rm.LoadAsync([recipeId], []);

        // Pins the read-model fix directly: the substitute product's own stock must be in the bag.
        Assert.True(bag.SubstitutionsByTargetProduct.ContainsKey(flourId));
        Assert.NotNull(bag.GetStock(riceFlourId));

        var enricher = new WeekBagEnricher(
            bag,
            new FulfillmentService(new NullStockReader(), new NullCatalogReader(), new NullConverter(), new NullExpiringSoonHorizonReader(), new NullSubstitutionReader()),
            new CostingService(new NullPriceReader(), new NullConverter(), new NullCatalogReader()),
            new RecipeExpansionService(new NullRecipeRepository()),
            Clock,
            expiringSoonDays: 7,
            NullLogger<WeekBagEnricher>.Instance);

        var weekGridResult = await enricher.EnrichAsync(recipeId, servings: 1, DateOnly.FromDateTime(DateTime.Today));
        Assert.NotNull(weekGridResult);

        // ── Async path: FulfillmentService.ComputeAsync fed the SAME facts (recipe, stock, substitution
        //    edge) via the same in-memory fakes RecipeReadModelAdapter*Tests use for this class — the
        //    real Recipe Details/Browse path (RecipeReadModelAdapter → ComputeAsync/ComputeExpandedAsync).
        //    Proves the two consumers agree given identical inputs, without re-deriving a full
        //    Postgres-backed adapter rig no other test in this file needs. ──
        var asyncCatalog = new FakeCatalog()
            .AddTrackedLeaf(flourId, _gramsId, "Flour")
            .AddTrackedLeaf(riceFlourId, _gramsId, "Rice Flour");
        var asyncStock = new FakeStock()
            .Add(flourId, 100m, _gramsId)
            .Add(riceFlourId, 1000m, _gramsId);
        var asyncSubstitutions = new FakeSubstitutions().Add(
            new SubstitutionEdge(Guid.NewGuid(), flourId, 1m, _gramsId, riceFlourId, 1m, _gramsId));

        var recipe = Recipe.Create(_household, "Flatbread", 1, Clock).Value;
        recipe.ReplaceIngredients([new IngredientLine(flourId, 500m, _gramsId, null, 0)], Clock);

        var fulfillmentServiceAsync = new FulfillmentService(
            asyncStock, asyncCatalog, new IdentityConverter(), new FixedHorizon(7), asyncSubstitutions);
        var asyncFulfillment = await fulfillmentServiceAsync.ComputeAsync(
            recipe, desiredServings: 1, today: DateOnly.FromDateTime(DateTime.Today));

        var asyncLine = Assert.Single(asyncFulfillment.Lines);
        Assert.Equal(IngredientStatus.InStockViaSubstitute, asyncLine.Status);

        // Both paths must agree: combined 1100 g >= 500 g required → fully satisfied. Before the fix,
        // the week grid's WeekBag never loaded substitution edges, so it would read the pre-substitution
        // percentage (Flour alone: 100/500 → 0% InStock lines) while Recipe Details/Browse already read
        // InStockViaSubstitute.
        Assert.Equal(100, weekGridResult!.FulfillmentPercent);
    }

    // ── Costing: week-grid cost matches the async expanded path for a sub-recipe inclusion (plantry-yqse) ──

    /// <summary>
    /// Regression for plantry-yqse: before the fix, <see cref="MealPlanWeekReadModel.LoadRecipesAsync"/>
    /// only ever loaded the WEEK'S OWN recipe ids and their direct <c>recipe_ingredient</c> rows — a
    /// recipe that included a sub-recipe had the sub's ingredients entirely absent from the bag, so
    /// <see cref="WeekBagEnricher"/> costed only the parent's direct lines while Recipe Details and the
    /// edit-meal popup (both routed through <see cref="RecipeExpansionService"/>) costed the full expanded
    /// total. Pins the fix: the inclusion-closure query widens the loaded recipe/ingredient set to the
    /// sub, and <see cref="WeekBagEnricher"/> now expands through the SAME <see cref="RecipeExpansionService"/>
    /// choke point before costing — so the week-grid figure must equal the async expanded-costing path,
    /// and (the discriminating assertion) must be STRICTLY GREATER than what a flat, direct-ingredients-only
    /// figure would have been, proving the sub-recipe's cost is actually included, not merely tolerated.
    /// </summary>
    [Fact(DisplayName = "plantry-yqse: week-grid cost matches the async expanded CostingService path for a recipe with a sub-recipe inclusion")]
    public async Task WeekGrid_Cost_Matches_AsyncExpandedCostingServicePath_ForSubRecipeInclusion()
    {
        Guid pitaId, yogurtId;
        await using (var setup = NewCatalogDb())
        {
            var pita = Product.Create(_household, "Pita Bread", UnitId.From(_gramsId), Clock);
            var yogurt = Product.Create(_household, "Yogurt", UnitId.From(_gramsId), Clock);
            await setup.Products.AddRangeAsync(pita, yogurt);
            await setup.SaveChangesAsync();
            pitaId = pita.Id.Value;
            yogurtId = yogurt.Id.Value;
        }

        // $0.01/g pita, $0.02/g yogurt — deliberately different rates so a dropped sub-recipe would
        // undercount the total rather than coincidentally landing on the same figure.
        await SeedPriceObservationAsync(pitaId, price: 2.00m, quantity: 200m, _gramsId, unitPrice: null, DateTime.UtcNow);
        await SeedPriceObservationAsync(yogurtId, price: 8.00m, quantity: 400m, _gramsId, unitPrice: null, DateTime.UtcNow);

        // Sub-recipe: "Tzatziki Sauce", default 4 servings, 400 g yogurt ($8.00 total, $2.00/serving).
        // Parent: "Gyro Wrap", default 2 servings, 200 g pita direct + one inclusion of 2 servings of
        // Tzatziki (= half the sub's default batch) — flat-only cost would be pita alone ($2.00);
        // the correct expanded cost adds half the sub's ingredient cost (200 g yogurt, $4.00) → $6.00.
        var subId = await SeedFlatRecipeAsync("Tzatziki Sauce", defaultServings: 4, yogurtId, quantity: 400m, _gramsId);

        Guid parentRecipeId;
        await using (var ctx = NewRecipesDb())
        {
            var repo = new RecipeRepository(ctx);
            var parent = Recipe.Create(_household, "Gyro Wrap", 2, Clock).Value;
            parent.ReplaceLines(
                RecipeLineSet.Create(
                    [new IngredientLine(pitaId, 200m, _gramsId, null, 0)],
                    [new InclusionLine(RecipeId.From(subId), 2m, null, 1)],
                    parent.Id).Value,
                Clock);
            parentRecipeId = parent.Id.Value;
            await repo.AddAsync(parent);
            await repo.SaveChangesAsync();
        }

        // ── Week-grid path: MealPlanWeekReadModel.LoadAsync + WeekBagEnricher (expanded via RecipeExpansionService) ──
        var rm = NewReadModel();
        var bag = await rm.LoadAsync([parentRecipeId], []);

        // Pins the read-model half of the fix directly: the sub-recipe's own ingredients must be in the
        // bag even though only the PARENT id was requested.
        Assert.True(bag.Recipes.ContainsKey(subId), "Inclusion-closure query must load the sub-recipe too.");
        Assert.NotEmpty(bag.GetIngredients(subId));

        var enricher = new WeekBagEnricher(
            bag,
            new FulfillmentService(new NullStockReader(), new NullCatalogReader(), new NullConverter(), new NullExpiringSoonHorizonReader(), new NullSubstitutionReader()),
            new CostingService(new NullPriceReader(), new NullConverter(), new NullCatalogReader()),
            new RecipeExpansionService(new NullRecipeRepository()),
            Clock,
            expiringSoonDays: 7,
            NullLogger<WeekBagEnricher>.Instance);

        var weekGridResult = await enricher.EnrichAsync(parentRecipeId, servings: 2, DateOnly.FromDateTime(DateTime.Today));
        Assert.NotNull(weekGridResult);

        // ── Async path: real Recipes ports over the real Catalog/Pricing schema, expanded through
        //    RecipeExpansionService exactly as Recipe Details (Details.cshtml.cs) and the edit-meal popup
        //    (RecipeReadModelAdapter.GetEnrichmentAsync) already do. ──
        await using var catalogDb = NewCatalogDb();
        await using var pricingDb = NewPricingDb();
        await using var recipesDb = NewRecipesDb();

        var productRepo = new ProductRepository(catalogDb);
        var unitRepo = new UnitRepository(catalogDb);
        var categoryRepo = new CategoryRepository(catalogDb);

        var catalogReader = new RecipeCatalogProductReader(productRepo, unitRepo, categoryRepo);
        var unitConverter = new ProductUnitConverter(productRepo, unitRepo);
        var priceReader = new RecipePriceReader(new PricingQueries(new PriceObservationRepository(pricingDb)), Clock, catalogReader, unitConverter);
        var costingServiceAsync = new CostingService(priceReader, unitConverter, catalogReader);

        var recipeRepo = new RecipeRepository(recipesDb);
        var expansionService = new RecipeExpansionService(recipeRepo);
        var parentRecipeIdTyped = RecipeId.From(parentRecipeId);

        var expandResult = await expansionService.ExpandAsync(parentRecipeIdTyped);
        Assert.True(expandResult.IsSuccess);
        var effectiveLines = expandResult.Value.AggregateByProductAndUnit();

        var asyncCost = await costingServiceAsync.ComputeExpandedAsync(effectiveLines, defaultServings: 2, desiredServings: 2);
        var asyncTotalCost = asyncCost.Amount.HasValue ? asyncCost.Amount.Value * 2 : (decimal?)null;

        // ── Edit-meal-popup path: the REAL RecipeReadModelAdapter (not a re-implementation of its
        //    expand→cost sequence) — this is the actual class MealPlan/Index.cshtml.cs's edit-meal
        //    popup calls (PlanCostingService.ComputeDishCostAsync → RecipeReadModelAdapter.
        //    GetEnrichmentAsync). Reuses the SAME real catalog/unit/price ports as the Recipe-Details
        //    leg above; stock/expiring-soon/substitution are irrelevant to the cost assertion (no stock
        //    was seeded, so a real stock read would be empty too) and are faked purely to keep the
        //    fulfillment half of GetEnrichmentAsync from needing its own DB-backed wiring. ──
        var fulfillmentServiceForAdapter = new FulfillmentService(
            new NullStockReader(), catalogReader, unitConverter, new NullExpiringSoonHorizonReader(), new NullSubstitutionReader());
        var adapter = new RecipeReadModelAdapter(
            recipesDb, expansionService, fulfillmentServiceForAdapter, costingServiceAsync, Clock,
            new RecipeRatingRepository(recipesDb), catalogReader,
            NullLogger<RecipeReadModelAdapter>.Instance);

        var adapterResult = await adapter.GetEnrichmentAsync(parentRecipeId, servings: 2, DateOnly.FromDateTime(DateTime.Today));
        Assert.NotNull(adapterResult);

        // All three paths must agree — before the fix the week grid never expanded the inclusion at
        // all, so it would have costed only the direct pita line ($2.00) while Recipe Details and the
        // edit-meal popup already costed the full expanded total ($6.00).
        Assert.Equal(6.00m, asyncTotalCost);
        Assert.Equal(6.00m, adapterResult!.TotalCost);
        Assert.Equal(asyncTotalCost, weekGridResult!.TotalCost);
        Assert.Equal(adapterResult.TotalCost, weekGridResult.TotalCost);
        Assert.False(weekGridResult.CostIsPartial);
        Assert.False(adapterResult.CostIsPartial);

        // Discriminating assertion: strictly greater than the flat (direct-ingredients-only) figure —
        // proves the sub-recipe's cost is actually folded in, not just structurally tolerated.
        Assert.True(weekGridResult.TotalCost > 2.00m,
            "Expanded cost must exceed the flat direct-ingredients-only figure — the sub-recipe must contribute.");
    }

    // ── Seeding ──────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Seeds a parent product (default unit = grams, HasVariants) and one live variant (default unit =
    /// <paramref name="variantDefaultUnitId"/>) carrying a conversion owned by the VARIANT's own product
    /// id — <paramref name="bridgeFromUnitId"/> → <paramref name="bridgeToUnitId"/> at
    /// <paramref name="bridgeFactor"/>. Two save round-trips: the parent must exist before the variant's
    /// FK reference is written.
    /// </summary>
    private async Task<(Guid ParentId, Guid VariantId)> SeedParentVariantWithDensityBridgeAsync(
        string parentName,
        string variantName,
        Guid variantDefaultUnitId,
        Guid bridgeFromUnitId,
        Guid bridgeToUnitId,
        decimal bridgeFactor)
    {
        ProductId parentId;
        await using (var setup = NewCatalogDb())
        {
            var parent = Product.Create(_household, parentName, UnitId.From(_gramsId), Clock);
            parent.SetHasVariants(true, Clock);
            await setup.Products.AddAsync(parent);
            await setup.SaveChangesAsync();
            parentId = parent.Id;
        }

        ProductId variantId;
        await using (var setup = NewCatalogDb())
        {
            var variant = Product.Create(_household, variantName, UnitId.From(variantDefaultUnitId), Clock);
            variant.MakeVariantOf(parentId, Clock);
            variant.AddConversion(UnitId.From(bridgeFromUnitId), UnitId.From(bridgeToUnitId), bridgeFactor, Clock);
            await setup.Products.AddAsync(variant);
            await setup.SaveChangesAsync();
            variantId = variant.Id;
        }

        return (parentId.Value, variantId.Value);
    }

    /// <summary>Seeds a flat recipe (no inclusions) with one ingredient line.</summary>
    private async Task<Guid> SeedFlatRecipeAsync(
        string name, int defaultServings, Guid productId, decimal quantity, Guid unitId)
    {
        await using var ctx = NewRecipesDb();
        var repo = new RecipeRepository(ctx);
        var recipe = Recipe.Create(_household, name, defaultServings, Clock).Value;
        recipe.ReplaceIngredients([new IngredientLine(productId, quantity, unitId, null, 0)], Clock);
        await repo.AddAsync(recipe);
        await repo.SaveChangesAsync();
        return recipe.Id.Value;
    }

    private async Task<Guid> SeedLocationAsync(string name)
    {
        await using var catalog = NewCatalogDb();
        var location = Location.Create(_household, name, LocationType.Ambient);
        await catalog.Locations.AddAsync(location);
        await catalog.SaveChangesAsync();
        return location.Id.Value;
    }

    private async Task EnsureProductStockAsync(Guid productId)
    {
        await using var conn = new NpgsqlConnection(db.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO inventory.product_stock (household_id, product_id, created_at, updated_at)
            VALUES (@hid, @pid, NOW(), NOW())
            ON CONFLICT (household_id, product_id) DO NOTHING
            """;
        cmd.Parameters.AddWithValue("hid", _household.Value);
        cmd.Parameters.AddWithValue("pid", productId);
        await cmd.ExecuteNonQueryAsync();
    }

    private async Task SeedStockEntryAsync(
        Guid productId, Guid locationId, decimal quantity, Guid unitId, DateOnly? expiryDate, bool depleted = false)
    {
        await EnsureProductStockAsync(productId);

        await using var conn = new NpgsqlConnection(db.ConnectionString);
        await conn.OpenAsync();

        await using var cmd = conn.CreateCommand();
        var depletedAt = depleted ? (object)DateTime.UtcNow : DBNull.Value;
        var expiryObj = expiryDate.HasValue ? (object)expiryDate.Value.ToDateTime(TimeOnly.MinValue) : DBNull.Value;

        cmd.CommandText = """
            INSERT INTO inventory.stock_entry
                (entry_id, household_id, product_id, location_id, quantity, unit_id, expiry_date,
                 is_open, created_at, updated_at, depleted_at, purchased_at)
            VALUES
                (@id, @hid, @pid, @lid, @qty, @uid, @exp,
                 false, NOW(), NOW(), @dep, NOW())
            """;
        cmd.Parameters.AddWithValue("id", Guid.NewGuid());
        cmd.Parameters.AddWithValue("hid", _household.Value);
        cmd.Parameters.AddWithValue("pid", productId);
        cmd.Parameters.AddWithValue("lid", locationId);
        cmd.Parameters.AddWithValue("qty", quantity);
        cmd.Parameters.AddWithValue("uid", unitId);
        cmd.Parameters.AddWithValue("exp", expiryObj);
        cmd.Parameters.AddWithValue("dep", depletedAt);
        await cmd.ExecuteNonQueryAsync();
    }

    private async Task<Guid> SeedPriceObservationAsync(
        Guid productId, decimal price, decimal quantity, Guid unitId, decimal? unitPrice, DateTime observedAt)
    {
        await using var conn = new NpgsqlConnection(db.ConnectionString);
        await conn.OpenAsync();

        var id = Guid.NewGuid();
        await using var cmd = conn.CreateCommand();
        var unitPriceObj = unitPrice.HasValue ? (object)unitPrice.Value : DBNull.Value;

        cmd.CommandText = """
            INSERT INTO pricing.price_observation
                (observation_id, household_id, product_id, price, quantity, unit_id, unit_price,
                 source, source_ref, observed_at, user_id)
            VALUES
                (@id, @hid, @pid, @price, @qty, @uid, @up,
                 'Purchase', @ref, @obs, @usr)
            """;
        cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.AddWithValue("hid", _household.Value);
        cmd.Parameters.AddWithValue("pid", productId);
        cmd.Parameters.AddWithValue("price", price);
        cmd.Parameters.AddWithValue("qty", quantity);
        cmd.Parameters.AddWithValue("uid", unitId);
        cmd.Parameters.AddWithValue("up", unitPriceObj);
        cmd.Parameters.AddWithValue("ref", Guid.NewGuid());
        cmd.Parameters.AddWithValue("obs", observedAt);
        cmd.Parameters.AddWithValue("usr", Guid.NewGuid());
        await cmd.ExecuteNonQueryAsync();
        return id;
    }

    private MealPlanWeekReadModel NewReadModel()
    {
        var tenant = new TenantContext();
        tenant.Set(_household.Value);
        return new MealPlanWeekReadModel(db.ConnectionString, tenant, Clock);
    }

    private PlantryDbContext NewCatalogDb()
    {
        var ctx = new PlantryDbContext(
            new DbContextOptionsBuilder<PlantryDbContext>().UseNpgsql(db.ConnectionString).Options);
        ctx.SetHouseholdId(_household.Value);
        return ctx;
    }

    private PlantryDbContext NewRecipesDb()
    {
        var ctx = new PlantryDbContext(
            new DbContextOptionsBuilder<PlantryDbContext>().UseNpgsql(db.ConnectionString).Options);
        ctx.SetHouseholdId(_household.Value);
        return ctx;
    }

    private PlantryDbContext NewPricingDb()
    {
        var ctx = new PlantryDbContext(
            new DbContextOptionsBuilder<PlantryDbContext>().UseNpgsql(db.ConnectionString).Options);
        ctx.SetHouseholdId(_household.Value);
        return ctx;
    }

    // ── Null-returning port fakes for the pure WeekBagEnricher.EnrichAsync path ────────────────────
    // WeekBagEnricher only invokes the pure Compute overloads (all data supplied via the pre-loaded
    // WeekBag), so these ports are never actually called — mirrors WeekBagEnricherTests' fakes.

    private sealed class NullStockReader : IInventoryStockReader
    {
        public Task<Plantry.Recipes.Application.ProductStock?> FindStockAsync(Guid productId, CancellationToken ct = default) =>
            Task.FromResult<Plantry.Recipes.Application.ProductStock?>(null);
        public Task<IReadOnlyDictionary<Guid, Plantry.Recipes.Application.ProductStock>> FindStockBatchAsync(IReadOnlyList<Guid> productIds, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyDictionary<Guid, Plantry.Recipes.Application.ProductStock>>(new Dictionary<Guid, Plantry.Recipes.Application.ProductStock>());
    }

    private sealed class NullExpiringSoonHorizonReader : Plantry.Pantry.Application.IExpiringSoonHorizon
    {
        public Task<int> GetDaysAsync(CancellationToken ct = default) => Task.FromResult(7);
    }

    private sealed class NullCatalogReader : ICatalogProductReader
    {
        public Task<CatalogProduct?> FindAsync(Guid productId, CancellationToken ct = default) =>
            Task.FromResult<CatalogProduct?>(null);
        public Task<IReadOnlyList<CatalogProductCandidate>> SearchAsync(string nameQuery, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<CatalogProductCandidate>>([]);
        public Task<IReadOnlyDictionary<Guid, CatalogProductSummary>> ResolveSummariesAsync(IReadOnlyList<Guid> productIds, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyDictionary<Guid, CatalogProductSummary>>(new Dictionary<Guid, CatalogProductSummary>());
        public Task<IReadOnlyDictionary<Guid, string>> ResolveUnitCodesAsync(IReadOnlyList<Guid> unitIds, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyDictionary<Guid, string>>(new Dictionary<Guid, string>());
        public Task<IReadOnlyList<CatalogUnitOption>> ListUnitsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<CatalogUnitOption>>([]);
        public Task<IReadOnlyList<CatalogGroupOption>> ListGroupsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<CatalogGroupOption>>([]);
        public Task<IReadOnlyList<CatalogCategoryOption>> ListCategoriesAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<CatalogCategoryOption>>([]);
    }

    private sealed class NullConverter : IUnitConverter
    {
        public Task<Result<decimal>> ConvertAsync(Guid productId, decimal amount, Guid fromUnitId, Guid toUnitId, CancellationToken ct = default) =>
            Task.FromResult(Result<decimal>.Success(amount));
    }

    private sealed class NullSubstitutionReader : ISubstitutionReader
    {
        public Task<IReadOnlyDictionary<Guid, IReadOnlyList<SubstitutionEdge>>> ListByTargetProductIdsAsync(IReadOnlyList<Guid> targetProductIds, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyDictionary<Guid, IReadOnlyList<SubstitutionEdge>>>(new Dictionary<Guid, IReadOnlyList<SubstitutionEdge>>());
        public Task<IReadOnlyList<SubstitutionEdge>> ListTouchingProductAsync(Guid productId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SubstitutionEdge>>([]);
    }

    private sealed class NullPriceReader : IPriceReader
    {
        public Task<PricePoint?> FindLatestAsync(Guid productId, CancellationToken ct = default) =>
            Task.FromResult<PricePoint?>(null);
    }
}
