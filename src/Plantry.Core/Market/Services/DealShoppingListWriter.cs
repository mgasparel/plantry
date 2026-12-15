using Plantry.Market.Application;
using Plantry.Market.Domain;
using Plantry.SharedKernel.Domain;
using Plantry.SharedKernel.Tenancy;
using Plantry.Planning.Application;
using Plantry.Planning.Domain;

namespace Plantry.Market.Services;

public sealed class DealShoppingListWriter(
    IShoppingListRepository repository,
    IShoppingCatalogReader catalogReader,
    IClock clock,
    ITenantContext tenant)
{
    public async Task AddItemAsync(Guid productId, DealId dealId, CancellationToken ct = default)
    {
        var command = new AddItemCommand(
            productId: productId,
            freeText: null,
            quantity: 1m,
            unitId: null,
            note: null,
            source: ItemSource.Deal,
            sourceRef: dealId.Value,
            intentionalDuplicate: false,
            repository: repository,
            catalogReader: catalogReader,
            clock: clock,
            tenant: tenant);

        var result = await command.ExecuteAsync(ct);
        if (result.IsFailure)
            throw new InvalidOperationException(
                $"DealShoppingListWriter.AddItemAsync failed for product {productId}: " +
                $"{result.Error.Code} — {result.Error.Description}");
    }
}
