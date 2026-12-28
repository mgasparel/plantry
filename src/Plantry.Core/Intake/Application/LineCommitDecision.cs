using Plantry.Intake.Domain;

namespace Plantry.Intake.Application;

/// <summary>Resolve measured price units once per receipt from household reference data.</summary>
public sealed class ReviewReferenceLookup
{
    private readonly IReadOnlyDictionary<string, Guid> _massUnits;

    public ReviewReferenceLookup(ReviewReferenceData reference)
    {
        var units = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        foreach (var unit in reference.Units)
            if (unit.Dimension == ReviewUnitDimension.Mass)
                units[unit.Code] = unit.Id;
        _massUnits = units;
    }

    public bool TryResolveWeightUnit(string label, out Guid unitId) =>
        _massUnits.TryGetValue(label, out unitId);
}

/// <summary>
/// The price-observation outcome for a single commit line (plantry-1mu / plantry-x7j0 Fix B). Exactly one
/// of: <see cref="NoPrice"/> (the line carries no price), <see cref="SkipUnresolvedWeightUnit"/> (the line
/// carries a receipt weight whose unit label did not resolve — recording would fall back to the committed
/// unit and produce a wrong-unit price, worse than a missing one, so the observation is skipped and
/// logged), or <see cref="Record"/> (observe <see cref="Record.Price"/> for <see cref="Record.Quantity"/>
/// of <see cref="Record.UnitId"/> — a weight-carrying line records in the receipt's TRUE weight unit, a
/// non-weight line in its committed quantity/unit).
/// </summary>
public abstract record PriceObservationDecision
{
    private PriceObservationDecision() { }

    /// <summary>The line has no price — nothing to observe.</summary>
    public sealed record NoPrice : PriceObservationDecision;

    /// <summary>The line carries a receipt weight whose unit label did not resolve to a household unit;
    /// the observation is skipped to avoid recording a wrong-unit price (stock/conversion unaffected).</summary>
    public sealed record SkipUnresolvedWeightUnit : PriceObservationDecision;

    /// <summary>Record a price observation of <paramref name="Price"/> for <paramref name="Quantity"/> of
    /// <paramref name="UnitId"/>.</summary>
    public sealed record Record(decimal Price, decimal Quantity, Guid UnitId) : PriceObservationDecision;
}

/// <summary>
/// The price-amendment outcome for a corrected purchase line (ADR-023 A8, plantry-hitc). Exactly one of:
/// <see cref="NoObservation"/> (the line never recorded a price observation at commit — nothing to
/// amend), <see cref="SkipWeightDenominated"/> (the line's observation was recorded against its fixed
/// receipt weight, not its committed quantity — the corrected quantity does not feed it, so it must be
/// left untouched: an each-count fix on a weight-priced line, plantry-1mu), or <see cref="Amend"/>
/// (the observation's quantity IS the committed quantity, so the corrected value replaces it).
/// </summary>
public abstract record AmendPriceDecision
{
    private AmendPriceDecision() { }

    /// <summary>The line never recorded a price observation — nothing to amend.</summary>
    public sealed record NoObservation : AmendPriceDecision;

    /// <summary>The observation is denominated in the line's fixed receipt weight, not its committed
    /// (correctable) quantity — untouched per A8.</summary>
    public sealed record SkipWeightDenominated : AmendPriceDecision;

    /// <summary>Re-derive the observation for <paramref name="CorrectedQuantity"/>.</summary>
    public sealed record Amend(decimal CorrectedQuantity) : AmendPriceDecision;
}

/// <summary>Pure decisions for pricing a purchase or amending its quantity.</summary>
public static class LineCommitDecision
{
    /// <summary>
    /// Decides how a line's price observation is recorded (plantry-1mu / plantry-x7j0 Fix B). Evaluated in
    /// order:
    /// <list type="number">
    ///   <item>no price on the line → <see cref="PriceObservationDecision.NoPrice"/>;</item>
    ///   <item>the line carries a receipt weight but its unit did not resolve
    ///     (<paramref name="weightUnitId"/> is null) → <see cref="PriceObservationDecision.SkipUnresolvedWeightUnit"/>
    ///     — recording would fall back to the committed unit and pollute pricing history with a wrong-unit
    ///     ($/each) observation, so it is skipped;</item>
    ///   <item>otherwise <see cref="PriceObservationDecision.Record"/> — a weight-carrying line observes in
    ///     the receipt's TRUE weight unit (<paramref name="weightUnitId"/>, guaranteed non-null here), a
    ///     non-weight line in its committed quantity/unit.</item>
    /// </list>
    /// </summary>
    public static PriceObservationDecision DecidePriceObservation(ImportLine line, Guid? weightUnitId)
    {
        if (line.Price is not { } price)
            return new PriceObservationDecision.NoPrice();

        var basis = PriceBasis(line.Quantity!.Value, line.UnitId!.Value, line.ReceiptWeight, weightUnitId);
        return basis is { } sale
            ? new PriceObservationDecision.Record(price, sale.Quantity, sale.UnitId)
            : new PriceObservationDecision.SkipUnresolvedWeightUnit();
    }

    /// <summary>Preview and commit must price the same sale, including corrections in its original unit.</summary>
    public static (decimal Quantity, Guid UnitId)? PriceBasis(
        decimal quantity, Guid unitId, decimal? receiptWeight, Guid? weightUnitId)
    {
        if (receiptWeight is null || unitId == weightUnitId)
            return (quantity, unitId);
        return weightUnitId is { } id ? (receiptWeight.Value, id) : null;
    }

    /// <summary>When stock and sale units match, a corrected quantity also corrects pricing.
    /// For a distinct measured sale unit (or a legacy unresolved weight), keep the original price basis.</summary>
    public static AmendPriceDecision DecidePriceAmendment(ImportLine line, decimal correctedQuantity)
    {
        if (line.PriceObservationId is null)
            return new AmendPriceDecision.NoObservation();

        if (line.ReceiptWeight is not null && line.ReceiptWeightUnitId != line.UnitId)
            return new AmendPriceDecision.SkipWeightDenominated();

        return new AmendPriceDecision.Amend(correctedQuantity);
    }
}
