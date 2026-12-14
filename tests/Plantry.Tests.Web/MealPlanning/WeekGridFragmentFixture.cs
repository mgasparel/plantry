using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Plantry.Identity.Infrastructure;
using Plantry.Planning.Application;
using Plantry.Planning.Domain;
using Plantry.SharedKernel;
using Plantry.SharedKernel.Domain;
using Plantry.Tests.Web.Infrastructure;
using Plantry.Web.MealPlanning;

namespace Plantry.Tests.Web.MealPlanning;

internal sealed class FakeCatalogProductReaderW(bool existsResult = true) : IMealPlanCatalogProductReader
{
    public Task<bool> ExistsAsync(Guid productId, CancellationToken ct = default)
        => Task.FromResult(existsResult);

    public Task<bool> IsPlannableAsync(Guid productId, CancellationToken ct = default)
        => Task.FromResult(existsResult);

    public Task<IReadOnlyList<MealPlanProductReadModel>> SearchAsync(string nameQuery, int maxResults, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<MealPlanProductReadModel>>([]);

    public Task<IReadOnlyDictionary<Guid, string>> ResolveNamesAsync(IReadOnlyList<Guid> productIds, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyDictionary<Guid, string>>(new Dictionary<Guid, string>());

    public Task<IReadOnlyDictionary<Guid, MealPlanProductPlanningInfo>> GetPlanningInfoAsync(
        IReadOnlyCollection<Guid> productIds, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyDictionary<Guid, MealPlanProductPlanningInfo>>(
            existsResult
                ? productIds.ToDictionary(
                    id => id,
                    id => new MealPlanProductPlanningInfo(
                        id,
                        DishServingsFactory.ProductUnitId,
                        "count",
                        [new MealPlanUnitOption(DishServingsFactory.ProductUnitId, "ea", "count")]))
                : new Dictionary<Guid, MealPlanProductPlanningInfo>());

    public Task<MealPlanProductPlanningInfo?> GetPlanningInfoAsync(Guid productId, CancellationToken ct = default)
        => Task.FromResult<MealPlanProductPlanningInfo?>(
            existsResult
                ? new MealPlanProductPlanningInfo(
                    productId,
                    DishServingsFactory.ProductUnitId,
                    "count",
                    [new MealPlanUnitOption(DishServingsFactory.ProductUnitId, "ea", "count")])
                : null);
}

public sealed class DishServingsFactory : MealPlanFragmentFactory
{
    public static readonly Guid ProductUnitId = Guid.Parse("77777777-0000-0000-0000-000000000007");

    public CapturingMealPlanRepo CapturingRepo { get; } = new();

    protected override IMealPlanRepository MealPlanRepo => CapturingRepo;

    // Reports all products as existing (for AssignDishesAsync's catalog check).
    protected override IMealPlanCatalogProductReader CatalogProductReader =>
        new FakeCatalogProductReaderW(existsResult: true);
}

public sealed class CapturingMealPlanRepo : IMealPlanRepository
{
    public Task<IReadOnlyDictionary<Guid, PlannedMealSlotInfo>> FindSlotLabelsAsync(
        IReadOnlyList<Guid> plannedMealIds, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyDictionary<Guid, PlannedMealSlotInfo>>(new Dictionary<Guid, PlannedMealSlotInfo>());

    private MealPlan? _stored;
    public MealPlan? Stored => _stored;

    public Task<MealPlan?> FindByWeekAsync(HouseholdId householdId, DateOnly weekStart, CancellationToken ct = default)
        => Task.FromResult(_stored);

    public Task<MealPlan> FindOrCreateAsync(HouseholdId householdId, DateOnly weekStart, IClock clock, CancellationToken ct = default)
    {
        _stored ??= MealPlan.Start(householdId, weekStart, clock);
        return Task.FromResult(_stored);
    }

    public Task SaveChangesAsync(CancellationToken ct = default) => Task.CompletedTask;
}
