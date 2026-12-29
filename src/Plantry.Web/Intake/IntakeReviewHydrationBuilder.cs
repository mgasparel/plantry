using System.Globalization;
using Plantry.Intake.Application;
using Plantry.Intake.Domain;

namespace Plantry.Web.Intake;

/// <summary>Builds review data and server-side line prefills for the Intake API.</summary>
public sealed class IntakeReviewHydrationBuilder
{
    private static readonly Dictionary<Guid, decimal> EmptyPriceDeltas = [];
    private static readonly HashSet<Guid> EmptyDealHitLineIds = [];

    public SessionHydration Build(
        SessionReviewView session, DateOnly today, DateTimeOffset now, TimeZoneInfo zone,
        string currencySymbol,
        IReadOnlyDictionary<Guid, decimal>? priceDeltaPercentByLineId = null,
        decimal? trailingAverageBasket = null,
        IReadOnlySet<Guid>? dealHitLineIds = null)
    {
        priceDeltaPercentByLineId ??= EmptyPriceDeltas;
        dealHitLineIds ??= EmptyDealHitLineIds;

        var reference = session.ReferenceData;

        var options = BuildOptions(reference, today);

        var stagedProducts = session.StagedProducts?
            .Select(p => new StagedProductHydration(
                p.Id.ToString(), p.Name, p.CategoryId?.ToString(), p.DefaultUnitId.ToString(), p.DefaultLocationId?.ToString()))
            .ToList();

        var lookups = ReviewPrefill.BuildLookups(reference);
        var productNameById = lookups.ProductNameById;

        // Per-line: line data + server-computed prefill (Boundary judgment call 1: chain stays server-side)
        var lines = session.Lines.Select(l =>
        {
            var (prefillProductId, prefillProductName, prefillQty, prefillUnitId, prefillLocationId, prefillPrice, prefillExpiry) =
                ReviewPrefill.ComputePrefill(l, lookups, today);

            // Alternatives: only resolved catalog entries, 2+ required
            IReadOnlyList<AlternativeHydration>? alternatives = null;
            if (l.SuggestedAlternatives is { Count: >= ImportLine.MinAlternativesForSuggestion } alts)
            {
                var resolved = alts
                    .Where(a => a.ProductId is { } p && productNameById.ContainsKey(p))
                    .Select(a => new AlternativeHydration(
                        ProductId: a.ProductId!.Value.ToString(),
                        ProductName: productNameById.TryGetValue(a.ProductId!.Value, out var n) ? n : a.ProductName,
                        Confidence: a.Confidence))
                    .ToList();
                if (resolved.Count >= ImportLine.MinAlternativesForSuggestion)
                    alternatives = resolved;
            }

            return new LineHydration(
                Line: new LineSeed(
                    LineId: l.LineId.ToString(),
                    ReceiptText: l.ReceiptText,
                    Confidence: l.Match?.Approved == true ? "High" : l.SuggestedConfidence.ToString(),
                    Status: l.Status.ToString(),
                    ProductId: l.ProductId?.ToString(),
                    SkuId: l.SkuId?.ToString(),
                    Quantity: l.Quantity,
                    UnitId: l.UnitId?.ToString(),
                    LocationId: l.LocationId?.ToString(),
                    ExpiryDate: l.ExpiryDate?.ToString("yyyy-MM-dd"),
                    Price: l.Price,
                    IsNewProduct: l.IsNewProduct,
                    NewProductName: l.NewProductName,
                    NewProductCategoryId: l.NewProductCategoryId?.ToString(),
                    SuggestedPrice: l.SuggestedPrice,
                    PriceDeltaPercent: priceDeltaPercentByLineId.TryGetValue(l.LineId, out var delta) ? delta : null,
                    DealHit: dealHitLineIds.Contains(l.LineId),
                    StagedProductId: l.StagedProductId?.ToString())
                    {
                        NewProductDefaultUnitId = l.NewProductDefaultUnitId?.ToString(),
                        NewProductDefaultLocationId = l.NewProductDefaultLocationId?.ToString()
                    },
                Prefill: new PrefillData(
                    ProductId: prefillProductId?.ToString(),
                    ProductName: prefillProductName,
                    Quantity: prefillQty,
                    UnitId: prefillUnitId?.ToString(),
                    LocationId: prefillLocationId?.ToString(),
                    Price: prefillPrice,
                    Expiry: prefillExpiry?.ToString("yyyy-MM-dd"),
                    SkuId: l.SkuId?.ToString()),
                Alternatives: alternatives,
                Estimate: prefillProductId is { } matched && lookups.ProductDefaultUnitById.TryGetValue(matched, out var stockUnit)
                    && !lookups.CountUnitIds.Contains(stockUnit)
                    ? null : EstimateFor(l, l.CountSuggestion),
                RequiresIndividualReview: ReviewPrefill.NeedsIndividualReview(l, prefillUnitId, reference)
                    || l.Match is { Approved: true } match && match.StoreId != session.EffectiveStoreId,
                Measured: l.ReceiptWeight.HasValue,
                QuantityEntered: l.QuantityEntered,
                ObservedDescription: l.ObservedDescription,
                ItemIdentifier: l.ItemIdentifier,
                ObservedCases: l.ObservedCases,
                PrintedPerCase: l.PrintedPerCase,
                StoreItemApproved: l.StoreItemApproved,
                ApprovedPerCase: l.ApprovedPerCase,
                ItemSource: l.Match?.Source.ToString(),
                Pack: PackFor(l, l.Match?.Pack),
                Breakdown: l.Breakdown);
        }).ToList();

        return new SessionHydration(
            MerchantText: string.IsNullOrWhiteSpace(session.MerchantText) ? "Receipt" : session.MerchantText,
            SessionDate: TimeZoneInfo.ConvertTime(session.CreatedAt, zone)
                .ToString("ddd MMM d, yyyy", CultureInfo.CurrentCulture),
            Today: today.ToString("yyyy-MM-dd"),
            Products: options.Products,
            Units: options.Units,
            Locations: options.Locations,
            Categories: options.Categories,
            Stores: options.Stores,
            Lines: lines,
            // Receipt-panel metadata — via tag reflects the source; the rest is present-only display data.
            ScanVia: session.SourceType switch
            {
                ImportSourceType.Receipt => "photo",
                ImportSourceType.Manual => "manual",
                _ => throw new ArgumentOutOfRangeException(nameof(session), session.SourceType, "Unknown import source type."),
            },
            ScannedLabel: RelativeScanLabel(session.CreatedAt, now, zone),
            StoreBranch: NullIfBlank(session.StoreBranch),
            PurchaseDate: session.PurchaseDate is { } pd
                ? pd.ToString("ddd MMM d, yyyy", CultureInfo.CurrentCulture) : null,
            PurchaseTime: session.PurchaseTime is { } pt
                ? pt.ToString("h:mm tt", CultureInfo.CurrentCulture) : null,
            // Editable-header seeds (plantry-yobz): raw machine values the client's edit controls round-trip.
            MerchantTextRaw: NullIfBlank(session.MerchantText),
            SelectedStoreId: session.SelectedStoreId?.ToString(),
            PurchaseDateRaw: session.PurchaseDate?.ToString("yyyy-MM-dd"),
            PurchaseTimeRaw: session.PurchaseTime?.ToString("HH:mm", CultureInfo.InvariantCulture),
            Subtotal: session.Subtotal,
            Tax: session.Tax,
            Total: session.Total,
            TrailingAverageBasket: trailingAverageBasket,
            Payment: NullIfBlank(session.PaymentDescriptor),
            ReceiptNo: NullIfBlank(session.ReceiptNumber),
            // Household display-currency symbol resolved by the caller (Review.cshtml.cs) via MoneyDisplay.Symbol —
            // the client prefixes it in its money formatters (plantry-2x6e.3).
            CurrencySymbol: currencySymbol,
            StagedProducts: stagedProducts is { Count: > 0 } ? stagedProducts : null,
            OriginalMerchantText: session.OriginalMerchantText,
            EffectiveStoreId: session.EffectiveStoreId,
            ReviewToken: session.ReviewToken);
    }

