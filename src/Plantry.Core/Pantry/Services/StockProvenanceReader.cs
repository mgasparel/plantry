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
        IReadOnlyList<(Guid JournalId, StockSourceType? SourceType, Guid? SourceRef)> rows,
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
        IReadOnlyList<(Guid JournalId, StockSourceType? SourceType, Guid? SourceRef)> rows,
        HouseholdId householdId, Dictionary<Guid, ProvenanceChip> result, CancellationToken ct)
    {
        var movementIds = rows.Where(r => r.SourceType is StockSourceType.Intake or null)
            .Select(r => r.JournalId).Distinct().ToArray();
        if (movementIds.Length == 0)
            return;

        var lines = await sessions.FindLinesForProvenanceAsync(householdId, movementIds, ct);
        foreach (var line in lines)
        {
            var store = string.IsNullOrWhiteSpace(line.MerchantText) ? "Unknown store" : line.MerchantText;
            var date = line.PurchaseDate ?? clock.ToLocalDate(line.SessionCreatedAt);
            var label = $"{store} · {date:d MMM}";
            result[line.MovementId] = new ProvenanceChip(ProvenanceChipKind.Intake, label, line.SessionId, line.ImportLineId);
        }
    }

    private async Task ResolveCookAsync(
        IReadOnlyList<(Guid JournalId, StockSourceType? SourceType, Guid? SourceRef)> rows,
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
