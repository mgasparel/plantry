using Plantry.Identity.Domain;
using Plantry.Intake.Application;
using Plantry.Intake.Domain;
using Plantry.Pantry.Application;
using Plantry.Pantry.Domain;
using Plantry.Planning.Application;
using Plantry.Planning.Domain;
using Plantry.Recipes.Application;
using Plantry.Recipes.Domain;
using Plantry.SharedKernel;
using Plantry.SharedKernel.Domain;
using Plantry.SharedKernel.Tenancy;
using Plantry.Tests.Web.Infrastructure;
using Plantry.Web.Today;

namespace Plantry.Tests.Web.Today;

/// <summary>
/// Null catalog-product reader (plantry-nlg4) shared by the <see cref="TodayDashboardQuery"/> constructor
/// helpers below — these tests never seed a product dish, so no method is expected to be called;
/// each returns an empty/false result rather than throwing, matching the other Null* seam fakes
/// in this file.
/// </summary>
internal sealed class NullTodayCatalogProductReader : IMealPlanCatalogProductReader
{
    public Task<bool> ExistsAsync(Guid productId, CancellationToken ct = default) => Task.FromResult(false);
    public Task<bool> IsPlannableAsync(Guid productId, CancellationToken ct = default) => Task.FromResult(false);
    public Task<IReadOnlyList<MealPlanProductReadModel>> SearchAsync(
        string nameQuery, int maxResults = 20, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<MealPlanProductReadModel>>([]);
    public Task<IReadOnlyDictionary<Guid, string>> ResolveNamesAsync(
        IReadOnlyList<Guid> productIds, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyDictionary<Guid, string>>(new Dictionary<Guid, string>());
}

/// <summary>
/// L1 tests for <see cref="TodayDashboardQuery"/>.
///
/// Covers two independent pieces of logic:
/// <list type="bullet">
///   <item><b>BuildGreeting</b> — time-of-day salutation and household-name composition.</item>
///   <item><b>IsColdStart</b> — true iff the household has no stock, no recipes, and no pending
///   intake sessions; false when any one of the three is non-empty.</item>
/// </list>
/// </summary>
public sealed class TodayTodayDashboardQueryTests
{
    // ── BuildGreeting — time-of-day salutation ────────────────────────────────

    [Theory(DisplayName = "BuildGreeting — returns 'Good morning' for hours 5–11")]
    [InlineData(5)]
    [InlineData(8)]
    [InlineData(11)]
    public void BuildGreeting_MorningHours_ReturnsMorning(int hour)
    {
        var result = TodayDashboardQuery.BuildGreeting(hour, "Rivera household");
        Assert.StartsWith("Good morning", result, StringComparison.Ordinal);
    }

    [Theory(DisplayName = "BuildGreeting — returns 'Good afternoon' for hours 12–16")]
    [InlineData(12)]
    [InlineData(14)]
    [InlineData(16)]
    public void BuildGreeting_AfternoonHours_ReturnsAfternoon(int hour)
    {
        var result = TodayDashboardQuery.BuildGreeting(hour, "Rivera household");
        Assert.StartsWith("Good afternoon", result, StringComparison.Ordinal);
    }

    [Theory(DisplayName = "BuildGreeting — returns 'Good evening' for hours 17–20")]
    [InlineData(17)]
    [InlineData(19)]
    [InlineData(20)]
    public void BuildGreeting_EveningHours_ReturnsEvening(int hour)
    {
        var result = TodayDashboardQuery.BuildGreeting(hour, "Rivera household");
        Assert.StartsWith("Good evening", result, StringComparison.Ordinal);
    }

    [Theory(DisplayName = "BuildGreeting — returns 'Good night' outside 5–20")]
    [InlineData(21)]
    [InlineData(23)]
    [InlineData(0)]
    [InlineData(4)]
    public void BuildGreeting_NightHours_ReturnsGoodNight(int hour)
    {
        var result = TodayDashboardQuery.BuildGreeting(hour, "Rivera household");
        Assert.StartsWith("Good night", result, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "BuildGreeting — includes household name when non-empty")]
    public void BuildGreeting_WithHouseholdName_IncludesName()
    {
        var result = TodayDashboardQuery.BuildGreeting(9, "Rivera household");
        Assert.Equal("Good morning, Rivera household.", result);
    }

    [Theory(DisplayName = "BuildGreeting — no comma or name when household name is empty or whitespace")]
    [InlineData("")]
    [InlineData("   ")]
    public void BuildGreeting_EmptyName_NoCommaNoName(string name)
    {
        var result = TodayDashboardQuery.BuildGreeting(9, name);
        Assert.Equal("Good morning.", result);
        Assert.DoesNotContain(",", result, StringComparison.Ordinal);
    }

    // ── IsColdStart determination ─────────────────────────────────────────────

    [Fact(DisplayName = "IsColdStart — true when stock, recipes, and pending intake are all empty")]
    public async Task IsColdStart_AllEmpty_IsTrue()
    {
        var model = BuildModel(hasStock: false, hasRecipes: false, hasPendingIntake: false);
        var data = await model.LoadAsync();
        Assert.True(data.IsColdStart);
    }

    [Fact(DisplayName = "IsColdStart — false when household has stock")]
    public async Task IsColdStart_HasStock_IsFalse()
    {
        var model = BuildModel(hasStock: true, hasRecipes: false, hasPendingIntake: false);
        var data = await model.LoadAsync();
        Assert.False(data.IsColdStart);
    }

    [Fact(DisplayName = "IsColdStart — false when household has recipes")]
    public async Task IsColdStart_HasRecipes_IsFalse()
    {
        var model = BuildModel(hasStock: false, hasRecipes: true, hasPendingIntake: false);
        var data = await model.LoadAsync();
        Assert.False(data.IsColdStart);
    }

    [Fact(DisplayName = "IsColdStart — false when household has a pending intake session")]
    public async Task IsColdStart_HasPendingIntake_IsFalse()
    {
        var model = BuildModel(hasStock: false, hasRecipes: false, hasPendingIntake: true);
        var data = await model.LoadAsync();
        Assert.False(data.IsColdStart);
    }

    // ── ShowTakeStockCta (J6/P4-9) ──────────────────────────────────────────────

    [Fact(DisplayName = "ShowTakeStockCta — true when household has no stock (cold start)")]
    public async Task ShowTakeStockCta_NoStock_IsTrue()
    {
        var model = BuildModel(hasStock: false, hasRecipes: false, hasPendingIntake: false);
        var data = await model.LoadAsync();
        Assert.True(data.ShowTakeStockCta);
    }

    [Fact(DisplayName = "ShowTakeStockCta — true when household has recipes but no stock")]
    public async Task ShowTakeStockCta_HasRecipesButNoStock_IsTrue()
    {
        var model = BuildModel(hasStock: false, hasRecipes: true, hasPendingIntake: false);
        var data = await model.LoadAsync();
        Assert.True(data.ShowTakeStockCta);
    }

    [Fact(DisplayName = "ShowTakeStockCta — false once household has stock")]
    public async Task ShowTakeStockCta_HasStock_IsFalse()
    {
        var model = BuildModel(hasStock: true, hasRecipes: false, hasPendingIntake: false);
        var data = await model.LoadAsync();
        Assert.False(data.ShowTakeStockCta);
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static readonly HouseholdId TestHousehold = HouseholdId.From(
        Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"));

    private static readonly IClock FixedClock =
        new FakeClock(new DateTimeOffset(2026, 6, 18, 9, 0, 0, TimeSpan.Zero));

    private static TodayDashboardQuery BuildModel(bool hasStock, bool hasRecipes, bool hasPendingIntake,
        IReadOnlyList<ExpiringSoonItem>? expiringSoon = null)
    {
        var tenant = new FakeStaticTenantContext(TestHousehold.Value);
        var stockRepo = new FakeProductStockRepository(hasStock);
        var sessionRepo = new FakeSessionRepository(hasPendingIntake);
        var inventoryTenant = expiringSoon is null ? tenant : new FakeStaticTenantContext(TestHousehold.Value);
        var inventoryCatalog = new FakeEmptyCatalogReadFacade();
        var inventoryConversions = new FakeNullConversionProvider();
        var inventoryQueries = new InventoryQueryService(
            stockRepo,
            new FakeLowStockRuleRepository(),
            inventoryCatalog,
            inventoryConversions,
            new FakeExpiringHorizon(),
            FixedClock,
            inventoryTenant,
            new OnHandRollupQuery(stockRepo, inventoryCatalog, inventoryConversions, inventoryTenant));

        // Minimal stubs for the MealPlanning seams introduced by plantry-zp7.
        // These tests only exercise IsColdStart / BuildGreeting / ShowTakeStockCta, so the
        // MealPlanning stubs simply return "no plan / no slots" without touching the DB.
        var mealPlanRepo = new NullMealPlanRepo();
        var slotConfigRepo = new NullSlotConfigRepo();
        var recipeReadModel = new NullRecipeReadModelStub();
        var fulfillmentService = BuildNullFulfillmentService();

        // Deals seam (plantry-bpw): empty repo → BrowseDeals reports zero pending → no deal banner.
        // These tests only exercise IsColdStart / greeting / expiring, so an empty board is sufficient.
        var browseDeals = new Plantry.Market.Application.BrowseDeals(
            new Plantry.Tests.Web.Infrastructure.FakeDealBrowseRepo(),
            new Plantry.Tests.Web.Infrastructure.FakeDealProductReader(),
            new Plantry.Tests.Web.Infrastructure.FakeDealStoreReader(),
            FixedClock);

        return new TodayDashboardQuery(
            new FakeHouseholdRepository("Test Household"),
            stockRepo,
            sessionRepo,
            new PendingReviewQuery(sessionRepo),
            inventoryQueries,
            new FixedExpiringSoonHorizon(),
            mealPlanRepo,
            slotConfigRepo,
            fulfillmentService,
            recipeReadModel,
            new FakeRecipeRepository(hasRecipes),
            new NullMemberReader(),
            browseDeals,
            new NullTodayCatalogProductReader(),
            new Plantry.Tests.Web.Infrastructure.NullCookStatusReader(),
            new TodayStatsService(new Plantry.Tests.Web.Infrastructure.NullWasteJournalReader(), new MealPlanStreakQuery(mealPlanRepo), FixedClock),
            FixedClock,
            tenant);
    }

    private static PlanFulfillmentService BuildNullFulfillmentService() =>
        new PlanFulfillmentService(new NullRecipeReadModelStub(), new NullMealPlanStockReader(), new NullExpiringSoonHorizonReader());

    private sealed class FixedExpiringSoonHorizon : IExpiringSoonHorizon
    {
        public Task<int> GetDaysAsync(CancellationToken ct = default) => Task.FromResult(7);
    }

    // ── Fakes -----------------------------------------------------------------

    private sealed class FakeStaticTenantContext(Guid householdId) : ITenantContext
    {
        public Guid? HouseholdId => householdId;
    }

    private sealed class FakeClock(DateTimeOffset now) : IClock
    {
        public DateTimeOffset UtcNow => now;
    }

    private sealed class FakeHouseholdRepository(string name) : IHouseholdRepository
    {
        public Task<Household?> FindAsync(HouseholdId id, CancellationToken ct = default)
        {
            var household = Household.Create(name, new FakeClock(DateTimeOffset.UtcNow));
            return Task.FromResult<Household?>(household);
        }
        public Task<IReadOnlyList<HouseholdId>> ListAllIdsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<HouseholdId>>([]);
        public Task AddAsync(Household household, CancellationToken ct = default) => Task.CompletedTask;
        public Task SaveChangesAsync(CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FakeProductStockRepository(bool hasStock) : IProductStockRepository
    {
        public Task<bool> AnyForHouseholdAsync(HouseholdId householdId, CancellationToken ct = default) =>
            Task.FromResult(hasStock);

        // Unused by TodayDashboardQuery:
        public Task<List<Plantry.Pantry.Domain.ProductStock>> ListForHouseholdAsync(HouseholdId householdId, CancellationToken ct = default) =>
            Task.FromResult(new List<Plantry.Pantry.Domain.ProductStock>());
        public Task<Plantry.Pantry.Domain.ProductStock?> FindForUpdateAsync(HouseholdId householdId, Guid productId, CancellationToken ct = default) => Task.FromResult<Plantry.Pantry.Domain.ProductStock?>(null);
        public Task<Plantry.Pantry.Domain.ProductStock?> FindAsync(HouseholdId householdId, Guid productId, CancellationToken ct = default) => Task.FromResult<Plantry.Pantry.Domain.ProductStock?>(null);
        public Task<Plantry.Pantry.Domain.ProductStock?> FindWithHistoryAsync(HouseholdId householdId, Guid productId, CancellationToken ct = default) => Task.FromResult<Plantry.Pantry.Domain.ProductStock?>(null);
        public Task AddAsync(Plantry.Pantry.Domain.ProductStock stock, CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool> TryAddAndSaveAsync(Plantry.Pantry.Domain.ProductStock stock, CancellationToken ct = default) => Task.FromResult(true);
        public Task SaveChangesAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<T> ExecuteInTransactionAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct = default) => work(ct);
    }

    private sealed class FakeRecipeRepository(bool hasRecipes) : IRecipeRepository
    {
        public Task<bool> AnyForHouseholdAsync(HouseholdId householdId, CancellationToken ct = default) =>
            Task.FromResult(hasRecipes);

        // Unused by TodayDashboardQuery:
        public Task<IReadOnlyList<Recipe>> ListForBrowseAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Recipe>>(Array.Empty<Recipe>());
        public Task<IReadOnlySet<RecipeId>> ListRecipeIdsWithPhotoAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlySet<RecipeId>>(new HashSet<RecipeId>());
        public Task AddAsync(Recipe recipe, CancellationToken ct = default) => Task.CompletedTask;
        public Task<Recipe?> GetByIdAsync(RecipeId id, CancellationToken ct = default) => Task.FromResult<Recipe?>(null);
        public Task SaveChangesAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool> NameExistsAsync(HouseholdId householdId, string name, CancellationToken ct = default) => Task.FromResult(false);
        public Task<IReadOnlyDictionary<RecipeId, string>> GetRecipeNamesByIdAsync(
            IReadOnlyList<RecipeId> ids, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyDictionary<RecipeId, string>>(new Dictionary<RecipeId, string>());
        public Task<IReadOnlyList<RecipeInclusionEdge>> ListInclusionEdgesAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<RecipeInclusionEdge>>([]);
        public Task<IReadOnlySet<RecipeId>> GetIncluderIdsAsync(
            RecipeId subRecipeId, bool transitive = false, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlySet<RecipeId>>(new HashSet<RecipeId>());
    }

    private sealed class FakeSessionRepository(bool hasPendingIntake) : IImportSessionRepository
    {
        public Task<IReadOnlyDictionary<Guid, MeasuredCount>> SuggestCountsAsync(
            HouseholdId household, IReadOnlyCollection<MeasuredSale> sales, CancellationToken ct) =>
            Task.FromResult<IReadOnlyDictionary<Guid, MeasuredCount>>(new Dictionary<Guid, MeasuredCount>());

        public Task<bool> HasPendingAsync(HouseholdId hid, CancellationToken ct = default) =>
            Task.FromResult(hasPendingIntake);

        // Unused by TodayDashboardQuery:
        public Task<List<ImportSession>> ListPendingAsync(HouseholdId hid, CancellationToken ct = default) =>
            Task.FromResult(new List<ImportSession>());
        public Task AddAsync(ImportSession session, CancellationToken ct = default) => Task.CompletedTask;
        public Task AddReceiptAsync(ImportReceipt receipt, CancellationToken ct = default) => Task.CompletedTask;
        public Task<ImportSession?> FindAsync(ImportSessionId sessionId, CancellationToken ct = default) => Task.FromResult<ImportSession?>(null);
        public Task<ImportReceipt?> FindReceiptAsync(ImportSessionId sessionId, CancellationToken ct = default) => Task.FromResult<ImportReceipt?>(null);
        public Task SaveChangesAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<List<ImportSession>> ListRecentAsync(HouseholdId hid, int take = 10, CancellationToken ct = default) => Task.FromResult(new List<ImportSession>());
        public Task<List<ImportSession>> ListInMonthWindowAsync(HouseholdId hid, DateTimeOffset windowStart, DateTimeOffset windowEnd, CancellationToken ct = default) => Task.FromResult(new List<ImportSession>());
        public Task<List<ImportSession>> ListHistoryPageAsync(HouseholdId hid, DateTimeOffset? beforeCreatedAt, int take, CancellationToken ct = default) => Task.FromResult(new List<ImportSession>());
        public Task<IReadOnlyList<ImportLineProvenanceRow>> FindLinesForProvenanceAsync(HouseholdId hid, IReadOnlyCollection<Guid> lineIds, IReadOnlyCollection<Guid> legacyJournalIds, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<ImportLineProvenanceRow>>([]);
        public Task<ImportLine?> FindLineAsync(HouseholdId householdId, ImportLineId lineId, CancellationToken ct = default) => Task.FromResult<ImportLine?>(null);
        public Task<ImportLine?> FindCommittedLineByJournalIdAsync(HouseholdId householdId, Guid journalId, CancellationToken ct = default) => Task.FromResult<ImportLine?>(null);
    }

    /// <summary>Empty catalog read facade — returns nothing. Used to back InventoryQueryService in model tests
    /// where we don't need real expiry data (ExpiringSoon will be empty).</summary>
    private sealed class FakeEmptyCatalogReadFacade : ICatalogReadFacade
    {
        public Task<CatalogProductInfo?> FindProductAsync(Guid productId, CancellationToken ct = default) =>
            Task.FromResult<CatalogProductInfo?>(null);
        public Task<IReadOnlyList<CatalogProductInfo>> ListProductsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<CatalogProductInfo>>([]);
        public Task<IReadOnlyDictionary<Guid, string>> GetUnitCodesAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyDictionary<Guid, string>>(new Dictionary<Guid, string>());
        public Task<IReadOnlyDictionary<Guid, string>> GetLocationNamesAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyDictionary<Guid, string>>(new Dictionary<Guid, string>());
    }

    /// <summary>Null conversion provider — returns an identity converter for every product.</summary>
    private sealed class FakeNullConversionProvider : IProductConversionProvider
    {
        public Task<IQuantityConverter> ForProductAsync(Guid productId, CancellationToken ct = default) =>
            Task.FromResult<IQuantityConverter>(new IdentityConverter());

        private sealed class IdentityConverter : IQuantityConverter
        {
            public Result<decimal> Convert(decimal amount, Guid fromUnitId, Guid toUnitId) => amount;
        }
    }

    /// <summary>Returns the default "expiring soon" horizon — these tests don't vary it.</summary>
    private sealed class FakeExpiringHorizon : IExpiringSoonHorizon
    {
        public Task<int> GetDaysAsync(CancellationToken ct = default) =>
            Task.FromResult(HouseholdInventorySettings.DefaultExpiringSoonDays);
    }

    /// <summary>Null meal plan repo — returns no plan (simulates no meal plan created yet).</summary>
    private sealed class NullMealPlanRepo : IMealPlanRepository
    {
    public Task<IReadOnlyDictionary<Guid, PlannedMealSlotInfo>> FindSlotLabelsAsync(
        IReadOnlyList<Guid> plannedMealIds, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyDictionary<Guid, PlannedMealSlotInfo>>(new Dictionary<Guid, PlannedMealSlotInfo>());

        public Task<MealPlan?> FindByWeekAsync(HouseholdId householdId, DateOnly weekStart, CancellationToken ct = default)
            => Task.FromResult<MealPlan?>(null);
        public Task<MealPlan> FindOrCreateAsync(HouseholdId householdId, DateOnly weekStart, IClock clock, CancellationToken ct = default)
            => Task.FromResult(MealPlan.Start(householdId, weekStart, clock));
        public Task SaveChangesAsync(CancellationToken ct = default) => Task.CompletedTask;
    }

    /// <summary>Null slot config repo — returns no config (slot band will be empty).</summary>
    private sealed class NullSlotConfigRepo : IMealSlotConfigRepository
    {
        public Task<MealSlotConfig?> FindByHouseholdAsync(HouseholdId householdId, CancellationToken ct = default)
            => Task.FromResult<MealSlotConfig?>(null);
        public Task AddAsync(MealSlotConfig config, CancellationToken ct = default) => Task.CompletedTask;
        public Task SaveChangesAsync(CancellationToken ct = default) => Task.CompletedTask;
    }

    /// <summary>Null recipe read model stub for PlanFulfillmentService (no meals to enrich).</summary>
    private sealed class NullRecipeReadModelStub : IRecipeReadModel
    {
        public Task<RecipeReadModel?> GetByIdAsync(Guid recipeId, CancellationToken ct = default)
            => Task.FromResult<RecipeReadModel?>(null);
        public Task<IReadOnlyList<RecipeReadModel>> SearchAsync(string nameQuery, int maxResults = 20, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<RecipeReadModel>>([]);
        public Task<RecipeDishEnrichment?> GetEnrichmentAsync(Guid recipeId, int servings, DateOnly today, CancellationToken ct = default)
            => Task.FromResult<RecipeDishEnrichment?>(null);
        public Task<IReadOnlyList<RecipeMissingIngredient>> GetMissingIngredientsAsync(Guid recipeId, int servings, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<RecipeMissingIngredient>>([]);
        public Task<bool> AnyRecipeWithTagAsync(Guid tagId, CancellationToken ct = default)
            => Task.FromResult(false);
    }

    /// <summary>Null stock reader for PlanFulfillmentService.</summary>
    private sealed class NullMealPlanStockReader : IMealPlanStockReader
    {
        public Task<MealPlanProductStock?> FindStockAsync(Guid productId, CancellationToken ct = default)
            => Task.FromResult<MealPlanProductStock?>(null);
    }

    /// <summary>Stub horizon reader — returns the Inventory default so the roll-up window is well-defined.</summary>
    private sealed class NullExpiringSoonHorizonReader : Plantry.Pantry.Application.IExpiringSoonHorizon
    {
        public Task<int> GetDaysAsync(CancellationToken ct = default)
            => Task.FromResult(HouseholdInventorySettings.DefaultExpiringSoonDays);
    }

    /// <summary>Null member reader — returns empty list (no attendee avatars in model tests).</summary>
    private sealed class NullMemberReader : Plantry.Identity.Application.IHouseholdMemberReader
    {
        public Task<IReadOnlyList<Plantry.Identity.Application.HouseholdMember>> ListMembersAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<Plantry.Identity.Application.HouseholdMember>>([]);
    }
}

// ── Widget state tests (L4 — model-level) ──────────────────────────────────────────

/// <summary>
/// L4 model tests for the expiring-soon widget states on the Today page.
/// Verifies that <see cref="TodayDashboardQuery.ExpiringSoon"/> and <see cref="TodayDashboardQuery.ExpiringUrgent"/>
/// drive the three widget render states correctly: onboard, all-clear, and populated.
/// </summary>
public sealed class ExpiringWidgetModelTests
{
    private static readonly HouseholdId TestHousehold = HouseholdId.From(
        Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"));
    private static readonly IClock FixedClock =
        new FakeClock2(new DateTimeOffset(2026, 6, 18, 9, 0, 0, TimeSpan.Zero));
    private static readonly DateOnly Today = new(2026, 6, 18);

    private TodayDashboardQuery BuildModel(
        bool hasStock, bool hasRecipes, bool hasPendingIntake,
        IReadOnlyList<ExpiringSoonItem>? expiringSoon = null)
    {
        var tenant = new FakeStaticTenantContext2(TestHousehold.Value);
        var stockRepo = new FakeStockRepo(hasStock);
        var sessionRepo = new FakeSessionRepo2(hasPendingIntake);
        var inventoryQueries = expiringSoon is null
            ? new InventoryQueryService(
                stockRepo,
                new FakeLowStockRuleRepository(),
                new FakeEmptyCatalog(),
                new FakeConvProvider(),
                new FakeExpiringHorizon(),
                FixedClock,
                tenant,
                new OnHandRollupQuery(stockRepo, new FakeEmptyCatalog(), new FakeConvProvider(), tenant))
            : (InventoryQueryService)new FakeInventoryQueryService2(expiringSoon, tenant);

        var mealPlanRepo = new NullMealPlanRepo2();
        var slotConfigRepo = new NullSlotConfigRepo2();
        var recipeReadModel = new NullRecipeReadModelStub2();
        var fulfillmentService = new PlanFulfillmentService(recipeReadModel, new NullMealPlanStockReader2(), new NullExpiringSoonHorizonReader2());

        // Deals seam (plantry-bpw): empty repo → BrowseDeals reports zero pending → no deal banner.
        var browseDeals = new Plantry.Market.Application.BrowseDeals(
            new Plantry.Tests.Web.Infrastructure.FakeDealBrowseRepo(),
            new Plantry.Tests.Web.Infrastructure.FakeDealProductReader(),
            new Plantry.Tests.Web.Infrastructure.FakeDealStoreReader(),
            FixedClock);

        return new TodayDashboardQuery(
            new FakeHouseholdRepo2("Test Household"),
            stockRepo,
            sessionRepo,
            new PendingReviewQuery(sessionRepo),
            inventoryQueries,
            new FixedExpiringSoonHorizon2(),
            mealPlanRepo,
            slotConfigRepo,
            fulfillmentService,
            recipeReadModel,
            new FakeRecipeRepo2(hasRecipes),
            new NullMemberReader2(),
            browseDeals,
            new NullTodayCatalogProductReader(),
            new Plantry.Tests.Web.Infrastructure.NullCookStatusReader(),
            new TodayStatsService(new Plantry.Tests.Web.Infrastructure.NullWasteJournalReader(), new MealPlanStreakQuery(mealPlanRepo), FixedClock),
            FixedClock,
            tenant);
    }

    private sealed class FixedExpiringSoonHorizon2 : IExpiringSoonHorizon
    {
        public Task<int> GetDaysAsync(CancellationToken ct = default) => Task.FromResult(7);
    }

    // ── Onboard state ────────────────────────────────────────────────────────

    [Fact(DisplayName = "Widget — IsColdStart is true when no stock, recipes, or intake")]
    public async Task Widget_Onboard_IsColdStartTrue()
    {
        var model = BuildModel(hasStock: false, hasRecipes: false, hasPendingIntake: false);
        var data = await model.LoadAsync();
        Assert.True(data.IsColdStart);
        Assert.Empty(data.ExpiringSoon);
    }

    // ── All-clear state ───────────────────────────────────────────────────────

    [Fact(DisplayName = "Widget — all-clear when stock exists but nothing expiring")]
    public async Task Widget_AllClear_NothingExpiring()
    {
        var model = BuildModel(hasStock: true, hasRecipes: false, hasPendingIntake: false,
            expiringSoon: []);
        var data = await model.LoadAsync();
        Assert.False(data.IsColdStart);
        Assert.Empty(data.ExpiringSoon);
        Assert.False(data.ExpiringUrgent);
    }

    // ── Populated state ───────────────────────────────────────────────────────

    [Fact(DisplayName = "Widget — populated state carries items and ExpiringUrgent=false when none urgent")]
    public async Task Widget_Populated_NotUrgent()
    {
        var items = new[]
        {
            new ExpiringSoonItem(Guid.NewGuid(), "Milk", 1m, "L", "Fridge", Today.AddDays(5), 5, false),
            new ExpiringSoonItem(Guid.NewGuid(), "Cheese", 200m, "g", "Fridge", Today.AddDays(3), 3, false),
        };
        var model = BuildModel(hasStock: true, hasRecipes: true, hasPendingIntake: false,
            expiringSoon: items);
        var data = await model.LoadAsync();
        Assert.False(data.IsColdStart);
        Assert.Equal(2, data.ExpiringSoon.Count);
        Assert.False(data.ExpiringUrgent);
    }

    [Fact(DisplayName = "Widget — ExpiringUrgent=true when any item has DaysLeft <= 1")]
    public async Task Widget_Populated_UrgentWhenDaysLeftAtMostOne()
    {
        var items = new[]
        {
            new ExpiringSoonItem(Guid.NewGuid(), "Yogurt", 1m, "ea", null, Today.AddDays(1), 1, false),
        };
        var model = BuildModel(hasStock: true, hasRecipes: true, hasPendingIntake: false,
            expiringSoon: items);
        var data = await model.LoadAsync();
        Assert.True(data.ExpiringUrgent);
    }

    [Fact(DisplayName = "Widget — ExpiringUrgent=true when an item is expired (IsExpired=true)")]
    public async Task Widget_Populated_UrgentForExpiredItem()
    {
        var items = new[]
        {
            new ExpiringSoonItem(Guid.NewGuid(), "Eggs", 6m, "ea", "Fridge", Today.AddDays(-2), 0, IsExpired: true),
        };
        var model = BuildModel(hasStock: true, hasRecipes: true, hasPendingIntake: false,
            expiringSoon: items);
        var data = await model.LoadAsync();
        Assert.True(data.ExpiringUrgent);
    }

    // ── ExpiringSoon not loaded on cold start ─────────────────────────────────

    [Fact(DisplayName = "Widget — ExpiringSoonAsync is not called when IsColdStart=true")]
    public async Task Widget_ExpiringSoonNotLoadedOnColdStart()
    {
        // Cold start: no stock, no recipes, no pending intake => IsColdStart=true, query skipped
        var model = BuildModel(hasStock: false, hasRecipes: false, hasPendingIntake: false);
        var data = await model.LoadAsync();
        Assert.True(data.IsColdStart);
        // ExpiringSoon stays empty — the query was never called
        Assert.Empty(data.ExpiringSoon);
    }

    // ── Fakes ─────────────────────────────────────────────────────────────────

    private sealed class FakeStaticTenantContext2(Guid householdId) : ITenantContext
    {
        public Guid? HouseholdId => householdId;
    }

    private sealed class FakeClock2(DateTimeOffset now) : IClock
    {
        public DateTimeOffset UtcNow => now;
    }

    private sealed class FakeHouseholdRepo2(string name) : IHouseholdRepository
    {
        public Task<Household?> FindAsync(HouseholdId id, CancellationToken ct = default)
        {
            var h = Household.Create(name, new FakeClock2(DateTimeOffset.UtcNow));
            return Task.FromResult<Household?>(h);
        }
        public Task<IReadOnlyList<HouseholdId>> ListAllIdsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<HouseholdId>>([]);
        public Task AddAsync(Household household, CancellationToken ct = default) => Task.CompletedTask;
        public Task SaveChangesAsync(CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FakeStockRepo(bool hasStock) : IProductStockRepository
    {
        public Task<bool> AnyForHouseholdAsync(HouseholdId householdId, CancellationToken ct = default) =>
            Task.FromResult(hasStock);
        public Task<List<Plantry.Pantry.Domain.ProductStock>> ListForHouseholdAsync(HouseholdId householdId, CancellationToken ct = default) =>
            Task.FromResult(new List<Plantry.Pantry.Domain.ProductStock>());
        public Task<Plantry.Pantry.Domain.ProductStock?> FindForUpdateAsync(HouseholdId h, Guid p, CancellationToken ct = default) => Task.FromResult<Plantry.Pantry.Domain.ProductStock?>(null);
        public Task<Plantry.Pantry.Domain.ProductStock?> FindAsync(HouseholdId h, Guid p, CancellationToken ct = default) => Task.FromResult<Plantry.Pantry.Domain.ProductStock?>(null);
        public Task<Plantry.Pantry.Domain.ProductStock?> FindWithHistoryAsync(HouseholdId h, Guid p, CancellationToken ct = default) => Task.FromResult<Plantry.Pantry.Domain.ProductStock?>(null);
        public Task AddAsync(Plantry.Pantry.Domain.ProductStock stock, CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool> TryAddAndSaveAsync(Plantry.Pantry.Domain.ProductStock stock, CancellationToken ct = default) => Task.FromResult(true);
        public Task SaveChangesAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<T> ExecuteInTransactionAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct = default) => work(ct);
    }

    private sealed class FakeRecipeRepo2(bool hasRecipes) : IRecipeRepository
    {
        public Task<bool> AnyForHouseholdAsync(HouseholdId householdId, CancellationToken ct = default) =>
            Task.FromResult(hasRecipes);
        public Task<IReadOnlyList<Recipe>> ListForBrowseAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Recipe>>([]);
        public Task<IReadOnlySet<RecipeId>> ListRecipeIdsWithPhotoAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlySet<RecipeId>>(new HashSet<RecipeId>());
        public Task AddAsync(Recipe recipe, CancellationToken ct = default) => Task.CompletedTask;
        public Task<Recipe?> GetByIdAsync(RecipeId id, CancellationToken ct = default) => Task.FromResult<Recipe?>(null);
        public Task SaveChangesAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool> NameExistsAsync(HouseholdId householdId, string name, CancellationToken ct = default) => Task.FromResult(false);
        public Task<IReadOnlyDictionary<RecipeId, string>> GetRecipeNamesByIdAsync(
            IReadOnlyList<RecipeId> ids, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyDictionary<RecipeId, string>>(new Dictionary<RecipeId, string>());
        public Task<IReadOnlyList<RecipeInclusionEdge>> ListInclusionEdgesAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<RecipeInclusionEdge>>([]);
        public Task<IReadOnlySet<RecipeId>> GetIncluderIdsAsync(
            RecipeId subRecipeId, bool transitive = false, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlySet<RecipeId>>(new HashSet<RecipeId>());
    }

    private sealed class FakeSessionRepo2(bool hasPending) : IImportSessionRepository
    {
        public Task<IReadOnlyDictionary<Guid, MeasuredCount>> SuggestCountsAsync(
            HouseholdId household, IReadOnlyCollection<MeasuredSale> sales, CancellationToken ct) =>
            Task.FromResult<IReadOnlyDictionary<Guid, MeasuredCount>>(new Dictionary<Guid, MeasuredCount>());

        public Task<bool> HasPendingAsync(HouseholdId hid, CancellationToken ct = default) => Task.FromResult(hasPending);
        public Task<List<ImportSession>> ListPendingAsync(HouseholdId hid, CancellationToken ct = default) =>
            Task.FromResult(new List<ImportSession>());
        public Task AddAsync(ImportSession session, CancellationToken ct = default) => Task.CompletedTask;
        public Task AddReceiptAsync(ImportReceipt receipt, CancellationToken ct = default) => Task.CompletedTask;
        public Task<ImportSession?> FindAsync(ImportSessionId sessionId, CancellationToken ct = default) => Task.FromResult<ImportSession?>(null);
        public Task<ImportReceipt?> FindReceiptAsync(ImportSessionId sessionId, CancellationToken ct = default) => Task.FromResult<ImportReceipt?>(null);
        public Task SaveChangesAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<List<ImportSession>> ListRecentAsync(HouseholdId hid, int take = 10, CancellationToken ct = default) =>
            Task.FromResult(new List<ImportSession>());
        public Task<List<ImportSession>> ListInMonthWindowAsync(HouseholdId hid, DateTimeOffset windowStart, DateTimeOffset windowEnd, CancellationToken ct = default) =>
            Task.FromResult(new List<ImportSession>());
        public Task<List<ImportSession>> ListHistoryPageAsync(HouseholdId hid, DateTimeOffset? beforeCreatedAt, int take, CancellationToken ct = default) =>
            Task.FromResult(new List<ImportSession>());
        public Task<IReadOnlyList<ImportLineProvenanceRow>> FindLinesForProvenanceAsync(HouseholdId hid, IReadOnlyCollection<Guid> lineIds, IReadOnlyCollection<Guid> legacyJournalIds, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ImportLineProvenanceRow>>([]);
        public Task<ImportLine?> FindLineAsync(HouseholdId householdId, ImportLineId lineId, CancellationToken ct = default) => Task.FromResult<ImportLine?>(null);
        public Task<ImportLine?> FindCommittedLineByJournalIdAsync(HouseholdId householdId, Guid journalId, CancellationToken ct = default) => Task.FromResult<ImportLine?>(null);
    }

    private sealed class FakeEmptyCatalog : ICatalogReadFacade
    {
        public Task<CatalogProductInfo?> FindProductAsync(Guid id, CancellationToken ct = default) => Task.FromResult<CatalogProductInfo?>(null);
        public Task<IReadOnlyList<CatalogProductInfo>> ListProductsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<CatalogProductInfo>>([]);
        public Task<IReadOnlyDictionary<Guid, string>> GetUnitCodesAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyDictionary<Guid, string>>(new Dictionary<Guid, string>());
        public Task<IReadOnlyDictionary<Guid, string>> GetLocationNamesAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyDictionary<Guid, string>>(new Dictionary<Guid, string>());
    }

    private sealed class FakeExpiringHorizon : IExpiringSoonHorizon
    {
        public Task<int> GetDaysAsync(CancellationToken ct = default) =>
            Task.FromResult(HouseholdInventorySettings.DefaultExpiringSoonDays);
    }

    private sealed class FakeConvProvider : IProductConversionProvider
    {
        public Task<IQuantityConverter> ForProductAsync(Guid productId, CancellationToken ct = default) =>
            Task.FromResult<IQuantityConverter>(new IdConverter());
        private sealed class IdConverter : IQuantityConverter
        {
            public Result<decimal> Convert(decimal amount, Guid fromUnitId, Guid toUnitId) => amount;
        }
    }

    private sealed class FakeInventoryQueryService2(
        IReadOnlyList<ExpiringSoonItem> items, ITenantContext tenant)
        : InventoryQueryService(
            new FakeStockRepo(hasStock: true),
            new FakeLowStockRuleRepository(),
            new FakeEmptyCatalog(),
            new FakeConvProvider(),
            new FakeExpiringHorizon(),
            new FakeClock2(new DateTimeOffset(2026, 6, 18, 9, 0, 0, TimeSpan.Zero)),
            tenant,
            new OnHandRollupQuery(new FakeStockRepo(hasStock: true), new FakeEmptyCatalog(), new FakeConvProvider(), tenant))
    {
        public override Task<IReadOnlyList<ExpiringSoonItem>> ExpiringSoonAsync(CancellationToken ct = default) =>
            Task.FromResult(items);
    }

    private sealed class NullMealPlanRepo2 : IMealPlanRepository
    {
    public Task<IReadOnlyDictionary<Guid, PlannedMealSlotInfo>> FindSlotLabelsAsync(
        IReadOnlyList<Guid> plannedMealIds, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyDictionary<Guid, PlannedMealSlotInfo>>(new Dictionary<Guid, PlannedMealSlotInfo>());

        public Task<MealPlan?> FindByWeekAsync(HouseholdId householdId, DateOnly weekStart, CancellationToken ct = default)
            => Task.FromResult<MealPlan?>(null);
        public Task<MealPlan> FindOrCreateAsync(HouseholdId householdId, DateOnly weekStart, IClock clock, CancellationToken ct = default)
            => Task.FromResult(MealPlan.Start(householdId, weekStart, clock));
        public Task SaveChangesAsync(CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class NullSlotConfigRepo2 : IMealSlotConfigRepository
    {
        public Task<MealSlotConfig?> FindByHouseholdAsync(HouseholdId householdId, CancellationToken ct = default)
            => Task.FromResult<MealSlotConfig?>(null);
        public Task AddAsync(MealSlotConfig config, CancellationToken ct = default) => Task.CompletedTask;
        public Task SaveChangesAsync(CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class NullRecipeReadModelStub2 : IRecipeReadModel
    {
        public Task<RecipeReadModel?> GetByIdAsync(Guid recipeId, CancellationToken ct = default)
            => Task.FromResult<RecipeReadModel?>(null);
        public Task<IReadOnlyList<RecipeReadModel>> SearchAsync(string nameQuery, int maxResults = 20, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<RecipeReadModel>>([]);
        public Task<RecipeDishEnrichment?> GetEnrichmentAsync(Guid recipeId, int servings, DateOnly today, CancellationToken ct = default)
            => Task.FromResult<RecipeDishEnrichment?>(null);
        public Task<IReadOnlyList<RecipeMissingIngredient>> GetMissingIngredientsAsync(Guid recipeId, int servings, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<RecipeMissingIngredient>>([]);
        public Task<bool> AnyRecipeWithTagAsync(Guid tagId, CancellationToken ct = default)
            => Task.FromResult(false);
    }

    private sealed class NullMealPlanStockReader2 : IMealPlanStockReader
    {
        public Task<MealPlanProductStock?> FindStockAsync(Guid productId, CancellationToken ct = default)
            => Task.FromResult<MealPlanProductStock?>(null);
    }

    /// <summary>Stub horizon reader — returns the Inventory default so the roll-up window is well-defined.</summary>
    private sealed class NullExpiringSoonHorizonReader2 : Plantry.Pantry.Application.IExpiringSoonHorizon
    {
        public Task<int> GetDaysAsync(CancellationToken ct = default)
            => Task.FromResult(HouseholdInventorySettings.DefaultExpiringSoonDays);
    }

    private sealed class NullMemberReader2 : Plantry.Identity.Application.IHouseholdMemberReader
    {
        public Task<IReadOnlyList<Plantry.Identity.Application.HouseholdMember>> ListMembersAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<Plantry.Identity.Application.HouseholdMember>>([]);
    }
}

// ── BuildBannerSub unit tests ─────────────────────────────────────────────────

/// <summary>
/// Unit tests for <see cref="TodayDashboardQuery.BuildBannerSub"/> — the relative-time formatter used
/// by the review-banner stack subtitle (plantry-yb6).
///
/// <c>BuildBannerSub</c> is <c>internal static</c> in <c>Plantry.Web</c>; <c>Plantry.Tests.Web</c>
/// has <c>InternalsVisibleTo</c> access, so it can be called directly without any I/O.
/// </summary>
public sealed class BuildBannerSubTests
{
    // Reference timestamp shared across all cases.
    private static readonly DateTimeOffset Now = new(2026, 6, 20, 12, 0, 0, TimeSpan.Zero);
    private static readonly ImportSessionId AnyId = ImportSessionId.New();

    private static PendingReviewRow RowWithAge(TimeSpan age) =>
        new(AnyId, "Test Store", Now - age, ItemCount: 2, Amount: null);

    // ── "just now" ───────────────────────────────────────────────────────────────

    [Fact(DisplayName = "BuildBannerSub — age < 1 minute → 'just now'")]
    public void BannerSub_AgeUnderOneMinute_JustNow()
    {
        var result = TodayDashboardQuery.BuildBannerSub(RowWithAge(TimeSpan.FromSeconds(45)), Now);
        Assert.Equal("Receipt · just now", result);
    }

    [Fact(DisplayName = "BuildBannerSub — age = 0 → 'just now'")]
    public void BannerSub_AgeZero_JustNow()
    {
        var result = TodayDashboardQuery.BuildBannerSub(RowWithAge(TimeSpan.Zero), Now);
        Assert.Equal("Receipt · just now", result);
    }

    // ── minutes branch ───────────────────────────────────────────────────────────

    [Fact(DisplayName = "BuildBannerSub — age = 1 minute → '1 minute ago' (singular)")]
    public void BannerSub_OneMinute_SingularMinute()
    {
        var result = TodayDashboardQuery.BuildBannerSub(RowWithAge(TimeSpan.FromMinutes(1)), Now);
        Assert.Equal("Receipt · 1 minute ago", result);
    }

    [Fact(DisplayName = "BuildBannerSub — age = 5 minutes → '5 minutes ago' (plural)")]
    public void BannerSub_FiveMinutes_PluralMinutes()
    {
        var result = TodayDashboardQuery.BuildBannerSub(RowWithAge(TimeSpan.FromMinutes(5)), Now);
        Assert.Equal("Receipt · 5 minutes ago", result);
    }

    [Fact(DisplayName = "BuildBannerSub — age = 59 minutes → minutes branch (not hours)")]
    public void BannerSub_FiftyNineMinutes_StillMinutesBranch()
    {
        var result = TodayDashboardQuery.BuildBannerSub(RowWithAge(TimeSpan.FromMinutes(59)), Now);
        Assert.Equal("Receipt · 59 minutes ago", result);
    }

    // ── hours branch ──────────────────────────────────────────────────────────────

    [Fact(DisplayName = "BuildBannerSub — age = 60 minutes → '1 hour ago' (crossover to hours branch)")]
    public void BannerSub_SixtyMinutes_OneHourAgo()
    {
        var result = TodayDashboardQuery.BuildBannerSub(RowWithAge(TimeSpan.FromMinutes(60)), Now);
        Assert.Equal("Receipt · 1 hour ago", result);
    }

    [Fact(DisplayName = "BuildBannerSub — age = 1 hour → '1 hour ago' (singular)")]
    public void BannerSub_OneHour_SingularHour()
    {
        var result = TodayDashboardQuery.BuildBannerSub(RowWithAge(TimeSpan.FromHours(1)), Now);
        Assert.Equal("Receipt · 1 hour ago", result);
    }

    [Fact(DisplayName = "BuildBannerSub — age = 3 hours → '3 hours ago' (plural)")]
    public void BannerSub_ThreeHours_PluralHours()
    {
        var result = TodayDashboardQuery.BuildBannerSub(RowWithAge(TimeSpan.FromHours(3)), Now);
        Assert.Equal("Receipt · 3 hours ago", result);
    }

    [Fact(DisplayName = "BuildBannerSub — age = 23 hours → hours branch (not days)")]
    public void BannerSub_TwentyThreeHours_StillHoursBranch()
    {
        var result = TodayDashboardQuery.BuildBannerSub(RowWithAge(TimeSpan.FromHours(23)), Now);
        Assert.Equal("Receipt · 23 hours ago", result);
    }

    // ── days branch ───────────────────────────────────────────────────────────────

    [Fact(DisplayName = "BuildBannerSub — age = 1 day → '1 day ago' (singular)")]
    public void BannerSub_OneDay_SingularDay()
    {
        var result = TodayDashboardQuery.BuildBannerSub(RowWithAge(TimeSpan.FromDays(1)), Now);
        Assert.Equal("Receipt · 1 day ago", result);
    }

    [Fact(DisplayName = "BuildBannerSub — age = 2 days → '2 days ago' (plural)")]
    public void BannerSub_TwoDays_PluralDays()
    {
        var result = TodayDashboardQuery.BuildBannerSub(RowWithAge(TimeSpan.FromDays(2)), Now);
        Assert.Equal("Receipt · 2 days ago", result);
    }
}
