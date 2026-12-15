using Microsoft.AspNetCore.Mvc.Testing;
using Plantry.Planning.Application;
using Plantry.Planning.Domain;
using Plantry.SharedKernel;
using Plantry.SharedKernel.Domain;
using Plantry.Tests.Web.Infrastructure;

namespace Plantry.Tests.Web.MealPlanning;

public sealed class EatActionFactory(decimal? onHand = null, bool stubUnitCodes = false, bool mixedUnitDone = false) : MealPlanFragmentFactory
{
    public EatActionMealPlanRepo Repo { get; } = new();
    public SpyEatWriter Writer { get; } = new();

    protected override string FakeUserId => "00000000-0000-0000-0000-0000000000cc";
    protected override IMealPlanRepository MealPlanRepo => Repo;
    protected override IMealSlotConfigRepository SlotConfigRepo => new FakeSlotRepo(EatActionFixture.SlotConfig);
    protected override Plantry.Identity.Application.IHouseholdMemberReader MemberReader => new FakeMemberReader([]);
    protected override IRecipeReadModel RecipeReadModel => new FakeRecipeReader([]);

    // Reuses the plantry-ri26 stub (MealPlanProductUnitLabelTests.cs) when a sheet test needs a
    // resolvable product name/unit code ("Flour"/"ea") instead of the "Unknown product"/"?"
    // fallback FakeCatalogProductReaderW leaves unresolved — the plain Eat/Undo tests don't
    // care, so they keep the original default.
    protected override IMealPlanCatalogProductReader CatalogProductReader =>
        stubUnitCodes ? new StubUnitCodeCatalogProductReader() : new FakeCatalogProductReaderW(existsResult: true);

    // The port under test's handler wiring: a spy that both records calls AND drives the
    // cook-status reader, so a POST's effect is immediately visible in the next fragment render —
    // UNLESS mixedUnitDone fabricates the mixed-unit fallback status directly (plantry-vqa7), which
    // no real Eat call in this test project can produce.
    protected override IMealPlanEatWriter? EatWriter => Writer;
    protected override IMealPlanCookStatusReader CookStatusReader =>
        mixedUnitDone
            ? new FixedCookStatusReader(new Dictionary<Guid, DishCookStatus>
                {
                    // ConsumedQuantity/ConsumedUnitId both null — the mixed-unit fallback
                    // MealPlanCookStatusReader produces when a dish's journal movements span
                    // more than one unit.
                    [Repo.ProductDishId] = new DishCookStatus(MealPlanningTestClock.Instant),
                })
            : Writer;

    // Configurable on-hand (plantry-yuy3): null (default) reports no stock record for every
    // product, exactly as before; a sheet test passing onHand drives the Eat auto-trigger check
    // (UseUpZone.IsInUseUpZone) into or out of the sliver zone.
    protected override IMealPlanStockReader StockReader =>
        onHand is { } oh ? new SingleProductStockReader(Repo.ProductId, oh, EatActionFixture.EachUnitId) : new NullStockReader();
}

internal static class EatActionFixture
{
    public static readonly Guid HouseholdId = Guid.Parse("66666666-0000-0000-0000-000000000006");

    private static readonly HouseholdId HhId = SharedKernel.HouseholdId.From(HouseholdId);
    public static readonly MealSlotConfig SlotConfig = MealSlotConfig.CreateWithDefaults(HhId, new FixedClock(MealPlanningTestClock.Instant));

    private static readonly List<MealSlot> OrderedSlots = [.. SlotConfig.Slots.OrderBy(s => s.Ordinal)];
    public static readonly MealSlotId LunchSlotId = OrderedSlots[1].Id;

    /// <summary>
    /// This fixture's single "each" unit — the unit the stock reader reports on-hand in AND the
    /// unit every spied Eat's <see cref="DishCookStatus.ConsumedUnitId"/> is stamped with
    /// (plantry-vqa7; <see cref="SpyEatWriter"/> never fabricates a mixed-unit journal, so every
    /// eat it records is real-eaten-quantity-displayable). Must NOT equal
    /// <see cref="ProductUnitLabelFixture.GramsUnitId"/>: <see cref="StubUnitCodeCatalogProductReader"/>
    /// is deliberately id-aware and resolves that one id to "g" and every other id to "ea", so
    /// this value is exactly what makes AC2's "Eaten · 2 ea" render.
    /// </summary>
    public static readonly Guid EachUnitId = Guid.Parse("eeeeeeee-0000-0000-0000-00000000000e");
}

