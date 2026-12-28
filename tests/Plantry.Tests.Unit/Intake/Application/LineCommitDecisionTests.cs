using Plantry.Intake.Application;
using Plantry.Intake.Domain;
using Plantry.SharedKernel;
using Plantry.SharedKernel.Domain;

namespace Plantry.Tests.Unit.Intake.Application;

/// <summary>Price observation and amendment decisions for measured and counted receipts.</summary>
public sealed class LineCommitDecisionTests
{
    private static readonly IClock Clock = SystemClock.Instance;
    private readonly Guid _household = Guid.NewGuid();
    private readonly Guid _userId = Guid.CreateVersion7();
    private readonly Guid _locationId = Guid.CreateVersion7();

    private readonly Guid _lbUnitId = Guid.CreateVersion7();
    private readonly Guid _kgUnitId = Guid.CreateVersion7();
    private readonly Guid _eachUnitId = Guid.CreateVersion7();

    private ReviewReferenceLookup Lookup() =>
        new(new ReviewReferenceData(
            Products: [],
            Units:
            [
                new ReviewUnitOption(_lbUnitId, "lb", "Pound", ReviewUnitDimension.Mass),
                new ReviewUnitOption(_kgUnitId, "kg", "Kilogram", ReviewUnitDimension.Mass),
                new ReviewUnitOption(_eachUnitId, "each", "Each", ReviewUnitDimension.Count),
            ],
            Locations: [],
            Categories: [],
            Stores: []));

    private ImportSession NewSession() =>
        ImportSession.Start(HouseholdId.From(_household), ImportSourceType.Receipt, _userId, Clock);

    // ── ReviewReferenceLookup ───────────────────────────────────────────────────────

    [Fact]
    public void Lookup_Resolves_A_Known_Weight_Label_Case_Insensitively()
    {
        var lookup = Lookup();

        Assert.True(lookup.TryResolveWeightUnit("LB", out var unitId));
        Assert.Equal(_lbUnitId, unitId);
    }

    [Fact]
    public void Lookup_Does_Not_Resolve_An_Unknown_Weight_Label()
    {
        var lookup = Lookup();

        Assert.False(lookup.TryResolveWeightUnit("oz", out _));
    }

    [Fact]
    public void Case_variants_resolve_consistently_for_review_and_pricing()
    {
        var units = new ReviewUnitOption[]
        {
            new(Guid.CreateVersion7(), "KG", "Kilograms", ReviewUnitDimension.Mass),
            new(_kgUnitId, "kg", "Kilogram", ReviewUnitDimension.Mass)
        };
        var data = new ReviewReferenceData([], units, [], [], []);
        Assert.Equal(_kgUnitId, ReviewPrefill.BuildLookups(data).UnitIdByCode["KG"]);
        Assert.True(new ReviewReferenceLookup(data).TryResolveWeightUnit("kg", out var id));
        Assert.Equal(_kgUnitId, id);
    }

    [Fact]
    public void Lookup_Rejects_Count_Units_As_Weight()
    {
        Assert.False(Lookup().TryResolveWeightUnit("each", out _));
    }

    // ── Price-observation decision — the three outcomes ──────────────────────────────

    [Fact]
    public void Price_Is_NoPrice_When_The_Line_Has_No_Price()
    {
        var session = NewSession();
        var line = session.AddLine(1, "Free sample", SuggestedConfidence.High, null);
        line.Confirm(Guid.CreateVersion7(), null, 1m, _eachUnitId, _locationId, null, price: null);

        var decision = LineCommitDecision.DecidePriceObservation(line, weightUnitId: null);

        Assert.IsType<PriceObservationDecision.NoPrice>(decision);
    }

    [Fact]
    public void Price_Skips_When_A_Weight_Line_Has_A_Price_But_The_Weight_Unit_Did_Not_Resolve()
    {
        // Receipt weight in "oz" — a label no household unit matches. weightUnitId is null: recording would
        // fall back to the committed each-unit ($/each), which plantry-1mu forbids, so it is skipped.
        var session = NewSession();
        var productId = Guid.CreateVersion7();
        var line = session.AddLine(1, "BULK ALMONDS 12 oz", SuggestedConfidence.High, """{"x":1}""",
            suggestedProductId: productId, suggestedQuantity: 12m, suggestedUnitLabel: "oz", suggestedPrice: 5.00m,
            receiptWeight: 12m, receiptWeightUnitLabel: "oz",
            estimatedEachCount: 3m, estimatedEachConfidence: SuggestedConfidence.High);
        line.Confirm(productId, null, 3m, _eachUnitId, _locationId, null, price: 5.00m);

        var decision = LineCommitDecision.DecidePriceObservation(line, weightUnitId: null);

        Assert.IsType<PriceObservationDecision.SkipUnresolvedWeightUnit>(decision);
    }

    [Fact]
    public void Price_Records_A_Weight_Line_In_Its_Receipt_Weight_Unit_Not_The_Committed_Each()
    {
        // Accepted an each-count, but pricing observes in the receipt's TRUE unit (lb), never $/each.
        var session = NewSession();
        var productId = Guid.CreateVersion7();
        var line = session.AddLine(1, "ORG BANANAS 1.34 lb", SuggestedConfidence.High, """{"x":1}""",
            suggestedProductId: productId, suggestedQuantity: 1.34m, suggestedUnitLabel: "lb", suggestedPrice: 0.79m,
            receiptWeight: 1.34m, receiptWeightUnitLabel: "lb",
            estimatedEachCount: 7m, estimatedEachConfidence: SuggestedConfidence.High);
        line.Confirm(productId, null, 7m, _eachUnitId, _locationId, null, price: 0.79m);

        var decision = LineCommitDecision.DecidePriceObservation(line, weightUnitId: _lbUnitId);

        var record = Assert.IsType<PriceObservationDecision.Record>(decision);
        Assert.Equal(0.79m, record.Price);
        Assert.Equal(1.34m, record.Quantity);   // the true weight, not the 7-each count
        Assert.Equal(_lbUnitId, record.UnitId);  // $/lb — never a $/each observation
    }

