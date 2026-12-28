using Plantry.Intake.Domain;
using Plantry.SharedKernel;

namespace Plantry.Intake.Application;

public static class ReceiptReview
{
    // Run on preparation or a changed Store. Ordinary reloads use the saved proposal.
    public static async Task PrepareAsync(ImportSession session, IImportSessionRepository sessions,
        Guid? storeId, CancellationToken ct)
    {
        if (session.SourceType != ImportSourceType.Receipt)
            return;
        var lines = session.Lines.Where(l => l.Status is LineStatus.Pending or LineStatus.Confirmed).ToList();
        var descriptions = lines.Select(l => l.ObservedDescription).OfType<string>().Distinct().ToArray();
        var identifiers = lines.Select(l => l.ItemIdentifier).OfType<string>().Distinct().ToArray();
        var items = storeId is { } id
            ? await sessions.StoreItemsAsync(session.HouseholdId, id, descriptions, identifiers, ct)
            : [];
        var previous = lines.ToDictionary(l => l.Id, l => l.ProposedProductId);
        foreach (var line in lines)
        {
            var match = ReceiptMatch.Recognize(storeId, line, items);
            if (line.Status == LineStatus.Confirmed || (match.ProductId ?? line.SuggestedProductId) == previous[line.Id])
                match = match with { Pack = line.Match?.Pack };
            line.SaveMatch(match);
        }

        var affected = lines.Where(l => l.Status == LineStatus.Pending && l.ObservedCases.HasValue
            && !l.ReceiptWeight.HasValue && l.Match?.Pack is null && l.ProposedProductId.HasValue).ToList();
        var products = affected.Select(l => l.ProposedProductId!.Value).Distinct().ToArray();
        if (products.Length > 0)
        {
            var packs = await sessions.PacksAsync(session.HouseholdId, products, ct);
            foreach (var line in affected)
                line.SaveMatch(line.Match! with { Pack = ReceiptMatch.PackFor(line.ProposedProductId!.Value, packs) });
        }

        var measured = lines.Where(l => l.Status == LineStatus.Pending && l.ReceiptWeight.HasValue &&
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

    public static async Task<PackSuggestion?> PreviewPackAsync(IImportSessionRepository sessions, HouseholdId household,
        Guid productId, CancellationToken ct)
    {
        var packs = await sessions.PacksAsync(household, [productId], ct);
        return ReceiptMatch.PackFor(productId, packs);
    }
}
