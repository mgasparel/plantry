using Microsoft.Extensions.Logging;
using Plantry.Recipes.Application;
using Plantry.SharedKernel;
using Plantry.SharedKernel.Domain;
using Plantry.SharedKernel.Tenancy;
using Plantry.Planning.Application;
using Plantry.Planning.Domain;

namespace Plantry.Recipes.Services;

public sealed class ShoppingListWriter(
    IShoppingListRepository repository,
    IShoppingCatalogReader catalogReader,
    IClock clock,
    ITenantContext tenant,
    ILogger<SyncSourceContributionCommand>? syncLogger = null) : IShoppingListWriter
{
    public async Task<ShoppingSyncOutcome> SyncSourceContributionAsync(
        IReadOnlyList<ShoppingItem> items,
        string source,
        Guid sourceRef,
        CancellationToken ct = default)
    {
        var itemSource = ParseSource(source);

        var command = new SyncSourceContributionCommand(
            items: items.Select(i => new SyncItem(i.ProductId, i.Quantity, i.UnitId)).ToList(),
            source: itemSource,
            sourceRef: sourceRef,
            repository: repository,
            catalogReader: catalogReader,
            clock: clock,
            tenant: tenant,
            logger: syncLogger);

        // On failure (e.g. no shopping list for the household), abort — a missing list is a
        // setup/seeding problem, not an expected runtime condition.
        var result = await command.ExecuteAsync(ct);
        if (result.IsFailure)
            throw new InvalidOperationException(
                $"ShoppingListWriter.SyncSourceContributionAsync failed for source '{source}' ref {sourceRef}: " +
                $"{result.Error.Code} — {result.Error.Description}");

        var outcome = result.Value;
        return new ShoppingSyncOutcome(outcome.Added, outcome.AlreadyPresent, outcome.CheckedOff);
    }

    private static ItemSource ParseSource(string source) => source switch
    {
        "recipe"    => ItemSource.Recipe,
        "meal_plan" => ItemSource.MealPlan,
        "deal"      => ItemSource.Deal,
        "manual"    => ItemSource.Manual,
        _ => throw new ArgumentOutOfRangeException(nameof(source),
            $"Unknown shopping item source: '{source}'"),
    };
}
