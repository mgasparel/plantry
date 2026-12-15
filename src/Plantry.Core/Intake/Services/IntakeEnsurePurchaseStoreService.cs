using Microsoft.Extensions.Logging;
using Plantry.Pantry.Application;
using Plantry.Pantry.Domain;
using Plantry.Intake.Application;
using Plantry.SharedKernel.Domain;
using Plantry.SharedKernel.Tenancy;

namespace Plantry.Intake.Services;

public sealed class IntakeEnsurePurchaseStoreService(
    IStoreRepository stores,
    ITenantContext tenant,
    IClock clock,
    ILogger<EnsureStoreByNameCommand>? logger = null) : IEnsurePurchaseStorePort
{
    public async Task<Guid> EnsureAsync(string merchantName, CancellationToken ct = default)
    {
        var result = await new EnsureStoreByNameCommand(merchantName, stores, tenant, clock, logger)
            .ExecuteAsync(ct);

        if (result.IsFailure)
            throw new InvalidOperationException(
                $"Ensure purchase store failed ({result.Error.Code}): {result.Error.Description}");

        return result.Value.Value;
    }
}
