using Plantry.Intake.Domain;
using Plantry.Pantry.Application;
using Plantry.Pantry.Domain;
using Plantry.Recipes.Domain;
using Plantry.SharedKernel;
using Plantry.SharedKernel.Domain;
using Plantry.SharedKernel.Tenancy;

namespace Plantry.Pantry.Services;

public sealed class StockProvenanceReader(
    IImportSessionRepository sessions,
    ICookEventRepository cookEvents,
    IRecipeRepository recipes,
    ITenantContext tenant,
    IClock clock)
{
    public async Task<IReadOnlyDictionary<Guid, ProvenanceChip>> ResolveAsync(
        IReadOnlyList<(Guid JournalId, StockSourceType SourceType, Guid? SourceRef)> rows,
        CancellationToken ct = default)
    {
        var result = new Dictionary<Guid, ProvenanceChip>();
        if (rows.Count == 0 || tenant.HouseholdId is not { } hid)
            return result;

        var householdId = HouseholdId.From(hid);
        await ResolveIntakeAsync(rows, householdId, result, ct);
        await ResolveCookAsync(rows, result, ct);
        return result;
    }

    private async Task ResolveIntakeAsync(
        IReadOnlyList<(Guid JournalId, StockSourceType SourceType, Guid? SourceRef)> rows,
        HouseholdId householdId, Dictionary<Guid, ProvenanceChip> result, CancellationToken ct)
    {
        var intakeRows = rows.Where(r => r.SourceType == StockSourceType.Intake).ToList();
        if (intakeRows.Count == 0)
            return;

        // New-style rows (post-H1): SourceRef IS the committing line's own id. Legacy rows (pre-H1):
        // SourceRef is null, so the journal row's OWN id is reverse-matched against the line's JournalId.
        var newStyleLineIds = intakeRows.Where(r => r.SourceRef is not null).Select(r => r.SourceRef!.Value).ToList();
        var legacyJournalIds = intakeRows.Where(r => r.SourceRef is null).Select(r => r.JournalId).ToList();

        var lines = await sessions.FindLinesForProvenanceAsync(householdId, newStyleLineIds, legacyJournalIds, ct);
        if (lines.Count == 0)
            return;

        var byLineId = lines.ToDictionary(l => l.ImportLineId);
        var byJournalId = lines.ToDictionary(l => l.JournalId);

        foreach (var row in intakeRows)
        {
            var line = row.SourceRef is { } lineRef
                ? byLineId.GetValueOrDefault(lineRef)
                : byJournalId.GetValueOrDefault(row.JournalId);
            if (line is null)
                continue; // unresolvable — the line no longer exists, or matched no committed row

            var store = string.IsNullOrWhiteSpace(line.MerchantText) ? "Unknown store" : line.MerchantText;
            var date = line.PurchaseDate ?? clock.ToLocalDate(line.SessionCreatedAt);
            var label = $"{store} · {date:d MMM}";
            result[row.JournalId] = new ProvenanceChip(ProvenanceChipKind.Intake, label, line.SessionId, line.ImportLineId);
        }
    }

    private async Task ResolveCookAsync(
        IReadOnlyList<(Guid JournalId, StockSourceType SourceType, Guid? SourceRef)> rows,
        Dictionary<Guid, ProvenanceChip> result, CancellationToken ct)
    {
        var cookRows = rows.Where(r => r.SourceType == StockSourceType.Cook && r.SourceRef is not null).ToList();
        if (cookRows.Count == 0)
            return;

        var cookEventIds = cookRows.Select(r => r.SourceRef!.Value).Distinct().ToList();
        var recipeIdsByCookEvent = await cookEvents.GetRecipeIdsByCookEventIdsAsync(cookEventIds, ct);
        if (recipeIdsByCookEvent.Count == 0)
            return;

        var recipeIds = recipeIdsByCookEvent.Values.Distinct().ToList();
        var namesByRecipeId = await recipes.GetRecipeNamesByIdAsync(recipeIds, ct);

        foreach (var row in cookRows)
        {
            if (!recipeIdsByCookEvent.TryGetValue(row.SourceRef!.Value, out var recipeId))
                continue; // cook event deleted/foreign-household — no chip

            if (!namesByRecipeId.TryGetValue(recipeId, out var name))
                continue; // recipe since deleted — no chip

            result[row.JournalId] = new ProvenanceChip(ProvenanceChipKind.Cook, name, recipeId.Value);
        }
    }
}