    public static PackHydration? PackFor(ReviewLineView line, PackSuggestion? pack) =>
        pack is null ? null : new(pack.ProductId, pack.UnitId, pack.UnitsPerCase, pack.Ambiguous,
            !pack.CanUse(line.PrintedPerCase), pack.Cleared);

    public static EstimateHydration? EstimateFor(ReviewLineView line, MeasuredCount? suggestion)
    {
        if (line.ReceiptWeight is not { } mass || line.ReceiptWeightUnitLabel is not { } unit)
            return null;
        var confidence = (line.EstimatedEachConfidence ?? SuggestedConfidence.Low).ToString();
        if (suggestion is not null)
            return suggestion.Count is { } count
                ? new EstimateHydration(count, mass, unit, confidence, suggestion.Source.ToString(),
                    suggestion.Purchases, suggestion.UnitId.ToString())
                : null;
        return line.EstimatedEachCount is { } estimate
            ? new EstimateHydration(estimate, mass, unit, confidence)
            : null;
    }

    public static IntakeOptions BuildOptions(ReviewReferenceData reference, DateOnly today)
    {
        // Products — include defaults so the client can fill empty unit/location/expiry
        // on product re-selection (Boundary judgment call 2: form-filling from held data = UI, allowed).
        var products = reference.Products.Select(p => new ProductHydration(
            Id: p.Id.ToString(),
            Name: p.Name,
            Skus: p.Skus.Select(s => new SkuOption(s.Id.ToString(), s.Label)).ToList(),
            Defaults: new ProductDefaults(
                UnitId: p.DefaultUnitId.ToString(),
                LocationId: p.DefaultLocationId?.ToString(),
                Expiry: p.DefaultDueDays is { } n ? today.AddDays(n).ToString("yyyy-MM-dd") : null))).ToList();

        var units = reference.Units
            .Select(u => new UnitHydration(u.Id.ToString(), u.Code, u.Name)).ToList();

        var locations = reference.Locations
            .Select(l => new LocationHydration(l.Id.ToString(), l.Name)).ToList();

        var categories = reference.Categories
            .Select(c => new CategoryHydration(c.Id.ToString(), c.Name, c.Hue)).ToList();

        var stores = reference.Stores
            .Select(s => new StoreHydration(s.Id.ToString(), s.Name)).ToList();

        return new IntakeOptions(products, units, locations, categories, stores);
    }

