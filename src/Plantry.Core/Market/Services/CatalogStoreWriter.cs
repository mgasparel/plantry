using Microsoft.Extensions.Logging;
using Plantry.Pantry.Application;
using Plantry.Pantry.Domain;
using Plantry.Market.Application;
using Plantry.SharedKernel.Domain;
using Plantry.SharedKernel.Tenancy;

namespace Plantry.Market.Services;

public sealed class CatalogStoreWriter(
    IStoreRepository stores,
    ITenantContext tenant,
    IClock clock,
    ILogger<EnsureStoreCommand>? logger = null) : ICatalogStoreWriter
{
    public async Task<Guid> EnsureAsync(string externalRef, string name, CancellationToken ct = default)
    {
        var result = await new EnsureStoreCommand(externalRef, name, stores, tenant, clock, logger)
            .ExecuteAsync(ct);

        if (result.IsFailure)
            throw new InvalidOperationException(
                $"Ensure catalog store failed ({result.Error.Code}): {result.Error.Description}");

        return result.Value.Value;
    }
}
