using Plantry.Intake.Domain;

namespace Plantry.Intake.Application;

/// <summary>
/// The server-side prefill priority chain for the intake review form (ADR-020 §3, Boundary judgment
/// call 1: this is domain, it stays server-side and is never re-derived in the island). Lives in the
/// Application layer so both callers reach it: the review page's hydration builder (<c>ReviewModel</c>)
/// and <see cref="ConfirmLinesCommand"/>'s bulk-confirm of household-backed "sure things" (plantry-kr9h) —
/// the latter uses saved line suggestions rather than trusting anything the
/// client echoes back.
/// </summary>
public static class ReviewPrefill
{
    /// <summary>The reference-data lookups <see cref="ComputePrefill"/> needs, built once from the
    /// household's <see cref="ReviewReferenceData"/> and reused across every line.</summary>
    public sealed record Lookups(
        IReadOnlyDictionary<string, Guid> UnitIdByCode,
        IReadOnlyDictionary<Guid, string> ProductNameById,
        IReadOnlyDictionary<Guid, Guid?> ProductDefaultLocationById,
        IReadOnlyDictionary<Guid, Guid> ProductDefaultUnitById,
        IReadOnlyDictionary<Guid, int?> ProductDefaultDueDaysById,
        IReadOnlySet<Guid> CountUnitIds);

    /// <summary>Builds the <see cref="Lookups"/> from reference data — the single construction point shared
    /// by the hydration builder and the <see cref="ConfirmLinesCommand"/> bulk-confirm predicate.</summary>
    public static Lookups BuildLookups(ReviewReferenceData reference) =>
        new(
            reference.Units.GroupBy(u => u.Code, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.Last().Id, StringComparer.OrdinalIgnoreCase),
            reference.Products.ToDictionary(p => p.Id, p => p.Name),
            reference.Products.ToDictionary(p => p.Id, p => p.DefaultLocationId),
            reference.Products.ToDictionary(p => p.Id, p => p.DefaultUnitId),
            reference.Products.ToDictionary(p => p.Id, p => p.DefaultDueDays),
            reference.Units.Where(u => u.Dimension == ReviewUnitDimension.Count).Select(u => u.Id).ToHashSet());

    // A household-derived measured count retains the existing produce review path.
    public static bool EligibleMatch(ReviewLineView line) =>
        line.Match is { Approved: true } match && (line.ProductId is null || line.ProductId == match.ProductId) ||
        (line.Match is null || line.Match.Source == ItemSource.Unfamiliar &&
            line.CountSuggestion?.Source is CountSource.PurchaseHistory or CountSource.ConfirmedConversion)
        && line.SuggestedConfidence == SuggestedConfidence.High;

    public static bool NeedsIndividualReview(ReviewLineView line, Guid? unitId, ReviewReferenceData reference) =>
        line.Breakdown is not null
        || line.Match is not null && !EligibleMatch(line)
        || line.ObservedCases.HasValue && line.Match?.Pack?.CanUse(line.PrintedPerCase) != true
        || line.ReceiptWeight.HasValue &&
        (line.CountSuggestion is { Source: CountSource.Ai or CountSource.Required }
            || line.CountSuggestion is null && !reference.Units.Any(u =>
                u.Id == unitId && u.Dimension == ReviewUnitDimension.Mass));

    /// <summary>Convenience overload over a prebuilt <see cref="Lookups"/> — the shape both non-test callers use.</summary>
    public static (Guid? ProductId, string? ProductName, decimal? Qty, Guid? UnitId, Guid? LocationId, decimal? Price, DateOnly? Expiry) ComputePrefill(
        ReviewLineView line, Lookups lookups, DateOnly today) =>
        ComputePrefill(line, lookups.UnitIdByCode, lookups.ProductNameById, lookups.ProductDefaultLocationById,
            lookups.ProductDefaultUnitById, lookups.ProductDefaultDueDaysById, today, lookups.CountUnitIds);

