using Plantry.SharedKernel;

namespace Plantry.Intake.Domain;

/// <summary>History chip for a movement with a proven receipt line.</summary>
public sealed record ImportLineProvenanceRow(
    Guid ImportLineId,
    Guid SessionId,
    Guid MovementId,
    string? MerchantText,
    DateOnly? PurchaseDate,
    DateTimeOffset SessionCreatedAt);

public interface IImportSessionRepository
{
    Task<Guid?> MatchStoreAsync(HouseholdId household, string? merchant, CancellationToken ct) =>
        Task.FromResult<Guid?>(null);

    Task<IReadOnlyList<StoreItemEvidence>> StoreItemsAsync(HouseholdId household, Guid storeId,
        string[] descriptions, string[] identifiers, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<StoreItemEvidence>>([]);

    Task<IReadOnlyList<PackEvidence>> PacksAsync(HouseholdId household, Guid[] products, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<PackEvidence>>([]);

    Task<IReadOnlyDictionary<Guid, MeasuredCount>> SuggestCountsAsync(
        HouseholdId household, IReadOnlyCollection<MeasuredSale> sales, CancellationToken ct);

    /// <summary>Serialize commits and read the current review after acquiring the session lock.</summary>
    Task<ImportSession?> FindForCommitAsync(HouseholdId household, ImportSessionId id, CancellationToken ct) =>
        FindAsync(id, ct);

    Task AddAsync(ImportSession session, CancellationToken ct = default);
    /// <summary>False when a competing request already inserted this session ID.</summary>
    async Task<bool> TryInsertManualAsync(ImportSession session, CancellationToken ct)
    {
        await AddAsync(session, ct);
        await SaveChangesAsync(ct);
        return true;
    }

    Task AddReceiptAsync(ImportReceipt receipt, CancellationToken ct = default);
    Task<ImportSession?> FindAsync(ImportSessionId sessionId, CancellationToken ct = default);
    Task<ImportReceipt?> FindReceiptAsync(ImportSessionId sessionId, CancellationToken ct = default);
    Task SaveChangesAsync(CancellationToken ct = default);
    async Task<Result> SaveReviewAsync(CancellationToken ct)
    {
        await SaveChangesAsync(ct);
        return Result.Success();
    }
    Task<List<ImportSession>> ListPendingAsync(HouseholdId householdId, CancellationToken ct = default);

    /// <summary>
    /// Returns true if the household has at least one pending (Ready) import session — used for
    /// the Today-page cold-start check to avoid materializing the full pending list.
    /// </summary>
    Task<bool> HasPendingAsync(HouseholdId householdId, CancellationToken ct = default);

    /// <summary>
    /// Returns the most recent <paramref name="take"/> sessions for the household across all
    /// terminal and in-progress statuses (Ready, Committed, Failed), ordered newest first.
    /// Excludes Parsing and Discarded sessions.
    /// </summary>
    Task<List<ImportSession>> ListRecentAsync(HouseholdId householdId, int take = 10, CancellationToken ct = default);

    /// <summary>
    /// Returns every session for the household whose <see cref="ImportSession.CreatedAt"/> OR
    /// <see cref="ImportSession.CommittedAt"/> falls within the inclusive window
    /// [<paramref name="windowStart"/>, <paramref name="windowEnd"/>]. The union of the two date
    /// columns is deliberate: a session created before the window but committed inside it still
    /// contributes to committed-based aggregates, while a session created inside the window counts
    /// as a scan even if never committed. No status filtering is applied here — callers decide which
    /// statuses to include so the semantics stay testable outside the database.
    /// </summary>
    Task<List<ImportSession>> ListInMonthWindowAsync(
        HouseholdId householdId,
        DateTimeOffset windowStart,
        DateTimeOffset windowEnd,
        CancellationToken ct = default);

    /// <summary>
    /// Returns one page of history rows (receipt-intake-history.md H5/H6) for the household — every status
    /// except <see cref="ImportStatus.Parsing"/> (a live upload has no place in a completed history),
    /// newest-scan-first (<see cref="ImportSession.CreatedAt"/> descending), with <see cref="ImportSession.Lines"/>
    /// eagerly loaded so the query layer can project item counts/totals. When <paramref name="beforeCreatedAt"/>
    /// is supplied, only sessions scanned strictly before that instant are returned (the "Show earlier"
    /// cursor). Paging is keyed on the indexed <c>created_at</c> column rather than the displayed
    /// purchase-date label — in the overwhelming common case (a receipt scanned the day of the purchase)
    /// the two coincide; a receipt scanned well after the fact may display under a slightly different
    /// month header than its scan-order position in the page. A page shorter than <paramref name="take"/>
    /// means there is nothing earlier.
    /// </summary>
    Task<List<ImportSession>> ListHistoryPageAsync(
        HouseholdId householdId,
        DateTimeOffset? beforeCreatedAt,
        int take,
        CancellationToken ct = default);

    /// <summary>Resolve purchase movements through allocations and other Intake actions through their source references.</summary>
    Task<IReadOnlyList<ImportLineProvenanceRow>> FindLinesForProvenanceAsync(
        HouseholdId householdId,
        IReadOnlyCollection<Guid> movementIds,
        CancellationToken ct = default);

    /// <summary>
    /// Loads one <see cref="ImportLine"/> directly by its own id, household-scoped (ADR-023
    /// <c>AmendCommittedLineCommand</c>) — the line is its own EF-mapped root table
    /// (<c>intake.import_line</c>), so this does not require loading the owning <see cref="ImportSession"/>.
    /// The returned entity is tracked by the same context as <see cref="SaveChangesAsync"/>, so a caller
    /// that mutates it (e.g. <see cref="ImportLine.MarkAmended"/>) can save through this repository.
    /// </summary>
    Task<ImportLine?> FindLineAsync(HouseholdId householdId, ImportLineId lineId, CancellationToken ct = default);

    /// <summary>Resolve a live, exclusive receipt price after checking every linked observation.</summary>
    Task<Guid?> FindOwnedPriceAsync(ImportLine line, Guid productId, Guid saleUnitId, CancellationToken ct) =>
        Task.FromResult<Guid?>(null);

    /// <summary>
    /// Reverse-lookup read for the web layer (ADR-023 §6, ADR-021 cross-schema read model): resolves the
    /// committed <see cref="ImportLine"/> whose own <see cref="ImportLine.JournalId"/> column equals
    /// <paramref name="journalId"/> — the value <c>CommitSessionCommand</c> stamped via
    /// <see cref="ImportLine.MarkCommitted"/> for the lot the line's purchase created. A Pantry Product
    /// Detail History row resolves to this line to render the "Amend" action and its eligibility.
    /// Household-scoped; returns null when no committed line matches (a non-intake or manually-added lot).
    /// </summary>
    Task<ImportLine?> FindCommittedLineByJournalIdAsync(
        HouseholdId householdId, Guid journalId, CancellationToken ct = default);

    /// <summary>
    /// Trailing basket totals for the household's most recently <b>committed</b> sessions (plantry-bb7p
    /// Intake-review trip context: "this basket vs your average"), newest-first, capped at
    /// <paramref name="take"/>, lean-projected to just <see cref="ImportSession.Total"/> — no <c>Lines</c>
    /// include, since the caller only ever averages the totals. A session with a null <c>Total</c> is
    /// excluded rather than treated as zero (a session that committed with an unknown total shouldn't drag
    /// the average toward zero).
    ///
    /// <para>Default implementation reuses <see cref="ListRecentAsync"/> (same fallback-for-fakes
    /// precedent as <see cref="FindCommittedLineIdsByJournalIdsAsync"/>) and over-fetches by 4x before
    /// filtering to Committed, since <see cref="ListRecentAsync"/> mixes Ready/Committed/Failed — a test
    /// double built against the default rarely has more than a handful of seeded sessions, so exactness
    /// here doesn't matter; the EF repository overrides this with a precise, Committed-only query.</para>
    /// </summary>
    async Task<IReadOnlyList<decimal>> ListRecentCommittedTotalsAsync(
        HouseholdId householdId, int take, CancellationToken ct = default)
    {
        var sessions = await ListRecentAsync(householdId, take: take * 4, ct: ct);
        return sessions
            .Where(s => s.Status == ImportStatus.Committed && s.Total is not null)
            .OrderByDescending(s => s.CommittedAt)
            .Take(take)
            .Select(s => s.Total!.Value)
            .ToList();
    }

    /// <summary>
    /// Batch form of <see cref="FindCommittedLineByJournalIdAsync"/> (ADR-023 §6) — the Pantry Product
    /// Detail History grid's render pass needs to know, for every Purchase row on the page in one shot,
    /// whether it earns the "Amend" action, rather than issuing one query per row. Returns each matched
    /// journalId mapped to its committed line's own id; a journalId with no committed line is simply
    /// absent from the result (mirrors <see cref="FindCommittedLineByJournalIdAsync"/>'s null-means-
    /// unresolvable semantics).
    ///
    /// <para>Default implementation loops <see cref="FindCommittedLineByJournalIdAsync"/> per id, so
    /// existing test doubles need not reimplement it (same default-interface-method precedent as
    /// <c>IProductStockRepository.ListProductIdsWithStockAsync</c>); the EF repository overrides this
    /// with one batched query.</para>
    /// </summary>
    async Task<IReadOnlyDictionary<Guid, Guid>> FindCommittedLineIdsByJournalIdsAsync(
        HouseholdId householdId, IReadOnlyCollection<Guid> journalIds, CancellationToken ct = default)
    {
        var result = new Dictionary<Guid, Guid>();
        foreach (var journalId in journalIds)
        {
            var line = await FindCommittedLineByJournalIdAsync(householdId, journalId, ct);
            if (line is not null)
                result[journalId] = line.Id.Value;
        }
        return result;
    }
}
