using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.EntityFrameworkCore;
using Plantry.Identity.Application;
using Plantry.Infrastructure;
using Plantry.Infrastructure.Tenancy;
using Plantry.Market.Application;
using Plantry.Market.Domain;
using Plantry.Market.Infrastructure;
using Plantry.Pantry.Application;
using Plantry.Pantry.Domain;
using Plantry.Pantry.Infrastructure;
using Plantry.Planning.Domain;
using Plantry.Planning.Infrastructure;
using Plantry.Planning.Services;
using Plantry.Recipes.Application;
using Plantry.Recipes.Domain;
using Plantry.Recipes.Infrastructure;
using Plantry.Recipes.Services;
using Plantry.SharedKernel;
using Plantry.SharedKernel.Tenancy;
using Plantry.Tests.Integration.Infrastructure;
using Xunit;

namespace Plantry.Tests.Integration.MealPlanning;

public sealed partial class MealPlanVariantConversionParityTests
{
    [Fact]
    public async Task Browse_and_today_use_constant_queries_for_more_recipes_ingredients_and_dishes()
    {
        var today = DateOnly.FromDateTime(Clock.UtcNow.UtcDateTime);
        var location = await SeedLocationAsync("Pantry");
        var (parent, variant) = await SeedParentVariantWithDensityBridgeAsync(
            "Peanuts", "Jar", _cupsId, _cupsId, _gramsId, 240m);
        await SeedStockEntryAsync(variant, location, 1m, _cupsId, today.AddDays(1));
        await SeedPriceObservationAsync(variant, 4.80m, 1m, _cupsId, null, Clock.UtcNow.UtcDateTime);
        var sub = await SeedFlatRecipeAsync("Sauce", 1, parent, 200m, _gramsId);
        var target = Product.Create(_household, "Missing", UnitId.From(_gramsId), Clock);
        var foreign = Recipe.Create(HouseholdId.New(), "Other household", 1, Clock).Value;
        foreign.ReplaceIngredients([new IngredientLine(parent, 1m, _gramsId, null, 0)], Clock);
        await using (var setup = NewCatalogDb())
        {
            setup.Products.Add(target);
            setup.Recipes.Add(foreign);
            setup.Substitutions.Add(Substitution.Create(_household, target.Id.Value, 1m, _gramsId, parent, 1m, _gramsId, Clock));
            await setup.SaveChangesAsync();
        }

        var tenant = new TenantContext();
        tenant.Set(_household.Value);
        var counter = new QueryCountingInterceptor();
        await using var context = AppContext(tenant, counter);
        var products = new ProductRepository(context);
        var units = new UnitRepository(context);
        var categories = new CategoryRepository(context);
        var conversions = new CatalogConversionProvider(products, units);
        var availability = new ProductAvailabilityQuery(new ProductLotReader(context), conversions, tenant,
            NullLogger<ProductAvailabilityQuery>.Instance);
        var catalog = new RecipeCatalogProductReader(products, units, categories);
        var converter = new ProductUnitConverter(products, units);
        var prices = new RecipePriceReader(new PricingQueries(new PriceObservationRepository(context)), Clock, catalog, converter);
        var horizon = new NullExpiringSoonHorizonReader();
        var fulfillment = new FulfillmentService(new InventoryStockReader(availability),
            catalog, converter, horizon, new SubstitutionReader(context));
        var costing = new CostingService(prices, converter, catalog);
        var recipes = new RecipeRepository(context);
        var expansion = new RecipeExpansionService(recipes);
        var ratings = new RecipeRatingRepository(context);
        var browse = new BrowseRecipesQuery(recipes, new TagRepository(context), ratings, new NoMembers(),
            expansion, fulfillment, costing, tenant, Clock, NullLogger<BrowseRecipesQuery>.Instance);
        var reader = new RecipeReadModelAdapter(context, expansion, fulfillment, costing, Clock, ratings, catalog,
            NullLogger<RecipeReadModelAdapter>.Instance);
        var rollups = new PlanFulfillmentService(reader, new MealPlanStockReader(availability),
            horizon, converter);

        async Task<(int Browse, int Today)> MeasureAsync(List<Guid> roots)
        {
            counter.Reset();
            var page = await browse.ExecuteAsync(new BrowseRecipesFilter(NameQuery: "Sauce"));
            var browseCount = counter.Count;
            Assert.Equal("Sauce", Assert.Single(page.Rows).Name);
            Assert.Equal(roots.Count + 1, page.ActiveRecipeCount);
            Assert.Equal(page.ActiveRecipeCount, page.CookableCount);
            Assert.Equal(4m, page.Rows[0].CostPerServing);
            Assert.True(page.Rows[0].HasIngredientExpiringSoon);

            var plan = MealPlan.Start(_household, MealPlan.NormalizeToMonday(today), Clock);
            void Add(DishSpec spec) => plan.AssignMeal(today, MealSlotId.New(), [spec], null, "manual", Guid.NewGuid(), Clock);
            Add(DishSpec.ForRecipe(sub, 1));
            Add(DishSpec.ForRecipe(sub, 2));
            Add(DishSpec.ForProduct(target.Id.Value, 1m, _gramsId));
            foreach (var id in roots) Add(DishSpec.ForRecipe(id, 1));
            Add(DishSpec.ForRecipe(sub, 1));
            counter.Reset();
            var facts = await rollups.RollUpMealsAsync(plan.PlannedMeals, today, default);
            var calls = counter.Count;
            Assert.Equal(roots.Count + 4, facts.Count);
            Assert.Equal(100, facts[plan.PlannedMeals[0]].FulfillmentPercent);
            Assert.True(facts[plan.PlannedMeals[0]].HasExpiringIngredients);
            Assert.Equal(0, facts[plan.PlannedMeals[1]].FulfillmentPercent);
            // Bare product requests cannot be covered by recipe-only substitution edges.
            Assert.Equal(0, facts[plan.PlannedMeals[2]].FulfillmentPercent);
            Assert.All(plan.PlannedMeals.Skip(3), m => Assert.Equal(100, facts[m].FulfillmentPercent));
            return (browseCount, calls);
        }

        async Task<Guid> AddRootAsync(int n)
        {
            await using var setup = NewRecipesDb();
            var recipe = Recipe.Create(_household, $"Wrap {n}", 1, Clock).Value;
            recipe.ReplaceLines(RecipeLineSet.Create(
                [new IngredientLine(target.Id.Value, 1m, _gramsId, null, 0)],
                [new InclusionLine(RecipeId.From(sub), 1m, null, 1)], recipe.Id).Value, Clock);
            setup.Recipes.Add(recipe);
            await setup.SaveChangesAsync();
            return recipe.Id.Value;
        }

        var roots = new List<Guid> { await AddRootAsync(1) };
        await MeasureAsync(roots); // warm scoped reference-data caches
        var small = await MeasureAsync(roots);
        Assert.True(small.Browse > 0 && small.Today > 0);
        for (var n = 2; n <= 5; n++) roots.Add(await AddRootAsync(n));
        Assert.Equal(small, await MeasureAsync(roots));
        var mixed = await reader.GetEnrichmentsAsync([(sub, 1), (foreign.Id.Value, 1)], today, default);
        Assert.Equal((sub, 1), Assert.Single(mixed).Key);
    }

