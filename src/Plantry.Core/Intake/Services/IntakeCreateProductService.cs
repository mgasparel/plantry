using Plantry.Pantry.Application;
using Plantry.Pantry.Domain;
using Plantry.Intake.Application;
using Plantry.SharedKernel;
using Plantry.SharedKernel.Domain;
using Plantry.SharedKernel.Tenancy;

namespace Plantry.Intake.Services;

public sealed class IntakeCreateProductService(
    IProductRepository products,
    IUnitRepository units,
    ICategoryRepository categories,
    ILocationRepository locations,
    IClock clock,
    ITenantContext tenant) : ICreateProductPort
{
    public async Task<Guid> CreateAsync(
        string name,
        Guid? categoryId,
        Guid defaultUnitId,
        Guid? defaultLocationId,
        CancellationToken ct = default)
    {
        var command = new CreateProductCommand(
            name, defaultUnitId, categoryId, defaultLocationId,
            products, units, categories, locations, clock, tenant);

        var result = await command.ExecuteAsync(ct);
        if (result.IsFailure)
            throw new InvalidOperationException($"Create product failed ({result.Error.Code}): {result.Error.Description}");

        return result.Value.Value;
    }
}