    /// <summary>
    /// Pure prefill computation — no URL or HTTP context needed. Applies the priority chain:
    /// user-resolved fields first, AI suggestions for Pending lines as fallback. Only uses
    /// <paramref name="unitIdByCode"/> (label → Guid) and <paramref name="productNameById"/>
    /// (Guid → name).
    ///
    /// <para>Unit priority: user-resolved > receipt-parsed label > (no-receipt-unit only) product default.
    /// Expiry: user-resolved > (Pending + matched + DefaultDueDays) today+N > null.</para>
    /// </summary>
    public static (Guid? ProductId, string? ProductName, decimal? Qty, Guid? UnitId, Guid? LocationId, decimal? Price, DateOnly? Expiry) ComputePrefill(
        ReviewLineView line,
        IReadOnlyDictionary<string, Guid> unitIdByCode,
        IReadOnlyDictionary<Guid, string> productNameById,
        IReadOnlyDictionary<Guid, Guid?> productDefaultLocationById,
        IReadOnlyDictionary<Guid, Guid>? productDefaultUnitById = null,
        IReadOnlyDictionary<Guid, int?>? productDefaultDueDaysById = null,
        DateOnly? today = null,
        IReadOnlySet<Guid>? countUnitIds = null)
    {
        var isPending = line.Status == LineStatus.Pending;

        Guid? prefillProductId = line.IsNewProduct ? null
            : line.ProductId
              ?? (isPending && line.ProposedProductId is { } sugPid && productNameById.ContainsKey(sugPid)
                  ? sugPid : (Guid?)null);

        string? prefillProductName = line.IsNewProduct ? null
            : prefillProductId is { } ppid && productNameById.TryGetValue(ppid, out var ppname)
                ? ppname
                : (isPending && line.Match?.ProductId is null ? line.SuggestedProductName : null);

        // A saved estimate (including an explicit need for input) takes precedence over raw AI fields.
        var saved = isPending && line.CountSuggestion?.ProductId == prefillProductId
            ? line.CountSuggestion : null;
        var eachOverride = saved?.UnitId ?? (isPending
            && line.UnitId is null
            && line.Match?.ProductId is null
            && line.EstimatedEachCount is { } && line.EstimatedEachConfidence == SuggestedConfidence.High
            && prefillProductId is { } eachPid
            && productDefaultUnitById is not null
            && productDefaultUnitById.TryGetValue(eachPid, out var eachUnitId)
            && countUnitIds?.Contains(eachUnitId) == true
            ? (Guid?)eachUnitId
            : null);

        var prefillQty = line.Quantity
            ?? (saved is not null ? saved.Count
                : eachOverride is not null ? line.EstimatedEachCount
                : isPending ? line.SuggestedQuantity : null);

        var pack = isPending && line.Match?.Pack is { } proposal && proposal.ProductId == prefillProductId
            ? proposal : null;
        if (line.Breakdown is null && pack is not null && line.ObservedCases is { } cases && line.ApprovedPerCase is null)
            prefillQty = pack.CanUse(line.PrintedPerCase) ? (decimal)cases * pack.UnitsPerCase : null;

        var hasReceiptUnit = isPending && line.SuggestedUnitLabel is not null;

        Guid? prefillUnitId = line.UnitId
            ?? pack?.UnitId
            ?? eachOverride
            ?? (isPending && line.SuggestedUnitLabel is { } lbl && unitIdByCode.TryGetValue(lbl, out var sugUid)
                ? sugUid
                : (isPending && !hasReceiptUnit && prefillProductId is { } unitPid
                   && productDefaultUnitById is not null
                   && productDefaultUnitById.TryGetValue(unitPid, out var defUid)
                    ? defUid
                    : (Guid?)null));

        Guid? prefillLocationId = line.LocationId
            ?? (isPending && pack?.Cleared != true && prefillProductId is { } locPid && productDefaultLocationById.TryGetValue(locPid, out var defLoc)
                ? defLoc
                : (Guid?)null);

        var prefillPrice = line.Price ?? (isPending && pack?.Cleared != true ? line.SuggestedPrice : null);

        DateOnly? prefillExpiry = line.ExpiryDate
            ?? (isPending && pack?.Cleared != true && prefillProductId is { } expPid
                && productDefaultDueDaysById is not null
                && productDefaultDueDaysById.TryGetValue(expPid, out var dueDays)
                && dueDays is { } n
                && today is { } t
                ? t.AddDays(n)
                : (DateOnly?)null);

        return (prefillProductId, prefillProductName, prefillQty, prefillUnitId, prefillLocationId, prefillPrice, prefillExpiry);
    }
}
