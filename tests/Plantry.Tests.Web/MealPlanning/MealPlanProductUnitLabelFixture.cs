using Microsoft.AspNetCore.Mvc.Testing;
using Plantry.Planning.Application;
using Plantry.Planning.Domain;
using Plantry.SharedKernel;
using Plantry.SharedKernel.Domain;
using Plantry.Tests.Web.Infrastructure;
using System.Text.Json;

namespace Plantry.Tests.Web.MealPlanning;

internal sealed class StubUnitCodeCatalogProductReader : IMealPlanCatalogProductReader
{
    public Task<bool> ExistsAsync(Guid productId, CancellationToken ct = default) => Task.FromResult(true);

    public Task<bool> IsPlannableAsync(Guid productId, CancellationToken ct = default) => Task.FromResult(true);

    public Task<IReadOnlyList<MealPlanProductReadModel>> SearchAsync(
        string nameQuery, int maxResults = 20, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<MealPlanProductReadModel>>(
            [new MealPlanProductReadModel(ProductUnitLabelFixture.FlourProductId, "Flour", "ea")]);

    public Task<IReadOnlyDictionary<Guid, string>> ResolveNamesAsync(
        IReadOnlyList<Guid> productIds, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyDictionary<Guid, string>>(
            productIds.ToDictionary(id => id, _ => "Flour"));

    public Task<IReadOnlyDictionary<Guid, string>> ResolveDefaultUnitCodesAsync(
        IReadOnlyList<Guid> productIds, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyDictionary<Guid, string>>(
            productIds.ToDictionary(id => id, _ => "ea"));

    /// <summary>
    /// plantry-vqa7: resolves <see cref="ProductUnitLabelFixture.GramsUnitId"/> to "g" and every other
    /// requested id to "ea" — id-aware (not a blanket "ea" for everything) so a done row's
    /// ConsumedUnitCode can be proven to come from the JOURNAL unit id, distinct from the product's
    /// own configured default unit code.
    /// </summary>
    public Task<IReadOnlyDictionary<Guid, string>> ResolveUnitCodesAsync(
        IReadOnlyCollection<Guid> unitIds, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyDictionary<Guid, string>>(
            unitIds.ToDictionary(id => id, id => id == ProductUnitLabelFixture.GramsUnitId ? "g" : "ea"));
}

internal static class ProductUnitLabelFixture
{
    public static readonly Guid HouseholdId = Guid.Parse("77777777-0000-0000-0000-000000000007");

    private static readonly HouseholdId HhId = SharedKernel.HouseholdId.From(HouseholdId);
    public static readonly MealSlotConfig SlotConfig =
        MealSlotConfig.CreateWithDefaults(HhId, new FixedClock(MealPlanningTestClock.Instant));

    private static readonly List<MealSlot> OrderedSlots = [.. SlotConfig.Slots.OrderBy(s => s.Ordinal)];
    public static readonly MealSlotId BreakfastSlotId = OrderedSlots[0].Id;
    public static readonly MealSlotId LunchSlotId = OrderedSlots[1].Id;

    /// <summary>The one product used across every scenario in this file — its configured default
    /// unit code is always "ea" per <see cref="StubUnitCodeCatalogProductReader"/>.</summary>
    public static readonly Guid FlourProductId = Guid.CreateVersion7();

    /// <summary>
    /// A journal unit deliberately distinct from every id that resolves to the product's own default
    /// unit code, resolving to a
    /// DIFFERENT display code ("g", not "ea") via
    /// <see cref="StubUnitCodeCatalogProductReader.ResolveUnitCodesAsync"/> — so the done row's
    /// ConsumedUnitCode is provably read from the journal unit id, not silently reusing the product's
    /// own configured default unit code (both of which happen to be "ea" for Flour, which would let a
    /// `ConsumedUnitCode`/`UnitCode` mix-up pass unnoticed).
    /// </summary>
    public static readonly Guid GramsUnitId = Guid.Parse("99999999-0000-0000-0000-000000000009");
}
