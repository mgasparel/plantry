using Plantry.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;
using Plantry.Intake.Domain;
using Plantry.Pantry.Domain;
using Plantry.SharedKernel;

namespace Plantry.Intake.Infrastructure;

public sealed class ImportSessionRepository(PlantryDbContext db, ILogger<ImportSessionRepository>? logger = null) : IImportSessionRepository
{
    public async Task<Guid?> MatchStoreAsync(HouseholdId household, string? merchant, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(merchant) || household.Value != db.CurrentHouseholdId)
            return null;
        var store = await db.Stores.AsNoTracking()
            .Where(s => s.HouseholdId == household && s.ArchivedAt == null && s.Name == merchant)
            .SingleOrDefaultAsync(ct);
        return store?.Id.Value;
    }

    public async Task<IReadOnlyList<StoreItemEvidence>> StoreItemsAsync(HouseholdId household, Guid storeId,
        string[] descriptions, string[] identifiers, CancellationToken ct)
    {
        if (household.Value != db.CurrentHouseholdId || descriptions.Length + identifiers.Length == 0)
            return [];
        return await db.Database.SqlQuery<StoreItemEvidence>($"""
            SELECT DISTINCT l.observed_description AS "Description", l.item_identifier AS "Identifier",
                   p.id AS "ProductId", l.association_flagged AS "Flagged"
            FROM intake.import_line l
            JOIN intake.import_session s ON s.household_id = l.household_id AND s.session_id = l.session_id
            JOIN catalog.products p ON p.household_id = l.household_id
                AND p.id = COALESCE(l.product_id, l.created_product_id)
            WHERE l.household_id = {household.Value} AND s.effective_store_id = {storeId}
              AND s.source_type = 'Receipt' AND s.status = 'Committed' AND l.status = 'Committed'
              AND l.journal_id IS NOT NULL AND l.observed_description IS NOT NULL
              AND (l.association_flagged OR (l.store_item_approved AND p.archived_at IS NULL AND NOT p.has_variants))
              AND (l.observed_description = ANY({descriptions}) OR l.item_identifier = ANY({identifiers}))
            """).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<PackEvidence>> PacksAsync(HouseholdId household, Guid[] products, CancellationToken ct)
    {
        if (household.Value != db.CurrentHouseholdId || products.Length == 0)
            return [];
        return await db.Database.SqlQuery<PackEvidence>($"""
            SELECT DISTINCT p.id AS "ProductId", p.default_unit_id AS "UnitId", facts.size AS "UnitsPerCase"
            FROM catalog.products p
            JOIN catalog.units u ON u.household_id = p.household_id AND u.id = p.default_unit_id
            LEFT JOIN (
                SELECT l.household_id, COALESCE(l.product_id, l.created_product_id) AS product_id,
                       l.unit_id, l.approved_per_case AS size
                FROM intake.import_line l
                JOIN intake.import_session s ON s.household_id = l.household_id AND s.session_id = l.session_id
                WHERE l.household_id = {household.Value} AND s.source_type = 'Receipt'
                  AND s.status = 'Committed' AND l.status = 'Committed' AND l.journal_id IS NOT NULL
                  AND NOT l.association_flagged AND l.approved_per_case > 0
                  AND COALESCE(l.product_id, l.created_product_id) = ANY({products})
            ) facts ON facts.household_id = p.household_id AND facts.product_id = p.id
                AND facts.unit_id = p.default_unit_id
            WHERE p.household_id = {household.Value} AND p.id = ANY({products})
              AND p.archived_at IS NULL AND NOT p.has_variants AND u.dimension = 'count'
            """).ToListAsync(ct);
    }

    private sealed record CountProduct(Guid ProductId, Guid UnitId);
    private sealed record PurchaseCount(Guid ProductId, decimal Mass, decimal Count);

    public async Task<IReadOnlyDictionary<Guid, MeasuredCount>> SuggestCountsAsync(
        HouseholdId household, IReadOnlyCollection<MeasuredSale> sales, CancellationToken ct)
    {
        var suggestions = new Dictionary<Guid, MeasuredCount>();
        if (sales.Count == 0 || household.Value != db.CurrentHouseholdId)
            return suggestions;

        var ids = sales.Select(sale => sale.ProductId).Distinct().ToArray();
        var products = await db.Database.SqlQuery<CountProduct>($"""
            SELECT p.id AS "ProductId", p.default_unit_id AS "UnitId"
            FROM catalog.products p
            JOIN catalog.units u ON u.household_id = p.household_id AND u.id = p.default_unit_id
            WHERE p.household_id = {household.Value} AND p.id = ANY({ids})
              AND p.archived_at IS NULL AND NOT p.has_variants AND u.dimension = 'count'
            """).ToDictionaryAsync(product => product.ProductId, ct);
        if (products.Count == 0)
            return suggestions;

        var units = await db.Units.AsNoTracking().Where(u => u.HouseholdId == household).ToListAsync(ct);
        var massUnits = units.Where(u => u.Dimension == Dimension.Mass)
            .GroupBy(u => u.Code, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.Single(), StringComparer.OrdinalIgnoreCase);
        var conversions = await db.Database.SqlQuery<ConfirmedFactor>($"""
            SELECT product_id AS "ProductId", from_unit_id AS "FromId", to_unit_id AS "ToId", factor AS "Factor"
            FROM catalog.product_conversions
            WHERE household_id = {household.Value} AND product_id = ANY({ids}) AND source = 'user_confirmed'
            ORDER BY from_unit_id, to_unit_id
            """).ToListAsync(ct);
        var factors = conversions.ToLookup(c => c.ProductId,
            c => new UnitConverter.ConversionShape(c.FromId, c.ToId, c.Factor));
        var unitShapes = units.Select(u => new UnitConverter.UnitShape(u.Id.Value, u.Dimension, u.FactorToBase)).ToList();
        var remaining = new List<(MeasuredSale Sale, decimal Mass)>();
        foreach (var sale in sales)
        {
            if (!products.TryGetValue(sale.ProductId, out var product))
                continue;
            if (!massUnits.TryGetValue(sale.UnitLabel, out var massUnit))
            {
                suggestions[sale.LineId] = new(sale.ProductId, product.UnitId, CountSource.Required, null);
                continue;
            }

            var converted = UnitConverter.Convert(sale.Weight, massUnit.Id.Value, product.UnitId,
                unitShapes, factors[sale.ProductId].ToList());
            if (converted.IsSuccess)
            {
                suggestions[sale.LineId] = new(sale.ProductId, product.UnitId, CountSource.ConfirmedConversion,
                    MeasuredCount.WholeCount(converted.Value), sale.Weight * massUnit.FactorToBase, converted.Value);
            }
            else
                remaining.Add((sale, sale.Weight * massUnit.FactorToBase));
        }
        if (remaining.Count == 0)
            return suggestions;

        var history = await LatestCounts(household, remaining.Select(r => r.Sale.ProductId).Distinct().ToArray())
            .ToListAsync(ct);
        var windows = history.ToLookup(row => row.ProductId);
        foreach (var (sale, mass) in remaining)
        {
            var window = windows[sale.ProductId];
            var unitId = products[sale.ProductId].UnitId;
            var fallback = sale.AiCount is { } count ? MeasuredCount.WholeCount(count) : null;
            suggestions[sale.LineId] = window.Any()
                ? MeasuredCount.FromHistory(sale, unitId, mass, window.Sum(row => row.Mass),
                    window.Sum(row => row.Count), window.Count())
                : new(sale.ProductId, unitId, fallback.HasValue ? CountSource.Ai : CountSource.Required, fallback);
        }
        return suggestions;
    }

    private sealed record ConfirmedFactor(Guid ProductId, Guid FromId, Guid ToId, decimal Factor);

    // Filter the current facts before ranking. A correction stays at the original purchase date.
    private IQueryable<PurchaseCount> LatestCounts(HouseholdId household, Guid[] ids) =>
        db.Database.SqlQuery<PurchaseCount>($"""
            SELECT product_id AS "ProductId", mass AS "Mass", quantity AS "Count"
            FROM (
                SELECT p.id AS product_id, l.receipt_weight * u.factor_to_base AS mass,
                       COALESCE(l.amended_quantity, l.quantity) AS quantity,
                       ROW_NUMBER() OVER (
                           PARTITION BY p.id
                           ORDER BY COALESCE(s.purchase_date, (s.committed_at AT TIME ZONE 'UTC')::date) DESC,
                                    s.purchase_time DESC NULLS LAST, s.committed_at DESC, l.line_id DESC
                       ) AS position
                FROM intake.import_line l
                JOIN intake.import_session s ON s.household_id = l.household_id AND s.session_id = l.session_id
                JOIN catalog.products p ON p.household_id = l.household_id
                    AND p.id = COALESCE(l.product_id, l.created_product_id) AND p.default_unit_id = l.unit_id
                JOIN catalog.units u ON u.household_id = l.household_id AND u.id = l.receipt_weight_unit_id
                WHERE l.household_id = {household.Value} AND p.id = ANY({ids})
                  AND s.status = 'Committed' AND l.status = 'Committed' AND l.journal_id IS NOT NULL
                  AND NOT l.association_flagged AND l.receipt_weight > 0 AND u.dimension = 'mass'
                  AND u.factor_to_base > 0 AND COALESCE(l.amended_quantity, l.quantity) > 0
                  AND (l.count_corrected OR (l.amended_quantity IS NULL AND l.quantity_entered))
            ) eligible
            WHERE position <= 5
            """);

    public async Task AddAsync(ImportSession session, CancellationToken ct = default) =>
        await db.ImportSessions.AddAsync(session, ct);

    public async Task<bool> TryInsertManualAsync(ImportSession session, CancellationToken ct)
    {
        await AddAsync(session, ct);
        try
        {
            await SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "PK_import_session" })
        {
            logger?.LogWarning(ex, "Manual purchase insert collided for session {SessionId}: {ErrorCode}.",
                session.Id.Value, "Intake.ConcurrentInsert");
            // The caller rolls back this attempt and rereads under its household filter.
            return false;
        }
    }

    public async Task AddReceiptAsync(ImportReceipt receipt, CancellationToken ct = default) =>
        await db.ImportReceipts.AddAsync(receipt, ct);

    public Task<ImportSession?> FindAsync(ImportSessionId sessionId, CancellationToken ct = default) =>
        db.ImportSessions
            .Include(s => s.Lines).ThenInclude(l => l.Allocations)
            .Include(s => s.StagedProducts)
            .FirstOrDefaultAsync(s => s.Id == sessionId, ct);

    public async Task<ImportSession?> FindForCommitAsync(HouseholdId household, ImportSessionId id, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Session commits require a transaction.");

        // Take the lock first. Load children in a separate statement so a concurrent winner's
        // line references and aliases are visible as well as its final session status.
        var locked = await db.ImportSessions
            .FromSql($"SELECT * FROM intake.import_session WHERE household_id = {household.Value} AND session_id = {id.Value} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        return locked is null ? null : await FindAsync(id, ct);
    }

    // Receipt is kept off the hot path — load only on demand.
    public Task<ImportReceipt?> FindReceiptAsync(ImportSessionId sessionId, CancellationToken ct = default) =>
        db.ImportReceipts.FirstOrDefaultAsync(r => r.Id == sessionId, ct);

    public async Task<Result> SaveReviewAsync(CancellationToken ct)
    {
        try
        {
            await SaveChangesAsync(ct);
            return Result.Success();
        }
        catch (DbUpdateConcurrencyException ex)
        {
            var sessionId = ex.Entries.Select(e => e.Entity).OfType<ImportSession>().FirstOrDefault()?.Id.Value;
            logger?.LogWarning(ex, "Review save rejected for session {SessionId}. Error: {ErrorCode}.",
                sessionId, ImportSession.StaleReview.Code);
            // The session token or Ready status changed after validation. EF rolled back the graph.
            return ImportSession.StaleReview;
        }
    }

    public async Task SaveChangesAsync(CancellationToken ct = default)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (IsStagedProductNameConflict(ex))
        {
            // PostgreSQL has rolled back this SaveChanges transaction, but EF still tracks the losing
            // Added alias and the line mutation. Clear them before ConfirmLineAsNewCommand reloads the
            // winner through this repository; otherwise FindAsync would return the stale failed graph.
            var sessionIds = db.ChangeTracker.Entries<StagedProduct>()
                .Where(e => e.State == EntityState.Added)
                .Select(e => e.Entity.SessionId)
                .ToHashSet();
            foreach (var entry in db.ChangeTracker.Entries().Where(e => e.Entity switch
            {
                StagedProduct product => sessionIds.Contains(product.SessionId),
                ImportLine line => sessionIds.Contains(line.SessionId),
                ImportSession session => sessionIds.Contains(session.Id),
                _ => false
            }).ToList())
                entry.State = EntityState.Detached;
            throw new StagedProductNameConflictException(ex);
        }
    }

    private static bool IsStagedProductNameConflict(DbUpdateException exception) =>
        exception.InnerException is PostgresException postgres &&
        postgres.SqlState == PostgresErrorCodes.UniqueViolation &&
        string.Equals(
            postgres.ConstraintName,
            StagedProduct.NormalizedNameUniqueIndexName,
            StringComparison.Ordinal);

    public Task<List<ImportSession>> ListPendingAsync(HouseholdId householdId, CancellationToken ct = default) =>
        db.ImportSessions
            .Include(s => s.Lines).ThenInclude(l => l.Allocations)
            .Include(s => s.StagedProducts)
            .Where(s => s.HouseholdId == householdId && s.Status == ImportStatus.Ready)
            .ToListAsync(ct);

    public Task<bool> HasPendingAsync(HouseholdId householdId, CancellationToken ct = default) =>
        db.ImportSessions
            .AnyAsync(s => s.HouseholdId == householdId && s.Status == ImportStatus.Ready, ct);

    public Task<List<ImportSession>> ListRecentAsync(HouseholdId householdId, int take = 10, CancellationToken ct = default) =>
        db.ImportSessions
            .Include(s => s.Lines)
            .Where(s => s.HouseholdId == householdId &&
                        (s.Status == ImportStatus.Ready ||
                         s.Status == ImportStatus.Committed ||
                         s.Status == ImportStatus.Failed))
            .OrderByDescending(s => s.CreatedAt)
            .Take(take)
            .ToListAsync(ct);

    // No .Include(Lines): the monthly stats read only session-level columns (Status, CreatedAt,
    // CommittedAt, ParsedAt, Total), so keep the lines off the query. The CreatedAt-OR-CommittedAt
    // union window is applied in SQL; status/null semantics are applied by the query.
    public Task<List<ImportSession>> ListInMonthWindowAsync(
        HouseholdId householdId,
        DateTimeOffset windowStart,
        DateTimeOffset windowEnd,
        CancellationToken ct = default)
    {
        // Normalize the window bounds to UTC before they become SQL parameters. Npgsql rejects a
        // DateTimeOffset with a non-UTC offset when writing to 'timestamp with time zone' (it throws
        // "only offset 0 (UTC) is supported"). Callers compute the month window in server-local time
        // (GetMonthlyIntakeStatsQuery uses clock.LocalNow()), so the offset is non-zero off
        // UTC machines. ToUniversalTime() preserves the exact instant, so the comparison is unchanged.
        var startUtc = windowStart.ToUniversalTime();
        var endUtc = windowEnd.ToUniversalTime();
        return db.ImportSessions
            .Where(s => s.HouseholdId == householdId &&
                        ((s.CreatedAt >= startUtc && s.CreatedAt <= endUtc) ||
                         (s.CommittedAt != null &&
                          s.CommittedAt >= startUtc && s.CommittedAt <= endUtc)))
            .ToListAsync(ct);
    }

    // Every status but Parsing (a live upload, never a completed history entry) — includes Discarded,
    // which ListRecentAsync deliberately excludes (receipt-intake-history.md H5: the history is a truthful
    // log of every scan, so a discarded session stays visible, just muted/unlinked at render time).
    public Task<List<ImportSession>> ListHistoryPageAsync(
        HouseholdId householdId, DateTimeOffset? beforeCreatedAt, int take, CancellationToken ct = default) =>
        db.ImportSessions
            .Include(s => s.Lines)
            .Where(s => s.HouseholdId == householdId &&
                        s.Status != ImportStatus.Parsing &&
                        (beforeCreatedAt == null || s.CreatedAt < beforeCreatedAt))
            .OrderByDescending(s => s.CreatedAt)
            .Take(take)
            .ToListAsync(ct);

    // Precise Committed-only, Total-only projection (plantry-bb7p) — no .Include(Lines), same economy as
    // ListInMonthWindowAsync above; overrides the interface's over-fetch-and-filter default.
    public async Task<IReadOnlyList<decimal>> ListRecentCommittedTotalsAsync(
        HouseholdId householdId, int take, CancellationToken ct = default) =>
        await db.ImportSessions
            .Where(s => s.HouseholdId == householdId &&
                        s.Status == ImportStatus.Committed &&
                        s.Total != null)
            .OrderByDescending(s => s.CommittedAt)
            .Take(take)
            .Select(s => s.Total!.Value)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<ImportLineProvenanceRow>> FindLinesForProvenanceAsync(
        HouseholdId householdId, IReadOnlyCollection<Guid> movementIds, CancellationToken ct = default)
    {
        if (movementIds.Count == 0 || householdId.Value != db.CurrentHouseholdId)
            return [];

        // Purchase identity comes from the movement's allocation. A checkpoint is a lot
        // ID and a source reference alone can be ambiguous. Amendments own their line reference.
        return await db.Database.SqlQuery<ImportLineProvenanceRow>($"""
            SELECT l.line_id AS "ImportLineId", s.session_id AS "SessionId", m.journal_id AS "MovementId",
                   s.merchant_text AS "MerchantText", s.purchase_date AS "PurchaseDate",
                   s.created_at AS "SessionCreatedAt"
            FROM inventory.stock_journal_entry m
            LEFT JOIN intake.purchase_allocation a
              ON a.household_id = m.household_id AND a.product_id = m.product_id
             AND a.allocation_id = m.allocation_id
            JOIN intake.import_line l ON l.household_id = m.household_id
             AND l.line_id = CASE WHEN m.reason = 'Purchase' THEN a.line_id
                                  WHEN m.source_type = 'Intake' THEN m.source_ref END
             AND coalesce(l.product_id, l.created_product_id) = m.product_id
            JOIN intake.import_session s ON s.household_id = l.household_id AND s.session_id = l.session_id
            WHERE m.household_id = {householdId.Value} AND m.journal_id = ANY({movementIds.ToArray()})
              AND m.kind = 'Movement' AND l.status = 'Committed'
            """).ToListAsync(ct);
    }

    public Task<ImportLine?> FindLineAsync(HouseholdId householdId, ImportLineId lineId, CancellationToken ct = default) =>
        db.ImportLines.Include(l => l.Allocations).FirstOrDefaultAsync(l => l.HouseholdId == householdId && l.Id == lineId, ct);

    public async Task<Guid?> FindOwnedPriceAsync(ImportLine line, Guid productId, Guid saleUnitId, CancellationToken ct)
    {
        if (line.HouseholdId.Value != db.CurrentHouseholdId || line.PriceObservationId is not { } observationId)
            return null;

        var householdId = line.HouseholdId.Value;
        // Follow the requested chain, then walk back to every possible claimant.
        // UNION deduplicates IDs, including in a malformed cycle with no live tail.
        return await db.Database.SqlQuery<Guid?>($"""
            WITH RECURSIVE chain(id) AS (
                SELECT i.price_observation_id
                FROM intake.import_line i
                WHERE i.household_id = {householdId} AND i.line_id = {line.Id.Value}
                  AND i.status = 'Committed' AND i.price_observation_id = {observationId}
                UNION
                SELECT p.superseded_by_id FROM chain c
                JOIN pricing.price_observation p ON p.household_id = {householdId} AND p.observation_id = c.id
                WHERE p.superseded_by_id IS NOT NULL
            ), ancestors(id) AS (
                SELECT id FROM chain
                UNION
                SELECT p.observation_id FROM ancestors a
                JOIN pricing.price_observation p ON p.household_id = {householdId} AND p.superseded_by_id = a.id
            )
            SELECT live.observation_id AS "Value"
            FROM chain c
            JOIN pricing.price_observation live ON live.household_id = {householdId} AND live.observation_id = c.id
            WHERE live.superseded_by_id IS NULL
              AND NOT EXISTS (
                  SELECT FROM chain target
                  JOIN pricing.price_observation p ON p.household_id = {householdId} AND p.observation_id = target.id
                  WHERE p.source <> 'Purchase' OR p.source_ref IS DISTINCT FROM {line.SessionId.Value}
                     OR p.product_id <> {productId} OR p.unit_id <> {saleUnitId}
              )
              AND NOT EXISTS (
                  SELECT FROM intake.import_line other
                  JOIN ancestors a ON a.id = other.price_observation_id
                  WHERE other.household_id = {householdId} AND other.line_id <> {line.Id.Value}
              )
            """).SingleOrDefaultAsync(ct);
    }

    public Task<ImportLine?> FindCommittedLineByJournalIdAsync(
        HouseholdId householdId, Guid journalId, CancellationToken ct = default) =>
        db.ImportLines.FirstOrDefaultAsync(
            l => l.HouseholdId == householdId && l.Status == LineStatus.Committed && l.JournalId == journalId
                && l.StockRestriction == null, ct);

    public async Task<IReadOnlyDictionary<Guid, Guid>> FindCommittedLineIdsByJournalIdsAsync(
        HouseholdId householdId, IReadOnlyCollection<Guid> journalIds, CancellationToken ct = default)
    {
        if (journalIds.Count == 0)
            return new Dictionary<Guid, Guid>();

        var wanted = journalIds.ToHashSet();
        var rows = await db.ImportLines
            .Where(l => l.HouseholdId == householdId && l.Status == LineStatus.Committed &&
                        l.StockRestriction == null && l.JournalId != null && wanted.Contains(l.JournalId.Value))
            .Select(l => new { l.Id, JournalId = l.JournalId!.Value })
            .ToListAsync(ct);

        return rows.GroupBy(r => r.JournalId)
            .Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.Single().Id.Value);
    }
}