    [Fact]
    public void Price_Records_A_Non_Weight_Line_In_Its_Committed_Quantity_And_Unit()
    {
        var session = NewSession();
        var productId = Guid.CreateVersion7();
        var line = session.AddLine(1, "EGGS DOZEN", SuggestedConfidence.High, null,
            suggestedProductId: productId, suggestedQuantity: 2m, suggestedUnitLabel: "each", suggestedPrice: 3.50m);
        line.Confirm(productId, null, 2m, _eachUnitId, _locationId, null, price: 3.50m);

        var decision = LineCommitDecision.DecidePriceObservation(line, weightUnitId: null);

        var record = Assert.IsType<PriceObservationDecision.Record>(decision);
        Assert.Equal(3.50m, record.Price);
        Assert.Equal(2m, record.Quantity);        // committed quantity
        Assert.Equal(_eachUnitId, record.UnitId);  // committed unit
    }

    // ── Price-amendment decision (ADR-023 A8) — the three outcomes ──────────────────

    [Fact]
    public void Amend_Is_NoObservation_When_The_Line_Never_Recorded_A_Price()
    {
        var session = NewSession();
        var line = session.AddLine(1, "Free sample", SuggestedConfidence.High, null);
        line.Confirm(Guid.CreateVersion7(), null, 1m, _eachUnitId, _locationId, null, price: null);
        line.MarkCommitted(Guid.CreateVersion7(), null);

        var decision = LineCommitDecision.DecidePriceAmendment(line, correctedQuantity: 5m);

        Assert.IsType<AmendPriceDecision.NoObservation>(decision);
    }

    [Fact]
    public void Amend_Skips_A_Weight_Priced_Line_Even_Though_Its_EachCount_Was_Corrected()
    {
        // spec acceptance #5: an each-count fix on a weight-priced line (plantry-1mu) must leave the
        // weight-denominated observation untouched — the observation's quantity is the FIXED receipt
        // weight, never the corrected committed each-count.
        var session = NewSession();
        var productId = Guid.CreateVersion7();
        var line = session.AddLine(1, "ORG BANANAS 1.34 lb", SuggestedConfidence.High, """{"x":1}""",
            suggestedProductId: productId, suggestedQuantity: 1.34m, suggestedUnitLabel: "lb", suggestedPrice: 0.79m,
            receiptWeight: 1.34m, receiptWeightUnitLabel: "lb",
            estimatedEachCount: 7m, estimatedEachConfidence: SuggestedConfidence.High);
        line.Confirm(productId, null, 7m, _eachUnitId, _locationId, null, price: 0.79m);
        line.MarkCommitted(Guid.CreateVersion7(), Guid.CreateVersion7());

        var decision = LineCommitDecision.DecidePriceAmendment(line, correctedQuantity: 9m); // 7 -> 9 each

        Assert.IsType<AmendPriceDecision.SkipWeightDenominated>(decision);
    }

    [Fact]
    public void Same_unit_mass_corrections_feed_pricing_both_at_review_and_after_commit()
    {
        var line = NewSession().AddLine(1, "Pears", SuggestedConfidence.High, null,
            receiptWeight: 1.5m, receiptWeightUnitLabel: "kg");
        line.Confirm(Guid.CreateVersion7(), null, 1.4m, _kgUnitId, _locationId, null, price: 4m);
        var price = Assert.IsType<PriceObservationDecision.Record>(
            LineCommitDecision.DecidePriceObservation(line, _kgUnitId));
        Assert.Equal(1.4m, price.Quantity);
        Assert.Equal(_kgUnitId, price.UnitId);
        line.MarkCommitted(Guid.CreateVersion7(), Guid.CreateVersion7(), receiptWeightUnitId: _kgUnitId);
        var amend = Assert.IsType<AmendPriceDecision.Amend>(LineCommitDecision.DecidePriceAmendment(line, 1.6m));
        Assert.Equal(1.6m, amend.CorrectedQuantity);
        Assert.Equal(1.5m, line.ReceiptWeight);
    }

    [Fact]
    public void Amend_Amends_A_Non_Weight_Line_With_The_Corrected_Quantity()
    {
        var session = NewSession();
        var productId = Guid.CreateVersion7();
        var line = session.AddLine(1, "ONIONS YELLOW", SuggestedConfidence.High, null,
            suggestedProductId: productId, suggestedQuantity: 1m, suggestedUnitLabel: "lb", suggestedPrice: 3.98m);
        line.Confirm(productId, null, 1m, _lbUnitId, _locationId, null, price: 3.98m);
        line.MarkCommitted(Guid.CreateVersion7(), Guid.CreateVersion7());

        var decision = LineCommitDecision.DecidePriceAmendment(line, correctedQuantity: 3m);

        var amend = Assert.IsType<AmendPriceDecision.Amend>(decision);
        Assert.Equal(3m, amend.CorrectedQuantity);
    }
}