public sealed class EatActionMealPlanRepo : IMealPlanRepository
{
    public Task<IReadOnlyDictionary<Guid, PlannedMealSlotInfo>> FindSlotLabelsAsync(
        IReadOnlyList<Guid> plannedMealIds, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyDictionary<Guid, PlannedMealSlotInfo>>(new Dictionary<Guid, PlannedMealSlotInfo>());

    private readonly HouseholdId _household = SharedKernel.HouseholdId.From(EatActionFixture.HouseholdId);
    public MealPlan Plan { get; }
    public DateOnly WeekMonday { get; }
    public DateOnly Today { get; }
    public string TodayIso => Today.ToString("yyyy-MM-dd");

    public Guid ProductId { get; } = Guid.CreateVersion7();
    public Guid ProductDishId { get; private set; }

    public EatActionMealPlanRepo()
    {
        var clock = new FixedClock(MealPlanningTestClock.Instant);
        Today = DateOnly.FromDateTime(MealPlanningTestClock.Instant.UtcDateTime);
        WeekMonday = MealPlan.NormalizeToMonday(Today);

        Plan = MealPlan.Start(_household, WeekMonday, clock);
        Plan.AssignMeal(Today, EatActionFixture.LunchSlotId,
            [DishSpec.ForProduct(ProductId, 2m, EatActionFixture.EachUnitId)],
            null, "manual", Guid.Empty, clock);

        var meal = Plan.PlannedMeals.Single(m => m.MealSlotId == EatActionFixture.LunchSlotId);
        ProductDishId = meal.PlannedDishes.Single(d => d.ProductId == ProductId).Id.Value;
    }

    public Task<MealPlan?> FindByWeekAsync(HouseholdId householdId, DateOnly weekStart, CancellationToken ct = default) =>
        Task.FromResult(householdId == _household && weekStart == WeekMonday ? Plan : null);

    public Task<MealPlan> FindOrCreateAsync(HouseholdId householdId, DateOnly weekStart, IClock clock, CancellationToken ct = default) =>
        Task.FromResult(Plan);

    public Task SaveChangesAsync(CancellationToken ct = default) => Task.CompletedTask;
}

public sealed class SpyEatWriter : IMealPlanEatWriter, IMealPlanCookStatusReader
{
    private readonly Dictionary<Guid, DishCookStatus> _statuses = new();

    public List<(Guid DishId, Guid ProductId, decimal Quantity, Guid UserId)> EatCalls { get; } = [];
    public List<(Guid DishId, Guid ProductId, decimal Quantity, Guid UserId)> UndoCalls { get; } = [];

    /// <summary>When set, the next <see cref="EatAsync"/> call returns this instead of consuming — spies the
    /// "nothing to eat" (no stock) signal (plantry-ljng) without needing a real ConsumeStockCommand failure.</summary>
    public bool NextEatConsumes { get; set; } = true;
    public bool RejectWrite { get; set; }

    public Task<bool> EatAsync(Guid plannedDishId, Guid productId, decimal quantity, Guid userId, CancellationToken ct = default)
    {
        if (RejectWrite) throw new InvalidOperationException("Conversion failed: private details");
        EatCalls.Add((plannedDishId, productId, quantity, userId));
        if (!NextEatConsumes)
            return Task.FromResult(false);
        // plantry-vqa7: mirrors the real MealPlanCookStatusReader's netting — a single-movement
        // eat is always uniform-unit, so ConsumedQuantity is set to exactly the quantity consumed,
        // denominated in the fixture's single "each" unit (see EatActionFixture.EachUnitId's doc
        // comment for the load-bearing constraint on that value).
        _statuses[plannedDishId] = new DishCookStatus(MealPlanningTestClock.Instant, quantity, EatActionFixture.EachUnitId);
        return Task.FromResult(true);
    }

    public Task UndoEatAsync(Guid plannedDishId, Guid productId, decimal quantity, Guid userId, CancellationToken ct = default)
    {
        if (RejectWrite) throw new InvalidOperationException("No active storage location: private details");
        UndoCalls.Add((plannedDishId, productId, quantity, userId));
        _statuses.Remove(plannedDishId);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyDictionary<Guid, DishCookStatus>> GetStatusesAsync(
        IReadOnlyCollection<Guid> plannedDishIds, CancellationToken ct = default)
    {
        IReadOnlyDictionary<Guid, DishCookStatus> result = plannedDishIds
            .Where(_statuses.ContainsKey)
            .ToDictionary(id => id, id => _statuses[id]);
        return Task.FromResult(result);
    }
}
