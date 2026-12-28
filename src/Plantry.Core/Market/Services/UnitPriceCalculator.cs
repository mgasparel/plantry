using Plantry.Pantry.Domain;
using Plantry.Market.Application;

namespace Plantry.Market.Services;

public sealed class UnitPriceCalculator(IUnitRepository units) : IUnitPriceCalculator
{
    private readonly Dictionary<Guid, Unit?> _units = [];

    private bool _complete;

    public async Task PrepareAsync(CancellationToken ct)
    {
        if (_complete) return;
        foreach (var unit in await units.ListAsync(ct)) _units[unit.Id.Value] = unit;
        _complete = true;
    }

    public async Task<decimal?> TryNormalizeAsync(
        decimal price, decimal quantity, Guid unitId, CancellationToken ct = default)
    {
        if (!_units.TryGetValue(unitId, out var unit) && !_complete)
            _units[unitId] = unit = await units.FindAsync(UnitId.From(unitId), ct);
        if (unit is null || quantity <= 0m || unit.FactorToBase <= 0m)
            return null;

        var normalized = price / (quantity * unit.FactorToBase);
        // PostgreSQL rounds numeric(12,6) before checking its six integer digits.
        var stored = decimal.Round(normalized, 6, MidpointRounding.AwayFromZero);
        return decimal.Abs(stored) < 1_000_000m ? normalized : null;
    }
}
