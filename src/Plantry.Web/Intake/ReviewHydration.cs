using System.Text.Json.Serialization;
using Plantry.Intake.Domain;

namespace Plantry.Web.Intake;

public sealed record CountPreview(decimal? Quantity, Guid UnitId, EstimateHydration? Estimate, string? BasisToken = null,
    PackHydration? Pack = null,
    PurchaseBreakdown? Breakdown = null);
public sealed record PackHydration(Guid ProductId, Guid UnitId, int? UnitsPerCase, bool Ambiguous, bool RequiresChoice, bool Cleared = false);

public sealed record SessionHydration(
    string MerchantText,
    string SessionDate,
    string Today,
    IReadOnlyList<ProductHydration> Products,
    IReadOnlyList<UnitHydration> Units,
    IReadOnlyList<LocationHydration> Locations,
    IReadOnlyList<CategoryHydration> Categories,
    IReadOnlyList<StoreHydration> Stores,
    IReadOnlyList<LineHydration> Lines,
    // ── Receipt-panel metadata (display-only, EXCEPT the editable header fields below) ──
    string ScanVia,
    string ScannedLabel,
    string? StoreBranch,
    string? PurchaseDate,
    string? PurchaseTime,
    // ── Editable header (plantry-yobz): the user-correctable store + date/time. The *Raw fields seed the
    //    edit controls (unformatted) while the display strings above render the locked view. MerchantTextRaw
    //    is the un-"Receipt"-defaulted merchant (null when the AI read no store — the picker prompts entry);
    //    SelectedStoreId is the currently-picked store (null = AI value / typed name). ──
    string? MerchantTextRaw,
    string? SelectedStoreId,
    string? PurchaseDateRaw,
    string? PurchaseTimeRaw,
    decimal? Subtotal,
    decimal? Tax,
    decimal? Total,
    // Trip-context stat (plantry-bb7p, stats-page-prototype.html injection appendix): the household's
    // trailing average committed-basket total, so the client can render "this basket vs your average."
    // Null when the household has no committed baskets yet (nothing to average against).
    decimal? TrailingAverageBasket,
    string? Payment,
    string? ReceiptNo,
    // Household display-currency symbol (plantry-2x6e.3), sourced once from MoneyDisplay.Symbol so the client's
    // client-side money formatters (fmtMoney/fmtRcpt) prefix the same glyph the server renders with — no currency
    // map in JS. Does NOT relabel the bare receipt-facsimile column numbers (SUBTOTAL/TAX/TOTAL), which stay bare.
    string CurrencySymbol,
    // Staged aliases are omitted for sessions that have none so the pre-alias wire contract remains
    // backwards-compatible; a session with an alias emits the list and the client merges it into its
    // search options.
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<StagedProductHydration>? StagedProducts = null,
    string? OriginalMerchantText = null,
    Guid? EffectiveStoreId = null,
    Guid? ReviewToken = null);

/// <summary>A catalog product the drawer can resolve a line to, with the defaults the
/// client applies on (re-)selection.</summary>
public sealed record ProductHydration(
    string Id,
    string Name,
    IReadOnlyList<SkuOption> Skus,
    ProductDefaults Defaults);

/// <summary>The unit/location/expiry the client fills into empty fields when a product is selected.</summary>
public sealed record ProductDefaults(
    string UnitId,
    string? LocationId,
    string? Expiry);

/// <summary>A purchasable pack-size option for a matched product.</summary>
public sealed record SkuOption(
    string Id,
    string Label);

public sealed record UnitHydration(
    string Id,
    string Code,
    string Name);

public sealed record LocationHydration(
    string Id,
    string Name);

public sealed record CategoryHydration(
    string Id,
    string Name,
    int? Hue);

/// <summary>An active household merchant the review header's store picker filters over (plantry-yobz).
/// Picking one resolves the session's purchase store to this id directly at commit.</summary>
public sealed record StoreHydration(
    string Id,
    string Name);

/// <summary>A session-scoped deferred Catalog product decision selectable by later receipt lines.</summary>
public sealed record StagedProductHydration(
    string Id,
    string Name,
    string? CategoryId,
    string DefaultUnitId,
    string? DefaultLocationId);

/// <summary>One review row: the saved/edited line state, the server-computed prefill
/// (ADR-020 §3 case 1 — the priority chain stays server-side), and resolved alternatives.</summary>
public sealed record LineHydration(
    LineSeed Line,
    PrefillData Prefill,
    IReadOnlyList<AlternativeHydration>? Alternatives,
    /// <summary>Display-only measured count estimate and source.</summary>
    EstimateHydration? Estimate = null,
    bool? RequiresIndividualReview = null,
    bool? Measured = null,
    bool? QuantityEntered = null,
    string? ObservedDescription = null,
    string? ItemIdentifier = null,
    int? ObservedCases = null,
    int? PrintedPerCase = null,
    bool? StoreItemApproved = null,
    int? ApprovedPerCase = null,
    string? ItemSource = null,
    PackHydration? Pack = null,
    PurchaseBreakdown? Breakdown = null);

/// <summary>Measured sale, approximate count and the reason for the suggestion.</summary>
public sealed record EstimateHydration(
    decimal EachCount,
    decimal Weight,
    string WeightUnit,
    string Confidence,
    string? Source = null,
    int? Purchases = null,
    string? UnitId = null);

/// <summary>The persisted line state the client hydrates a row from.</summary>
public sealed record LineSeed(
    string LineId,
    string ReceiptText,
    string Confidence,
    string Status,
    string? ProductId,
    string? SkuId,
    decimal? Quantity,
    string? UnitId,
    string? LocationId,
    string? ExpiryDate,
    decimal? Price,
    bool IsNewProduct,
    string? NewProductName,
    string? NewProductCategoryId,
    decimal? SuggestedPrice,
    // Per-line unit-price delta vs the product's last purchase (plantry-bb7p, stats-page-prototype.html
    // injection appendix — "▲ 12% vs last time"), e.g. 0.12m for +12%, -0.08m for -8%. Only ever set for a
    // Confirmed line whose own unit price AND a prior purchase unit price both normalized ("confidently
    // unit-normalizable"); null otherwise, including for every Pending/Dismissed line.
    decimal? PriceDeltaPercent,
    // "You got the deal" marker (plantry-bb7p, now unblocked by plantry-j9q4): true only for a Confirmed
    // line whose own unit price matched an active Confirmed deal at the session's picked store/purchase
    // date, using the exact same query + tolerance the commit-time stamp uses (DealHitMatcher).
    bool DealHit,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? StagedProductId = null)
{
    public string? NewProductDefaultUnitId { get; init; }
    public string? NewProductDefaultLocationId { get; init; }
}

/// <summary>Server-computed prefill values (the priority chain's output) the drawer renders.
/// The client never re-derives the chain — it consumes these.</summary>
public sealed record PrefillData(
    string? ProductId,
    string? ProductName,
    decimal? Quantity,
    string? UnitId,
    string? LocationId,
    decimal? Price,
    string? Expiry,
    string? SkuId);

/// <summary>A catalog-resolved "did you mean" candidate for the suggestion block.</summary>
public sealed record AlternativeHydration(
    string ProductId,
    string ProductName,
    decimal Confidence);
