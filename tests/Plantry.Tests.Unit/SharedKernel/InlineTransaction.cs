using Plantry.SharedKernel;

namespace Plantry.Tests.Unit;

/// <summary>Only for in-memory ports. Rollback is exercised with PostgreSQL in integration tests.</summary>
internal sealed class InlineTransaction : ICommandTransaction
{
    public Task<T> RunAsync<T>(Func<CancellationToken, Task<T>> execute, CancellationToken ct)
        where T : IResultOutcome => execute(ct);
}
