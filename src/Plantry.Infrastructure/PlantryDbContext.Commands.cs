using Microsoft.EntityFrameworkCore;
using Plantry.SharedKernel;

namespace Plantry.Infrastructure;

public sealed partial class PlantryDbContext : ICommandTransaction
{
    private List<Action>? _afterCommit;

    internal void AfterCommit(Action action)
    {
        if (_afterCommit is { } pending) pending.Add(action);
        else action();
    }

    public async Task LockInventoryProductsAsync(HouseholdId household, IEnumerable<Guid> productIds, CancellationToken ct)
    {
        if (Database.CurrentTransaction is null)
            throw new InvalidOperationException("Inventory locks require a transaction.");

        var ids = productIds.Distinct().ToArray();
        if (ids.Length == 0) return;

        // PostgreSQL orders the catalog rows before locking them. The same ordering
        // applies to receipts, cooks and individual stock commands.
        await Database.ExecuteSqlInterpolatedAsync($"""
            SELECT id FROM catalog.products
            WHERE household_id = {household.Value} AND id = ANY({ids})
            ORDER BY id FOR NO KEY UPDATE
            """, ct);
    }

    public async Task<T> RunAsync<T>(Func<CancellationToken, Task<T>> execute, CancellationToken ct)
        where T : IResultOutcome
    {
        // A command owns its writes. Never silently flush or discard another operation's work.
        if (ChangeTracker.HasChanges() || Database.CurrentTransaction is not null)
            throw new InvalidOperationException("A command requires a clean unit of work.");

        // The manual purchase or a previous read may have loaded a now stale session.
        // Start with a clean identity map so the locking read sees the winning commit.
        ChangeTracker.Clear();
        await using var transaction = await Database.BeginTransactionAsync(ct);
        var notifications = new List<Action>();
        _afterCommit = notifications;
        try
        {
            var result = await execute(ct);
            ct.ThrowIfCancellationRequested();
            if (result.IsFailure)
                return result; // disposal rolls back even if the caller cancelled

            await transaction.CommitAsync(ct);
            foreach (var notify in notifications) notify();
            return result;
        }
        finally
        {
            _afterCommit = null;
            // Saves inside the command can have advanced tracked versions even on rollback.
            ChangeTracker.Clear();
        }
    }
}
