using Plantry.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Plantry.Planning.Application;
using Plantry.Planning.Domain;
using Plantry.Planning.Infrastructure;
using Plantry.SharedKernel;
using Plantry.SharedKernel.Domain;
using Plantry.SharedKernel.Tenancy;
using Plantry.Tests.Integration.Infrastructure;
using Plantry.Tests.Integration.Shopping;
using Plantry.Web.MealPlanning;
using Plantry.Web.Shopping;
using Xunit;

namespace Plantry.Tests.Integration.MealPlanning;

/// <summary>
/// L3 integration tests for <see cref="ShopForWeekService"/> — the "Shop for this week" J6 flow
/// end-to-end, writing to Shopping's <see cref="AddItemCommand"/> directly (intra-context since the
/// Planning merge, ADR-024) and Shopping persistence.
///
/// Covers:
/// - L3-a: missing recipe ingredient is written to the shopping list with source=meal_plan.
/// - L3-b: running ShopForWeek twice is idempotent — the Shopping reconcile rule
///         (plantry-wxho) yields toAdd = max(0, shortfall − alreadyOnList) = 0 for an
///         unchanged shortfall, so no quantity inflation (AddItemCommand, intentionalDuplicate=false,
///         keyed on ProductId &amp;&amp; !IsChecked).
/// - L3-c: fully-stocked week adds nothing (0 items returned, list unchanged).
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class ShopForWeekIntegrationTests(PostgresFixture db) : IAsyncLifetime
{
    private HouseholdId _household;
    private MealSlotId _slotId = MealSlotId.New();
    private static readonly IClock Clock = SystemClock.Instance;
    private static readonly DateOnly Monday = new(2026, 6, 8); // a known Monday (June 8, 2026 is Monday)

    // Soft-ref IDs — these are never inserted into Catalog; Shopping stores them as raw Guids.
    private readonly Guid _productId = Guid.CreateVersion7();
    private readonly Guid _unitId = Guid.CreateVersion7();
    private readonly Guid _recipeId = Guid.CreateVersion7();

    public async Task InitializeAsync()
    {
        await db.ResetAsync();
        _household = HouseholdId.New();
        _slotId = MealSlotId.New();

        // Seed the household's shopping list (ShoppingList aggregate must exist).
        await using var shopCtx = NewShoppingDb();
        var seeder = new ShoppingReferenceDataSeeder(shopCtx, Clock);
        await seeder.SeedAsync(_household);

        // Seed the MealSlotConfig so the FK constraint on planned_meal is satisfied.
        await SeedSlotConfigAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    // ── L3-a: missing recipe ingredient is written to the shopping list ──────

    [Fact(DisplayName = "L3-a — ShopForWeek writes missing recipe ingredient to shopping list (source=meal_plan)")]
    public async Task ShopForWeek_WritesMissingIngredientToShoppingList()
    {
        // Seed a plan with a recipe dish (recipe is identified by soft-ref GUID — no DB row needed in Recipes).
        await SeedMealPlanAsync(MakeSingleRecipePlan(servings: 2));

        var (mealPlanRepo, shopRepo, tenant) = BuildAdapters();
        var recipeReader = new FakeMissingReader(_recipeId,
            [new RecipeMissingIngredient(_productId, 1.5m, _unitId)]);
        var stockReader = new NullMealPlanStockReader();

        var svc = MakeService(mealPlanRepo, recipeReader, stockReader, shopRepo, tenant);
        var result = await svc.ExecuteAsync(_household, Monday);

        Assert.Equal(1, result.ItemsAdded);

        // Reload shopping list from DB and assert item exists with source=meal_plan (contribution model)
        await using var shopCtx = NewShoppingDb();
        var list = await shopCtx.ShoppingLists
            .Include(l => l.Items)
            .ThenInclude(i => i.Contributions)
            .FirstAsync();
        var item = Assert.Single(list.Items);
        Assert.Equal(_productId, item.ProductId);
        Assert.Equal(1.5m, item.Quantity);
        var contrib = Assert.Single(item.Contributions);
        Assert.Equal(Plantry.Planning.Domain.ItemSource.MealPlan, contrib.Source);
    }

    // ── L3-b: running ShopForWeek twice is idempotent (no duplicate lines, no inflated qty) ────

    [Fact(DisplayName = "L3-b — ShopForWeek called twice is idempotent: one row, quantity unchanged (plantry-wxho)")]
    public async Task ShopForWeek_CalledTwice_IsIdempotent()
    {
        // Seed a plan with a recipe dish missing 1.5 units of the product.
        await SeedMealPlanAsync(MakeSingleRecipePlan(servings: 2));

        var (mealPlanRepo, shopRepo, tenant) = BuildAdapters();
        var recipeReader = new FakeMissingReader(_recipeId,
            [new RecipeMissingIngredient(_productId, 1.5m, _unitId)]);
        var stockReader = new NullMealPlanStockReader();

        var svc = MakeService(mealPlanRepo, recipeReader, stockReader, shopRepo, tenant);

        // First shop — 1.5 units written to the list
        var r1 = await svc.ExecuteAsync(_household, Monday);
        Assert.Equal(1, r1.ItemsAdded);

        // Verify first add wrote 1.5
        await using (var shopCtx = NewShoppingDb())
        {
            var list = await shopCtx.ShoppingLists.Include(l => l.Items).ThenInclude(i => i.Contributions).FirstAsync();
            var item = Assert.Single(list.Items);
            Assert.Equal(1.5m, item.Quantity);
        }

        // Second shop — same product, same shortfall (still missing): reconcile → no-op
        var (mealPlanRepo2, shopRepo2, tenant2) = BuildAdapters();
        var svc2 = MakeService(mealPlanRepo2, recipeReader, stockReader, shopRepo2, tenant2);
        var r2 = await svc2.ExecuteAsync(_household, Monday);
        Assert.Equal(1, r2.ItemsAdded);

        // Reload — must be exactly ONE row, with quantity = 1.5 (idempotent, not doubled to 3.0)
        await using var shopCtx2 = NewShoppingDb();
        var list2 = await shopCtx2.ShoppingLists.Include(l => l.Items).ThenInclude(i => i.Contributions).FirstAsync();
        var item2 = Assert.Single(list2.Items);  // NOT two rows
        Assert.Equal(1.5m, item2.Quantity);       // idempotent — not inflated to 3.0
    }

    // ── L3-c: fully-stocked week — nothing added ─────────────────────────────

    [Fact(DisplayName = "L3-c — ShopForWeek returns 0 items when recipe has no missing ingredients")]
    public async Task ShopForWeek_FullyStocked_AddsNothing()
    {
        await SeedMealPlanAsync(MakeSingleRecipePlan(servings: 2));

        var (mealPlanRepo, shopRepo, tenant) = BuildAdapters();
        // Empty missing list — all ingredients in stock
        var recipeReader = new FakeMissingReader(_recipeId, []);
        var stockReader = new NullMealPlanStockReader();

        var svc = MakeService(mealPlanRepo, recipeReader, stockReader, shopRepo, tenant);
        var result = await svc.ExecuteAsync(_household, Monday);

        Assert.Equal(0, result.ItemsAdded);

        await using var shopCtx = NewShoppingDb();
        var list = await shopCtx.ShoppingLists.Include(l => l.Items).FirstAsync();
        Assert.Empty(list.Items);
    }

    // ── L3-d: never-stocked product dish written to shopping list ────────────

    [Fact(DisplayName = "L3-d — ShopForWeek writes never-stocked product dish (zero-qty snapshot from adapter)")]
    public async Task ShopForWeek_WritesProductDish_WhenNeverStocked_ZeroQtySnapshot()
    {
        // A product dish plan (not a recipe — the product itself is the dish).
        var productPlan = MealPlan.Start(_household, Monday, Clock);
        productPlan.AssignMeal(Monday, _slotId,
            [DishSpec.ForProduct(_productId, 2m, _unitId)],
            null, "manual", Guid.Empty, Clock);
        await SeedMealPlanAsync(productPlan);

        var (mealPlanRepo, shopRepo, tenant) = BuildAdapters();
        var recipeReader = new FakeMissingReader(_recipeId, []); // no recipe dishes
        // ZeroStockReader simulates the fixed MealPlanStockReaderAdapter behaviour:
        // returns 0 available + the real DefaultUnitId (was null before fix, causing Guid.Empty drop).
        var stockReader = new ZeroStockReader(_productId, _unitId);

        var svc = MakeService(mealPlanRepo, recipeReader, stockReader, shopRepo, tenant);
        var result = await svc.ExecuteAsync(_household, Monday);

        Assert.Equal(1, result.ItemsAdded);

        await using var shopCtx = NewShoppingDb();
        var list = await shopCtx.ShoppingLists
            .Include(l => l.Items)
            .ThenInclude(i => i.Contributions)
            .FirstAsync();
        var item = Assert.Single(list.Items);
        Assert.Equal(_productId, item.ProductId);
        Assert.Equal(2m, item.Quantity); // all 2 servings needed (0 available)
        // Source is now on the contribution (plantry-9scq).
        var contrib = Assert.Single(item.Contributions);
        Assert.Equal(Plantry.Planning.Domain.ItemSource.MealPlan, contrib.Source);
    }

    // ── L3-e: same product across two slots → ONE line, two per-slot contributions that SUM,
    //          and the contribution SourceRefs resolve through GetMealPlanSlotsAsync (plantry-jie7) ──

    [Fact(DisplayName = "L3-e — ShopForWeek: same product on two slots → one line, two summing per-slot contributions; slot refs resolve to labels")]
    public async Task ShopForWeek_SameProductAcrossTwoSlots_SumsToOneLine_AndSlotRefsResolve()
    {
        // Same recipe planned on Monday and Thursday (two distinct planned_meal slots), each missing
        // 1.5 units of the product. Contribution model: one product line, two contributions that sum.
        var thursday = Monday.AddDays(3);
        var plan = MealPlan.Start(_household, Monday, Clock);
        plan.AssignMeal(Monday, _slotId,
            [new DishSpec(DishKind.Recipe, _recipeId, 2)], null, "manual", Guid.Empty, Clock);
        plan.AssignMeal(thursday, _slotId,
            [new DishSpec(DishKind.Recipe, _recipeId, 2)], null, "manual", Guid.Empty, Clock);
        await SeedMealPlanAsync(plan);

        // Expected slot ids (the two planned_meal ids), reloaded from persistence.
        Guid mondayMealId, thursdayMealId;
        await using (var mpCtx = NewMealPlanningDb())
        {
            var reloaded = await new MealPlanRepository(mpCtx).FindByWeekAsync(_household, Monday);
            mondayMealId = reloaded!.PlannedMeals.Single(m => m.Date == Monday).Id.Value;
            thursdayMealId = reloaded.PlannedMeals.Single(m => m.Date == thursday).Id.Value;
        }

        var (mealPlanRepo, shopRepo, tenant) = BuildAdapters();
        var recipeReader = new FakeMissingReader(_recipeId,
            [new RecipeMissingIngredient(_productId, 1.5m, _unitId)]);
        var stockReader = new NullMealPlanStockReader();

        var svc = MakeService(mealPlanRepo, recipeReader, stockReader, shopRepo, tenant);
        var result = await svc.ExecuteAsync(_household, Monday);

        // User-facing count is distinct product LINES, not contributions.
        Assert.Equal(1, result.ItemsAdded);

        // ONE product line whose Quantity is the SUM of the two per-slot contributions (no fan-out).
        await using var shopCtx = NewShoppingDb();
        var list = await shopCtx.ShoppingLists
            .Include(l => l.Items)
            .ThenInclude(i => i.Contributions)
            .FirstAsync();
        var item = Assert.Single(list.Items);
        Assert.Equal(_productId, item.ProductId);
        Assert.Equal(3.0m, item.Quantity); // 1.5 (Mon) + 1.5 (Thu)

        // Two distinct MealPlan contributions, keyed by the two planned_meal slot ids (NOT plan.Id, NOT recipeId).
        Assert.Equal(2, item.Contributions.Count);
        Assert.All(item.Contributions, c => Assert.Equal(Plantry.Planning.Domain.ItemSource.MealPlan, c.Source));
        var contribRefs = item.Contributions.Select(c => c.SourceRef).ToHashSet();
        Assert.Equal(new HashSet<Guid?> { mondayMealId, thursdayMealId }, contribRefs);
        Assert.DoesNotContain((Guid?)plan.Id.Value, contribRefs);
        Assert.DoesNotContain((Guid?)_recipeId, contribRefs);

        // The contribution SourceRefs resolve through IMealPlanRepository.FindSlotLabelsAsync
        // (plantry-jwyb; intra-context since the Planning merge, ADR-024) to the per-slot labels.
        await using var readerCtx = NewMealPlanningDb();
        var slotReader = new MealPlanRepository(readerCtx);
        var resolved = await slotReader.FindSlotLabelsAsync(
            [mondayMealId, thursdayMealId]);
        Assert.Equal(2, resolved.Count);
        Assert.Equal(DayOfWeek.Monday, resolved[mondayMealId].Day);
        Assert.Equal(DayOfWeek.Thursday, resolved[thursdayMealId].Day);
        Assert.Equal("Dinner", resolved[mondayMealId].MealType);
        Assert.Equal("Dinner", resolved[thursdayMealId].MealType);
    }

    // ── L3-f: cooked recipe dish is excluded (plantry-366k) ──────────────────

    [Fact(DisplayName = "L3-f — ShopForWeek excludes a recipe dish that has already been cooked")]
    public async Task ShopForWeek_ExcludesCookedRecipeDish()
    {
        var plan = MakeSingleRecipePlan(servings: 2);
        await SeedMealPlanAsync(plan);

        var dishId = plan.PlannedMeals.Single().PlannedDishes.Single().Id.Value;
        var cookStatusReader = new FakeCookStatusReader(
            new Dictionary<Guid, DishCookStatus> { [dishId] = new(Clock.UtcNow) });

        var (mealPlanRepo, shopRepo, tenant) = BuildAdapters();
        var recipeReader = new FakeMissingReader(_recipeId,
            [new RecipeMissingIngredient(_productId, 1.5m, _unitId)]);
        var stockReader = new NullMealPlanStockReader();

        var svc = MakeService(mealPlanRepo, recipeReader, stockReader, shopRepo, tenant, cookStatusReader);
        var result = await svc.ExecuteAsync(_household, Monday);

        Assert.Equal(0, result.ItemsAdded);

        await using var shopCtx = NewShoppingDb();
        var list = await shopCtx.ShoppingLists.Include(l => l.Items).FirstAsync();
        Assert.Empty(list.Items);
    }

    // ── L3-g: consumed product dish is excluded (plantry-366k) ───────────────

    [Fact(DisplayName = "L3-g — ShopForWeek excludes a product dish that has already been eaten/consumed")]
    public async Task ShopForWeek_ExcludesConsumedProductDish()
    {
        var productPlan = MealPlan.Start(_household, Monday, Clock);
        productPlan.AssignMeal(Monday, _slotId,
            [DishSpec.ForProduct(_productId, 2m, _unitId)],
            null, "manual", Guid.Empty, Clock);
        await SeedMealPlanAsync(productPlan);

        var dishId = productPlan.PlannedMeals.Single().PlannedDishes.Single().Id.Value;
        var cookStatusReader = new FakeCookStatusReader(
            new Dictionary<Guid, DishCookStatus> { [dishId] = new(Clock.UtcNow) });

        var (mealPlanRepo, shopRepo, tenant) = BuildAdapters();
        var recipeReader = new FakeMissingReader(_recipeId, []);
        var stockReader = new ZeroStockReader(_productId, _unitId);

        var svc = MakeService(mealPlanRepo, recipeReader, stockReader, shopRepo, tenant, cookStatusReader);
        var result = await svc.ExecuteAsync(_household, Monday);

        Assert.Equal(0, result.ItemsAdded);

        await using var shopCtx = NewShoppingDb();
        var list = await shopCtx.ShoppingLists.Include(l => l.Items).FirstAsync();
        Assert.Empty(list.Items);
    }

    // ── helpers ───────────────────────────────────────────────────────────────

    private (MealPlanRepository mealPlanRepo, ShoppingListRepository shopRepo, SimpleTenantContext tenant) BuildAdapters()
    {
        var mealPlanCtx = NewMealPlanningDb();
        var mealPlanRepo = new MealPlanRepository(mealPlanCtx);

        var shopCtx = NewShoppingDb();
        var shopRepo = new ShoppingListRepository(shopCtx);
        var tenant = new SimpleTenantContext(_household.Value);

        return (mealPlanRepo, shopRepo, tenant);
    }

    /// <summary>
    /// Builds a <see cref="ShopForWeekService"/> over the given adapters — calls Shopping's
    /// AddItemCommand directly (formerly through the ACL adapter <c>MealPlanShoppingWriterAdapter</c>,
    /// collapsed to an intra-context call by the Planning merge, ADR-024, plantry-g3da.5).
    /// </summary>
    private static ShopForWeekService MakeService(
        MealPlanRepository mealPlanRepo,
        IRecipeReadModel recipeReader,
        IMealPlanStockReader stockReader,
        ShoppingListRepository shopRepo,
        SimpleTenantContext tenant,
        IMealPlanCookStatusReader? cookStatusReader = null) =>
        new(mealPlanRepo, recipeReader, stockReader, shopRepo, NullShoppingCatalogReader.Instance,
            Clock, tenant, NullLogger<ShopForWeekService>.Instance,
            cookStatusReader ?? new FakeCookStatusReader(new Dictionary<Guid, DishCookStatus>()));

    private MealPlan MakeSingleRecipePlan(int servings)
    {
        var plan = MealPlan.Start(_household, Monday, Clock);
        plan.AssignMeal(Monday, _slotId,
            [new DishSpec(DishKind.Recipe, _recipeId, servings)],
            null, "manual", Guid.Empty, Clock);
        return plan;
    }

    private async Task SeedMealPlanAsync(MealPlan plan)
    {
        await using var ctx = NewMealPlanningDb();
        var repo = new MealPlanRepository(ctx);
        var existing = await repo.FindByWeekAsync(_household, Monday);
        if (existing is not null) return; // already seeded

        // MealPlanRepository.FindOrCreateAsync creates-and-saves; use it to avoid direct ctx add.
        // But we need a plan with a specific meal — use a bypass: add via EF directly.
        ctx.MealPlans.Add(plan);
        await ctx.SaveChangesAsync();
    }

    private async Task SeedSlotConfigAsync()
    {
        await using var ctx = new PlantryDbContext(MealPlanningOptions());
        var configId = Guid.NewGuid();
        // Insert via raw SQL to bypass query filter (EF filter requires household to be set,
        // but seed operations use the superuser connection which bypasses RLS).
        // Use parameterized form ({0}, {1}, ...) matching MealPlanPersistenceTests.SeedSlotConfigAsync.
        // meal_slot_config has created_at/updated_at; meal_slot does NOT (matches DB schema).
        // The '{{}}' in the raw string literal escapes to '{}' for the Postgres JSON empty array.
        await ctx.Database.ExecuteSqlRawAsync(@"
            INSERT INTO meal_planning.meal_slot_config (meal_slot_config_id, household_id, created_at, updated_at)
            VALUES ({0}, {1}, NOW(), NOW());
            INSERT INTO meal_planning.meal_slot (meal_slot_id, household_id, meal_slot_config_id, label, ordinal, default_attendees)
            VALUES ({2}, {1}, {0}, 'Dinner', 1, '{{}}');",
            configId, _household.Value, _slotId.Value);
    }

    private DbContextOptions<PlantryDbContext> MealPlanningOptions() =>
        new DbContextOptionsBuilder<PlantryDbContext>().UseNpgsql(db.ConnectionString).Options;

    private PlantryDbContext NewMealPlanningDb()
    {
        var ctx = new PlantryDbContext(MealPlanningOptions());
        ctx.SetHouseholdId(_household.Value);
        return ctx;
    }

    private DbContextOptions<PlantryDbContext> ShoppingOptions() =>
        new DbContextOptionsBuilder<PlantryDbContext>().UseNpgsql(db.ConnectionString).Options;

    private PlantryDbContext NewShoppingDb()
    {
        var ctx = new PlantryDbContext(ShoppingOptions());
        ctx.SetHouseholdId(_household.Value);
        return ctx;
    }

    private sealed class SimpleTenantContext(Guid householdId) : ITenantContext
    {
        public Guid? HouseholdId { get; } = householdId;
    }
}

// ── test doubles ──────────────────────────────────────────────────────────────

internal sealed class FakeMissingReader(
    Guid recipeId,
    IReadOnlyList<RecipeMissingIngredient> missing) : IRecipeReadModel
{
    public Task<RecipeReadModel?> GetByIdAsync(Guid id, CancellationToken ct = default)
        => Task.FromResult<RecipeReadModel?>(null);

    public Task<IReadOnlyList<RecipeReadModel>> SearchAsync(string q, int max, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<RecipeReadModel>>([]);

    public Task<RecipeDishEnrichment?> GetEnrichmentAsync(Guid id, int servings, DateOnly today, CancellationToken ct = default)
        => Task.FromResult<RecipeDishEnrichment?>(null);

    public Task<IReadOnlyList<RecipeMissingIngredient>> GetMissingIngredientsAsync(Guid id, int servings, CancellationToken ct = default)
        => Task.FromResult(id == recipeId ? missing : (IReadOnlyList<RecipeMissingIngredient>)[]);

    public Task<bool> AnyRecipeWithTagAsync(Guid tagId, CancellationToken ct = default)
        => Task.FromResult(true);
}

internal sealed class NullMealPlanStockReader : IMealPlanStockReader
{
    public Task<MealPlanProductStock?> FindStockAsync(Guid productId, CancellationToken ct = default)
        => Task.FromResult<MealPlanProductStock?>(null);
}

/// <summary>
/// Simulates the fixed <c>MealPlanStockReaderAdapter</c> behaviour for a never-stocked product:
/// returns a zero-quantity snapshot with the product's catalog DefaultUnitId (not null, not Guid.Empty).
/// Before the fix, the adapter returned null → Guid.Empty → ShopForWeekService silently dropped the dish.
/// </summary>
internal sealed class ZeroStockReader(Guid knownProductId, Guid defaultUnitId) : IMealPlanStockReader
{
    public Task<MealPlanProductStock?> FindStockAsync(Guid productId, CancellationToken ct = default)
    {
        if (productId == knownProductId)
            return Task.FromResult<MealPlanProductStock?>(
                new MealPlanProductStock(productId, 0m, defaultUnitId, null));
        return Task.FromResult<MealPlanProductStock?>(null);
    }
}

/// <summary>
/// Fixed <see cref="IMealPlanCookStatusReader"/> — returns exactly the pre-seeded statuses,
/// filtered to what was asked for (plantry-366k). Mirrors the ACL port contract without exercising
/// the real Recipes/Pantry-backed adapter, which is out of scope for this Planning-context L3 suite.
/// </summary>
internal sealed class FakeCookStatusReader(IReadOnlyDictionary<Guid, DishCookStatus> statuses) : IMealPlanCookStatusReader
{
    public Task<IReadOnlyDictionary<Guid, DishCookStatus>> GetStatusesAsync(
        IReadOnlyCollection<Guid> plannedDishIds, CancellationToken ct = default)
    {
        IReadOnlyDictionary<Guid, DishCookStatus> result = plannedDishIds
            .Where(statuses.ContainsKey)
            .ToDictionary(id => id, id => statuses[id]);
        return Task.FromResult(result);
    }
}
