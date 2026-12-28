using Plantry.Intake.Domain;
using Plantry.SharedKernel;
using Plantry.SharedKernel.Domain;
using Plantry.Tests.Unit.Intake.Application;

namespace Plantry.Tests.Unit.Intake.Domain;

public sealed class ImportLineTests
{
    private static readonly HouseholdId Household = HouseholdId.New();
    private static readonly Guid ProductId = Guid.CreateVersion7();
    private static readonly Guid UnitId = Guid.CreateVersion7();
    private static readonly Guid LocationId = Guid.CreateVersion7();
    private static readonly IClock Clock = new MutableClock(new DateTimeOffset(2026, 12, 28, 0, 0, 0, TimeSpan.Zero));

    private static ImportLine MakeLine(SuggestedConfidence confidence = SuggestedConfidence.High) =>
        MakeLineWithSuggestions(confidence);

    private static ImportLine MakeLineWithSuggestions(
        SuggestedConfidence confidence = SuggestedConfidence.High,
        Guid? suggestedProductId = null,
        string? suggestedProductName = null,
        decimal? suggestedQuantity = null,
        string? suggestedUnitLabel = null,
        decimal? suggestedPrice = null)
    {
        var session = ImportSession.Start(Household, ImportSourceType.Receipt, Guid.CreateVersion7(), Clock);
        return session.AddLine(1, "500g Flour", confidence, """{"qty":500}""",
            suggestedProductId, suggestedProductName, suggestedQuantity, suggestedUnitLabel, suggestedPrice);
    }

    [Fact]
    public void Approval_requires_one_actual_pair_and_a_flag_overrides_older_matches()
    {
        var session = ImportSession.Start(Household, ImportSourceType.Receipt, Guid.NewGuid(), Clock);
        var line = session.AddLine(1, "BUBLY LIME MRJ", SuggestedConfidence.High, null, itemIdentifier: "0017");
        var store = Guid.Parse("10000000-0000-0000-0000-000000000001");
        var description = new StoreItemEvidence("BUBLY LIME MRJ", "0018", ProductId, false);
        var number = new StoreItemEvidence("BUBLY LIME", "0017", ProductId, false);
        var partial = ReceiptMatch.Recognize(store, line, [description, number]);
        Assert.False(partial.Approved);
        Assert.Equal(ProductId, partial.ProductId);
        var exact = number with { Description = line.ObservedDescription! };
        Assert.True(ReceiptMatch.Recognize(store, line, [description, number, exact]).Approved);
        var flagged = ReceiptMatch.Recognize(store, line, [exact, exact with { Flagged = true }]);
        Assert.Equal(ItemSource.Flagged, flagged.Source);
        Assert.Null(flagged.ProductId);
        Assert.False(flagged.Approved);
    }

    [Fact]
    public void Conflicting_pack_evidence_never_supplies_a_default()
    {
        var twelve = new PackEvidence(ProductId, UnitId, 12);
        var known = ReceiptMatch.PackFor(ProductId, [twelve, twelve])!;
        Assert.True(known.CanUse(null));
        Assert.False(known.CanUse(8));
        Assert.False((known with { Cleared = true }).CanUse(12));
        var ambiguous = ReceiptMatch.PackFor(ProductId, [twelve, twelve with { UnitsPerCase = 8 }])!;
        Assert.True(ambiguous.Ambiguous);
        Assert.Null(ambiguous.UnitsPerCase);
        Assert.False(ambiguous.CanUse(8));
    }

    [Fact]
    public void Format_survives_price_and_location_edits_but_requires_a_new_choice_after_rematching()
    {
        var line = MakeLine();
        line.Confirm(ProductId, null, 24, UnitId, LocationId, null, 12, format: new CaseFormat(12));
        var otherLocation = Guid.Parse("10000000-0000-0000-0000-000000000001");
        line.Confirm(ProductId, null, 24, UnitId, otherLocation, null, 10);
        Assert.Equal(12, line.ApprovedPerCase);

        var replacement = Guid.Parse("20000000-0000-0000-0000-000000000001");
        line.Confirm(replacement, null, 24, UnitId, LocationId, null, 10);
        Assert.True(line.StoreItemApproved);
        Assert.Null(line.ApprovedPerCase);
        Assert.True(line.Confirm(replacement, null, 24, UnitId, LocationId, null, 10, format: new CaseFormat(0)).IsFailure);
        Assert.Null(line.ApprovedPerCase);

        line.Confirm(replacement, null, 24, UnitId, LocationId, null, 10, format: new CaseFormat(12));
        line.Confirm(replacement, null, 24, UnitId, LocationId, null, 10, format: new CaseFormat(null));
        Assert.Null(line.ApprovedPerCase);
    }

