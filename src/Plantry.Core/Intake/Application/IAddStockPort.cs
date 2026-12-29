using Plantry.Intake.Domain;

namespace Plantry.Intake.Application;

public interface IAddStockPort
{
    /// <summary>Apply one line's allocations together. The first Lot ID remains the
    /// line checkpoint. Each purchase movement links its own allocation and source line.</summary>
    Task<Guid> AddStockAsync(IReadOnlyList<PurchaseAllocation> allocations, Guid? skuId,
        DateOnly purchasedAt, Guid userId, CancellationToken ct = default);
}
