using Plantry.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Plantry.Pantry.Application;

namespace Plantry.Pantry.Infrastructure;

/// <summary>Purchase occasions for the current household. An Intake session can
/// introduce several lines and Lots of the same product in a single purchase.</summary>
public sealed class PurchaseJournalReader(PlantryDbContext db) : IPurchaseJournalReader
{
    private sealed record PurchaseOccasion(Guid ProductId, DateTimeOffset OccurredAt);

    // The allocation is authoritative for a linked purchase. Earlier Intake
    // movements may carry only a line reference. Keep unlinked movements
    // independent rather than guessing an occasion from their timestamp.
    private IQueryable<PurchaseOccasion> Purchases() =>
        db.Database.SqlQuery<PurchaseOccasion>($"""
            SELECT m.product_id AS "ProductId", min(m.occurred_at) AS "OccurredAt"
            FROM inventory.stock_journal_entry m
            LEFT JOIN intake.purchase_allocation a
              ON a.household_id = m.household_id AND a.product_id = m.product_id
             AND a.allocation_id = m.allocation_id
            LEFT JOIN intake.import_line l
              ON l.household_id = m.household_id
             AND l.line_id = CASE WHEN m.allocation_id IS NOT NULL THEN a.line_id
                                  WHEN m.source_type = 'Intake' THEN m.source_ref END
             AND coalesce(l.product_id, l.created_product_id) = m.product_id
            WHERE m.household_id = {db.CurrentHouseholdId}
              AND m.kind = 'Movement' AND m.reason = 'Purchase'
              AND l.association_flagged IS NOT TRUE
            GROUP BY m.household_id, m.product_id, l.session_id,
                     CASE WHEN l.session_id IS NULL THEN m.journal_id END
            """);

    public async Task<IReadOnlyDictionary<Guid, int>> CountPurchasesSinceAsync(
        DateTimeOffset since, CancellationToken ct = default)
    {
        var counts = await Purchases()
            .Where(j => j.OccurredAt >= since)
            .GroupBy(j => j.ProductId)
            .Select(g => new { ProductId = g.Key, Count = g.Count() })
            .ToListAsync(ct);

        return counts.ToDictionary(r => r.ProductId, r => r.Count);
    }

    public async Task<IReadOnlyDictionary<Guid, IReadOnlyList<DateTimeOffset>>> PurchaseDatesForProductsAsync(
        IEnumerable<Guid> productIds, CancellationToken ct = default)
    {
        var idList = productIds.Distinct().ToList();
        if (idList.Count == 0)
            return new Dictionary<Guid, IReadOnlyList<DateTimeOffset>>();

        var rows = await Purchases()
            .Where(j => idList.Contains(j.ProductId))
            .OrderBy(j => j.OccurredAt)
            .Select(j => new { j.ProductId, j.OccurredAt })
            .ToListAsync(ct);

        return rows
            .GroupBy(r => r.ProductId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<DateTimeOffset>)g.Select(r => r.OccurredAt).ToList());
    }
}
