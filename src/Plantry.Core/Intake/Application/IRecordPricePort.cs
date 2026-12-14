namespace Plantry.Intake.Application;

public interface IRecordPricePort
{
    Task<Guid> RecordAsync(
        Guid productId,
        Guid? skuId,
        decimal price,
        decimal quantity,
        Guid unitId,
        string? merchantText,
        Guid? storeId,
        Guid sourceRef,
        DateTimeOffset observedAt,
        Guid userId,
        CancellationToken ct = default);
}
