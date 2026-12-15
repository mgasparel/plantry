using Plantry.Pantry.Application;
using Plantry.Pantry.Domain;
using Plantry.Recipes.Application;
using Plantry.SharedKernel.Domain;
using Plantry.SharedKernel.Tenancy;

namespace Plantry.Recipes.Services;

public sealed class CatalogWriter(
    IProductRepository products,
    IUnitRepository units,
    ICategoryRepository categories,
    ILocationRepository locations,
    IClock clock,
    ITenantContext tenant) : ICatalogWriter
{
    public async Task<Guid> CreateUntrackedStapleAsync(string name, Guid defaultUnitId, CancellationToken ct = default)
    {
        var command = new CreateProductCommand(
            name, defaultUnitId, categoryId: null, defaultLocationId: null,
            products, units, categories, locations, clock, tenant, trackStock: false);

        var result = await command.ExecuteAsync(ct);
        if (result.IsFailure)
            throw new InvalidOperationException($"Create untracked staple failed ({result.Error.Code}): {result.Error.Description}");

        return result.Value.Value;
    }

    public async Task<Guid> CreateTrackedProductAsync(string name, Guid defaultUnitId, Guid? categoryId, Guid? defaultLocationId = null, bool isProduced = false, CancellationToken ct = default)
    {
        var command = new CreateProductCommand(
            name, defaultUnitId, categoryId, defaultLocationId,
            products, units, categories, locations, clock, tenant, trackStock: true, isProduced: isProduced);

        var result = await command.ExecuteAsync(ct);
        if (isProduced && result.IsFailure && result.Error.Code is
            "Catalog.DuplicateProductName" or "Catalog.UnknownUnit" or "Catalog.UnknownCategory" or "Catalog.UnknownLocation")
            throw new YieldRejectedException(result.Error.Description);
        if (result.IsFailure)
            throw new InvalidOperationException($"Create tracked product failed ({result.Error.Code}): {result.Error.Description}");

        return result.Value.Value;
    }

    public async Task<Guid> CreateTrackedVariantAsync(Guid parentGroupId, string variantName, Guid? unitOverride, Guid? categoryOverride, Guid? locationOverride = null, CancellationToken ct = default)
    {
        var command = new CreateVariantCommand(
            ProductId.From(parentGroupId), variantName,
            unitOverride, categoryOverride, locationOverride,
            products, units, categories, locations, clock, tenant);

        var result = await command.ExecuteAsync(ct);
        if (result.IsFailure)
            throw new InvalidOperationException($"Create tracked variant failed ({result.Error.Code}): {result.Error.Description}");

        return result.Value.Value;
    }

    public async Task<Guid> CreateTrackedGroupedProductAsync(string groupName, string variantName, Guid defaultUnitId, Guid? categoryId, Guid? defaultLocationId = null, CancellationToken ct = default)
    {
        var command = new CreateGroupedProductCommand(
            groupName, variantName, defaultUnitId, categoryId, defaultLocationId,
            products, units, categories, locations, clock, tenant);

        var result = await command.ExecuteAsync(ct);
        if (result.IsFailure)
            throw new InvalidOperationException($"Create tracked grouped product failed ({result.Error.Code}): {result.Error.Description}");

        return result.Value.Value;
    }

    public async Task AddConversionAsync(Guid productId, Guid fromUnitId, Guid toUnitId, decimal factor, CancellationToken ct = default)
    {
        var command = new AddConversionCommand(
            ProductId.From(productId), fromUnitId, toUnitId, factor, products, units, clock);

        var result = await command.ExecuteAsync(ct);
        if (result.IsFailure)
            throw new InvalidOperationException($"Add product conversion failed ({result.Error.Code}): {result.Error.Description}");
    }
}
