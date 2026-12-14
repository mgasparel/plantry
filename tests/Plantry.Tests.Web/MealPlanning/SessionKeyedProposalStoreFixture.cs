using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Plantry.Planning.Application;
using Plantry.Planning.Domain;
using Plantry.Planning.Infrastructure;
using Plantry.SharedKernel;
using Plantry.SharedKernel.Domain;
using Plantry.Tests.Web.Infrastructure;

namespace Plantry.Tests.Web.MealPlanning;

internal static class SessionKeyedStoreFixture
{
    public static readonly Guid HouseholdId = Guid.Parse("22222222-0000-0000-0000-000000000002");
    public static readonly DateOnly WeekStart = new DateOnly(2026, 6, 16); // Monday

    public static readonly Guid RecipeId = Guid.Parse("ff000000-0000-0000-0000-000000000001");
    public const string RecipeName = "Session Test Recipe";

    public static MealSlot GhostSlot =>
        WeekGridFixture.SharedConfig.Slots.Where(s => s.IsActive).OrderBy(s => s.Ordinal).First();
}

public sealed class SessionKeyedStoreFactory : MealPlanFragmentFactory
{
    // A field-backed instance (not `new SessionKeyedMealPlanRepo()` inline in the property) so the
    // plan persists across requests — the hook is evaluated once and handed to AddSingleton, so a
    // field is exactly equivalent to the old registration's captured-instance semantics.
    private readonly SessionKeyedMealPlanRepo _repo = new();

    protected override IMealPlanRepository MealPlanRepo => _repo;
    protected override IRecipeReadModel RecipeReadModel => new SessionKeyedRecipeReader();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);

        builder.ConfigureTestServices(services =>
        {
            // CRITICAL: Register the REAL DistributedCachePendingProposalStore with an in-memory
            // distributed cache. This is what makes this factory different from all the others —
            // the session-keyed store path is actually exercised, not bypassed by a fake that
            // ignores the storeKey. The in-memory cache is shared across requests within the WAF
            // because it is registered as a singleton. (This is DI-constructed, not a plain instance,
            // so it can't go through the ProposalStore hook — hence the post-base override here.)
            services.RemoveAll<IDistributedCache>();
            services.AddDistributedMemoryCache();
            services.RemoveAll<IPendingProposalStore>();
            services.AddSingleton<IPendingProposalStore, DistributedCachePendingProposalStore>();
        });
    }
}

internal sealed class SessionKeyedMealPlanRepo : IMealPlanRepository
{
    public Task<IReadOnlyDictionary<Guid, PlannedMealSlotInfo>> FindSlotLabelsAsync(
        IReadOnlyList<Guid> plannedMealIds, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyDictionary<Guid, PlannedMealSlotInfo>>(new Dictionary<Guid, PlannedMealSlotInfo>());

    private readonly Dictionary<string, MealPlan> _plans = [];
    private static readonly IClock _clock = new FixedClock(MealPlanningTestClock.Instant);

    public Task<MealPlan?> FindByWeekAsync(HouseholdId householdId, DateOnly weekStart, CancellationToken ct = default)
    {
        _plans.TryGetValue(PlanKey(householdId, weekStart), out var plan);
        return Task.FromResult(plan);
    }

    public Task<MealPlan> FindOrCreateAsync(HouseholdId householdId, DateOnly weekStart, IClock clock, CancellationToken ct = default)
    {
        var key = PlanKey(householdId, weekStart);
        if (!_plans.TryGetValue(key, out var plan))
        {
            plan = MealPlan.Start(householdId, weekStart, clock);
            _plans[key] = plan;
        }
        return Task.FromResult(plan);
    }

    public Task SaveChangesAsync(CancellationToken ct = default) => Task.CompletedTask;

    private static string PlanKey(HouseholdId h, DateOnly w) => $"{h.Value:N}_{w:yyyyMMdd}";
}

internal sealed class SessionKeyedRecipeReader : IRecipeReadModel
{
    private static readonly RecipeReadModel _recipe = new(
        SessionKeyedStoreFixture.RecipeId,
        SessionKeyedStoreFixture.RecipeName,
        TagIds: [],
        DefaultServings: 4);

    public Task<RecipeReadModel?> GetByIdAsync(Guid recipeId, CancellationToken ct = default)
        => Task.FromResult<RecipeReadModel?>(recipeId == SessionKeyedStoreFixture.RecipeId ? _recipe : null);

    public Task<IReadOnlyList<RecipeReadModel>> SearchAsync(string q, int maxResults, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<RecipeReadModel>>([_recipe]);

    public Task<RecipeDishEnrichment?> GetEnrichmentAsync(Guid id, int servings, DateOnly today, CancellationToken ct = default)
        => Task.FromResult<RecipeDishEnrichment?>(null);

    public Task<IReadOnlyList<RecipeMissingIngredient>> GetMissingIngredientsAsync(Guid id, int servings, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<RecipeMissingIngredient>>([]);

    // so5.5: targeted full-corpus tag check — returns true for any tag (all cells are fulfillable in this scenario).
    public Task<bool> AnyRecipeWithTagAsync(Guid tagId, CancellationToken ct = default)
        => Task.FromResult(true);
}