    private static string? NullIfBlank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;

    /// <summary>Humanises how long ago the receipt was scanned, for the receipt panel's meta line
    /// ("scanned just now" / "scanned 5 minutes ago" / "scanned on Jun 7, 2026"). Coarse buckets only —
    /// this is ambient display copy, not a precise timestamp.</summary>
    private static string RelativeScanLabel(DateTimeOffset scannedAt, DateTimeOffset now, TimeZoneInfo zone)
    {
        var elapsed = now - scannedAt;
        if (elapsed < TimeSpan.Zero) elapsed = TimeSpan.Zero;
        if (elapsed < TimeSpan.FromMinutes(1)) return "scanned just now";
        if (elapsed < TimeSpan.FromHours(1))
        {
            var mins = (int)elapsed.TotalMinutes;
            return $"scanned {mins} minute{(mins == 1 ? "" : "s")} ago";
        }
        if (elapsed < TimeSpan.FromDays(1))
        {
            var hours = (int)elapsed.TotalHours;
            return $"scanned {hours} hour{(hours == 1 ? "" : "s")} ago";
        }
        return "scanned on " + TimeZoneInfo.ConvertTime(scannedAt, zone).ToString("MMM d, yyyy", CultureInfo.CurrentCulture);
    }
}

public sealed record IntakeOptions(
    IReadOnlyList<ProductHydration> Products,
    IReadOnlyList<UnitHydration> Units,
    IReadOnlyList<LocationHydration> Locations,
    IReadOnlyList<CategoryHydration> Categories,
    IReadOnlyList<StoreHydration> Stores);
