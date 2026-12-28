namespace Plantry.SharedKernel;

/// <summary>Runs one user command. Only a successful result commits its writes.</summary>
public interface ICommandTransaction
{
    /// <summary>Acquire inventory locks for all existing products before applying a batch in user order.</summary>
    Task LockInventoryProductsAsync(HouseholdId household, IEnumerable<Guid> productIds, CancellationToken ct);

    Task<T> RunAsync<T>(Func<CancellationToken, Task<T>> execute, CancellationToken ct)
        where T : IResultOutcome;
}

/// <summary>
/// Report successful saves immediately outside a command. During a command, publish only
/// after the outer transaction commits and discard notifications on rollback.
/// </summary>
public interface ICommitNotifications
{
    void AfterCommit(Action notify) => notify();
}
