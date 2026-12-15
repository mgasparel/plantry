using Plantry.Pantry.Domain;
using Plantry.Recipes.Application;

namespace Plantry.Recipes.Services;

public sealed class RecipeQuantityFormatter(IUnitRepository units) : IQuantityFormatter
{
    private IReadOnlyList<Unit>? _units;

    public async Task<IReadOnlyDictionary<string, FormattedQuantity>> FormatAsync(
        IReadOnlyList<QuantityFormatRequest> requests, CancellationToken ct = default)
    {
        if (requests.Count == 0)
            return new Dictionary<string, FormattedQuantity>();

        var allUnits = _units ??= await units.ListAsync(ct);
        return QuantityFormatting.Format(requests, allUnits);
    }
}
