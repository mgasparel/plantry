using Plantry.Recipes.Services;
using Plantry.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Plantry.Pantry.Domain;
using Plantry.Pantry.Infrastructure;
using Plantry.Pantry.Application;
using Plantry.Recipes.Application;
using Plantry.Recipes.Domain;
using Plantry.Recipes.Infrastructure;
using Plantry.SharedKernel;
using Plantry.SharedKernel.Domain;
using Plantry.SharedKernel.Tenancy;
using Plantry.Tests.Integration.Infrastructure;
using Plantry.Web.Recipes;
using Xunit;
using CatalogUnit = Plantry.Pantry.Domain.Unit;
using InventoryProductStock = Plantry.Pantry.Domain.ProductStock;
using CatalogCategoryRepository = Plantry.Pantry.Infrastructure.CategoryRepository;
using CatalogLocationRepository = Plantry.Pantry.Infrastructure.LocationRepository;

namespace Plantry.Tests.Integration.Recipes;

/// <summary>
/// L3 integration test for the yield-on-cook produce path (plantry-854a, Gate 10B / plantry-v0p).
/// The real <see cref="InventoryProducer"/> was previously proven only at L1 domain
/// (<c>ProductStockAddStockTests</c>) and via recording fakes at L4 (<c>CookOnPostYieldTests</c>) —
/// never end-to-end through the real EF repo + a live Postgres DB with RLS. This harness wires the
/// adapter across the Recipes/Inventory seam against a real database and proves:
/// <list type="bullet">
/// <item>a produce lands exactly one lot stamped <see cref="StockSourceType.Cook"/> in the household's
/// first active location, carrying the user-supplied expiry (ADR-011);</item>
/// <item>a produce prefers the yielded product's configured default location over that alphabetical
/// fallback; falls through to the household's configured default location when the product has none;
/// and falls back to the alphabetical default when neither is set or active (plantry-iypo);</item>
/// <item>a re-driven <see cref="ReconcilePendingCooks"/> (interrupted-then-reconciled cook) does not
/// double-add — a single lot + single journal row survive via the (source_ref, source_line_ref)
/// idempotency short-circuit (plantry-292a / plantry-fks);</item>
/// <item>the produced lot is RLS-scoped to the cooking household — proven over a non-superuser
/// app_user connection so Postgres RLS (not the EF query filter) is what hides the produced rows from
/// another household.</item>
/// </list>
/// FEFO / add-lot mechanics are covered by the Inventory unit tests; this test proves the adapter
/// wiring, source stamping, location resolution, idempotency, and tenancy end-to-end.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class InventoryProducerTests(PostgresFixture db) : IAsyncLifetime
{
    private static readonly IClock Clock = new FixedClock(new DateOnly(2026, 1, 1));
    private HouseholdId _household;
    private readonly Guid _userId = Guid.CreateVersion7();
    private Guid _productId;
    private Guid _unitId;

    // The household's active locations, alphabetically ordered — the adapter stores yield in the first.
    private Guid _firstActiveLocationId;

    public async Task InitializeAsync()
    {
        await db.ResetAsync();
        _household = HouseholdId.New();

        // Seed a unit + a stock-holding yield product in Catalog so the adapter's AddStockCommand can
        // resolve the product, and TWO active locations so "first active location" is a deterministic
        // choice (LocationRepository.ListActiveAsync orders by Name) rather than an accident of seeding.
        await using var catalogDb = NewCatalogDb(_household);
        var grams = CatalogUnit.Create(_household, "g", "grams", Dimension.Mass, 1m, isBase: true);
        await catalogDb.Units.AddAsync(grams);
        var product = Product.Create(_household, "Cooked Rice", grams.Id, Clock);
        await catalogDb.Products.AddAsync(product);

        // "Alpha Pantry" sorts before "Zeta Pantry", so it is the first active location.
        var alpha = Location.Create(_household, "Alpha Pantry", LocationType.Ambient);
        var zeta = Location.Create(_household, "Zeta Pantry", LocationType.Ambient);
        await catalogDb.Locations.AddAsync(alpha);
        await catalogDb.Locations.AddAsync(zeta);
        await catalogDb.SaveChangesAsync();

        _unitId = grams.Id.Value;
        _productId = product.Id.Value;
        _firstActiveLocationId = alpha.Id.Value;
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private readonly RecordingLogger<AddStockCommand> _addLog = new();
    private readonly RecordingLogger<ConsumeStockCommand> _consumeLog = new();

    [Theory]
    [InlineData("yield")]
    [InlineData("consume")]
    [InlineData("produce")]
    [InlineData("event")]
    public async Task Atomic_cook_rolls_back_flushed_writes_and_retries_once(string fault)
    {
        var recipe = Recipe.Create(_household, "Rice bowl", 1, Clock).Value;
        recipe.ReplaceIngredients([new IngredientLine(_productId, 30m, _unitId, null, 0)], Clock);
        var other = HouseholdId.New();
        await using (var setup = NewRecipesDb(_household))
        {
            setup.Units.Add(CatalogUnit.Create(_household, "srv", "serving", Dimension.Count, 1m, isBase: true));
            setup.Recipes.Add(recipe);
            foreach (var owner in new[] { _household, other })
            {
                var initial = InventoryProductStock.Start(owner, _productId, Clock);
                initial.AddStock(100m, _unitId, _firstActiveLocationId, _userId, Clock);
                setup.AddStock(initial);
            }
            await setup.SaveChangesAsync();
        }

        var command = new CookRecipeCommand(recipe.Id, 1, _userId, [], StoredYieldQuantity: 1,
            PlannedDishId: Guid.NewGuid());
        await using (var attempt = NewRecipesDb(_household))
        {
            // Fault after the actual SQL flush. An InvalidOperationException must never turn into
            // a tolerated no-stock outcome or an invalid leftovers selection.
            attempt.SavedChanges += (_, _) =>
            {
                var step = attempt.CookEvents.Local.Any() ? "event"
                    : attempt.StockMovements.Local.Any(x => x.Reason == StockReason.Cook) ? "produce"
                    : attempt.StockMovements.Local.Any(x => x.Reason == StockReason.Consumed) ? "consume"
                    : "yield";
                if (step == fault) throw new InvalidOperationException($"fault after {fault}");
            };
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => BuildCook(attempt).ExecuteAsync(command));
            Assert.Equal($"fault after {fault}", error.Message);
            Assert.Empty(attempt.ChangeTracker.Entries());
        }

        Assert.Empty(_consumeLog.SuccessMessages);
        Assert.Empty(_addLog.SuccessMessages);
        await using (var beforeRetry = NewRecipesDb(_household))
        {
            Assert.Empty(await beforeRetry.CookEvents.ToListAsync());
            Assert.Null((await beforeRetry.Recipes.SingleAsync()).YieldProductId);
            Assert.Single(await beforeRetry.Products.ToListAsync());
            Assert.Equal(100m, (await beforeRetry.StockEntries.SingleAsync()).Quantity);
            Assert.Single(await beforeRetry.StockMovements.ToListAsync());
        }

        await using var retry = NewRecipesDb(_household);
        var result = Assert.IsType<CookRecipeResult.Cooked>(await BuildCook(retry).ExecuteAsync(command));
        var consumed = Assert.Single(_consumeLog.SuccessMessages);
        Assert.Contains("Reason: Consumed", consumed);
        Assert.Contains("SourceType: Cook", consumed);
        Assert.Contains("Stock added", Assert.Single(_addLog.SuccessMessages));
        await using var verify = NewRecipesDb(_household);
        var cooked = await verify.CookEvents.Include(e => e.ConsumeLines).Include(e => e.ProduceLines).SingleAsync();
        Assert.Equal(result.CookEventId, cooked.Id);
        Assert.Equal(command.PlannedDishId, cooked.PlannedDishId);
        var consume = Assert.Single(cooked.ConsumeLines);
        var produce = Assert.Single(cooked.ProduceLines);
        Assert.Equal(CookConsumeLineStatus.Applied, consume.Status);
        Assert.Equal(CookProduceLineStatus.Applied, produce.Status);
        Assert.Equal(produce.ProductId, (await verify.Recipes.SingleAsync()).YieldProductId);
        var movements = await verify.StockMovements.Where(j => j.SourceRef == cooked.Id.Value).ToListAsync();
        Assert.Equal(2, movements.Count);
        Assert.Equal(-30m, Assert.Single(movements, m => m.SourceLineRef == consume.Id.Value).Delta);
        Assert.Equal(1m, Assert.Single(movements, m => m.SourceLineRef == produce.Id.Value).Delta);
        Assert.Equal(70m, (await verify.StockEntries.SingleAsync(e => e.ProductId == _productId)).Quantity);
        await using var neighbor = NewRecipesDb(other);
        Assert.Equal(100m, (await neighbor.StockEntries.SingleAsync()).Quantity);
        Assert.Empty(await neighbor.CookEvents.ToListAsync());
    }

    private CookRecipe BuildCook(PlantryDbContext context)
    {
        var tenant = new TestTenant(_household.Value);
        var products = new ProductRepository(context);
        var units = new UnitRepository(context);
        var locations = new CatalogLocationRepository(context);
        var categories = new CatalogCategoryRepository(context);
        var catalog = new CatalogReadFacade(products, new UnitCodesAccessor(units), categories, locations,
            new FakeHouseholdExpiryDefaultsReader());
        var stocks = new ProductStockRepository(context);
        var consumer = new InventoryConsumer(stocks, new LowStockRuleRepository(context), catalog,
            new CatalogConversionProvider(products, units), Clock, tenant, _consumeLog);
        var defaults = new HouseholdDefaultLocationService(new HouseholdInventorySettingsRepository(context),
            locations, tenant, NullLogger<HouseholdDefaultLocationService>.Instance);
        var producer = new InventoryProducer(stocks, catalog, locations, defaults, Clock, tenant,
            _addLog, NullLogger<InventoryProducer>.Instance);
        var events = new CookEventRepository(context);
        var recipes = new RecipeRepository(context);
        return new CookRecipe(recipes, events, new CookLineDriver(consumer, producer, NullLogger<CookLineDriver>.Instance),
            new RecipeCatalogProductReader(products, units, categories),
            new CatalogWriter(products, units, categories, locations, Clock, tenant),
            new RecipeExpansionService(recipes), Clock, tenant, context,
            new ApplyDeferredUnitGaps(events, consumer, tenant, NullLogger<ApplyDeferredUnitGaps>.Instance),
            NullLogger<CookRecipe>.Instance);
    }

    // ── Criterion 1: one Cook-sourced lot, first active location, user expiry ───────

    [Fact(DisplayName = "Produce adds one Cook-sourced lot in the first active location with the user-supplied expiry")]
    public async Task Produce_Adds_One_Cook_Sourced_Lot_In_First_Active_Location_With_Expiry()
    {
        var cookEventId = Guid.CreateVersion7();
        var sourceLineRef = Guid.CreateVersion7();
        var expiry = new DateOnly(2026, 8, 15);

        await BuildProducer(_household).ProduceAsync(
            _productId, quantity: 400m, _unitId, expiry,
            ProduceReason.Recipe, cookEventId, _userId, sourceLineRef);

        await using var verify = NewInventoryDb(_household);
        var loaded = await verify.ProductStocks
            .Include(p => p.Entries)
            .Include(p => p.Journal)
            .SingleAsync(p => p.ProductId == _productId);

        // Exactly one lot, holding the produced quantity, in the alphabetically-first active location,
        // carrying the user-supplied expiry.
        var lot = Assert.Single(loaded.Entries);
        Assert.Equal(400m, lot.Quantity);
        Assert.Equal(_firstActiveLocationId, lot.LocationId);
        Assert.Equal(expiry, lot.ExpiryDate);
        Assert.True(lot.IsActive);

        // Exactly one journal row: a positive Cook addition (plantry-a45c) stamped source_type = Cook, with the
        // cook event as source_ref and the produce line as the idempotency source_line_ref.
        var journalRow = Assert.Single(loaded.Journal);
        Assert.Equal(400m, journalRow.Delta);
        Assert.Equal(StockReason.Cook, journalRow.Reason);
        Assert.Equal(StockSourceType.Cook, journalRow.SourceType);
        Assert.Equal(cookEventId, journalRow.SourceRef);
        Assert.Equal(sourceLineRef, journalRow.SourceLineRef);
    }

    // ── Criterion (plantry-iypo): product default location wins over the alphabetical fallback ──

    [Fact(DisplayName = "Produce stores the yield in the product's default location, not the alphabetically-first active location")]
    public async Task Produce_Uses_Product_Default_Location_Over_Alphabetical_Fallback()
    {
        // A third location, "Zeta Freezer" (sorts after both seeded locations), set as this product's
        // configured default — proves the adapter now prefers Product.DefaultLocationId over
        // ListActiveAsync()[0] (which would otherwise pick "Alpha Pantry", per InitializeAsync).
        Guid defaultLocationId;
        await using (var catalogDb = NewCatalogDb(_household))
        {
            var freezer = Location.Create(_household, "Zeta Freezer", LocationType.Frozen);
            await catalogDb.Locations.AddAsync(freezer);
            var productRepo = new Plantry.Pantry.Infrastructure.ProductRepository(catalogDb);
            var product = await productRepo.FindAsync(ProductId.From(_productId)) ?? throw new InvalidOperationException("Seeded product not found.");
            product.SetDefaultLocation(freezer.Id, Clock);
            await catalogDb.SaveChangesAsync();
            defaultLocationId = freezer.Id.Value;
        }

        await BuildProducer(_household).ProduceAsync(
            _productId, quantity: 200m, _unitId, expiryDate: null,
            ProduceReason.Recipe, Guid.CreateVersion7(), _userId, sourceLineRef: Guid.CreateVersion7());

        await using var verify = NewInventoryDb(_household);
        var loaded = await verify.ProductStocks
            .Include(p => p.Entries)
            .SingleAsync(p => p.ProductId == _productId);
        var lot = Assert.Single(loaded.Entries);
        Assert.Equal(defaultLocationId, lot.LocationId);
        Assert.NotEqual(_firstActiveLocationId, lot.LocationId);
    }

    [Fact(DisplayName = "Produce falls back to the alphabetically-first active location when the product's default location was archived")]
    public async Task Produce_Falls_Back_When_Default_Location_Archived()
    {
        await using (var catalogDb = NewCatalogDb(_household))
        {
            var stale = Location.Create(_household, "Zeta Freezer", LocationType.Frozen);
            await catalogDb.Locations.AddAsync(stale);
            await catalogDb.SaveChangesAsync();
            stale.Archive(Clock);
            var productRepo = new Plantry.Pantry.Infrastructure.ProductRepository(catalogDb);
            var product = await productRepo.FindAsync(ProductId.From(_productId)) ?? throw new InvalidOperationException("Seeded product not found.");
            product.SetDefaultLocation(stale.Id, Clock);
            await catalogDb.SaveChangesAsync();
        }

        await BuildProducer(_household).ProduceAsync(
            _productId, quantity: 150m, _unitId, expiryDate: null,
            ProduceReason.Recipe, Guid.CreateVersion7(), _userId, sourceLineRef: Guid.CreateVersion7());

        await using var verify = NewInventoryDb(_household);
        var loaded = await verify.ProductStocks
            .Include(p => p.Entries)
            .SingleAsync(p => p.ProductId == _productId);
        var lot = Assert.Single(loaded.Entries);
        Assert.Equal(_firstActiveLocationId, lot.LocationId);
    }

    [Fact(DisplayName = "Produce falls through to the household's default location when the product has none")]
    public async Task Produce_Uses_Household_Default_Location_When_Product_Has_None()
    {
        // The seeded product carries no Product.DefaultLocationId (InitializeAsync never sets one), so
        // rung 1 is empty — this proves rung 2 (household default) wins over rung 3 (alphabetical
        // fallback), which would otherwise pick "Alpha Pantry".
        Guid householdDefaultLocationId;
        var (catalog, stocks, locations, tenant) = BuildInventoryDependencies(_household);
        await using (var catalogDb = NewCatalogDb(_household))
        {
            var freezer = Location.Create(_household, "Zeta Freezer", LocationType.Frozen);
            await catalogDb.Locations.AddAsync(freezer);
            await catalogDb.SaveChangesAsync();
            householdDefaultLocationId = freezer.Id.Value;
        }
        var setResult = await BuildHouseholdDefaultLocationService(_household, locations, tenant)
            .SetDefaultLocationAsync(householdDefaultLocationId);
        Assert.True(setResult.IsSuccess);

        await BuildProducer(_household).ProduceAsync(
            _productId, quantity: 100m, _unitId, expiryDate: null,
            ProduceReason.Recipe, Guid.CreateVersion7(), _userId, sourceLineRef: Guid.CreateVersion7());

        await using var verify = NewInventoryDb(_household);
        var loaded = await verify.ProductStocks
            .Include(p => p.Entries)
            .SingleAsync(p => p.ProductId == _productId);
        var lot = Assert.Single(loaded.Entries);
        Assert.Equal(householdDefaultLocationId, lot.LocationId);
        Assert.NotEqual(_firstActiveLocationId, lot.LocationId);
    }

    [Fact(DisplayName = "Produce falls back to the alphabetically-first active location when neither the product nor the household default is set")]
    public async Task Produce_Falls_Back_To_Alphabetical_When_No_Defaults_Set()
    {
        // Neither Product.DefaultLocationId nor HouseholdInventorySettings.DefaultLocationId is set for
        // this household/product (InitializeAsync's baseline state) — the original alphabetical-fallback
        // behaviour must still hold with both new rungs in place.
        await BuildProducer(_household).ProduceAsync(
            _productId, quantity: 75m, _unitId, expiryDate: null,
            ProduceReason.Recipe, Guid.CreateVersion7(), _userId, sourceLineRef: Guid.CreateVersion7());

        await using var verify = NewInventoryDb(_household);
        var loaded = await verify.ProductStocks
            .Include(p => p.Entries)
            .SingleAsync(p => p.ProductId == _productId);
        var lot = Assert.Single(loaded.Entries);
        Assert.Equal(_firstActiveLocationId, lot.LocationId);
    }

    [Fact(DisplayName = "Produce throws when the household has no active storage location")]
    public async Task Produce_Throws_When_No_Active_Location()
    {
        // A household with a product but no location — the deterministic storage fallback has nowhere to go.
        var barren = HouseholdId.New();
        Guid barrenProduct;
        Guid barrenUnit;
        await using (var catalogDb = NewCatalogDb(barren))
        {
            var grams = CatalogUnit.Create(barren, "g", "grams", Dimension.Mass, 1m, isBase: true);
            await catalogDb.Units.AddAsync(grams);
            var product = Product.Create(barren, "Cooked Rice", grams.Id, Clock);
            await catalogDb.Products.AddAsync(product);
            await catalogDb.SaveChangesAsync();
            barrenProduct = product.Id.Value;
            barrenUnit = grams.Id.Value;
        }

        await Assert.ThrowsAsync<YieldRejectedException>(() =>
            BuildProducer(barren).ProduceAsync(
                barrenProduct, quantity: 100m, barrenUnit, expiryDate: null,
                ProduceReason.Recipe, Guid.CreateVersion7(), _userId, Guid.CreateVersion7()));
    }

    // ── Criterion 2: re-driven ReconcilePendingCooks does not double-add ───────────

    [Theory]
    [InlineData(false, false, "Cook")]
    [InlineData(true, false, "Cook")]
    [InlineData(true, true, "Cook")]
    [InlineData(true, true, "Purchase")]
    public async Task Redriven_ReconcilePendingCooks_Does_Not_Double_Add(bool unknownSource, bool zero, string reason)
    {
        var expiry = new DateOnly(2026, 9, 1);

        // Persist a CookEvent whose single yield produce line is still Pending — the state left behind
        // when a cook crashed after the anchor commit (CookEvent + Pending lines) but before the produce
        // line's status transition was saved.
        var recipeId = await SeedRecipeAsync(_household);
        CookEventId cookEventId;
        Guid produceLineId;
        await using (var recipesDb = NewRecipesDb(_household))
        {
            var repo = new CookEventRepository(recipesDb);
            var cookEvent = CookEvent.Record(recipeId, _household, servingsCooked: 4, _userId, Clock).Value;
            var produceLine = cookEvent.AddProduceLine(_productId, 400m, _unitId, expiry);
            cookEventId = cookEvent.Id;
            produceLineId = produceLine.Id.Value;
            await repo.AddAsync(cookEvent);
            await repo.SaveChangesAsync();
        }

        // Simulate the interruption: the original produce ALREADY committed its inventory lot + journal
        // row (same source_ref / source_line_ref the reconciler will use), but the crash prevented the
        // produce line from being marked Applied. Drive the real adapter directly to lay down that row.
        await BuildProducer(_household).ProduceAsync(
            _productId, quantity: 400m, _unitId, expiry,
            ProduceReason.Recipe, cookEventId.Value, _userId, sourceLineRef: produceLineId);

        if (unknownSource)
        {
            await using var historical = NewInventoryDb(_household);
            await historical.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE inventory.stock_journal_entry SET source_type = NULL, delta = {(zero ? 0m : 400m)}, reason = {reason}
                WHERE household_id = {_household.Value} AND source_line_ref = {produceLineId}
                """);
            if (zero)
                await historical.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE inventory.lot SET quantity = 0, depleted_at = {Clock.UtcNow}
                    WHERE household_id = {_household.Value} AND product_id = {_productId}
                    """);
        }

        // Now re-drive through the REAL ReconcilePendingCooks: it re-issues the produce for the still-Pending
        // line. The Inventory add must short-circuit on the (source_ref, source_line_ref) pair — no second lot,
        // no second journal row — and the line transitions to Applied.
        var result = await BuildReconciler(_household).ExecuteAsync();
        Assert.Equal(1, result.ReconciledLineCount);

        // Inventory: still exactly one lot and one journal row — the re-drive was an idempotent no-op.
        await using (var verify = NewInventoryDb(_household))
        {
            var loaded = await verify.ProductStocks
                .Include(p => p.Entries)
                .Include(p => p.Journal)
                .SingleAsync(p => p.ProductId == _productId);

            var lot = Assert.Single(loaded.Entries);
            Assert.Equal(zero ? 0m : 400m, lot.Quantity);
            var journalRow = Assert.Single(loaded.Journal);
            Assert.Equal(zero ? 0m : 400m, journalRow.Delta);
            Assert.Equal(unknownSource ? null : StockSourceType.Cook, journalRow.SourceType);
            Assert.Equal(reason, journalRow.Reason.ToDbValue());
            Assert.Equal(cookEventId.Value, journalRow.SourceRef);
            Assert.Equal(produceLineId, journalRow.SourceLineRef);
        }

        // Recipes: the produce line is now Applied (reconciliation persisted the transition).
        await using (var verifyRecipes = NewRecipesDb(_household))
        {
            var reloaded = await verifyRecipes.CookEvents
                .Include(c => c.ProduceLines)
                .SingleAsync(c => c.Id == cookEventId);
            var produceLine = Assert.Single(reloaded.ProduceLines);
            Assert.Equal(CookProduceLineStatus.Applied, produceLine.Status);
        }
    }

    [Fact]
    public async Task ReconcilePendingCookPreservesAnUnknownSourceDeduction()
    {
        var recipeId = await SeedRecipeAsync(_household);
        var cook = CookEvent.Record(recipeId, _household, 1, _userId, Clock).Value;
        var line = cook.AddConsumeLine(Guid.CreateVersion7(), _productId, 20m, _unitId);
        await using (var seed = NewRecipesDb(_household))
        {
            seed.CookEvents.Add(cook);
            var stock = InventoryProductStock.Start(_household, _productId, Clock);
            var lot = stock.AddStock(100m, _unitId, _firstActiveLocationId, _userId, Clock);
            seed.AddStock(stock);
            await seed.SaveChangesAsync();
            await seed.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE inventory.lot SET quantity = 80
                WHERE household_id = {_household.Value} AND entry_id = {lot.Id.Value};
                INSERT INTO inventory.stock_journal_entry
                    (journal_id, household_id, product_id, entry_id, delta, unit_id, reason, source_type,
                     source_ref, source_line_ref, occurred_at, user_id)
                VALUES ({Guid.CreateVersion7()}, {_household.Value}, {_productId}, {lot.Id.Value},
                    -20, {_unitId}, 'Consumed', NULL, {cook.Id.Value}, {line.Id.Value}, {Clock.UtcNow}, {_userId})
                """);
        }

        var result = await BuildReconciler(_household).ExecuteAsync();
        Assert.Equal(1, result.ReconciledLineCount);

        await using var verify = NewRecipesDb(_household);
        var reloaded = await verify.CookEvents.Include(c => c.ConsumeLines).SingleAsync();
        var pending = Assert.Single(reloaded.ConsumeLines);
        Assert.Equal(CookConsumeLineStatus.Applied, pending.Status);
        Assert.Equal(0m, pending.Shortfall);
        Assert.Equal(80m, (await verify.StockEntries.SingleAsync()).Quantity);
        Assert.Equal(2, await verify.StockMovements.CountAsync());
        var movement = await verify.StockMovements.SingleAsync(m => m.SourceLineRef == line.Id.Value);
        Assert.Equal(-20m, movement.Delta);
        Assert.Null(movement.SourceType);
        Assert.Null(movement.RequestCovered);
    }

    [Fact(DisplayName = "ReconcilePendingCooks applies a never-run pending produce line, adding the lot exactly once")]
    public async Task ReconcilePendingCooks_Applies_A_NeverRun_Pending_Produce_Line()
    {
        var expiry = new DateOnly(2026, 9, 1);
        var recipeId = await SeedRecipeAsync(_household);

        // A cook whose produce line never ran at all (no prior inventory row) — reconciliation adds it now.
        await using (var recipesDb = NewRecipesDb(_household))
        {
            var repo = new CookEventRepository(recipesDb);
            var cookEvent = CookEvent.Record(recipeId, _household, servingsCooked: 4, _userId, Clock).Value;
            cookEvent.AddProduceLine(_productId, 250m, _unitId, expiry);
            await repo.AddAsync(cookEvent);
            await repo.SaveChangesAsync();
        }

        var result = await BuildReconciler(_household).ExecuteAsync();
        Assert.Equal(1, result.ReconciledLineCount);

        await using var verify = NewInventoryDb(_household);
        var loaded = await verify.ProductStocks
            .Include(p => p.Entries)
            .Include(p => p.Journal)
            .SingleAsync(p => p.ProductId == _productId);
        var lot = Assert.Single(loaded.Entries);
        Assert.Equal(250m, lot.Quantity);
        Assert.Equal(_firstActiveLocationId, lot.LocationId);
        Assert.Equal(expiry, lot.ExpiryDate);
        Assert.Equal(StockSourceType.Cook, Assert.Single(loaded.Journal).SourceType);

        // A second reconcile finds nothing to do — the line is Applied, not Pending — so nothing re-runs.
        var second = await BuildReconciler(_household).ExecuteAsync();
        Assert.Equal(0, second.ReconciledLineCount);
    }

    // ── Criterion 3: produced lot is RLS-scoped to the cooking household ───────────

    [Fact(DisplayName = "Produced lot is RLS-scoped to the cooking household — another household cannot read it")]
    public async Task Produced_Lot_Is_Rls_Scoped_To_Cooking_Household()
    {
        var otherHousehold = HouseholdId.New();
        var cookEventId = Guid.CreateVersion7();

        await BuildProducer(_household).ProduceAsync(
            _productId, quantity: 300m, _unitId, expiryDate: new DateOnly(2026, 8, 1),
            ProduceReason.Recipe, cookEventId, _userId, sourceLineRef: Guid.CreateVersion7());

        // The cooking household reads its own lot, and every persisted row carries its household id.
        await using (var owner = NewInventoryDb(_household))
        {
            var own = await owner.ProductStocks
                .Include(p => p.Entries)
                .Include(p => p.Journal)
                .SingleAsync(p => p.ProductId == _productId);
            Assert.Equal(_household, own.HouseholdId);
            Assert.All(own.Entries, e => Assert.Equal(_household, e.HouseholdId));
            Assert.All(own.Journal, j => Assert.Equal(_household, j.HouseholdId));
        }

        // Postgres RLS backstop over the produced lot: connect as the non-superuser app_user role (RLS
        // never applies to superusers, so this is the only path that actually exercises the policies) and
        // prove every inventory table hides the produced rows from another household. Setting
        // app.household_id to the cooking household first confirms the rows genuinely persisted and are
        // visible to their owner — so the emptiness under the other household is attributable to RLS, not
        // to the lot simply not existing.
        await using var conn = new NpgsqlConnection(db.AppUserConnectionString);
        await conn.OpenAsync();

        await SetHouseholdAsync(conn, _household.Value);
        Assert.True(await CountProducedRowsAsync(conn, "inventory.lot") >= 1);
        Assert.True(await CountProducedRowsAsync(conn, "inventory.stock_journal_entry") >= 1);

        await SetHouseholdAsync(conn, otherHousehold.Value);
        Assert.Equal(0, await CountProducedRowsAsync(conn, "inventory.lot"));
        Assert.Equal(0, await CountProducedRowsAsync(conn, "inventory.stock_journal_entry"));
    }

    private static async Task SetHouseholdAsync(NpgsqlConnection conn, Guid household)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SET app.household_id = '{household}'";
        await cmd.ExecuteNonQueryAsync();
    }

    // Counts rows for the produced product on an app_user connection, so the count reflects what RLS
    // admits for the currently-set app.household_id — not the EF query filter.
    private async Task<int> CountProducedRowsAsync(NpgsqlConnection conn, string table)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT COUNT(*) FROM {table} WHERE product_id = @productId";
        var p = cmd.CreateParameter();
        p.ParameterName = "productId";
        p.Value = _productId;
        cmd.Parameters.Add(p);
        return Convert.ToInt32(await cmd.ExecuteScalarAsync());
    }

    // ── Helpers ────────────────────────────────────────────────────────────────

    private IInventoryProducer BuildProducer(HouseholdId household)
    {
        var (catalog, stocks, locations, tenant) = BuildInventoryDependencies(household);
        var householdDefaultLocation = BuildHouseholdDefaultLocationService(household, locations, tenant);
        return new InventoryProducer(
            stocks, catalog, locations, householdDefaultLocation, Clock, tenant,
            NullLogger<AddStockCommand>.Instance, NullLogger<InventoryProducer>.Instance);
    }

    // Real service (not a fake) — the household-default rung of the fallback chain is a subject of this
    // test file (plantry-iypo), so it exercises the same read/write path production wiring uses.
    private HouseholdDefaultLocationService BuildHouseholdDefaultLocationService(
        HouseholdId household, CatalogLocationRepository locations, TestTenant tenant)
    {
        var settingsRepo = new HouseholdInventorySettingsRepository(NewInventoryDb(household));
        return new HouseholdDefaultLocationService(
            settingsRepo, locations, tenant, NullLogger<HouseholdDefaultLocationService>.Instance);
    }

    private ReconcilePendingCooks BuildReconciler(HouseholdId household)
    {
        var recipesDb = NewRecipesDb(household);
        var cookEvents = new CookEventRepository(recipesDb);

        // Real producer over the Recipes/Inventory seam — the subject of this test.
        var producer = BuildProducer(household);

        // Use the real consumer and producer across the same seams as the recovery command.
        var (catalog, stocks, _, tenant) = BuildInventoryDependencies(household);
        var rules = new LowStockRuleRepository(NewInventoryDb(household));
        var catDb = NewCatalogDb(household);
        var conversions = new CatalogConversionProvider(
            new Plantry.Pantry.Infrastructure.ProductRepository(catDb),
            new Plantry.Pantry.Infrastructure.UnitRepository(catDb));
        var consumer = new InventoryConsumer(
            stocks, rules, catalog, conversions, Clock, tenant, NullLogger<ConsumeStockCommand>.Instance);

        var lineDriver = new CookLineDriver(consumer, producer, NullLogger<CookLineDriver>.Instance);
        return new ReconcilePendingCooks(
            cookEvents, lineDriver, tenant, NullLogger<ReconcilePendingCooks>.Instance);
    }

    private (ICatalogReadFacade Catalog, ProductStockRepository Stocks, CatalogLocationRepository Locations, TestTenant Tenant)
        BuildInventoryDependencies(HouseholdId household)
    {
        var invDb = NewInventoryDb(household);
        var catDb = NewCatalogDb(household);
        var productRepo = new Plantry.Pantry.Infrastructure.ProductRepository(catDb);
        var unitRepo = new Plantry.Pantry.Infrastructure.UnitRepository(catDb);
        var categoryRepo = new CatalogCategoryRepository(catDb);
        var locationRepo = new CatalogLocationRepository(catDb);
        var catalog = new CatalogReadFacade(productRepo, new UnitCodesAccessor(unitRepo), categoryRepo, locationRepo, new FakeHouseholdExpiryDefaultsReader());
        var stocks = new ProductStockRepository(invDb);
        var tenant = new TestTenant(household.Value);
        return (catalog, stocks, locationRepo, tenant);
    }

    private async Task<RecipeId> SeedRecipeAsync(HouseholdId household)
    {
        await using var ctx = NewRecipesDb(household);
        var repo = new RecipeRepository(ctx);
        var recipe = Recipe.Create(household, "Yield-declaring Recipe", 4, Clock).Value;
        recipe.ReplaceIngredients(
            [new IngredientLine(Guid.CreateVersion7(), 1m, Guid.CreateVersion7(), null, 0)], Clock);
        await repo.AddAsync(recipe);
        await repo.SaveChangesAsync();
        return recipe.Id;
    }

    private PlantryDbContext NewInventoryDb(HouseholdId household)
    {
        var ctx = new PlantryDbContext(
            new DbContextOptionsBuilder<PlantryDbContext>().UseNpgsql(db.ConnectionString).Options);
        ctx.SetHouseholdId(household.Value);
        return ctx;
    }

    private PlantryDbContext NewCatalogDb(HouseholdId household)
    {
        var ctx = new PlantryDbContext(
            new DbContextOptionsBuilder<PlantryDbContext>().UseNpgsql(db.ConnectionString).Options);
        ctx.SetHouseholdId(household.Value);
        return ctx;
    }

    private PlantryDbContext NewRecipesDb(HouseholdId household)
    {
        var ctx = new PlantryDbContext(
            new DbContextOptionsBuilder<PlantryDbContext>().UseNpgsql(db.ConnectionString).Options);
        ctx.SetHouseholdId(household.Value);
        return ctx;
    }

    private sealed class TestTenant(Guid household) : ITenantContext
    {
        public Guid? HouseholdId { get; } = household;
    }
}
