using Plantry.SharedKernel;

namespace Plantry.Tests;

/// <summary>Only for in-memory ports. Rollback is exercised with PostgreSQL in integration tests.</summary>
internal sealed class InlineTransaction : ICommandTransaction
{
    public Task LockInventoryProductsAsync(HouseholdId household, IEnumerable<Guid> productIds, CancellationToken ct) =>
        Task.CompletedTask;

    public Task<T> RunAsync<T>(Func<CancellationToken, Task<T>> execute, CancellationToken ct)
        where T : IResultOutcome => execute(ct);
}
