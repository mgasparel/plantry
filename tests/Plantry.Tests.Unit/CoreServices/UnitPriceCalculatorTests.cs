using Plantry.Market.Services;
using Plantry.Pantry.Domain;
using Plantry.SharedKernel;
using CatalogUnit = Plantry.Pantry.Domain.Unit;

namespace Plantry.Tests.Unit.CoreServices;

/// <summary>
/// L2 tests for <see cref="UnitPriceCalculator"/>'s per-request unit memoization (plantry-bb7p
/// code review) — the receipt-review page normalizes every line's own price in a loop, so repeated
/// <c>TryNormalizeAsync</c> calls for the same unit must resolve <see cref="IUnitRepository.FindAsync"/>
/// exactly once per unit id per (scoped) adapter instance. Mirrors the
/// <see cref="UnitCodesAccessorTests"/> call-counting pattern for the same symptom
/// (plantry-47tc/plantry-hw39).
/// <para><c>Plantry.Pantry.Domain.Unit</c> is aliased to <see cref="CatalogUnit"/> — this file's own
/// namespace has an enclosing segment literally named <c>Unit</c> (<c>Plantry.Tests.Unit</c>), which
/// shadows the unqualified domain type name.</para>
/// </summary>
public sealed class UnitPriceCalculatorTests
{
    [Fact(DisplayName = "Two TryNormalizeAsync calls for the same unit id issue exactly one FindAsync")]
    public async Task Memoizes_Repeat_Lookups_For_Same_Unit()
    {
        var household = HouseholdId.New();
        var grams = CatalogUnit.Create(household, "g", "grams", Dimension.Mass, 1m, isBase: true);
        var repo = new CountingUnitRepository(grams);
        var adapter = new UnitPriceCalculator(repo);

        var first = await adapter.TryNormalizeAsync(price: 5m, quantity: 500m, grams.Id.Value);
        var second = await adapter.TryNormalizeAsync(price: 3m, quantity: 100m, grams.Id.Value);

        Assert.Equal(0.01m, first);
        Assert.Equal(0.03m, second);
        Assert.Equal(1, repo.FindCallCount);
    }

    [Fact(DisplayName = "Two different unit ids issue two FindAsync calls — the cache is per unit id, not global")]
    public async Task Resolves_Each_Distinct_Unit_Once()
    {
        var household = HouseholdId.New();
        var grams = CatalogUnit.Create(household, "g", "grams", Dimension.Mass, 1m, isBase: true);
        var kilograms = CatalogUnit.Create(household, "kg", "kilograms", Dimension.Mass, 1000m);
        var repo = new CountingUnitRepository(grams, kilograms);
        var adapter = new UnitPriceCalculator(repo);

        await adapter.TryNormalizeAsync(price: 5m, quantity: 500m, grams.Id.Value);
        await adapter.TryNormalizeAsync(price: 12m, quantity: 2m, kilograms.Id.Value);

        Assert.Equal(2, repo.FindCallCount);
    }

    [Fact(DisplayName = "A missing unit's null result is memoized too — the soft-fail does not re-query per line")]
    public async Task Memoizes_Negative_Lookups()
    {
        var repo = new CountingUnitRepository();
        var adapter = new UnitPriceCalculator(repo);
        var unknownId = Guid.CreateVersion7();

        var first = await adapter.TryNormalizeAsync(price: 5m, quantity: 1m, unknownId);
        var second = await adapter.TryNormalizeAsync(price: 7m, quantity: 2m, unknownId);

        Assert.Null(first);
        Assert.Null(second);
        Assert.Equal(1, repo.FindCallCount);
    }

    [Fact]
    public async Task NormalizationChecksThePostgresRangeAfterRounding()
    {
        var grams = CatalogUnit.Create(HouseholdId.New(), "g", "grams", Dimension.Mass, 1m, isBase: true);
        var calculator = new UnitPriceCalculator(new CountingUnitRepository(grams));

        Assert.Equal(999_999.99999949m, await calculator.TryNormalizeAsync(999_999.99999949m, 1m, grams.Id.Value));
        Assert.Null(await calculator.TryNormalizeAsync(999_999.9999995m, 1m, grams.Id.Value));
        Assert.Null(await calculator.TryNormalizeAsync(1_000_000m, 1m, grams.Id.Value));
    }

    [Fact]
    public async Task Receipt_batch_loads_all_units_once_including_missing_unit_handling()
    {
        var household = HouseholdId.New();
        var grams = CatalogUnit.Create(household, "g", "grams", Dimension.Mass, 1m, isBase: true);
        var kg = CatalogUnit.Create(household, "kg", "kilograms", Dimension.Mass, 1000m);
        var repo = new CountingUnitRepository(grams, kg);
        var adapter = new UnitPriceCalculator(repo);
        await adapter.PrepareAsync(default);
        Assert.Equal(0.01m, await adapter.TryNormalizeAsync(5m, 500m, grams.Id.Value));
        Assert.Equal(0.006m, await adapter.TryNormalizeAsync(12m, 2m, kg.Id.Value));
        Assert.Null(await adapter.TryNormalizeAsync(1m, 1m, Guid.NewGuid()));
        await adapter.PrepareAsync(default);
        Assert.Equal(1, repo.ListCallCount);
        Assert.Equal(0, repo.FindCallCount);
    }

    private sealed class CountingUnitRepository(params CatalogUnit[] units) : IUnitRepository
    {
        public int FindCallCount { get; private set; }

        public Task<CatalogUnit?> FindAsync(UnitId id, CancellationToken ct = default)
        {
            FindCallCount++;
            return Task.FromResult(units.FirstOrDefault(u => u.Id == id));
        }

        public Task<CatalogUnit?> FindByCodeAsync(string code, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public int ListCallCount { get; private set; }

        public Task<List<CatalogUnit>> ListAsync(CancellationToken ct = default)
        {
            ListCallCount++;
            return Task.FromResult(units.ToList());
        }

        public Task AddAsync(CatalogUnit unit, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task SaveChangesAsync(CancellationToken ct = default) =>
            throw new NotSupportedException();
    }
}