    [Fact]
    public void Measured_staged_quantity_keeps_provenance_across_price_edits_and_resets_on_reopen()
    {
        var session = ImportSession.Start(Household, ImportSourceType.Receipt, Guid.CreateVersion7(), Clock);
        var line = session.AddLine(1, "Pears", SuggestedConfidence.Low, null,
            receiptWeight: 2m, receiptWeightUnitLabel: "kg", estimatedEachCount: 8m,
            estimatedEachConfidence: SuggestedConfidence.Low);
        var stagedId = Guid.CreateVersion7();
        line.ConfirmAsNew("Pears", null, null, 8m, UnitId, UnitId, LocationId, null, 5m, stagedId,
            quantityEntered: true);
        Assert.True(line.QuantityEntered);
        line.ConfirmAsNew("Pears", null, null, 8m, UnitId, UnitId, LocationId, null, 6m, stagedId);
        Assert.True(line.QuantityEntered);
        line.Reopen();
        Assert.Null(line.QuantityEntered);
        line.Confirm(ProductId, null, 2m, UnitId, LocationId, null, 6m);
        Assert.False(line.QuantityEntered);
    }

    [Fact]
    public void A_new_staged_identity_rechecks_quantity_provenance_even_for_the_same_number()
    {
        var session = ImportSession.Start(Household, ImportSourceType.Receipt, Guid.NewGuid(), Clock);
        var line = session.AddLine(1, "Fruit", SuggestedConfidence.High, null,
            receiptWeight: 1.5m, receiptWeightUnitLabel: "kg");
        line.ConfirmAsNew("Apples", null, null, 8m, UnitId, UnitId, LocationId, null, 5m, Guid.NewGuid());
        Assert.False(line.QuantityEntered);
        var pears = Guid.NewGuid();
        line.ConfirmAsNew("Pears", null, null, 8m, UnitId, UnitId, LocationId, null, 5m, pears, quantityEntered: true);
        Assert.True(line.QuantityEntered);
        line.ConfirmAsNew("Pears", null, null, 8m, UnitId, UnitId, LocationId, null, 6m, pears);
        Assert.True(line.QuantityEntered);
    }

    [Fact]
    public void Returning_to_the_same_prefilled_estimate_never_adds_evidence()
    {
        var session = ImportSession.Start(Household, ImportSourceType.Receipt, Guid.CreateVersion7(), Clock);
        var line = session.AddLine(1, "Bananas", SuggestedConfidence.High, null,
            suggestedProductId: ProductId, receiptWeight: 1.5m, receiptWeightUnitLabel: "kg",
            estimatedEachCount: 8m, estimatedEachConfidence: SuggestedConfidence.High);
        line.Confirm(ProductId, null, 8m, UnitId, LocationId, null, 4m, quantityEntered: true);
        Assert.False(line.QuantityEntered);
    }

    [Fact]
    public void Weight_Each_Ground_Truth_Is_Set_At_Parse_And_Survives_Confirm()
    {
        var session = ImportSession.Start(Household, ImportSourceType.Receipt, Guid.CreateVersion7(), Clock);
        var line = session.AddLine(1, "ORG BANANAS 1.34 lb", SuggestedConfidence.High, """{"x":1}""",
            suggestedProductId: ProductId, suggestedQuantity: 1.34m, suggestedUnitLabel: "lb", suggestedPrice: 0.79m,
            receiptWeight: 1.34m, receiptWeightUnitLabel: "lb",
            estimatedEachCount: 7m, estimatedEachConfidence: SuggestedConfidence.High);

        Assert.True(line.HasEachEstimate);
        Assert.Equal(1.34m, line.ReceiptWeight);
        Assert.Equal("lb", line.ReceiptWeightUnitLabel);
        Assert.Equal(7m, line.EstimatedEachCount);
        Assert.Equal(SuggestedConfidence.High, line.EstimatedEachConfidence);

        // The user accepts the each-count: quantity=7 in the each unit. Ground truth must NOT be clobbered.
        var eachUnit = Guid.CreateVersion7();
        line.Confirm(ProductId, null, 7m, eachUnit, LocationId, expiryDate: null, price: 0.79m);

        Assert.Equal(7m, line.Quantity);          // user-resolved each-count
        Assert.Equal(eachUnit, line.UnitId);
        Assert.Equal(1.34m, line.ReceiptWeight);  // ground-truth weight preserved through confirm
        Assert.Equal("lb", line.ReceiptWeightUnitLabel);
        Assert.Equal(7m, line.EstimatedEachCount);
    }

