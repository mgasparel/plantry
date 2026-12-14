namespace Plantry.Intake.Application;

public interface ISeedConversionPort
{
    /// <summary>Seeds an AI-suggested <paramref name="factor"/> converting <paramref name="fromUnitId"/>
    /// (the receipt weight unit) to <paramref name="toUnitId"/> (the each unit) on the given product.</summary>
    Task SeedAsync(Guid productId, Guid fromUnitId, Guid toUnitId, decimal factor, CancellationToken ct = default);
}
