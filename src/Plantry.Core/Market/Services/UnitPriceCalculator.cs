using Plantry.Pantry.Domain;
using Plantry.Market.Application;

namespace Plantry.Market.Services;

public sealed class UnitPriceCalculator(IUnitRepository units) : IUnitPriceCalculator
{
    private readonly Dictionary<Guid, Unit?> _units = [];

    public async Task<decimal?> TryNormalizeAsync(
        decimal price, decimal quantity, Guid unitId, CancellationToken ct = default)
    {
        if (!_units.TryGetValue(unitId, out var unit))
            _units[unitId] = unit = await units.FindAsync(UnitId.From(unitId), ct);
        if (unit is null || quantity <= 0m || unit.FactorToBase <= 0m)
            return null;

        return price / (quantity * unit.FactorToBase);
    }
}
