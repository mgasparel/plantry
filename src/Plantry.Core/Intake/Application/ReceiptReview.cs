using Microsoft.Extensions.Logging;
using Plantry.Intake.Domain;
using Plantry.SharedKernel;

namespace Plantry.Intake.Application;

public static class ReceiptReview
{
    // Run on preparation or a changed Store. Ordinary reloads use the saved proposal.
    public static async Task PrepareAsync(ImportSession session, IImportSessionRepository sessions,
        Guid? storeId, CancellationToken ct, ILogger? logger = null)
    {
        if (session.SourceType != ImportSourceType.Receipt)
            return;
        try
        {
            await PrepareLinesAsync(session, sessions, storeId, ct);
            logger?.LogInformation("Receipt preparation succeeded for session {SessionId}.", session.Id.Value);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger?.LogError(ex, "Receipt preparation failed for session {SessionId}.", session.Id.Value);
            throw;
        }
    }

    private static async Task PrepareLinesAsync(ImportSession session, IImportSessionRepository sessions,
        Guid? storeId, CancellationToken ct)
    {
        var lines = session.Lines.Where(l => l.Status != LineStatus.Committed).ToList();
        var descriptions = lines.Select(l => l.ObservedDescription).OfType<string>().Distinct().ToArray();
        var identifiers = lines.Select(l => l.ItemIdentifier).OfType<string>().Distinct().ToArray();
        var items = storeId is { } id
            ? await sessions.StoreItemsAsync(session.HouseholdId, id, descriptions, identifiers, ct)
            : [];
        var previous = lines.ToDictionary(l => l.Id, l => l.ProposedProductId);
        foreach (var line in lines)
        {
            var match = ReceiptMatch.Recognize(storeId, line, items);
            if (!line.IsNewProduct && (line.ProductId is not null || (match.ProductId ?? line.SuggestedProductId) == previous[line.Id]))
                match = match with { Pack = line.Match?.PackForReview(line.ProductId, line.UnitId) };
            line.SaveMatch(match);
        }

        var affected = lines.Where(l => l.Status is LineStatus.Pending or LineStatus.Dismissed && l.ObservedCases.HasValue
            && !l.ReceiptWeight.HasValue && !l.IsNewProduct && l.Match?.Pack is null
            && !(l.ProductId.HasValue && l.UnitId.HasValue) && (l.ProductId ?? l.ProposedProductId).HasValue).ToList();
        var products = affected.Select(l => (l.ProductId ?? l.ProposedProductId)!.Value).Distinct().ToArray();
        if (products.Length > 0)
        {
            var packs = await sessions.PacksAsync(session.HouseholdId, products, ct);
            foreach (var line in affected)
                line.SaveMatch(line.Match! with { Pack = ReceiptMatch.PackFor((line.ProductId ?? line.ProposedProductId)!.Value, packs) });
        }

        var measured = lines.Where(l => l.Status is LineStatus.Pending or LineStatus.Dismissed && l.ProductId is null
            && l.ReceiptWeight.HasValue &&
            (l.CountSuggestion is null || previous[l.Id] != l.ProposedProductId)).ToList();
        var sales = measured.Where(l => l.ProposedProductId.HasValue)
            .Select(l => new MeasuredSale(l.Id.Value, l.ProposedProductId!.Value, l.ReceiptWeight!.Value,
                l.ReceiptWeightUnitLabel!, l.ProposedProductId == l.SuggestedProductId ? l.EstimatedEachCount : null))
            .ToList();
        if (measured.Count == 0)
            return;
        var counts = await sessions.SuggestCountsAsync(session.HouseholdId, sales, ct);
        foreach (var line in measured)
            line.SaveCountSuggestion(counts.GetValueOrDefault(line.Id.Value));
    }

    internal static async Task<Result> SaveAsync(IImportSessionRepository sessions, ImportSessionId sessionId,
        string operation, ILogger? logger, CancellationToken ct)
    {
        try
        {
            return await sessions.SaveReviewAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not StagedProductNameConflictException)
        {
            logger?.LogError(ex, "Review save failed for session {SessionId}. Operation: {Operation}.",
                sessionId.Value, operation);
            throw;
        }
    }

    public static async Task<MeasuredCount?> PreviewCountAsync(IImportSessionRepository sessions, HouseholdId household,
        MeasuredSale sale, ImportSessionId sessionId, ILogger? logger, CancellationToken ct)
    {
        try
        {
            var suggestions = await sessions.SuggestCountsAsync(household, [sale], ct);
            return suggestions.GetValueOrDefault(sale.LineId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger?.LogError(ex, "Measured rematch failed for session {SessionId}.", sessionId.Value);
            throw;
        }
    }

    /// <summary>A receipt keeps its reviewed unit even when the Catalog default changes.
    /// Only a new match needs fresh pack evidence or the current stocking unit.</summary>
    public static async Task<(Guid? UnitId, PackSuggestion? Pack)> CaseBasisAsync(
        IImportSessionRepository sessions, HouseholdId household, ImportSessionId sessionId,
        ReviewLineView line, Guid productId, Guid? stockingUnitId, CancellationToken ct, ILogger? logger)
    {
        if (line.ReviewPack is { } saved && saved.ProductId == productId)
            return (saved.UnitId, saved);
        if (line.ProductId == productId && line.UnitId is { } reviewedUnit)
            return (reviewedUnit, null);

        var proposal = await PreviewPackAsync(sessions, household, productId, ct, sessionId, logger);
        return (proposal?.UnitId ?? stockingUnitId, proposal);
    }

    public static async Task<PackSuggestion?> PreviewPackAsync(IImportSessionRepository sessions, HouseholdId household,
        Guid productId, CancellationToken ct, ImportSessionId sessionId, ILogger? logger)
    {
        try
        {
            var packs = await sessions.PacksAsync(household, [productId], ct);
            return ReceiptMatch.PackFor(productId, packs);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger?.LogError(ex, "Case preview failed for session {SessionId}.", sessionId.Value);
            throw;
        }
    }
}
