using Plantry.Intake.Domain;

namespace Plantry.Intake.Application;

public interface IReviewReferenceDataProvider
{
    Task<ReviewReferenceData> GetAsync(CancellationToken ct = default);
}

/// <summary>A purchasable pack-size option for a matched product, shown in the intake review drawer.</summary>
public sealed record ReviewSkuOption(Guid Id, string Label);

public sealed record ReviewProductOption(
    Guid Id,
    string Name,
    string DefaultUnitCode,
    /// <summary>The product's default stocking unit — required: every Product carries a non-null
    /// DefaultUnitId on the aggregate, so this is a required parameter, never defaulted.</summary>
    Guid DefaultUnitId,
    Guid? DefaultLocationId,
    IReadOnlyList<ReviewSkuOption> Skus,
    /// <summary>Default shelf-life in days from the date of purchase — null when the product has no expiry default.</summary>
    int? DefaultDueDays = null,
    /// <summary>Category id of this product. Null when uncategorised.</summary>
    Guid? CategoryId = null,
    /// <summary>Hue in degrees (0–359) from the product's category. Null when uncategorised or no hue assigned.</summary>
    int? CategoryHue = null);

/// <summary>
/// The measurement dimension a unit belongs to, as needed by Intake's commit-time gating. An
/// Intake-local mirror of Catalog's <c>Dimension</c> (Mass / Volume / Count) — deliberately *not* a
/// reference to it, so Plantry.Intake stays free of any Catalog dependency (the web adapter maps
/// Catalog's enum onto this one).
/// </summary>
public enum ReviewUnitDimension
{
    Mass,
    Volume,
    Count,
}

public sealed record ReviewUnitOption(Guid Id, string Code, string Name, ReviewUnitDimension Dimension);

public sealed record ReviewLocationOption(Guid Id, string Name);

public sealed record ReviewCategoryOption(
    Guid Id,
    string Name,
    /// <summary>Hue in degrees (0–359) on the oklch colour wheel. Null means no hue assigned (renders neutral chip).</summary>
    int? Hue = null);

/// <summary>An active household merchant the review header's store picker can resolve the receipt to
/// directly by id (plantry-yobz), instead of round-tripping the merchant name through find-or-create.</summary>
public sealed record ReviewStoreOption(Guid Id, string Name);

public sealed record ReviewReferenceData(
    IReadOnlyList<ReviewProductOption> Products,
    IReadOnlyList<ReviewUnitOption> Units,
    IReadOnlyList<ReviewLocationOption> Locations,
    IReadOnlyList<ReviewCategoryOption> Categories,
    IReadOnlyList<ReviewStoreOption> Stores)
{
    public bool ValidOptions(Guid? unit, Guid? location,
        Guid? defaultUnit, Guid? defaultLocation, Guid? category, PurchaseBreakdown? breakdown, bool allowMissingLocation = false) =>
        Units.Any(u => u.Id == unit)
        && (breakdown?.Portions is { } portions
            ? portions.All(p => p is not null && Locations.Any(l => l.Id == p.LocationId))
            : allowMissingLocation && location is null || Locations.Any(l => l.Id == location))
        && (defaultUnit is null || Units.Any(u => u.Id == defaultUnit))
        && (defaultLocation is null || Locations.Any(l => l.Id == defaultLocation))
        && (category is null || Categories.Any(c => c.Id == category));

    public Guid? MatchStore(string? merchant, Guid? selectedStoreId)
    {
        if (selectedStoreId.HasValue)
            return Stores.FirstOrDefault(store => store.Id == selectedStoreId)?.Id;

        if (string.IsNullOrWhiteSpace(merchant))
            return null;

        var name = Pantry.Application.EnsureStoreByNameCommand.NormalizeName(merchant);
        return Stores.FirstOrDefault(store => store.Name == name)?.Id;
    }
}
