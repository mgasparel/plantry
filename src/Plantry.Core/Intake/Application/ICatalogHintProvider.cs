namespace Plantry.Intake.Application;

public interface ICatalogHintProvider
{
    Task<IReadOnlyList<ProductHint>> GetHintsAsync(CancellationToken ct = default);
}
