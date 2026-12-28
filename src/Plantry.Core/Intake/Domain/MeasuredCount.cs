using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Plantry.Intake.Domain;

public sealed record MeasuredSale(Guid LineId, Guid ProductId, decimal Weight, string UnitLabel, decimal? AiCount);

[JsonConverter(typeof(JsonStringEnumConverter<CountSource>))]
public enum CountSource { ConfirmedConversion, PurchaseHistory, Ai, Required }

/// <summary>A snapshot of the basis shown in review. Mass is in the household's base mass unit.</summary>
public sealed record MeasuredCount(
    Guid ProductId, Guid UnitId, CountSource Source, decimal? Count,
    decimal? TotalMass = null, decimal? TotalCount = null, int? Purchases = null)
{
    // The client echoes only this fingerprint. The server recomputes the basis from trusted facts.
    public string BasisToken(Guid lineId) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { lineId, suggestion = this })));

    public static MeasuredCount FromHistory(MeasuredSale sale, Guid unitId, decimal mass,
        decimal totalMass, decimal totalCount, int purchases) =>
        new(sale.ProductId, unitId, CountSource.PurchaseHistory,
            WholeCount(mass / (totalMass / totalCount)), totalMass, totalCount, purchases);

    public static decimal? WholeCount(decimal value)
    {
        var rounded = decimal.Round(value, 0, MidpointRounding.AwayFromZero);
        return rounded is > 0 and <= 999999999m ? rounded : null;
    }
}
