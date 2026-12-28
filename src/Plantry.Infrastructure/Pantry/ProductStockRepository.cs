using Plantry.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Plantry.Pantry.Domain;
using Plantry.SharedKernel;

namespace Plantry.Pantry.Infrastructure;

public sealed class ProductStockRepository(PlantryDbContext db, ILogger<ProductStockRepository>? logger = null) : IProductStockRepository
{
    public async Task<ProductStock?> FindForUpdateAsync(HouseholdId householdId, Guid productId, CancellationToken ct = default)
    {
        // The catalog row exists before first stock. Also lock existing lots so legacy stock
        // without a catalog row remains safe to edit. Re-read after waiting for the lock.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT id FROM catalog.products
            WHERE household_id = {householdId.Value} AND id = {productId}
            FOR NO KEY UPDATE
            """, ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT entry_id FROM inventory.lot
            WHERE household_id = {householdId.Value} AND product_id = {productId}
            ORDER BY entry_id FOR UPDATE
            """, ct);

        return await FindWithHistoryAsync(householdId, productId, ct);
    }

    public Task<ProductStock?> FindAsync(HouseholdId householdId, Guid productId, CancellationToken ct = default) =>
        db.ProductStocks
            .Include(p => p.Entries)
            .FirstOrDefaultAsync(p => p.HouseholdId == householdId && p.ProductId == productId, ct);

    public Task<ProductStock?> FindWithHistoryAsync(HouseholdId householdId, Guid productId, CancellationToken ct = default) =>
        db.ProductStocks
            .Include(p => p.Entries)
            .Include(p => p.Journal)
            .FirstOrDefaultAsync(p => p.HouseholdId == householdId && p.ProductId == productId, ct);

    public async Task<IReadOnlyList<ProductStock>> ListWithHistoryForProductsAsync(
        HouseholdId householdId, IEnumerable<Guid> productIds, CancellationToken ct = default)
    {
        var ids = productIds.Distinct().ToArray();
        if (ids.Length == 0)
            return [];

        return await db.ProductStocks
            .Where(p => p.HouseholdId == householdId && ids.Contains(p.ProductId))
            .Include(p => p.Entries)
            .Include(p => p.Journal)
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<ProductStock>> ListForProductsAsync(
        HouseholdId householdId, IEnumerable<Guid> productIds, CancellationToken ct)
    {
        var ids = productIds.Distinct().ToArray();
        if (ids.Length == 0) return [];
        return await db.ProductStocks.AsNoTracking()
            .Where(p => p.HouseholdId == householdId && ids.Contains(p.ProductId))
            .Include(p => p.Entries.Where(e => e.DepletedAt == null && e.Quantity > 0m))
            .ToListAsync(ct);
    }

    public Task<List<ProductStock>> ListForHouseholdAsync(HouseholdId householdId, CancellationToken ct = default) =>
        db.ProductStocks
            .Include(p => p.Entries)
            .Where(p => p.HouseholdId == householdId)
            .ToListAsync(ct);

    public async Task<IReadOnlySet<Guid>> ListProductIdsWithStockAsync(
        HouseholdId householdId, IEnumerable<Guid> productIds, CancellationToken ct = default)
    {
        var idList = productIds.ToList();
        var found = await db.StockEntries
            .Where(p => p.HouseholdId == householdId && idList.Contains(p.ProductId))
            .Select(p => p.ProductId)
            .Distinct()
            .ToListAsync(ct);
        return found.ToHashSet();
    }

    public Task<bool> AnyForHouseholdAsync(HouseholdId householdId, CancellationToken ct = default) =>
        db.StockEntries
            .AnyAsync(p => p.HouseholdId == householdId, ct);

    public Task AddAsync(ProductStock stock, CancellationToken ct = default)
    {
        db.AddStock(stock);
        return Task.CompletedTask;
    }

    public Task<bool> TryAddAndSaveAsync(ProductStock stock, CancellationToken ct = default) =>
        ExecuteInTransactionAsync(async token =>
        {
            if (await FindForUpdateAsync(stock.HouseholdId, stock.ProductId, token) is not null)
                return false;

            db.AddStock(stock);
            await db.SaveChangesAsync(token);
            return true;
        }, ct);

    public Task SaveChangesAsync(CancellationToken ct = default) =>
        db.SaveChangesAsync(ct);

    public void AfterCommit(Action notify) => db.AfterCommit(notify);

    public async Task<T> ExecuteInTransactionAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct = default)
    {
        // A cook owns the transaction and therefore all locks and saves until its final result.
        if (db.Database.CurrentTransaction is not null)
            return await work(ct);

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        T result;
        try
        {
            result = await work(ct);
        }
        catch
        {
            // Best-effort: never let a failure inside RollbackAsync itself (a cancelled ct mid-
            // ROLLBACK, a broken connection) replace the real exception the caller needs to see —
            // that would silently turn "the delegate failed" into "the rollback failed" (plantry-bxzh
            // FIX pass 1). The `await using var tx` disposal below still rolls back without a token
            // if this best-effort attempt could not.
            try { await tx.RollbackAsync(ct); }
            catch (Exception rollbackEx)
            {
                logger?.LogWarning(rollbackEx,
                    "Transaction rollback failed while unwinding a failed ExecuteInTransactionAsync delegate; rethrowing the original exception.");
            }
            throw;
        }

        // Commands return Result/Result<T> failures rather than throwing, so a write that
        // flushed inside the delegate before the failure was detected must not be committed —
        // otherwise the caller sees an error while a partial effect is left durable
        // (plantry-bxzh). RollbackAsync is a no-op if nothing was actually written.
        if (result is IResultOutcome { IsFailure: true })
        {
            await tx.RollbackAsync(ct);
            return result;
        }

        await tx.CommitAsync(ct);
        return result;
    }
}
