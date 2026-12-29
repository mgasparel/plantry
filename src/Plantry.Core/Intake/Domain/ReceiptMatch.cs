using System.Text.Json.Serialization;

namespace Plantry.Intake.Domain;

public sealed record StoreItemEvidence(string Description, string? Identifier, Guid ProductId, bool Flagged);
public sealed record PackEvidence(Guid ProductId, Guid UnitId, int? UnitsPerCase);

[JsonConverter(typeof(JsonStringEnumConverter<ItemSource>))]
public enum ItemSource { Unfamiliar, ApprovedPair, ApprovedDescription, Description, Identifier, Ambiguous, Flagged }

/// <summary>The household's answer for one product and unit. Multiple sizes require a choice.</summary>
public sealed record PackSuggestion(Guid ProductId, Guid UnitId, int? UnitsPerCase, bool Ambiguous = false, bool Cleared = false)
{
    public bool CanUse(int? printed) => !Cleared && UnitsPerCase is { } known && (printed is null || printed == known);
}

/// <summary>Snapshot of the relevant evidence at review time, independent of the original AI proposal.</summary>
public sealed record ReceiptMatch(Guid? StoreId, ItemSource Source, Guid? ProductId, PackSuggestion? Pack = null)
{
    public bool Approved => Source is ItemSource.ApprovedPair or ItemSource.ApprovedDescription;

    // A refreshed suggestion must never replace the unit already reviewed for a purchase.
    public PackSuggestion? PackForReview(Guid? productId, Guid? unitId) =>
        Pack is { } pack && (productId is null || pack.ProductId == productId)
            && (unitId is null || pack.UnitId == unitId) ? pack : null;

    public static ReceiptMatch Recognize(Guid? storeId, ImportLine line, IEnumerable<StoreItemEvidence> candidates)
    {
        var description = line.ObservedDescription;
        var identifier = line.ItemIdentifier;
        var matches = candidates.Where(item =>
            item.Description == description || identifier != null && item.Identifier == identifier).ToList();
        if (matches.Any(item => item.Flagged))
            return new(storeId, ItemSource.Flagged, null);

        var descriptions = matches.Where(item => item.Description == description).ToList();
        var exact = descriptions.Where(item => item.Identifier == identifier).ToList();
        if (identifier is not null && exact.Count > 0)
            return Unique(storeId, ItemSource.ApprovedPair, exact);

        if (identifier is null && descriptions.Count > 0)
            return Unique(storeId, ItemSource.ApprovedDescription, descriptions);

        // A partial match is only a lead. A conflicting lead cannot identify a product.
        if (matches.Count > 0)
            return Unique(storeId, descriptions.Count > 0 ? ItemSource.Description : ItemSource.Identifier, matches);
        return new(storeId, ItemSource.Unfamiliar, null);
    }

    private static ReceiptMatch Unique(Guid? storeId, ItemSource source, IEnumerable<StoreItemEvidence> matches)
    {
        var products = matches.Select(item => item.ProductId).Distinct().Take(2).ToList();
        return products.Count == 1
            ? new(storeId, source, products[0])
            : new(storeId, ItemSource.Ambiguous, null);
    }

    public static PackSuggestion? PackFor(Guid productId, IEnumerable<PackEvidence> evidence)
    {
        var sizes = evidence.Where(item => item.ProductId == productId).Distinct().Take(2).ToList();
        return sizes.Count == 0 ? null : new(productId, sizes[0].UnitId,
            sizes.Count == 1 ? sizes[0].UnitsPerCase : null, sizes.Count > 1);
    }
}
