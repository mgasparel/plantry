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
using System.Text;
using System.Text.Json;

namespace Plantry.Tests.Web.MealPlanning;

internal static class ProductValidationFixture
{
    public static readonly Guid ProductId = Guid.Parse("11111111-2222-3333-4444-555555555555");
    public static readonly Guid CountUnitId = Guid.Parse("22222222-3333-4444-5555-666666666666");
    public static readonly Guid MassUnitId = Guid.Parse("44444444-5555-6666-7777-888888888888");
    public static readonly Guid UnreachableUnitId = Guid.Parse("33333333-4444-5555-6666-777777777777");
}

internal sealed class ProductValidationCatalogReader : IMealPlanCatalogProductReader
{
    private static readonly MealPlanProductPlanningInfo PlanningInfo = new(
        ProductValidationFixture.ProductId,
        ProductValidationFixture.CountUnitId,
        "Count",
        [new MealPlanUnitOption(ProductValidationFixture.CountUnitId, "ea", "Count"),
         new MealPlanUnitOption(ProductValidationFixture.MassUnitId, "kg", "Mass")]);

    public Task<bool> ExistsAsync(Guid productId, CancellationToken ct = default)
        => Task.FromResult(productId == ProductValidationFixture.ProductId);

    public Task<bool> IsPlannableAsync(Guid productId, CancellationToken ct = default)
        => Task.FromResult(productId == ProductValidationFixture.ProductId);

    public Task<IReadOnlyList<MealPlanProductReadModel>> SearchAsync(
        string nameQuery, int maxResults = 20, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<MealPlanProductReadModel>>(
            [new MealPlanProductReadModel(ProductValidationFixture.ProductId, "Validation product", "ea", ProductValidationFixture.CountUnitId, "Count", PlanningInfo.UnitOptions)]);

    public Task<IReadOnlyDictionary<Guid, string>> ResolveNamesAsync(
        IReadOnlyList<Guid> productIds, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyDictionary<Guid, string>>(
            productIds.Where(id => id == ProductValidationFixture.ProductId)
                .ToDictionary(id => id, _ => "Validation product"));

    public Task<MealPlanProductPlanningInfo?> GetPlanningInfoAsync(Guid productId, CancellationToken ct = default)
        => Task.FromResult(productId == ProductValidationFixture.ProductId ? PlanningInfo : null);
}