    [Fact]
    public void Confirm_Sets_All_User_Resolved_Fields_And_Transitions_To_Confirmed()
    {
        var line = MakeLine();
        var expiry = new DateOnly(2027, 1, 1);

        var result = line.Confirm(ProductId, null, 500m, UnitId, LocationId, expiry, 2.99m);

        Assert.True(result.IsSuccess);
        Assert.Equal(LineStatus.Confirmed, line.Status);
        Assert.Equal(ProductId, line.ProductId);
        Assert.Equal(500m, line.Quantity);
        Assert.Equal(UnitId, line.UnitId);
        Assert.Equal(LocationId, line.LocationId);
        Assert.Equal(expiry, line.ExpiryDate);
        Assert.Equal(2.99m, line.Price);
        Assert.Null(line.SkuId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ConfirmationUsesThePostedQuantityForExistingAndNewProducts(bool isNew)
    {
        var line = MakeLine();
        Result Confirm(decimal quantity) => isNew
            ? line.ConfirmAsNew("Milk", null, quantity, UnitId, LocationId, null, 3.98m)
            : line.Confirm(ProductId, null, quantity, UnitId, LocationId, null, 3.98m);

        Assert.Equal("Intake.InvalidQuantity", Confirm(0.0000004m).Error.Code);
        Assert.Equal(LineStatus.Pending, line.Status);
        Assert.Null(line.Quantity);
        Assert.True(Confirm(0.0000036m).IsSuccess);
        Assert.Equal(0.000004m, line.Quantity);
    }

    [Fact]
    public void Confirm_Fails_When_Line_Is_Dismissed()
    {
        var line = MakeLine();
        line.Dismiss();

        var result = line.Confirm(ProductId, null, 1m, UnitId, LocationId, null, null);

        Assert.True(result.IsFailure);
        Assert.Equal("Intake.LineAlreadyDismissed", result.Error.Code);
    }

    [Fact]
    public void Confirm_Fails_When_Line_Is_Already_Committed()
    {
        var line = MakeLine();
        line.Confirm(ProductId, null, 1m, UnitId, LocationId, null, null);
        line.MarkCommitted(Guid.NewGuid(), null);

        var result = line.Confirm(ProductId, null, 1m, UnitId, LocationId, null, null);

        Assert.True(result.IsFailure);
        Assert.Equal("Intake.LineAlreadyCommitted", result.Error.Code);
    }

    [Fact]
    public void ConfirmAsNew_Sets_New_Product_Intent_And_Leaves_ProductId_Null()
    {
        var line = MakeLine();
        var categoryId = Guid.CreateVersion7();

        var result = line.ConfirmAsNew("  Oat Milk  ", categoryId, 2m, UnitId, LocationId, null, 4.49m);

        Assert.True(result.IsSuccess);
        Assert.Equal(LineStatus.Confirmed, line.Status);
        Assert.True(line.IsNewProduct);
        Assert.Null(line.ProductId);
        Assert.Equal("Oat Milk", line.NewProductName); // trimmed
        Assert.Equal(categoryId, line.NewProductCategoryId);
        Assert.Equal(2m, line.Quantity);
        Assert.Equal(UnitId, line.UnitId);
        Assert.Equal(LocationId, line.LocationId);
        Assert.Equal(4.49m, line.Price);
    }

    [Fact(DisplayName = "Two lines can explicitly share one staged product id")]
    public void ConfirmAsNew_Shared_Staged_Product_Id_Is_Preserved_And_Reopen_Clears_Only_The_Line()
    {
        var session = ImportSession.Start(Household, ImportSourceType.Receipt, Guid.CreateVersion7(), Clock);
        var first = session.AddLine(1, "OAT MILK", SuggestedConfidence.Low, null);
        var second = session.AddLine(2, "OAT MILK", SuggestedConfidence.Low, null);
        var categoryId = Guid.CreateVersion7();
        var staged = session.GetOrCreateStagedProduct(null, "Oat Milk", categoryId, UnitId).Value;

        first.ConfirmAsNew("Oat Milk", categoryId, 1m, UnitId, LocationId, null, null, staged.Id);
        second.ConfirmAsNew("Oat Milk", categoryId, 2m, UnitId, LocationId, null, null, staged.Id);

        Assert.NotNull(first.StagedProductId);
        Assert.Equal(first.StagedProductId, second.StagedProductId);
        Assert.True(first.Reopen().IsSuccess);
        Assert.Null(first.StagedProductId);
        Assert.Equal(second.StagedProductId, session.StagedProducts.Single().Id);
    }

    [Fact(DisplayName = "Same-name new-product decisions reject a conflicting identity before a second alias is added")]
    public void ConfirmAsNew_Rejects_Conflicting_Same_Name_Identity()
    {
        var session = ImportSession.Start(Household, ImportSourceType.Receipt, Guid.CreateVersion7(), Clock);
        var first = session.AddLine(1, "OAT MILK", SuggestedConfidence.Low, null);
        var second = session.AddLine(2, "OAT MILK", SuggestedConfidence.Low, null);
        var categoryId = Guid.CreateVersion7();
        var firstStaged = session.GetOrCreateStagedProduct(null, "Oat Milk", categoryId, UnitId).Value;
        var conflict = session.GetOrCreateStagedProduct(null, " OAT   MILK ", Guid.CreateVersion7(), UnitId);

        first.ConfirmAsNew("Oat Milk", firstStaged.CategoryId, 1m, UnitId, LocationId, null, null, firstStaged.Id);
        second.ConfirmAsNew("Oat Milk", firstStaged.CategoryId, 1m, UnitId, LocationId, null, null, firstStaged.Id);

        Assert.True(conflict.IsFailure);
        Assert.Equal("Intake.StagedProductNameConflict", conflict.Error.Code);
        Assert.Equal(first.StagedProductId, second.StagedProductId);
        Assert.Single(session.StagedProducts);
    }

    [Fact]
    public void ConfirmAsNew_Fails_When_Line_Is_Dismissed()
    {
        var line = MakeLine();
        line.Dismiss();

        var result = line.ConfirmAsNew("Oat Milk", Guid.CreateVersion7(), 1m, UnitId, LocationId, null, null);

        Assert.True(result.IsFailure);
        Assert.Equal("Intake.LineAlreadyDismissed", result.Error.Code);
    }

    [Fact]
    public void ConfirmAsNew_Fails_When_Line_Is_Already_Committed()
    {
        var line = MakeLine();
        line.Confirm(ProductId, null, 1m, UnitId, LocationId, null, null);
        line.MarkCommitted(Guid.NewGuid(), null);

        var result = line.ConfirmAsNew("Oat Milk", Guid.CreateVersion7(), 1m, UnitId, LocationId, null, null);

        Assert.True(result.IsFailure);
        Assert.Equal("Intake.LineAlreadyCommitted", result.Error.Code);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void ConfirmAsNew_Fails_When_Name_Is_Blank(string blankName)
    {
        var line = MakeLine();

        var result = line.ConfirmAsNew(blankName, Guid.CreateVersion7(), 1m, UnitId, LocationId, null, null);

        Assert.True(result.IsFailure);
        Assert.Equal("Intake.MissingProductName", result.Error.Code);
        Assert.Equal(LineStatus.Pending, line.Status); // not transitioned
    }

    [Fact]
    public void Confirm_Clears_Prior_New_Product_Intent()
    {
        var line = MakeLine();
        line.ConfirmAsNew("Oat Milk", Guid.CreateVersion7(), 1m, UnitId, LocationId, null, null);

        line.Confirm(ProductId, null, 1m, UnitId, LocationId, null, null);

        Assert.False(line.IsNewProduct);
        Assert.Equal(ProductId, line.ProductId);
        Assert.Null(line.NewProductName);
        Assert.Null(line.NewProductCategoryId);
    }

    [Fact]
    public void Dismiss_Sets_Status_To_Dismissed()
    {
        var line = MakeLine();

        var result = line.Dismiss();

        Assert.True(result.IsSuccess);
        Assert.Equal(LineStatus.Dismissed, line.Status);
    }

    [Fact]
    public void Dismiss_Fails_When_Line_Is_Committed()
    {
        var line = MakeLine();
        line.Confirm(ProductId, null, 1m, UnitId, LocationId, null, null);
        line.MarkCommitted(Guid.NewGuid(), null);

        var result = line.Dismiss();

        Assert.True(result.IsFailure);
        Assert.Equal("Intake.LineAlreadyCommitted", result.Error.Code);
    }

    [Fact]
    public void Restore_Returns_Dismissed_Line_To_Pending()
    {
        var line = MakeLine();
        line.Dismiss();

        var result = line.Restore();

        Assert.True(result.IsSuccess);
        Assert.Equal(LineStatus.Pending, line.Status);
    }

    [Fact]
    public void Restore_Fails_When_Line_Is_Not_Dismissed()
    {
        var line = MakeLine(); // Pending

        var result = line.Restore();

        Assert.True(result.IsFailure);
        Assert.Equal("Intake.LineNotDismissed", result.Error.Code);
    }

    [Fact]
    public void Restore_Fails_When_Line_Is_Committed()
    {
        var line = MakeLine();
        line.Confirm(ProductId, null, 1m, UnitId, LocationId, null, null);
        line.MarkCommitted(Guid.NewGuid(), null);

        var result = line.Restore();

        Assert.True(result.IsFailure);
        Assert.Equal("Intake.LineNotDismissed", result.Error.Code);
        Assert.Equal(LineStatus.Committed, line.Status); // unchanged
    }

    // ── Reopen (plantry-v0wl) ──────────────────────────────────────────────────────

    [Fact]
    public void Reopen_Returns_A_Confirmed_Line_To_Pending()
    {
        var line = MakeLine();
        line.Confirm(ProductId, null, 1m, UnitId, LocationId, null, 2.50m);

        var result = line.Reopen();

        Assert.True(result.IsSuccess);
        Assert.Equal(LineStatus.Pending, line.Status);
    }

    [Fact]
    public void Reopen_Clears_User_Resolved_Fields_But_Preserves_Suggestion_And_Receipt_Data()
    {
        var sugId = Guid.CreateVersion7();
        var session = ImportSession.Start(Household, ImportSourceType.Receipt, Guid.CreateVersion7(), Clock);
        var line = session.AddLine(1, "ORG BANANAS 1.34 lb", SuggestedConfidence.High, """{"x":1}""",
            suggestedProductId: sugId, suggestedProductName: "Bananas", suggestedQuantity: 1.34m,
            suggestedUnitLabel: "lb", suggestedPrice: 0.79m,
            receiptWeight: 1.34m, receiptWeightUnitLabel: "lb",
            estimatedEachCount: 7m, estimatedEachConfidence: SuggestedConfidence.High);
        line.Confirm(ProductId, skuId: Guid.CreateVersion7(), 7m, UnitId, LocationId,
            new DateOnly(2027, 1, 1), 0.79m);

        var result = line.Reopen();

        Assert.True(result.IsSuccess);
        Assert.Equal(LineStatus.Pending, line.Status);

        // User-resolved fields are cleared so the prefill chain re-derives from the suggestions.
        Assert.Null(line.ProductId);
        Assert.Null(line.SkuId);
        Assert.Null(line.Quantity);
        Assert.Null(line.UnitId);
        Assert.Null(line.LocationId);
        Assert.Null(line.ExpiryDate);
        Assert.Null(line.Price);
        Assert.False(line.IsNewProduct);

        // Once-set receipt/suggestion data survives untouched — the prefill chain has its inputs back.
        Assert.Equal(sugId, line.SuggestedProductId);
        Assert.Equal("Bananas", line.SuggestedProductName);
        Assert.Equal(1.34m, line.SuggestedQuantity);
        Assert.Equal("lb", line.SuggestedUnitLabel);
        Assert.Equal(0.79m, line.SuggestedPrice);
        Assert.Equal(1.34m, line.ReceiptWeight);
        Assert.Equal("lb", line.ReceiptWeightUnitLabel);
        Assert.Equal(7m, line.EstimatedEachCount);
        Assert.Equal(SuggestedConfidence.High, line.EstimatedEachConfidence);
    }

    [Fact]
    public void Reopen_Clears_Prior_New_Product_Intent()
    {
        var line = MakeLine();
        line.ConfirmAsNew("Oat Milk", Guid.CreateVersion7(), 1m, UnitId, LocationId, null, 4.49m);

        var result = line.Reopen();

        Assert.True(result.IsSuccess);
        Assert.Equal(LineStatus.Pending, line.Status);
        Assert.False(line.IsNewProduct);
        Assert.Null(line.NewProductName);
        Assert.Null(line.NewProductCategoryId);
    }

    [Fact]
    public void Reopened_Line_Can_Be_Resolved_Again()
    {
        var line = MakeLine();
        line.Confirm(ProductId, null, 1m, UnitId, LocationId, null, 2.50m);
        line.Reopen();

        var newProduct = Guid.CreateVersion7();
        var result = line.Confirm(newProduct, null, 3m, UnitId, LocationId, null, 9.99m);

        Assert.True(result.IsSuccess);
        Assert.Equal(LineStatus.Confirmed, line.Status);
        Assert.Equal(newProduct, line.ProductId);
        Assert.Equal(3m, line.Quantity);
    }

    [Fact]
    public void Reopen_Fails_When_Line_Is_Pending()
    {
        var line = MakeLine(); // Pending, never confirmed

        var result = line.Reopen();

        Assert.True(result.IsFailure);
        Assert.Equal("Intake.LineNotConfirmed", result.Error.Code);
        Assert.Equal(LineStatus.Pending, line.Status);
    }

    [Fact]
    public void Reopen_Fails_When_Line_Is_Dismissed()
    {
        var line = MakeLine();
        line.Dismiss();

        var result = line.Reopen();

        Assert.True(result.IsFailure);
        Assert.Equal("Intake.LineNotConfirmed", result.Error.Code);
        Assert.Equal(LineStatus.Dismissed, line.Status);
    }

    [Fact]
    public void Reopen_Fails_When_Line_Is_Committed()
    {
        var line = MakeLine();
        line.Confirm(ProductId, null, 1m, UnitId, LocationId, null, null);
        line.MarkCommitted(Guid.NewGuid(), null);

        var result = line.Reopen();

        Assert.True(result.IsFailure);
        Assert.Equal("Intake.LineNotConfirmed", result.Error.Code);
        Assert.Equal(LineStatus.Committed, line.Status); // unchanged
    }

    [Fact]
    public void MarkCommitted_Records_Linkage_And_Transitions_To_Committed()
    {
        var line = MakeLine();
        line.Confirm(ProductId, null, 1m, UnitId, LocationId, null, null);
        var journalId = Guid.CreateVersion7();
        var priceObsId = Guid.CreateVersion7();
        var createdProductId = Guid.CreateVersion7();

        var result = line.MarkCommitted(journalId, priceObsId, createdProductId);

        Assert.True(result.IsSuccess);
        Assert.Equal(LineStatus.Committed, line.Status);
        Assert.Equal(journalId, line.JournalId);
        Assert.Equal(priceObsId, line.PriceObservationId);
        Assert.Equal(createdProductId, line.CreatedProductId);
    }

    [Fact]
    public void MarkCommitted_With_Null_PriceObservationId_Is_Allowed()
    {
        var line = MakeLine();
        line.Confirm(ProductId, null, 1m, UnitId, LocationId, null, null);

        var result = line.MarkCommitted(Guid.NewGuid(), null);

        Assert.True(result.IsSuccess);
        Assert.Equal(LineStatus.Committed, line.Status);
        Assert.Null(line.PriceObservationId);
    }

    [Fact]
    public void MarkCommitted_Fails_When_Line_Is_Not_Confirmed()
    {
        var line = MakeLine(); // Pending

        var result = line.MarkCommitted(Guid.NewGuid(), null);

        Assert.True(result.IsFailure);
        Assert.Equal("Intake.LineNotConfirmed", result.Error.Code);
    }

    [Fact]
    public void MarkCommitted_Fails_When_Line_Is_Dismissed()
    {
        var line = MakeLine();
        line.Dismiss();

        var result = line.MarkCommitted(Guid.NewGuid(), null);

        Assert.True(result.IsFailure);
        Assert.Equal("Intake.LineNotConfirmed", result.Error.Code);
    }

    [Fact]
    public void MarkAmended_Records_Corrected_Quantity_And_Timestamp_On_A_Committed_Line()
    {
        var line = MakeLine();
        line.Confirm(ProductId, null, 1m, UnitId, LocationId, null, 3.98m);
        line.MarkCommitted(Guid.CreateVersion7(), Guid.CreateVersion7());
        var amendedAt = Clock.UtcNow;

        var result = line.MarkAmended(3m, amendedAt);

        Assert.True(result.IsSuccess);
        Assert.Equal(3m, line.AmendedQuantity);
        Assert.Equal(amendedAt, line.AmendedAt);
    }

    [Fact]
    public void MarkAmended_Second_Amendment_Overwrites_The_First_ADR_023_A3()
    {
        var line = MakeLine();
        line.Confirm(ProductId, null, 1m, UnitId, LocationId, null, 3.98m);
        line.MarkCommitted(Guid.CreateVersion7(), Guid.CreateVersion7());
        line.MarkAmended(3m, Clock.UtcNow);

        var secondAmendedAt = Clock.UtcNow;
        var result = line.MarkAmended(2.5m, secondAmendedAt);

        Assert.True(result.IsSuccess);
        Assert.Equal(2.5m, line.AmendedQuantity);
        Assert.Equal(secondAmendedAt, line.AmendedAt);
    }

    [Fact]
    public void MarkAmended_Fails_When_Line_Is_Not_Committed()
    {
        var line = MakeLine(); // Pending

        var result = line.MarkAmended(3m, Clock.UtcNow);

        Assert.True(result.IsFailure);
        Assert.Equal("Intake.LineNotCommitted", result.Error.Code);
        Assert.Null(line.AmendedQuantity);
    }

    [Fact]
    public void RawParse_Is_Preserved_After_Confirm_And_Dismiss()
    {
        var line = MakeLine();
        var originalRaw = line.RawParse;

        line.Confirm(ProductId, null, 1m, UnitId, LocationId, null, null);

        Assert.Equal(originalRaw, line.RawParse);
    }

    [Fact]
    public void Create_Carries_Suggestion_Fields()
    {
        var sugId = Guid.CreateVersion7();
        var line = MakeLineWithSuggestions(
            suggestedProductId: sugId,
            suggestedProductName: "Oat Milk",
            suggestedQuantity: 2m,
            suggestedUnitLabel: "L",
            suggestedPrice: 3.49m);

        Assert.Equal(sugId, line.SuggestedProductId);
        Assert.Equal("Oat Milk", line.SuggestedProductName);
        Assert.Equal(2m, line.SuggestedQuantity);
        Assert.Equal("L", line.SuggestedUnitLabel);
        Assert.Equal(3.49m, line.SuggestedPrice);
    }

    [Fact]
    public void Confirm_Does_Not_Mutate_Suggestion_Fields()
    {
        var sugId = Guid.CreateVersion7();
        var line = MakeLineWithSuggestions(
            suggestedProductId: sugId,
            suggestedProductName: "Oat Milk",
            suggestedQuantity: 2m,
            suggestedUnitLabel: "L",
            suggestedPrice: 3.49m);

        line.Confirm(ProductId, null, 5m, UnitId, LocationId, null, 9.99m);

        Assert.Equal(sugId, line.SuggestedProductId);
        Assert.Equal("Oat Milk", line.SuggestedProductName);
        Assert.Equal(2m, line.SuggestedQuantity);
        Assert.Equal("L", line.SuggestedUnitLabel);
        Assert.Equal(3.49m, line.SuggestedPrice);
    }
}
