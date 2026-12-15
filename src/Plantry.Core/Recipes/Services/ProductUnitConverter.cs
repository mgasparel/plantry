using Plantry.Pantry.Domain;
using Plantry.Recipes.Application;
using Plantry.SharedKernel;

namespace Plantry.Recipes.Services;

public sealed class ProductUnitConverter(IProductRepository products, IUnitRepository units)
    : IUnitConverter
{
    private IReadOnlyList<Unit>? _units;

    public async Task<Result<decimal>> ConvertAsync(
        Guid productId, decimal amount, Guid fromUnitId, Guid toUnitId, CancellationToken ct = default)
    {
        var allUnits = _units ??= await units.ListAsync(ct);
        var product = await products.FindAsync(ProductId.From(productId), ct);
        IReadOnlyCollection<ProductConversion> conversions = product?.Conversions ?? [];

        return UnitConverter.Convert(amount, fromUnitId, toUnitId, allUnits, conversions);
    }

    public IUnitConverter ForProducts(IEnumerable<Guid> ids)
        => new Batch(this, ids.Distinct().Select(ProductId.From).ToArray());

    // If every source and target unit matches, a view needs no conversion data.
    // Otherwise resolve the whole set on first use, scoped only to that read.
    private sealed class Batch(ProductUnitConverter source, ProductId[] keys) : IUnitConverter
    {
        private Task<Snapshot>? _load;

        public async Task<Result<decimal>> ConvertAsync(
            Guid productId, decimal amount, Guid fromUnitId, Guid toUnitId, CancellationToken ct = default)
        {
            var data = await (_load ??= source.LoadAsync(keys, ct));
            return UnitConverter.Convert(amount, fromUnitId, toUnitId,
                data.Units, data.Conversions.GetValueOrDefault(productId, []));
        }
    }

    private async Task<Snapshot> LoadAsync(ProductId[] keys, CancellationToken ct)
    {
        var allUnits = _units ??= await units.ListAsync(ct);
        var loaded = await products.ListWithConversionsAsync(keys, ct);
        return new Snapshot(allUnits, loaded.ToDictionary(p => p.Id.Value, p => p.Conversions));
    }

    private sealed record Snapshot(
        IReadOnlyCollection<Unit> Units,
        IReadOnlyDictionary<Guid, IReadOnlyList<ProductConversion>> Conversions);

    public async Task<IReadOnlySet<(Guid ProductId, Guid FromUnitId, Guid ToUnitId)>> FindUnconvertiblePathsAsync(
        IEnumerable<(Guid ProductId, Guid FromUnitId, Guid ToUnitId)> triples, CancellationToken ct = default)
    {
        var keys = triples.Distinct().ToArray();
        if (keys.Length == 0) return new HashSet<(Guid, Guid, Guid)>();
        var snapshot = ForProducts(keys.Select(k => k.ProductId));
        return await snapshot.FindUnconvertiblePathsAsync(keys, ct);
    }
}