    [Fact]
    public async Task Shopping_attributes_only_visible_deals_and_stores_in_one_join()
    {
        var other = HouseholdId.New();
        var own = Store.Create(_household, "Own", Clock);
        var hidden = Store.Create(other, "Hidden", Clock);
        var window = ValidityWindow.Create(new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 7)).Value;
        Deal Stage(HouseholdId household, Store store, string name) =>
            Deal.Stage(household, null, store.Id.Value,
                new RawDeal(name, null, null, 2.99m, null, null, null, window),
                DealNormalizer.Normalize(name), MatchProposal.Unmatched(), Clock);
        var ownDeals = new[] { Stage(_household, own, "Milk"), Stage(_household, own, "Eggs") };
        var foreign = Stage(other, hidden, "Foreign");
        var cross = Stage(_household, hidden, "Wrong store");
        await using (var setup = NewCatalogDb())
        {
            setup.Stores.AddRange(own, hidden);
            setup.Deals.AddRange(ownDeals);
            setup.Deals.AddRange(foreign, cross);
            await setup.SaveChangesAsync();
        }

        var tenant = new TenantContext();
        tenant.Set(_household.Value);
        var counter = new QueryCountingInterceptor();
        await using var context = AppContext(tenant, counter);
        var reader = new ShoppingDealAttributionReader(context);
        var ids = ownDeals.Select(d => d.Id.Value).ToList();
        var names = await reader.GetDealStoreNamesAsync([.. ids, foreign.Id.Value, cross.Id.Value]);
        Assert.Equal(2, names.Count);
        Assert.All(ids, id => Assert.Equal("Own", names[id]));
        Assert.Contains("JOIN", Assert.Single(counter.Commands));
    }

    private PlantryDbContext AppContext(TenantContext tenant, QueryCountingInterceptor counter)
    {
        var context = new PlantryDbContext(new DbContextOptionsBuilder<PlantryDbContext>()
            .UseNpgsql(db.AppUserConnectionString)
            .AddInterceptors(new HouseholdRlsConnectionInterceptor(tenant), counter).Options);
        context.SetHouseholdId(_household.Value);
        return context;
    }

    private sealed class NoMembers : IHouseholdMemberReader
    {
        public Task<IReadOnlyList<HouseholdMember>> ListMembersAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<HouseholdMember>>([]);
    }
}
