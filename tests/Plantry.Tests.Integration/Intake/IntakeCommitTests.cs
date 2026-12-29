using Plantry.Intake.Services;
using Plantry.Market.Services;
using Plantry.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Plantry.Pantry.Domain;
using Plantry.Pantry.Infrastructure;
using Plantry.Intake.Application;
using Plantry.Intake.Domain;
using Plantry.Intake.Infrastructure;
using Plantry.Market.Application;
using Plantry.Market.Domain;
using Plantry.Market.Infrastructure;
using Plantry.SharedKernel;
using Plantry.SharedKernel.Domain;
using Plantry.SharedKernel.Tenancy;
using Plantry.Tests.Integration.Infrastructure;
using Plantry.Web.Intake;
using Plantry.Pantry.Application;
using Plantry.Web.Pricing;
using Xunit;
using Xunit.Abstractions;
using CatalogUnit = Plantry.Pantry.Domain.Unit;

namespace Plantry.Tests.Integration.Intake;

/// <summary>
/// L3 commit-path test: <see cref="CommitSessionCommand"/> wired over the REAL cross-context adapters
/// (the composition-root seams from Plantry.Web) against a real Postgres schema, with a fake AI upstream.
/// Proves a committed receipt lands a real Inventory lot/journal stamped <c>source = Intake</c> and a
/// real Pricing observation (<c>source = Purchase</c>), and that the EF household filter isolates other
/// households.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class IntakeCommitTests(PostgresFixture db, ITestOutputHelper output) : IAsyncLifetime
{
    private static readonly DateOnly ReviewDate = new(2026, 12, 28);
    private static readonly IClock Clock = new FixedClock(ReviewDate);
    private HouseholdId _household;
    private readonly Guid _userId = Guid.CreateVersion7();
    private Guid _locationId;
    private UnitId _gramsId;
    private ProductId _productId;
    private CategoryId _categoryId;
    private readonly RecordingLogger<RecordObservationCommand> _priceLog = new();

    public async Task InitializeAsync()
    {
        await db.ResetAsync();
        _household = HouseholdId.New();

        // Seed a base unit and a stock-holding product the receipt line resolves against.
        await using var catalog = NewIntakeDb();
        var location = Location.Create(_household, "Pantry", LocationType.Ambient);
        catalog.Locations.Add(location);
        _locationId = location.Id.Value;
        var grams = CatalogUnit.Create(_household, "g", "grams", Dimension.Mass, 1m, isBase: true);
        await catalog.Units.AddAsync(grams);
        var product = Product.Create(_household, "Flour", grams.Id, Clock);
        await catalog.Products.AddAsync(product);
        var category = Category.Create(_household, "Pantry");
        await catalog.Categories.AddAsync(category);
        await catalog.SaveChangesAsync();
        _gramsId = grams.Id;
        _productId = product.Id;
        _categoryId = category.Id;
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact(DisplayName = "Commit writes a real Intake-sourced stock journal + price observation")]
    public async Task Commit_Writes_Stock_And_Price()
    {
        // A Ready session with one confirmed line against the seeded product.
        ImportSessionId sessionId;
        await using (var setup = NewIntakeDb())
        {
            var session = ImportSession.Start(_household, ImportSourceType.Receipt, _userId, Clock);
            var line = session.AddLine(1, "FLOUR 1KG", SuggestedConfidence.High, """{"receipt_text":"FLOUR 1KG"}""");
            session.MarkReady("Superstore", Clock.UtcNow);
            line.Confirm(_productId.Value, skuId: null, 1000m, _gramsId.Value, _locationId, expiryDate: null, price: 4.99m);
            await setup.ImportSessions.AddAsync(session);
            await setup.SaveChangesAsync();
            sessionId = session.Id;
        }

        var result = await ExecuteCommitWithRealAdaptersAsync(sessionId, null);

        Assert.True(result.IsSuccess);

        // Inventory: one Intake-sourced purchase lot + journal row.
        await using var verifyInventory = NewIntakeDb();
        var stock = await verifyInventory.ProductStocks
            .Include(p => p.Journal)
            .SingleAsync(p => p.ProductId == _productId.Value);
        var journal = Assert.Single(stock.Journal);
        Assert.Equal(StockReason.Purchase, journal.Reason);
        Assert.Equal(StockSourceType.Intake, journal.SourceType);
        Assert.Equal(1000m, journal.Delta);

        // Pricing: one Purchase observation tied back to the session, with a normalized unit price.
        await using var verifyPricing = NewIntakeDb();
        var observation = await verifyPricing.PriceObservations.SingleAsync();
        Assert.Equal(PriceSource.Purchase, observation.Source);
        Assert.Equal(_productId.Value, observation.ProductId);
        Assert.Equal(sessionId.Value, observation.SourceRef);
        Assert.Equal(4.99m, observation.Price);
        Assert.NotNull(observation.UnitPrice); // grams is the base unit → price / (1000 × 1)
        Assert.NotNull(observation.StoreId);   // receipt merchant resolved to a catalog.store (DM-16)

        // Catalog: the receipt merchant "Superstore" was resolved find-or-create to a manual store whose
        // id is exactly the one stamped on the purchase observation.
        await using var verifyCatalog = NewIntakeDb();
        var store = await verifyCatalog.Stores.SingleAsync();
        Assert.Equal("Superstore", store.Name);
        Assert.Null(store.ExternalRef);        // purchase-side manual store, not a Flipp subscription
        Assert.Equal(store.Id.Value, observation.StoreId);

        // Intake: session + line committed, with the cross-context refs recorded.
        await using var verifyIntake = NewIntakeDb();
        var committed = await verifyIntake.ImportSessions.Include(s => s.Lines).SingleAsync(s => s.Id == sessionId);
        Assert.Equal(ImportStatus.Committed, committed.Status);
        var committedLine = Assert.Single(committed.Lines);
        Assert.Equal(LineStatus.Committed, committedLine.Status);
        Assert.Equal(committedLine.Id.Value, journal.SourceRef);
        Assert.Equal(journal.StockEntryId.Value, committedLine.JournalId);
        var allocation = await verifyIntake.PurchaseAllocations.SingleAsync();
        Assert.Equal(committedLine.Id, allocation.LineId);
        Assert.Equal(journal.PurchaseAllocationId, allocation.Id);
        Assert.Equal(_locationId, allocation.DestinationId);
        Assert.Equal(journal.Delta, allocation.Quantity);
        Assert.Equal(journal.UnitId, allocation.UnitId);
        Assert.NotNull(committedLine.PriceObservationId);
    }

    [Theory]
    [InlineData(10, 1, null)]
    [InlineData(40, 4, 995000)]
    [InlineData(36, 4, 995000)]
    [InlineData(5, 1, null)]
    public async Task CommitPreservesPurchaseWhenUnitPriceMayExceedStorage(
        int requestedTenMillionths, int postedMillionths, int? expectedUnitPrice)
    {
        var quantity = postedMillionths / 1_000_000m;
        var session = ImportSession.Start(_household, ImportSourceType.Receipt, _userId, Clock);
        var line = session.AddLine(1, "FLOUR", SuggestedConfidence.High, null);
        session.MarkReady("Superstore", Clock.UtcNow);
        var requested = requestedTenMillionths / 10_000_000m;
        Assert.True(line.Confirm(_productId.Value, null, requested, _gramsId.Value, _locationId, null, 3.98m).IsSuccess);
        Assert.Equal(quantity, line.Quantity);
        await using var db = NewIntakeDb();
        db.ImportSessions.Add(session);
        await db.SaveChangesAsync();

        Assert.True((await ExecuteCommitWithRealAdaptersAsync(session.Id, null)).IsSuccess);

        db.ChangeTracker.Clear();
        var stock = await db.ProductStocks.Include(p => p.Entries).Include(p => p.Journal).SingleAsync();
        Assert.Equal(quantity, Assert.Single(stock.Entries).Quantity);
        Assert.Equal(quantity, Assert.Single(stock.Journal).Delta);
        var observation = await db.PriceObservations.SingleAsync();
        Assert.Equal(3.98m, observation.Price);
        Assert.Equal(quantity, observation.Quantity);
        Assert.Equal(_gramsId.Value, observation.UnitId);
        Assert.Equal((decimal?)expectedUnitPrice, observation.UnitPrice);
        var committed = await db.ImportLines.SingleAsync();
        Assert.Equal(LineStatus.Committed, committed.Status);
        Assert.Equal(quantity, committed.Quantity);
        Assert.Equal(observation.Id.Value, committed.PriceObservationId);
    }

    [Fact]
    public async Task AmbiguousLegacyReceiptCannotReplayStockOrPrice()
    {
        await using var setup = NewIntakeDb();
        var session = ImportSession.Start(_household, ImportSourceType.Receipt, _userId, Clock);
        var line = session.AddLine(1, "FLOUR", SuggestedConfidence.High, """{"receipt_text":"FLOUR"}""");
        session.MarkReady("Superstore", Clock.UtcNow);
        line.Confirm(_productId.Value, null, 1m, _gramsId.Value, _locationId, null, 4.99m);
        setup.ImportSessions.Add(session);
        await setup.SaveChangesAsync();
        await setup.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE intake.import_session SET requires_purchase_review = true
            WHERE household_id = {_household.Value} AND session_id = {session.Id.Value}
            """);

        var result = await ExecuteCommitWithRealAdaptersAsync(session.Id, null);
        Assert.Equal("Intake.PurchaseReviewRequired", result.Error.Code);
        Assert.Empty(await setup.StockMovements.ToListAsync());
        Assert.Empty(await setup.PriceObservations.ToListAsync());
        Assert.Empty(await setup.PurchaseAllocations.ToListAsync());
    }

    [Fact(DisplayName = "Household filter: another household cannot see the committed session")]
    public async Task Other_Household_Cannot_See_The_Session()
    {
        await using (var setup = NewIntakeDb())
        {
            var session = ImportSession.Start(_household, ImportSourceType.Receipt, _userId, Clock);
            await setup.ImportSessions.AddAsync(session);
            await setup.SaveChangesAsync();
        }

        await using var otherDb = NewIntakeDbFor(HouseholdId.New());
        Assert.Equal(0, await otherDb.ImportSessions.CountAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Corrected_new_product_keeps_reviewed_cases_after_reload_and_commit(bool staged)
    {
        var tenant = new TestTenant(_household.Value);
        var each = CatalogUnit.Create(_household, "ea", "each", Dimension.Count, 1m, isBase: true);
        var garage = Location.Create(_household, "Garage", LocationType.Ambient);
        var session = ImportSession.Start(_household, ImportSourceType.Receipt, _userId, Clock);
        session.MarkReady("Corner shop", Clock.UtcNow);
        var line = session.AddLine(1, "MLIK", SuggestedConfidence.High, null, cases: 2);
        var portions = new PurchasePortion[]
        {
            new(12m, each.Id.Value, _locationId, new DateOnly(2026, 8, 21)),
            new(12m, each.Id.Value, garage.Id.Value, new DateOnly(2026, 8, 24)),
        };
        var split = new PurchaseBreakdown(2, 1, 12m, portions);

        ConfirmLineAsNewCommand Save(PlantryDbContext context, Guid? token, string name, Guid? alias,
            CaseFormat? format, PurchaseBreakdown breakdown) =>
            new(session.Id, line.Id, name, null, each.Id.Value, _locationId, 24m, each.Id.Value, _locationId,
                portions[0].ExpiryDate, 12m, new ImportSessionRepository(context), tenant,
                stagedProductId: alias, format: format, reviewToken: token, breakdown: breakdown);

        async Task<LineHydration> Reload(PlantryDbContext context)
        {
            var reference = new ReviewReferenceDataProvider(new ProductRepository(context), new UnitRepository(context),
                new LocationRepository(context), new CategoryRepository(context), new StoreRepository(context));
            var view = (await new GetSessionForReviewQuery(session.Id, new ImportSessionRepository(context),
                reference, tenant).ExecuteAsync()).Value;
            return Assert.Single(new IntakeReviewHydrationBuilder().Build(view,
                ReviewDate, Clock.UtcNow, TimeZoneInfo.Utc, "$").Lines);
        }

        await using (var setup = NewIntakeDb())
        {
            setup.Units.Add(each);
            setup.Locations.Add(garage);
            setup.ImportSessions.Add(session);
            await setup.SaveChangesAsync();
            Assert.True((await Save(setup, session.ReviewToken, "Mlik", null, new(12), split).ExecuteAsync()).IsSuccess);
            Assert.NotNull(line.StagedProductId);
            if (!staged)
                await setup.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE intake.import_line SET purchase_breakdown = NULL, staged_product_id = NULL
                    WHERE household_id = {_household.Value} AND line_id = {line.Id.Value}
                    """);
        }

        await using (var review = NewIntakeDb())
        {
            var shown = await Reload(review);
            Assert.Equal(staged ? line.StagedProductId?.ToString() : null, shown.Line.StagedProductId);
            Assert.Equal(12, shown.ApprovedPerCase);
            Assert.Equal(24m, shown.Prefill.Quantity);
            Assert.Equal(staged ? portions : null, shown.Breakdown?.Portions);
            if (staged)
            {
                // Reusing the alias allows a case-only spelling edit without a new size decision.
                Assert.True((await Save(review, session.ReviewToken, "MLIK", line.StagedProductId,
                    null, shown.Breakdown!).ExecuteAsync()).IsSuccess);
                var current = await review.ImportSessions.SingleAsync();
                Assert.Equal(12, Assert.Single(current.Lines).ApprovedPerCase);
                var mismatch = await Save(review, current.ReviewToken, "Milk", line.StagedProductId, null, split)
                    .ExecuteAsync();
                Assert.Equal("Intake.StagedProductMismatch", mismatch.Error.Code);
            }
        }

        await using (var unconfirmed = NewIntakeDb())
        {
            var current = await unconfirmed.ImportSessions.SingleAsync();
            var rejected = await Save(unconfirmed, current.ReviewToken, "Milk", null, null, split).ExecuteAsync();
            Assert.Equal("Intake.InvalidBreakdown", rejected.Error.Code);
        }

        await using (var edit = NewIntakeDb())
        {
            var shown = await Reload(edit);
            var current = await edit.ImportSessions.SingleAsync();
            var corrected = await Save(edit, current.ReviewToken, "Milk", null, new(shown.ApprovedPerCase),
                shown.Breakdown ?? split).ExecuteAsync();
            Assert.True(corrected.IsSuccess);
        }

        await using (var reload = NewIntakeDb())
        {
            var shown = await Reload(reload);
            Assert.Equal("Milk", shown.Line.NewProductName);
            Assert.NotNull(shown.Line.StagedProductId);
            Assert.NotEqual(line.StagedProductId?.ToString(), shown.Line.StagedProductId);
            Assert.Equal(12, shown.ApprovedPerCase);
            Assert.Equal(24m, shown.Prefill.Quantity);
            Assert.Equal(2, shown.Breakdown!.SaleUnits);
            Assert.Equal(1, shown.Breakdown.PacksPerSaleUnit);
            Assert.Equal(12m, shown.Breakdown.QuantityPerPack);
            Assert.Equal(portions, shown.Breakdown.Portions);
        }

        Assert.True((await ExecuteCommitWithRealAdaptersAsync(session.Id, null)).IsSuccess);
        await using var verify = NewIntakeDb();
        var committed = await verify.ImportLines.Include(l => l.Allocations).SingleAsync();
        Assert.Equal(2, committed.Allocations.Count);
        Assert.Equal("Milk", (await verify.Products.SingleAsync(p => p.Id == ProductId.From(committed.CreatedProductId!.Value))).Name);
        var lots = await verify.StockEntries.OrderBy(l => l.ExpiryDate).ToListAsync();
        Assert.Equal(portions.Select(p => (p.Quantity, p.LocationId, p.ExpiryDate)),
            lots.Select(l => (l.Quantity, l.LocationId, l.ExpiryDate)));
        var price = await verify.PriceObservations.SingleAsync();
        Assert.Equal(12m, price.Price);
        Assert.Equal(24m, price.Quantity);
    }

    [Fact(DisplayName = "A failed batch retry after reload reuses one staged Catalog product and preserves both lines")]
    public async Task Failed_batch_retry_after_reload_reuses_staged_product()
    {
        ImportSessionId sessionId;
        ImportLineId firstLineId;
        ImportLineId secondLineId;

        // Confirm two receipt lines against one explicit staged alias through the real application command,
        // then persist the Ready session before the commit attempt.
        await using (var setup = NewIntakeDb())
        {
            var session = ImportSession.Start(_household, ImportSourceType.Receipt, _userId, Clock);
            var first = session.AddLine(1, "OAT MILK 1L", SuggestedConfidence.None, rawPayload: null);
            var second = session.AddLine(2, "OAT MILK 2L", SuggestedConfidence.None, rawPayload: null);
            session.MarkReady("Resilient Grocer", Clock.UtcNow);
            await setup.ImportSessions.AddAsync(session);
            await setup.SaveChangesAsync();

            var tenant = new TestTenant(_household.Value);
            var sessions = new ImportSessionRepository(setup);
            var firstConfirm = await new ConfirmLineAsNewCommand(
                session.Id, first.Id, "Shared Oat Milk", _categoryId.Value, 1m, _gramsId.Value, _locationId,
                expiryDate: null, price: 4.99m, sessions, tenant, reviewToken: session.ReviewToken).ExecuteAsync();
            Assert.True(firstConfirm.IsSuccess);

            var stagedId = (await setup.StagedProducts.SingleAsync()).Id;
            var secondConfirm = await new ConfirmLineAsNewCommand(
                session.Id, second.Id, "Shared Oat Milk", _categoryId.Value, 2m, _gramsId.Value, _locationId,
                expiryDate: null, price: 9.98m, sessions, tenant, stagedProductId: stagedId, reviewToken: session.ReviewToken).ExecuteAsync();
            Assert.True(secondConfirm.IsSuccess);

            sessionId = session.Id;
            firstLineId = first.Id;
            secondLineId = second.Id;
        }

        // Fail after the first line has flushed its product, stock and price.
        var firstAttempt = await ExecuteCommitWithRealAdaptersAsync(
            sessionId, failAddStockOnCall: 2);
        Assert.True(firstAttempt.IsFailure);
        Assert.Equal("Intake.CommitFailed", firstAttempt.Error.Code);

        await using (var afterFailure = NewIntakeDb())
        {
            var persisted = await afterFailure.ImportSessions
                .Include(s => s.Lines)
                .Include(s => s.StagedProducts)
                .SingleAsync(s => s.Id == sessionId);
            Assert.Equal(ImportStatus.Ready, persisted.Status);
            Assert.Equal(LineStatus.Confirmed, persisted.Lines.Single(l => l.Id == firstLineId).Status);
            Assert.Equal(LineStatus.Confirmed, persisted.Lines.Single(l => l.Id == secondLineId).Status);
            Assert.Single(persisted.StagedProducts);
            Assert.Null(persisted.StagedProducts.Single().CreatedProductId);
            Assert.Empty(await afterFailure.ProductStocks.ToListAsync());
            Assert.Empty(await afterFailure.PriceObservations.ToListAsync());
            Assert.Empty(await afterFailure.Stores.ToListAsync());
            Assert.Single(await afterFailure.Products.ToListAsync());
        }

        var resumed = await ExecuteCommitWithRealAdaptersAsync(sessionId, failAddStockOnCall: null);
        Assert.True(resumed.IsSuccess);

        await using var verifyIntake = NewIntakeDb();
        var committed = await verifyIntake.ImportSessions
            .Include(s => s.Lines)
            .Include(s => s.StagedProducts)
            .SingleAsync(s => s.Id == sessionId);
        Assert.Equal(ImportStatus.Committed, committed.Status);
        Assert.All(committed.Lines.Where(l => l.Status == LineStatus.Committed), l => Assert.NotNull(l.JournalId));
        Assert.Equal(2, committed.Lines.Count(l => l.Status == LineStatus.Committed));
        var createdProductId = Assert.Single(committed.StagedProducts).CreatedProductId!.Value;
        Assert.Equal(createdProductId, committed.Lines.Single(l => l.Id == firstLineId).CreatedProductId);
        Assert.Equal(createdProductId, committed.Lines.Single(l => l.Id == secondLineId).CreatedProductId);

        await using var verifyCatalog = NewIntakeDb();
        Assert.Single(await verifyCatalog.Products.Where(p => p.Id == ProductId.From(createdProductId)).ToListAsync());

        await using var verifyInventory = NewIntakeDb();
        var stock = await verifyInventory.ProductStocks
            .Include(p => p.Journal)
            .SingleAsync(p => p.ProductId == createdProductId);
        Assert.Equal(2, stock.Journal.Count(j => j.SourceType == StockSourceType.Intake));
        Assert.Equal(2, stock.Journal.Where(j => j.SourceType == StockSourceType.Intake).Select(j => j.Id).Distinct().Count());

        await using var verifyPricing = NewIntakeDb();
        var observations = await verifyPricing.PriceObservations
            .Where(p => p.ProductId == createdProductId)
            .ToListAsync();
        Assert.Equal(2, observations.Count);
        Assert.Equal(2, observations.Select(o => o.Id).Distinct().Count());
    }

    [Fact(DisplayName = "Discarding a staged new product never creates a Catalog row")]
    public async Task Discard_before_commit_does_not_materialize_staged_product()
    {
        ImportSessionId sessionId;
        await using (var setup = NewIntakeDb())
        {
            var session = ImportSession.Start(_household, ImportSourceType.Receipt, _userId, Clock);
            var line = session.AddLine(1, "ORPHAN OAT MILK", SuggestedConfidence.None, rawPayload: null);
            session.MarkReady("Discarded Grocer", Clock.UtcNow);
            await setup.ImportSessions.AddAsync(session);
            await setup.SaveChangesAsync();

            var tenant = new TestTenant(_household.Value);
            var sessions = new ImportSessionRepository(setup);
            var confirm = await new ConfirmLineAsNewCommand(
                session.Id, line.Id, "Discarded Oat Milk", _categoryId.Value, 1m, _gramsId.Value, _locationId,
                expiryDate: null, price: 2.99m, sessions, tenant, reviewToken: session.ReviewToken).ExecuteAsync();
            Assert.True(confirm.IsSuccess);
            session.Discard();
            await setup.SaveChangesAsync();
            sessionId = session.Id;
        }

        await using var verifyIntake = NewIntakeDb();
        var discarded = await verifyIntake.ImportSessions
            .Include(s => s.StagedProducts)
            .SingleAsync(s => s.Id == sessionId);
        Assert.Equal(ImportStatus.Discarded, discarded.Status);
        Assert.Single(discarded.StagedProducts);
        Assert.Null(discarded.StagedProducts.Single().CreatedProductId);

        await using var verifyCatalog = NewIntakeDb();
        Assert.Empty(await verifyCatalog.Products.Where(p => p.Name == "Discarded Oat Milk").ToListAsync());
    }

    [Fact]
    public async Task Unconfirmed_receipt_cannot_create_stock_or_price()
    {
        await using var context = NewIntakeDb();
        var session = ImportSession.Start(_household, ImportSourceType.Receipt, _userId, Clock);
        session.AddLine(1, "Flour", SuggestedConfidence.High, null, suggestedProductId: _productId.Value);
        session.MarkReady("Corner store", Clock.UtcNow);
        context.ImportSessions.Add(session);
        await context.SaveChangesAsync();

        var result = await BuildCommand(context, session.Id, reviewToken: session.ReviewToken).ExecuteAsync();
        Assert.Equal("Intake.UnresolvedLine", result.Error.Code);
        await using var verify = NewIntakeDb();
        Assert.Equal(ImportStatus.Ready, (await verify.ImportSessions.SingleAsync()).Status);
        Assert.Equal(LineStatus.Pending, (await verify.ImportLines.SingleAsync()).Status);
        Assert.Empty(await verify.StockJournalEntries.ToListAsync());
        Assert.Empty(await verify.PriceObservations.ToListAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Manual_labels_are_display_only_and_failed_purchases_remain_ready(bool fail)
    {
        await using var context = NewIntakeDb();
        var line = new ManualPurchaseLineInput(_productId.Value, null, null, 100m, _gramsId.Value, _locationId, 2m);
        var command = Manual(context, ImportSessionId.New(), [line, line], fail);
        var result = await command.ExecuteAsync();
        Assert.Equal(!fail, result.IsSuccess);
        if (fail)
        {
            Assert.Equal("Intake.CommitFailed", result.Error.Code);
            Assert.Contains("No lines were committed", result.Error.Description);
        }
        await using var verify = NewIntakeDb();
        var session = await verify.ImportSessions.Include(x => x.Lines).SingleAsync();
        Assert.Equal(fail ? ImportStatus.Ready : ImportStatus.Committed, session.Status);
        Assert.Equal(2, session.Lines.Count);
        Assert.All(session.Lines, l =>
        {
            Assert.Equal(fail ? LineStatus.Confirmed : LineStatus.Committed, l.Status);
            Assert.Equal("Flour", l.ReceiptText);
            Assert.Null(l.ObservedDescription);
            Assert.Null(l.ItemIdentifier);
            Assert.Null(l.StoreItemApproved);
        });
        Assert.Null(session.OriginalMerchantText);
        Assert.Equal(fail ? 0 : 2, await verify.StockJournalEntries.CountAsync());
        Assert.Equal(fail ? 0 : 2, await verify.PurchaseAllocations.CountAsync());
        Assert.Equal(fail ? 0 : 2, await verify.PriceObservations.CountAsync());
    }

    private LogManualPurchaseCommand Manual(PlantryDbContext context, ImportSessionId id,
        IReadOnlyList<ManualPurchaseLineInput> lines, bool fail = false)
    {
        var tenant = new TestTenant(context.CurrentHouseholdId);
        var products = new ProductRepository(context);
        var units = new UnitRepository(context);
        var categories = new CategoryRepository(context);
        var locations = new LocationRepository(context);
        var stores = new StoreRepository(context);
        var catalog = new CatalogReadFacade(products, new UnitCodesAccessor(units), categories, locations,
            new FakeHouseholdExpiryDefaultsReader());
        var add = new IntakeAddStockService(new ProductStockRepository(context), catalog, Clock, tenant,
            NullLogger<AddStockCommand>.Instance);
        return new LogManualPurchaseCommand(id, _userId, "Grocer", null, new DateOnly(2026, 2, 3),
            lines, new ImportSessionRepository(context),
            new IntakeCreateProductService(products, units, categories, locations, Clock, tenant),
            fail ? new FailOnCallAddStockPort(add, 2) : add,
            new IntakeRecordPriceService(new PriceObservationRepository(context), new UnitPriceCalculator(units), tenant,
                NullLogger<RecordObservationCommand>.Instance),
            new IntakeEnsurePurchaseStoreService(stores, tenant, Clock),
            new ReviewReferenceDataProvider(products, units, locations, categories, stores),
            Clock, tenant, context, NullLogger<CommitSessionCommand>.Instance);

    }

    [Theory]
    [InlineData("5edcba98-7654-4321-8abc-1234567890ab")]
    [InlineData("5edcba98-7654-7321-0abc-1234567890ab")]
    public async Task Invalid_new_manual_session_id_cannot_stage_a_purchase(string id)
    {
        await using var context = NewIntakeDb();
        var line = new ManualPurchaseLineInput(_productId.Value, null, null, 24m, _gramsId.Value, _locationId, 12m);
        var result = await Manual(context, ImportSessionId.From(Guid.Parse(id)), [line]).ExecuteAsync();
        Assert.Equal("Intake.InvalidSessionId", result.Error.Code);
        Assert.Empty(await context.ImportSessions.ToListAsync());
        Assert.Empty(await context.Stores.ToListAsync());
        Assert.Empty(await context.StockEntries.ToListAsync());
        Assert.Empty(await context.StockMovements.ToListAsync());
        Assert.Empty(await context.PriceObservations.ToListAsync());
    }

    [Fact]
    public async Task Purchase_frequency_and_cadence_count_eligible_sessions_not_lots_or_days()
    {
        await using var setup = NewIntakeDb();
        var receipt = ImportSession.Start(_household, ImportSourceType.Receipt, _userId, Clock);
        receipt.MarkReady("Grocer", Clock.UtcNow);
        var cases = receipt.AddLine(1, "Flour", SuggestedConfidence.High, null);
        Assert.True(cases.Confirm(_productId.Value, null, 36m, _gramsId.Value, _locationId, null, 12m,
            breakdown: new(3, 1, 12m)).IsSuccess);
        var second = receipt.AddLine(2, "More flour", SuggestedConfidence.High, null);
        Assert.True(second.Confirm(_productId.Value, null, 10m, _gramsId.Value, _locationId, null, 2m).IsSuccess);
        setup.ImportSessions.Add(receipt);
        await setup.SaveChangesAsync();
        Assert.True((await BuildCommand(setup, receipt.Id, reviewToken: receipt.ReviewToken).ExecuteAsync()).IsSuccess);

        var reader = new PurchaseJournalReader(setup);
        async Task Check(int expected)
        {
            var counts = await reader.CountPurchasesSinceAsync(Clock.UtcNow);
            var dates = await reader.PurchaseDatesForProductsAsync([_productId.Value]);
            Assert.Equal(expected, counts[_productId.Value]);
            Assert.Equal(Enumerable.Repeat(Clock.UtcNow, expected), dates[_productId.Value]);
            Assert.Empty(await reader.CountPurchasesSinceAsync(Clock.UtcNow.AddDays(1)));
        }

        await Check(1);
        var manual = new ManualPurchaseLineInput(_productId.Value, null, null, 12m, _gramsId.Value, _locationId, 4m);
        Assert.True((await Manual(setup, ImportSessionId.New(), [manual]).ExecuteAsync()).IsSuccess);
        await Check(2);

        var saved = await setup.ImportLines.Where(l => l.SessionId == receipt.Id).OrderBy(l => l.LineNo).ToListAsync();
        Assert.True(saved[0].FlagAssociation().IsSuccess);
        await setup.SaveChangesAsync();
        await Check(2);
        Assert.True(saved[1].FlagAssociation().IsSuccess);
        await setup.SaveChangesAsync();
        await Check(1);
        Assert.Equal(5, await setup.StockMovements.CountAsync());
        Assert.Equal(18m, await setup.PriceObservations.SumAsync(p => p.Price));

        await using var foreign = NewIntakeDbFor(HouseholdId.New());
        var foreignReader = new PurchaseJournalReader(foreign);
        Assert.Empty(await foreignReader.CountPurchasesSinceAsync(Clock.UtcNow));
        Assert.Empty(await foreignReader.PurchaseDatesForProductsAsync([_productId.Value]));
    }

    [Fact]
    public async Task Different_sale_formats_keep_their_own_facts_and_three_linked_lots_per_purchase()
    {
        await using var setup = NewIntakeDb();
        var each = CatalogUnit.Create(_household, "ea", "each", Dimension.Count, 1m, isBase: true);
        var product = Product.Create(_household, "Buns", each.Id, Clock);
        setup.Units.Add(each);
        setup.Products.Add(product);
        await setup.SaveChangesAsync();

        var purchases = new[] { (Id: ImportSessionId.New(), Units: 1, Packs: 3),
                                (Id: ImportSessionId.New(), Units: 3, Packs: 1) };
        foreach (var purchase in purchases)
        {
            var input = new ManualPurchaseLineInput(product.Id.Value, null, null, 12m, each.Id.Value, _locationId,
                12m, Breakdown: new(purchase.Units, purchase.Packs, 4m));
            Assert.Equal(purchase.Id, (await Manual(setup, purchase.Id, [input]).ExecuteAsync()).Value);
        }

        await using var verify = NewIntakeDb();
        Assert.Equal(6, await verify.StockEntries.CountAsync());
        Assert.Equal(2, await verify.PriceObservations.CountAsync());
        foreach (var purchase in purchases)
        {
            var line = await verify.ImportLines.Include(l => l.Allocations).SingleAsync(l => l.SessionId == purchase.Id);
            Assert.Equal(purchase.Units, line.Breakdown!.SaleUnits);
            Assert.Equal(purchase.Packs, line.Breakdown.PacksPerSaleUnit);
            Assert.Equal(4m, line.Breakdown.QuantityPerPack);
            Assert.Equal(3, line.Allocations.Count);
            var movements = await verify.StockMovements.Where(m => m.SourceRef == line.Id.Value).ToListAsync();
            Assert.Equal(3, movements.Count);
            Assert.Equal(3, movements.Select(m => m.StockEntryId).Distinct().Count());
            foreach (var allocation in line.Allocations)
            {
                var movement = Assert.Single(movements, m => m.PurchaseAllocationId == allocation.Id);
                var lot = await verify.StockEntries.SingleAsync(l => l.Id == movement.StockEntryId);
                Assert.Equal(4m, lot.Quantity);
                Assert.Equal(4m, movement.Delta);
            }
            var price = await verify.PriceObservations.SingleAsync(p => p.SourceRef == purchase.Id.Value);
            Assert.Equal(12m, price.Quantity);
            Assert.Equal(12m, price.Price);
        }
    }

    [Fact]
    public async Task Concurrent_manual_submissions_and_lost_response_recover_the_same_purchase()
    {
        var id = ImportSessionId.New();
        var line = new ManualPurchaseLineInput(_productId.Value, null, null, 24m, _gramsId.Value, _locationId,
            12m, Breakdown: new(2, 1, 12m));
        await using var first = NewIntakeDb();
        await using var second = NewIntakeDb();
        using var barrier = new Barrier(2);
        void Synchronize(object? sender, SavingChangesEventArgs args)
        {
            var context = (PlantryDbContext)sender!;
            context.SavingChanges -= Synchronize;
            Assert.True(barrier.SignalAndWait(TimeSpan.FromSeconds(15)));
        }
        first.SavingChanges += Synchronize;
        second.SavingChanges += Synchronize;
        var results = await Task.WhenAll(
            Task.Run(() => Manual(first, id, [line]).ExecuteAsync()),
            Task.Run(() => Manual(second, id, [line]).ExecuteAsync()));
        Assert.All(results, result => Assert.Equal(id, result.Value));

        await using var verify = NewIntakeDb();
        var lots = await verify.StockEntries.Select(l => l.Id).ToListAsync();
        var price = await verify.PriceObservations.SingleAsync();
        Assert.Equal(2, lots.Count);
        Assert.Equal(24m, price.Quantity);
        Assert.Equal(12m, price.Price);
        Assert.Equal(2, await verify.StockMovements.CountAsync());
        Assert.Equal(2, await verify.PurchaseAllocations.CountAsync());
        var saved = await verify.ImportSessions.Include(s => s.Lines).SingleAsync();
        Assert.Equal(ImportStatus.Committed, saved.Status);
        Assert.Equal(12m, Assert.Single(saved.Lines).Price);

        // Catalog changes must not block recovery of an already accepted purchase.
        await verify.Products.Where(p => p.Id == _productId).ExecuteUpdateAsync(p =>
            p.SetProperty(product => product.ArchivedAt, Clock.UtcNow));
        Assert.Equal(id, (await Manual(first, id, [line]).ExecuteAsync()).Value);
        Assert.Equal("Intake.PurchaseConflict", (await Manual(first, id, [line with { Price = 13m }]).ExecuteAsync()).Error.Code);
        Assert.Equal("Intake.PurchaseConflict", (await Manual(first, id,
            [line with { Breakdown = new(1, 2, 12m) }]).ExecuteAsync()).Error.Code);
        await using var after = NewIntakeDb();
        Assert.Equal(lots.OrderBy(id => id.Value), (await after.StockEntries.Select(l => l.Id).ToListAsync()).OrderBy(id => id.Value));
        Assert.Equal(price.Id, (await after.PriceObservations.SingleAsync()).Id);
        Assert.Equal(2, await after.StockMovements.CountAsync());
        Assert.Equal(2, await after.PurchaseAllocations.CountAsync());
        Assert.Equal(1, await after.ImportSessions.CountAsync());
    }

    [Fact]
    public async Task Manual_retry_preserves_ready_edits_and_rejects_foreign_or_receipt_ids()
    {
        var id = ImportSessionId.New();
        var line = new ManualPurchaseLineInput(_productId.Value, null, null, 24m, _gramsId.Value, _locationId,
            12m, Breakdown: new(2, 1, 12m));
        await using var first = NewIntakeDb();
        Assert.Equal("Intake.CommitFailed", (await Manual(first, id, [line], true).ExecuteAsync()).Error.Code);
        await using var review = NewIntakeDb();
        var sessions = new ImportSessionRepository(review);
        var ready = (await sessions.FindAsync(id))!;
        var saved = Assert.Single(ready.Lines);
        Assert.Equal(ImportStatus.Ready, ready.Status);
        Assert.Equal(2, saved.Breakdown!.SaleUnits);
        Assert.Empty(saved.Allocations);
        var edit = new ResolveLineCommand(id, saved.Id, _productId.Value, null, 24m, _gramsId.Value, _locationId,
            null, 10m, sessions, new TestTenant(_household.Value), reviewToken: ready.ReviewToken,
            breakdown: saved.Breakdown);
        Assert.True((await edit.ExecuteAsync()).IsSuccess);
        Assert.Equal(id, (await Manual(first, id, [line]).ExecuteAsync()).Value);
        Assert.Equal(id, (await Manual(first, id, [line]).ExecuteAsync()).Value);
        Assert.Equal(10m, (await first.PriceObservations.SingleAsync()).Price);
        Assert.Equal(2, await first.StockEntries.CountAsync());

        var receipt = await SeedWeightedSessionAsync();
        var conflict = (await Manual(first, receipt, [line]).ExecuteAsync()).Error;
        Assert.Equal("Intake.PurchaseConflict", conflict.Code);
        await using var foreign = NewIntakeDbFor(HouseholdId.New());
        var unit = CatalogUnit.Create(HouseholdId.From(foreign.CurrentHouseholdId), "g", "grams", Dimension.Mass, 1m, isBase: true);
        var location = Location.Create(HouseholdId.From(foreign.CurrentHouseholdId), "Pantry", LocationType.Ambient);
        foreign.Units.Add(unit);
        foreign.Locations.Add(location);
        await foreign.SaveChangesAsync();
        var other = new ManualPurchaseLineInput(null, "Sugar", null, 1m, unit.Id.Value, location.Id.Value);
        Assert.Equal(conflict, (await Manual(foreign, id, [other]).ExecuteAsync()).Error);
        Assert.Empty(await foreign.ImportSessions.ToListAsync());
        Assert.Empty(await foreign.StockEntries.ToListAsync());

        var newId = ImportSessionId.New();
        Assert.Equal(newId, (await Manual(first, newId, [line]).ExecuteAsync()).Value);
        Assert.Equal(4, await first.StockEntries.CountAsync());
        Assert.Equal(2, await first.PriceObservations.CountAsync());
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task Review_and_commit_race_respects_the_winner(bool discard, bool commitFirst)
    {
        var id = await SeedWeightedSessionAsync();
        await using var edit = NewIntakeDb();
        await using var commit = NewIntakeDb();
        var sessions = new ImportSessionRepository(edit);
        var session = (await sessions.FindAsync(id))!;
        var token = session.ReviewToken;
        var tenant = new TestTenant(_household.Value);
        var line = Assert.Single(session.Lines);
        Task<Result> Write() => discard
            ? new DiscardSessionCommand(id, sessions, tenant, reviewToken: token).ExecuteAsync()
            : new DismissLineCommand(id, line.Id, sessions, tenant, reviewToken: token).ExecuteAsync();

        var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (commitFirst)
        {
            edit.SavingChanges += (_, _) =>
            {
                loaded.SetResult();
                resume.Task.Wait(TimeSpan.FromSeconds(15));
            };
        }
        var write = Task.Run(Write);
        if (commitFirst)
            await loaded.Task.WaitAsync(TimeSpan.FromSeconds(15));
        else
            Assert.True((await write).IsSuccess);
        var result = await BuildCommand(commit, id, reviewToken: token).ExecuteAsync();
        resume.TrySetResult();
        if (commitFirst)
        {
            Assert.True(result.IsSuccess);
            Assert.Equal("Intake.StaleReview", (await write).Error.Code);
            await VerifySinglePurchaseAsync();
        }
        else
        {
            Assert.False(result.IsSuccess);
            await using var verify = NewIntakeDb();
            Assert.Equal(discard ? ImportStatus.Discarded : ImportStatus.Ready,
                (await verify.ImportSessions.SingleAsync()).Status);
            Assert.Equal(discard ? LineStatus.Confirmed : LineStatus.Dismissed,
                (await verify.ImportLines.SingleAsync()).Status);
            Assert.Empty(await verify.StockEntries.ToListAsync());
            Assert.Empty(await verify.PriceObservations.ToListAsync());
        }
    }

    [Fact]
    public async Task Catalog_and_stock_history_reads_are_flat_across_packs_of_one_product()
    {
        async Task<(int Products, int Stock, int Journal)> CommitPacks(int packs)
        {
            await using var setup = NewIntakeDb();
            var session = ImportSession.Start(_household, ImportSourceType.Receipt, _userId, Clock);
            session.MarkReady(null, Clock.UtcNow);
            var line = session.AddLine(1, "Flour", SuggestedConfidence.High, null);
            Assert.True(line.Confirm(_productId.Value, null, packs * 12m, _gramsId.Value, _locationId, null, 12m,
                breakdown: new(packs, 1, 12m)).IsSuccess);
            setup.ImportSessions.Add(session);
            await setup.SaveChangesAsync();

            var counter = new QueryCountingInterceptor();
            await using var commit = new PlantryDbContext(new DbContextOptionsBuilder<PlantryDbContext>()
                .UseNpgsql(db.ConnectionString).AddInterceptors(counter).Options);
            commit.SetHouseholdId(_household.Value);
            Assert.True((await BuildCommand(commit, session.Id, reviewToken: session.ReviewToken).ExecuteAsync()).IsSuccess);
            var reads = (counter.CountMatching("FROM catalog.products"),
                counter.CountMatching("SELECT DISTINCT household_id, product_id FROM inventory.lot"),
                counter.CountMatching("FROM inventory.stock_journal_entry"));
            Assert.Equal(packs, await setup.StockMovements.CountAsync(m => m.SourceRef == line.Id.Value));
            Assert.Equal(1, await setup.PriceObservations.CountAsync(p => p.SourceRef == session.Id.Value));
            return reads;
        }

        await CommitPacks(1); // Both measured runs start with existing stock.
        var single = await CommitPacks(1);
        var many = await CommitPacks(24);
        Assert.True(single.Products > 0);
        Assert.Equal(1, single.Stock);
        Assert.Equal(1, single.Journal);
        Assert.Equal(single, many);
    }

    [Fact]
    public async Task Lot_two_failure_rolls_back_staged_product_price_and_earlier_lines()
    {
        await using var setup = NewIntakeDb();
        var session = ImportSession.Start(_household, ImportSourceType.Receipt, _userId, Clock);
        session.MarkReady("New shop", Clock.UtcNow);
        var first = session.AddLine(1, "Flour", SuggestedConfidence.High, null);
        first.Confirm(_productId.Value, null, 100m, _gramsId.Value, _locationId, null, 2m);
        var second = session.AddLine(2, "Sugar", SuggestedConfidence.High, null);
        Assert.True(second.ConfirmAsNew("Sugar", _categoryId.Value, null, 24m, _gramsId.Value, _gramsId.Value,
            _locationId, null, 12m, breakdown: new(2, 1, 12m)).IsSuccess);
        setup.ImportSessions.Add(session);
        await setup.SaveChangesAsync();
        var result = await BuildCommand(setup, session.Id, 3, session.ReviewToken).ExecuteAsync();
        Assert.Equal("Intake.CommitFailed", result.Error.Code);
        await using var verify = NewIntakeDb();
        var ready = await new ImportSessionRepository(verify).FindAsync(session.Id);
        Assert.Equal(ImportStatus.Ready, ready!.Status);
        Assert.Equal(session.ReviewToken, ready.ReviewToken);
        Assert.Equal(2, ready.Lines.Single(l => l.Id == second.Id).Breakdown!.SaleUnits);
        Assert.All(ready.Lines, line => Assert.Equal(LineStatus.Confirmed, line.Status));
        Assert.Empty(ready.StagedProducts);
        Assert.Empty(await verify.Stores.ToListAsync());
        Assert.Equal(_productId, (await verify.Products.SingleAsync()).Id);
        Assert.Empty(await verify.StockEntries.ToListAsync());
        Assert.Empty(await verify.StockMovements.ToListAsync());
        Assert.Empty(await verify.PurchaseAllocations.ToListAsync());
        Assert.Empty(await verify.PriceObservations.ToListAsync());
        Assert.True((await BuildCommand(verify, session.Id, reviewToken: ready.ReviewToken).ExecuteAsync()).IsSuccess);
        Assert.Equal(3, await verify.StockEntries.CountAsync());
        Assert.Equal(2, await verify.PriceObservations.CountAsync());
    }

    [Fact]
    public async Task Known_measured_portions_keep_their_own_amounts_and_expiry_dates()
    {
        await using var setup = NewIntakeDb();
        var session = ImportSession.Start(_household, ImportSourceType.Receipt, _userId, Clock);
        session.MarkReady("Market", Clock.UtcNow);
        var line = session.AddLine(1, "Flour", SuggestedConfidence.High, null,
            receiptWeight: 750m, receiptWeightUnitLabel: "g");
        var first = new PurchasePortion(350m, _gramsId.Value, _locationId, ReviewDate);
        var second = new PurchasePortion(400m, _gramsId.Value, _locationId, ReviewDate.AddDays(1));
        foreach (var invalid in new PurchaseBreakdown[]
        {
            new(Portions: []),
            new(Portions: [first, second with { Quantity = 399m }]),
            new(Portions: [first, second with { UnitId = Guid.NewGuid() }]),
            new(Portions: [first, second with { LocationId = Guid.Empty }]),
            new(Portions: [first, second with { Quantity = -1m }]),
            new(2, 1, 375m),
        })
        {
            var result = line.Confirm(_productId.Value, null, 750m, _gramsId.Value, _locationId, null, 6m,
                breakdown: invalid);
            Assert.Equal("Intake.InvalidBreakdown", result.Error.Code);
            Assert.Equal(LineStatus.Pending, line.Status);
        }

        Assert.True(line.Confirm(_productId.Value, null, 750m, _gramsId.Value, _locationId, null, 6m,
            breakdown: new(Portions: [first, second])).IsSuccess);
        setup.ImportSessions.Add(session);
        await setup.SaveChangesAsync();
        Assert.True((await BuildCommand(setup, session.Id, reviewToken: session.ReviewToken).ExecuteAsync()).IsSuccess);
        var lots = await setup.StockEntries.OrderBy(l => l.Quantity).ToListAsync();
        Assert.Equal(new[] { 350m, 400m }, lots.Select(l => l.Quantity));
        Assert.Equal(new DateOnly?[] { first.ExpiryDate, second.ExpiryDate }, lots.Select(l => l.ExpiryDate));
        var price = await setup.PriceObservations.SingleAsync();
        Assert.Equal(750m, price.Quantity);
        Assert.Equal(6m, price.Price);
    }

    [Fact]
    public async Task Flagged_real_purchase_retains_spend_but_no_longer_supplies_product_evidence()
    {
        await using var setup = NewIntakeDb();
        var each = CatalogUnit.Create(_household, "ea", "each", Dimension.Count, 1m, isBase: true);
        var product = Product.Create(_household, "Bubly", each.Id, Clock);
        setup.Units.Add(each);
        setup.Products.Add(product);
        var session = ImportSession.Start(_household, ImportSourceType.Receipt, _userId, Clock);
        var line = session.AddLine(1, "LIME", SuggestedConfidence.High, null, itemIdentifier: "0017", cases: 2);
        session.MarkReady("Shop", Clock.UtcNow);
        Assert.True(line.Confirm(product.Id.Value, null, 24m, each.Id.Value, _locationId, null, 12m,
            format: new(12)).IsSuccess);
        setup.ImportSessions.Add(session);
        await setup.SaveChangesAsync();
        Assert.True((await BuildCommand(setup, session.Id, reviewToken: session.ReviewToken).ExecuteAsync()).IsSuccess);
        var sessions = new ImportSessionRepository(setup);
        var committed = (await sessions.FindAsync(session.Id))!;
        var prices = new PriceObservationRepository(setup);
        Assert.NotNull(await prices.LatestForProductAsync(product.Id.Value));
        Assert.Equal(12, Assert.Single(await sessions.PacksAsync(_household, [product.Id.Value], default)).UnitsPerCase);
        Assert.True(Assert.Single(committed.Lines).FlagAssociation().IsSuccess);
        await setup.SaveChangesAsync();
        Assert.True((await BuildCommand(setup, session.Id, reviewToken: committed.ReviewToken).ExecuteAsync()).IsSuccess);
        Assert.Null(await prices.LatestForProductAsync(product.Id.Value));
        Assert.Empty(await prices.HistoryForProductAsync(product.Id.Value));
        Assert.Null(Assert.Single(await sessions.PacksAsync(_household, [product.Id.Value], default)).UnitsPerCase);
        var evidence = await sessions.StoreItemsAsync(_household, committed.EffectiveStoreId!.Value, ["LIME"], ["0017"], default);
        Assert.Equal(ItemSource.Flagged, ReceiptMatch.Recognize(committed.EffectiveStoreId, line, evidence).Source);
        var observation = Assert.Single(await prices.ListLiveBySourceRefAsync(PriceSource.Purchase, session.Id.Value));
        Assert.Equal(committed.EffectiveStoreId, observation.StoreId);
        Assert.Equal(12m, observation.Price);
        Assert.Equal(2, await setup.StockEntries.CountAsync());
        Assert.Equal(2, await setup.StockMovements.CountAsync());
    }

    [Theory]
    [InlineData("approved")]
    [InlineData("edited")]
    [InlineData("suggested")]
    [InlineData("ambiguous")]
    [InlineData("unconfirmed")]
    public async Task Pre_upgrade_ready_cases_recover_only_proven_sizes(string evidence)
    {
        await using var setup = NewIntakeDb();
        var each = CatalogUnit.Create(_household, "ea", "each", Dimension.Count, 1m, isBase: true);
        var product = Product.Create(_household, "Lime", each.Id, Clock);
        setup.Units.Add(each);
        setup.Products.Add(product);
        var session = ImportSession.Start(_household, ImportSourceType.Receipt, _userId, Clock);
        session.MarkReady("Corner shop", Clock.UtcNow);
        var line = session.AddLine(1, "BUBLY LIME", SuggestedConfidence.High, null, cases: 2, printedPerCase: 12);
        Assert.True(line.Confirm(product.Id.Value, null, 24m, each.Id.Value, _locationId, null, 12m,
            format: new(12)).IsSuccess);
        setup.ImportSessions.Add(session);
        await setup.SaveChangesAsync();

        // Recreate the exact persisted shape left by the nullable-column migration.
        var match = evidence == "unconfirmed" ? null : new ReceiptMatch(null, ItemSource.ApprovedDescription,
            product.Id.Value, new(product.Id.Value, each.Id.Value, 12, Ambiguous: evidence == "ambiguous"));
        var savedMatch = match is null ? null : System.Text.Json.JsonSerializer.Serialize(match);
        int? approved = evidence is "approved" or "edited" ? 12 : null;
        await setup.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE intake.import_line SET purchase_breakdown = NULL, approved_per_case = {approved},
                receipt_match = CAST({savedMatch} AS jsonb)
            WHERE household_id = {_household.Value} AND line_id = {line.Id.Value}
            """);

        await using var reload = NewIntakeDb();
        var ready = (await new ImportSessionRepository(reload).FindAsync(session.Id))!;
        Assert.Null(Assert.Single(ready.Lines).Breakdown);
        if (evidence == "edited")
        {
            var edit = new ResolveLineCommand(session.Id, line.Id, product.Id.Value, null, 24m, each.Id.Value,
                _locationId, null, 12m, new ImportSessionRepository(reload), new TestTenant(_household.Value),
                reviewToken: ready.ReviewToken);
            Assert.True((await edit.ExecuteAsync()).IsSuccess);
            Assert.Equal(12m, Assert.Single(ready.Lines).Breakdown!.QuantityPerPack);
        }
        var result = await BuildCommand(reload, session.Id, reviewToken: ready.ReviewToken).ExecuteAsync();
        if (evidence is "ambiguous" or "unconfirmed")
        {
            Assert.Equal("Intake.InvalidBreakdown", result.Error.Code);
            Assert.Equal(ImportStatus.Ready, (await reload.ImportSessions.SingleAsync()).Status);
            Assert.Empty(await reload.Stores.ToListAsync());
            Assert.Empty(await reload.StockEntries.ToListAsync());
            Assert.Empty(await reload.PriceObservations.ToListAsync());
            return;
        }

        Assert.True(result.IsSuccess);
        var committed = await reload.ImportLines.Include(l => l.Allocations).SingleAsync();
        Assert.Equal(approved, committed.ApprovedPerCase);
        Assert.Equal(2, committed.Breakdown!.SaleUnits);
        Assert.Equal(12m, committed.Breakdown.QuantityPerPack);
        Assert.Equal(2, committed.Allocations.Count);
        var movements = await reload.StockMovements.ToListAsync();
        Assert.Equal(2, movements.Count);
        Assert.Equal(2, movements.Select(m => m.StockEntryId).Distinct().Count());
        foreach (var allocation in committed.Allocations)
        {
            var movement = Assert.Single(movements, m => m.PurchaseAllocationId == allocation.Id);
            var lot = await reload.StockEntries.SingleAsync(l => l.Id == movement.StockEntryId);
            Assert.Equal(12m, lot.Quantity);
            Assert.Equal(_locationId, lot.LocationId);
        }
        var price = await reload.PriceObservations.SingleAsync();
        Assert.Equal(12m, price.Price);
        Assert.Equal(24m, price.Quantity);
    }

    [Fact]
    public async Task Infeasible_expansion_is_rejected_before_persisting_any_purchase_effects()
    {
        await using var setup = NewIntakeDb();
        var huge = new ManualPurchaseLineInput(_productId.Value, null, null, int.MaxValue,
            _gramsId.Value, _locationId, 12m, Breakdown: new(int.MaxValue, 1, 1m));
        var result = await Manual(setup, ImportSessionId.New(), [huge]).ExecuteAsync();
        Assert.Equal("Intake.InvalidBreakdown", result.Error.Code);
        Assert.Empty(await setup.ImportSessions.ToListAsync());

        var receipt = ImportSession.Start(_household, ImportSourceType.Receipt, _userId, Clock);
        receipt.MarkReady("Corner shop", Clock.UtcNow);
        foreach (var count in new[] { 2048, 2049 })
        {
            var line = receipt.AddLine(receipt.Lines.Count + 1, "Flour", SuggestedConfidence.High, null);
            Assert.True(line.Confirm(_productId.Value, null, count, _gramsId.Value, _locationId, null, 2m,
                breakdown: new(count, 1, 1m)).IsSuccess);
        }
        setup.ImportSessions.Add(receipt);
        await setup.SaveChangesAsync();
        var commit = await BuildCommand(setup, receipt.Id, reviewToken: receipt.ReviewToken).ExecuteAsync();
        Assert.Equal("Intake.PurchaseTooLarge", commit.Error.Code);
        Assert.Equal(ImportStatus.Ready, (await setup.ImportSessions.SingleAsync()).Status);
        Assert.Empty(await setup.Stores.ToListAsync());
        Assert.Empty(await setup.PurchaseAllocations.ToListAsync());
        Assert.Empty(await setup.StockEntries.ToListAsync());
        Assert.Empty(await setup.StockMovements.ToListAsync());
        Assert.Empty(await setup.PriceObservations.ToListAsync());
    }

    [Theory]
    [InlineData("dismissed")]
    [InlineData("restored")]
    [InlineData("persisted conflict")]
    public async Task Store_correction_keeps_reviewed_litres_on_a_restored_purchase(string state)
    {
        var tenant = new TestTenant(_household.Value);
        var litre = CatalogUnit.Create(_household, "L", "litre", Dimension.Volume, 1m, isBase: true);
        var each = CatalogUnit.Create(_household, "ea", "each", Dimension.Count, 1m, isBase: true);
        var milk = Product.Create(_household, "Milk", litre.Id, Clock);
        var garage = Location.Create(_household, "Garage", LocationType.Ambient);
        var store = Store.Create(_household, "Fresh Mart", Clock);
        var session = ImportSession.Start(_household, ImportSourceType.Receipt, _userId, Clock);
        session.MarkReady("Corner shop", Clock.UtcNow);
        var line = session.AddLine(1, "MILK 2 CASES", SuggestedConfidence.High, null,
            suggestedProductId: milk.Id.Value, cases: 2, printedPerCase: 12);
        var portions = new PurchasePortion[]
        {
            new(12m, litre.Id.Value, _locationId, new DateOnly(2026, 8, 21)),
            new(12m, litre.Id.Value, garage.Id.Value, new DateOnly(2026, 8, 24)),
        };
        ReviewReferenceDataProvider Reference(PlantryDbContext context) =>
            new(new ProductRepository(context), new UnitRepository(context), new LocationRepository(context),
                new CategoryRepository(context), new StoreRepository(context));

        await using (var setup = NewIntakeDb())
        {
            setup.Units.AddRange(litre, each);
            setup.Products.Add(milk);
            setup.Locations.Add(garage);
            setup.Stores.Add(store);
            setup.ImportSessions.Add(session);
            await setup.SaveChangesAsync();
            var sessions = new ImportSessionRepository(setup);
            var view = (await new GetSessionForReviewQuery(session.Id, sessions, Reference(setup), tenant)
                .ExecuteAsync()).Value;
            Assert.Null(Assert.Single(view.Lines).ReviewPack);
            var confirm = new ResolveLineCommand(session.Id, line.Id, milk.Id.Value, null, 24m, litre.Id.Value,
                _locationId, null, 12m, sessions, tenant, format: new(12), reviewToken: view.ReviewToken,
                breakdown: new(2, 1, 12m, portions), stockingUnitId: litre.Id.Value);
            Assert.True((await confirm.ExecuteAsync()).IsSuccess);
            Assert.True((await new DismissLineCommand(session.Id, line.Id, sessions, tenant,
                reviewToken: session.ReviewToken).ExecuteAsync()).IsSuccess);
            milk.SetDefaultUnit(each.Id, Clock);
            await setup.SaveChangesAsync();
        }

        await using (var refresh = NewIntakeDb())
        {
            var sessions = new ImportSessionRepository(refresh);
            var current = (await sessions.FindAsync(session.Id))!;
            var suggestion = Assert.Single(await sessions.PacksAsync(_household, [milk.Id.Value], default));
            Assert.Equal(each.Id.Value, suggestion.UnitId);
            Assert.Null(suggestion.UnitsPerCase);

            async Task Restore() => Assert.True((await new RestoreLineCommand(session.Id, line.Id, sessions, tenant,
                reviewToken: current.ReviewToken).ExecuteAsync()).IsSuccess);
            if (state != "dismissed")
                await Restore();
            var header = new CorrectSessionHeaderCommand(session.Id, store.Name, store.Id.Value, null, null,
                sessions, Reference(refresh), Clock, tenant, reviewToken: current.ReviewToken);
            Assert.True((await header.ExecuteAsync()).IsSuccess);
            Assert.Null(Assert.Single(current.Lines).Match!.Pack);
            if (state == "dismissed")
                await Restore();
            if (state == "persisted conflict")
            {
                // A prior review could already have stored the new count unit alongside the original litres.
                var conflicting = new ReceiptMatch(store.Id.Value, ItemSource.Unfamiliar, null,
                    new(milk.Id.Value, each.Id.Value, null));
                var json = System.Text.Json.JsonSerializer.Serialize(conflicting);
                await refresh.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE intake.import_line SET receipt_match = CAST({json} AS jsonb)
                    WHERE household_id = {_household.Value} AND line_id = {line.Id.Value}
                    """);
            }
        }

        await using (var reload = NewIntakeDb())
        {
            var sessions = new ImportSessionRepository(reload);
            var view = (await new GetSessionForReviewQuery(session.Id, sessions, Reference(reload), tenant)
                .ExecuteAsync()).Value;
            var saved = Assert.Single(view.Lines);
            Assert.Equal(LineStatus.Pending, saved.Status);
            Assert.Equal(state == "persisted conflict", saved.Match!.Pack is not null);
            Assert.Null(saved.ReviewPack);
            var shown = Assert.Single(new IntakeReviewHydrationBuilder().Build(view,
                ReviewDate, Clock.UtcNow, TimeZoneInfo.Utc, "$").Lines);
            Assert.Equal(litre.Id.ToString(), shown.Prefill.UnitId);
            Assert.Equal(24m, shown.Prefill.Quantity);
            Assert.Null(shown.Pack);
            Assert.Equal(portions, shown.Breakdown!.Portions);
            var basis = await ReceiptReview.CaseBasisAsync(sessions, _household, session.Id, saved,
                milk.Id.Value, each.Id.Value, default, null);
            Assert.Equal(litre.Id.Value, basis.UnitId);
            Assert.Null(basis.Pack);
            var save = new ResolveLineCommand(session.Id, line.Id, milk.Id.Value, null, 24m, litre.Id.Value,
                _locationId, null, 12m, sessions, tenant, reviewToken: view.ReviewToken,
                breakdown: shown.Breakdown, stockingUnitId: each.Id.Value);
            Assert.True((await save.ExecuteAsync()).IsSuccess);
        }

        Assert.True((await ExecuteCommitWithRealAdaptersAsync(session.Id, null)).IsSuccess);
        await using var verify = NewIntakeDb();
        var committed = await verify.ImportLines.Include(l => l.Allocations).SingleAsync();
        Assert.Null(committed.Match!.Pack);
        Assert.Equal(2, committed.Allocations.Count);
        var lots = await verify.StockEntries.OrderBy(l => l.ExpiryDate).ToListAsync();
        Assert.Equal(portions.Select(p => (p.Quantity, p.UnitId, p.LocationId, p.ExpiryDate)),
            lots.Select(l => (l.Quantity, l.UnitId, l.LocationId, l.ExpiryDate)));
        var price = await verify.PriceObservations.SingleAsync();
        Assert.Equal(12m, price.Price);
        Assert.Equal(24m, price.Quantity);
        Assert.Equal(litre.Id.Value, price.UnitId);
        Assert.Equal(store.Id.Value, price.StoreId);
    }

    [Fact]
    public async Task Restored_familiar_packs_require_individual_confirmation_and_keep_their_destinations()
    {
        var tenant = new TestTenant(_household.Value);
        var each = CatalogUnit.Create(_household, "ea", "each", Dimension.Count, 1m, isBase: true);
        var lime = Product.Create(_household, "Lime", each.Id, Clock);
        var garage = Location.Create(_household, "Garage", LocationType.Ambient);
        var store = Store.Create(_household, "Corner shop", Clock);
        ImportSessionId id;
        await using (var setup = NewIntakeDb())
        {
            setup.Units.Add(each);
            setup.Products.Add(lime);
            setup.Locations.Add(garage);
            setup.Stores.Add(store);
            var teaching = ImportSession.Start(_household, ImportSourceType.Receipt, _userId, Clock);
            teaching.MarkReady(store.Name, Clock.UtcNow);
            var original = teaching.AddLine(1, "LIME", SuggestedConfidence.High, null, cases: 2);
            Assert.True(original.Confirm(lime.Id.Value, null, 24m, each.Id.Value, _locationId, null, 12m,
                format: new(12)).IsSuccess);
            setup.ImportSessions.Add(teaching);
            await setup.SaveChangesAsync();
            Assert.True((await BuildCommand(setup, teaching.Id, reviewToken: teaching.ReviewToken).ExecuteAsync()).IsSuccess);

            var parsed = new ParsedLine(1, "LIME", null, null, 2, "case", 12m, "high", "{}", Cases: 2);
            id = (await new ParseSessionCommand([1], "image/jpeg", _userId, new ImportSessionRepository(setup),
                new FixedReceipt(new ReceiptParseResult(store.Name, [parsed])),
                new CatalogHintProvider(new ProductRepository(setup), new UnitRepository(setup)),
                Clock, tenant).ExecuteAsync()).Value;
        }

        var locations = new PurchasePortion[]
        {
            new(12m, each.Id.Value, _locationId, ReviewDate),
            new(12m, each.Id.Value, garage.Id.Value, ReviewDate.AddDays(1))
        };
        await using (var review = NewIntakeDb())
        {
            var sessions = new ImportSessionRepository(review);
            var session = (await sessions.FindAsync(id))!;
            var line = Assert.Single(session.Lines);
            Assert.True(line.Match!.Approved);
            Assert.Equal(12, line.Match.Pack!.UnitsPerCase);
            var save = new ResolveLineCommand(id, line.Id, lime.Id.Value, null, 24m, each.Id.Value,
                _locationId, null, 12m, sessions, tenant, reviewToken: session.ReviewToken,
                breakdown: new(2, 1, 12m, locations));
            Assert.True((await save.ExecuteAsync()).IsSuccess);
            Assert.True((await new DismissLineCommand(id, line.Id, sessions, tenant,
                reviewToken: session.ReviewToken).ExecuteAsync()).IsSuccess);
            Assert.True((await new RestoreLineCommand(id, line.Id, sessions, tenant,
                reviewToken: session.ReviewToken).ExecuteAsync()).IsSuccess);
        }

        await using (var reload = NewIntakeDb())
        {
            var sessions = new ImportSessionRepository(reload);
            var reference = new ReviewReferenceDataProvider(new ProductRepository(reload), new UnitRepository(reload),
                new LocationRepository(reload), new CategoryRepository(reload), new StoreRepository(reload));
            var view = (await new GetSessionForReviewQuery(id, sessions, reference, tenant).ExecuteAsync()).Value;
            var shown = Assert.Single(new IntakeReviewHydrationBuilder().Build(view,
                ReviewDate, Clock.UtcNow, TimeZoneInfo.Utc, "$").Lines);
            Assert.True(shown.RequiresIndividualReview);
            Assert.Equal(24m, shown.Prefill.Quantity);
            Assert.Equal(locations, shown.Breakdown!.Portions);
            var lineId = ImportLineId.From(Guid.Parse(shown.Line.LineId));
            var bulk = await new ConfirmLinesCommand(id, [lineId], sessions, reference, Clock, tenant,
                reviewToken: view.ReviewToken).ExecuteAsync();
            Assert.Equal("Intake.LineNotConfirmable", bulk.Error.Code);
            var pending = Assert.Single((await sessions.FindAsync(id))!.Lines);
            Assert.Equal(LineStatus.Pending, pending.Status);
            Assert.Equal(locations, pending.Breakdown!.Portions);
            var save = new ResolveLineCommand(id, lineId, lime.Id.Value, null, 24m, each.Id.Value,
                _locationId, null, 12m, sessions, tenant, reviewToken: view.ReviewToken,
                breakdown: shown.Breakdown);
            Assert.True((await save.ExecuteAsync()).IsSuccess);
        }

        Assert.True((await ExecuteCommitWithRealAdaptersAsync(id, null)).IsSuccess);
        await using var verify = NewIntakeDb();
        var lineAfter = await verify.ImportLines.SingleAsync(l => l.SessionId == id);
        var moves = await verify.StockMovements.Where(m => m.SourceRef == lineAfter.Id.Value).ToListAsync();
        var lotIds = moves.Select(m => m.StockEntryId).ToList();
        var lots = await verify.StockEntries.Where(l => lotIds.Contains(l.Id)).OrderBy(l => l.ExpiryDate).ToListAsync();
        Assert.Equal(locations.Select(l => l.LocationId), lots.Select(l => l.LocationId));
        Assert.Equal(locations.Select(l => l.ExpiryDate), lots.Select(l => l.ExpiryDate));
        Assert.Equal(12m, (await verify.PriceObservations.SingleAsync(p => p.SourceRef == id.Value)).Price);
    }

    [Fact]
    public async Task Bubly_receipt_review()
    {
        var tenant = new TestTenant(_household.Value);
        var each = CatalogUnit.Create(_household, "ea", "each", Dimension.Count, 1m, isBase: true);
        var bubly = Product.Create(_household, "Bubly Lime", each.Id, Clock);
        await using (var setup = NewIntakeDb())
        {
            setup.Units.Add(each);
            setup.Products.Add(bubly);
            setup.Stores.Add(Store.Create(_household, "Corner store", Clock));
            await setup.SaveChangesAsync();
        }

        var garage = Location.Create(_household, "Garage", LocationType.Ambient);
        await using (var setup = NewIntakeDb())
        {
            setup.Locations.Add(garage);
            await setup.SaveChangesAsync();
        }

        foreach (var (printedSize, source) in new (int?, ItemSource)[]
        {
            (12, ItemSource.Unfamiliar), (null, ItemSource.Identifier),
            (12, ItemSource.ApprovedPair), (8, ItemSource.Identifier)
        })
        {
            var size = printedSize ?? 12;
            var first = source == ItemSource.Unfamiliar;
            var exact = source == ItemSource.ApprovedPair;
            var teachSize = first || size == 8;
            var text = printedSize is null ? "BUBLY LIME" : $"BUBLY LIME {size}PK";
            var parsedLine = new ParsedLine(1, text, exact ? "Flour" : null, exact ? _productId.Value : null,
                2m, "case", 12m, exact ? "high" : "none",
                $$"""{"receipt_text":"{{text}}","item_id":"0017","cases":2,"per_case":{{printedSize?.ToString() ?? "null"}}}""",
                ItemIdentifier: "0017", Cases: 2, PrintedPerCase: printedSize);
            ImportSessionId id;
            await using (var parse = NewIntakeDb())
            {
                id = (await new ParseSessionCommand([1], "image/jpeg", _userId,
                    new ImportSessionRepository(parse), new FixedReceipt(new ReceiptParseResult(
                        exact ? "Corner  store" : "Corner store", [parsedLine])),
                    new CatalogHintProvider(new ProductRepository(parse), new UnitRepository(parse)),
                    Clock, tenant).ExecuteAsync()).Value;
            }

            var timer = System.Diagnostics.Stopwatch.StartNew();
            await using (var review = NewIntakeDb())
            {
                var sessions = new ImportSessionRepository(review);
                var reference = new ReviewReferenceDataProvider(new ProductRepository(review), new UnitRepository(review),
                    new LocationRepository(review), new CategoryRepository(review), new StoreRepository(review));
                var view = (await new GetSessionForReviewQuery(id, sessions, reference, tenant).ExecuteAsync()).Value;
                var shown = Assert.Single(new IntakeReviewHydrationBuilder().Build(view,
                    ReviewDate, Clock.UtcNow, TimeZoneInfo.Utc, "$").Lines);
                Assert.Equal((await review.Stores.SingleAsync()).Id.Value, view.EffectiveStoreId);
                Assert.Null(view.SelectedStoreId);
                Assert.Equal(exact ? "Corner  store" : "Corner store", view.OriginalMerchantText);
                Assert.Equal(text, shown.ObservedDescription);
                Assert.Equal("0017", shown.ItemIdentifier);
                Assert.Equal(2, shown.ObservedCases);
                Assert.Equal(printedSize, shown.PrintedPerCase);
                Assert.Null(shown.ApprovedPerCase);
                Assert.Equal(source.ToString(), shown.ItemSource);
                Assert.Equal(first ? null : bubly.Id.ToString(), shown.Prefill.ProductId);
                Assert.Null(shown.Prefill.LocationId);
                Assert.Equal(first ? null : each.Id.ToString(), shown.Prefill.UnitId);
                Assert.Equal(first ? 2m : size == 8 ? null : 24m, shown.Prefill.Quantity);
                Assert.Equal(12m, shown.Prefill.Price);
                Assert.Equal(!exact, shown.RequiresIndividualReview);
                Assert.Equal(first ? null : 12, shown.Pack?.UnitsPerCase);
                Assert.Equal(size == 8, shown.Pack?.RequiresChoice ?? false);
                Assert.NotNull(view.ReviewToken);
                var lineId = ImportLineId.From(Guid.Parse(shown.Line.LineId));
                Task<Result> Save(bool approve, CaseFormat? format) => new ResolveLineCommand(id, lineId, bubly.Id.Value,
                    null, 2 * size, each.Id.Value, _locationId, null, 12m, sessions, tenant,
                    format: format, reviewToken: view.ReviewToken, approveStoreItem: approve,
                    breakdown: exact ? new(2, 1, size,
                        [new(size, each.Id.Value, _locationId), new(size, each.Id.Value, garage.Id.Value)]) : null).ExecuteAsync();
                timer.Stop();
                if (size == 8)
                {
                    Assert.Equal("Intake.InvalidFormat", (await Save(true, null)).Error.Code);
                    foreach (var (qty, unit, format) in new (int, Guid, CaseFormat?)[]
                    {
                        (24, _gramsId.Value, null), (16, _gramsId.Value, new(8)), (24, each.Id.Value, new(8))
                    })
                    {
                        var result = await new ResolveLineCommand(id, lineId, bubly.Id.Value, null, qty, unit,
                            _locationId, null, 12m, sessions, tenant, reviewToken: view.ReviewToken,
                            approveStoreItem: true, format: format).ExecuteAsync();
                        Assert.Equal("Intake.InvalidFormat", result.Error.Code);
                    }
                }
                if (source == ItemSource.Identifier)
                    Assert.Equal("Intake.UnapprovedItem", (await Save(false, teachSize ? new(size) : null)).Error.Code);
                Assert.Equal(first ? 0 : exact ? 4 : size == 8 ? 6 : 2, await review.StockEntries.CountAsync());
                timer.Start();
                Assert.True((await Save(true, teachSize ? new(size) : null)).IsSuccess);
                timer.Stop();
                Assert.Equal("Intake.StaleReview", (await Save(true, new(size))).Error.Code);
            }

            timer.Start();
            await using (var reload = NewIntakeDb())
            {
                var confirmed = await reload.ImportLines.SingleAsync(l => l.SessionId == id);
                Assert.Equal(LineStatus.Confirmed, confirmed.Status);
                Assert.Equal(2 * size, confirmed.Quantity);
                Assert.True(confirmed.StoreItemApproved);
                Assert.Equal(teachSize ? size : null, confirmed.ApprovedPerCase);
                Assert.Equal(first ? null : 12, confirmed.Match?.Pack?.UnitsPerCase);
                Assert.Equal(printedSize, confirmed.PrintedPerCase);
                if (exact)
                    Assert.Equal(garage.Id.Value, confirmed.Breakdown!.Portions![1].LocationId);
            }
            timer.Stop();
            Assert.True((await ExecuteCommitWithRealAdaptersAsync(id, null)).IsSuccess);
            await using var verify = NewIntakeDb();
            var line = await verify.ImportLines.SingleAsync(l => l.SessionId == id);
            Assert.Equal(LineStatus.Committed, line.Status);
            Assert.Equal(2 * size, line.Quantity);
            Assert.Equal(text, line.ObservedDescription);
            Assert.Equal("0017", line.ItemIdentifier);
            Assert.Equal(2, line.ObservedCases);
            Assert.Equal(printedSize, line.PrintedPerCase);
            Assert.Equal(teachSize ? size : null, line.ApprovedPerCase);
            Assert.True(line.StoreItemApproved);
            var session = await verify.ImportSessions.SingleAsync(s => s.Id == id);
            Assert.Null(session.SelectedStoreId);
            Assert.Equal((await verify.Stores.SingleAsync()).Id.Value, session.EffectiveStoreId);
            var observationId = PriceObservationId.From(line.PriceObservationId!.Value);
            var observation = await verify.PriceObservations.SingleAsync(p => p.Id == observationId);
            Assert.Equal(session.EffectiveStoreId, observation.StoreId);
            Assert.Equal(12m, observation.Price);
            Assert.Equal(2 * size, observation.Quantity);
            var allocations = await verify.PurchaseAllocations.Where(a => a.LineId == line.Id).ToListAsync();
            Assert.Equal(2, allocations.Count);
            Assert.Equal(exact ? 1 : 0, allocations.Count(a => a.DestinationId == garage.Id.Value));
            var movements = await verify.StockJournalEntries.OfType<StockMovement>().Where(m => m.SourceRef == line.Id.Value).ToListAsync();
            Assert.Equal(2, movements.Count);
            Assert.Equal(2, movements.Select(m => m.StockEntryId).Distinct().Count());
            foreach (var allocation in allocations)
            {
                var movement = Assert.Single(movements, m => m.PurchaseAllocationId == allocation.Id);
                var lot = await verify.StockEntries.SingleAsync(l => l.Id == movement.StockEntryId);
                Assert.Equal(size, lot.Quantity);
                Assert.Equal(allocation.DestinationId, lot.LocationId);
            }
            Assert.Equal(StockAmendmentRestriction.MultipleLots, line.StockRestriction);
            var repository = new ImportSessionRepository(verify);
            Assert.Null(await repository.FindCommittedLineByJournalIdAsync(_household, line.JournalId!.Value));
            var provenance = await repository.FindLinesForProvenanceAsync(_household, movements.Select(m => m.Id.Value).ToList());
            Assert.Equal(2, provenance.Count);
            Assert.All(provenance, row => Assert.Equal(line.Id.Value, row.ImportLineId));
            var originalLots = movements.Select(m => m.StockEntryId).ToList();
            var originalStock = await verify.StockEntries.Where(l => originalLots.Contains(l.Id))
                .OrderBy(l => l.Id).Select(l => new { l.Id, l.Quantity, l.LocationId }).ToListAsync();
            var originalMovements = movements.OrderBy(m => m.Id.Value)
                .Select(m => new { m.Id, m.StockEntryId, m.PurchaseAllocationId, m.Delta }).ToList();
            var originalSpend = await new GetCommittedSessionSummaryQuery(id, repository, tenant).ExecuteAsync();
            Assert.Equal(12m, originalSpend.Value.StockedValue);
            var learned = await repository.PacksAsync(_household, [bubly.Id.Value], default);

            var amend = new AmendCommittedLineCommand(line.Id.Value, 12m, _userId, repository,
                new IntakeAmendStockService(new ProductStockRepository(verify), Clock, tenant,
                    NullLogger<AmendPurchaseCommand>.Instance),
                new IntakeAmendPriceService(new PriceObservationRepository(verify),
                    new UnitPriceCalculator(new UnitRepository(verify)), tenant,
                    NullLogger<RecordAmendedObservationCommand>.Instance),
                Clock, tenant, NullLogger<AmendCommittedLineCommand>.Instance);
            Assert.Equal("Intake.MultipleLots", (await amend.ExecuteAsync()).Error.Code);
            Assert.True((await BuildCommand(verify, id, reviewToken: session.ReviewToken).ExecuteAsync()).IsSuccess);

            await using var after = NewIntakeDb();
            var afterRepo = new ImportSessionRepository(after);
            Assert.Equal(originalStock, await after.StockEntries.Where(l => originalLots.Contains(l.Id))
                .OrderBy(l => l.Id).Select(l => new { l.Id, l.Quantity, l.LocationId }).ToListAsync());
            Assert.Equal(originalMovements, await after.StockMovements.Where(m => m.SourceRef == line.Id.Value)
                .OrderBy(m => m.Id).Select(m => new { m.Id, m.StockEntryId, m.PurchaseAllocationId, m.Delta }).ToListAsync());
            Assert.Equal(2, await after.PurchaseAllocations.CountAsync(a => a.LineId == line.Id));
            var afterPrice = await after.PriceObservations.SingleAsync(p => p.SourceRef == id.Value);
            Assert.Equal(observation.Id, afterPrice.Id);
            Assert.Equal(observation.Price, afterPrice.Price);
            Assert.Equal(observation.Quantity, afterPrice.Quantity);
            Assert.Equal(originalSpend.Value, (await new GetCommittedSessionSummaryQuery(id, afterRepo, tenant).ExecuteAsync()).Value);
            Assert.Equal(learned, await afterRepo.PacksAsync(_household, [bubly.Id.Value], default));
            var edits = first ? "product, size, location" : exact ? "location" :
                size == 8 ? "approve wording, size, location" : "approve wording, location";
            output.WriteLine($"Bubly {text} {source} review {timer.Elapsed.TotalMilliseconds:F2} ms; {edits}; committed {line.Quantity} ea");
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Saved_cases_keep_their_reviewed_unit_when_the_catalog_default_changes(bool savedPack)
    {
        var tenant = new TestTenant(_household.Value);
        var each = CatalogUnit.Create(_household, "ea", "each", Dimension.Count, 1m, isBase: true);
        var litre = CatalogUnit.Create(_household, "L", "litre", Dimension.Volume, 1m, isBase: true);
        var product = Product.Create(_household, "Milk", each.Id, Clock);
        var garage = Location.Create(_household, "Garage", LocationType.Ambient);
        var cellar = Location.Create(_household, "Cellar", LocationType.Ambient);
        var session = ImportSession.Start(_household, ImportSourceType.Receipt, _userId, Clock);
        session.MarkReady("Corner shop", Clock.UtcNow);
        var line = session.AddLine(1, "MILK", SuggestedConfidence.High, null, suggestedProductId: product.Id.Value,
            cases: 2, printedPerCase: 12);
        var portions = new PurchasePortion[]
        {
            new(12m, each.Id.Value, _locationId, new DateOnly(2026, 8, 21)),
            new(12m, each.Id.Value, garage.Id.Value, new DateOnly(2026, 8, 24)),
        };
        await using (var setup = NewIntakeDb())
        {
            setup.Units.AddRange(each, litre);
            setup.Products.Add(product);
            setup.Locations.AddRange(garage, cellar);
            setup.ImportSessions.Add(session);
            await setup.SaveChangesAsync();
            if (savedPack)
                await ReceiptReview.PrepareAsync(session, new ImportSessionRepository(setup), null, default);
            Assert.Equal(savedPack, line.Match?.Pack is not null);
            Assert.True(line.Confirm(product.Id.Value, null, 24m, each.Id.Value, _locationId, null, 12m,
                format: new(12), breakdown: new(2, 1, 12m, portions)).IsSuccess);
            await setup.SaveChangesAsync();
        }
        await using (var catalog = NewIntakeDb())
        {
            var current = await catalog.Products.SingleAsync(p => p.Id == product.Id);
            current.SetDefaultUnit(litre.Id, Clock);
            await catalog.SaveChangesAsync();
        }

        var edited = new[] { portions[0], portions[1] with { LocationId = cellar.Id.Value } };
        await using (var review = NewIntakeDb())
        {
            var sessions = new ImportSessionRepository(review);
            var reference = new ReviewReferenceDataProvider(new ProductRepository(review), new UnitRepository(review),
                new LocationRepository(review), new CategoryRepository(review), new StoreRepository(review));
            var view = (await new GetSessionForReviewQuery(session.Id, sessions, reference, tenant).ExecuteAsync()).Value;
            var shown = Assert.Single(view.Lines);
            var stockUnit = view.ReferenceData.Products.Single(p => p.Id == product.Id.Value).DefaultUnitId;
            Assert.Equal(litre.Id.Value, stockUnit);
            var basis = await ReceiptReview.CaseBasisAsync(sessions, _household, session.Id, shown,
                product.Id.Value, stockUnit, default, null);
            Assert.Equal(each.Id.Value, basis.UnitId);
            Assert.Equal(savedPack, basis.Pack is not null);

            Task<Result> Save(Guid unit, PurchasePortion[] destinations) =>
                new ResolveLineCommand(session.Id, line.Id, product.Id.Value, null, 24m, unit, _locationId, null, 12m,
                    sessions, tenant, reviewToken: view.ReviewToken, breakdown: shown.Breakdown! with { Portions = destinations },
                    stockingUnitId: stockUnit).ExecuteAsync();

            var converted = edited.Select(p => p with { UnitId = stockUnit }).ToArray();
            Assert.Equal("Intake.InvalidFormat", (await Save(stockUnit, converted)).Error.Code);
            Assert.True((await Save(each.Id.Value, edited)).IsSuccess);
        }

        await using (var reload = NewIntakeDb())
        {
            var saved = (await new ImportSessionRepository(reload).FindAsync(session.Id))!;
            var reviewed = Assert.Single(saved.Lines);
            Assert.Equal(each.Id.Value, reviewed.UnitId);
            Assert.Equal(12, reviewed.ApprovedPerCase);
            Assert.Equal(edited, reviewed.Breakdown!.Portions);
            Assert.Equal(savedPack, reviewed.Match?.Pack is not null);
            Assert.True((await BuildCommand(reload, session.Id, reviewToken: saved.ReviewToken).ExecuteAsync()).IsSuccess);
        }

        await using var verify = NewIntakeDb();
        var allocations = await verify.PurchaseAllocations.ToListAsync();
        var movements = await verify.StockMovements.ToListAsync();
        Assert.Equal(2, allocations.Count);
        Assert.Equal(2, movements.Count);
        Assert.Equal(2, movements.Select(m => m.StockEntryId).Distinct().Count());
        foreach (var allocation in allocations)
        {
            var movement = Assert.Single(movements, m => m.PurchaseAllocationId == allocation.Id);
            var lot = await verify.StockEntries.SingleAsync(l => l.Id == movement.StockEntryId);
            var portion = Assert.Single(edited, p => p.LocationId == allocation.DestinationId);
            Assert.Equal((portion.Quantity, portion.UnitId, portion.LocationId, portion.ExpiryDate),
                (lot.Quantity, lot.UnitId, lot.LocationId, lot.ExpiryDate));
        }
        var price = await verify.PriceObservations.SingleAsync();
        Assert.Equal(each.Id.Value, price.UnitId);
        Assert.Equal(24m, price.Quantity);
        Assert.Equal(12m, price.Price);
    }

    [Fact]
    public async Task Case_rematch_without_pack_history_requires_the_replacement_stock_unit_for_both_lots()
    {
        var tenant = new TestTenant(_household.Value);
        var each = CatalogUnit.Create(_household, "ea", "each", Dimension.Count, 1m, isBase: true);
        var litre = CatalogUnit.Create(_household, "L", "litre", Dimension.Volume, 1m, isBase: true);
        var cartons = Product.Create(_household, "Cartons", each.Id, Clock);
        var milk = Product.Create(_household, "Milk", litre.Id, Clock);
        var garage = Location.Create(_household, "Garage", LocationType.Ambient);
        var session = ImportSession.Start(_household, ImportSourceType.Receipt, _userId, Clock);
        session.MarkReady("Corner shop", Clock.UtcNow);
        var line = session.AddLine(1, "MILK", SuggestedConfidence.High, null, cases: 2);
        var portions = new PurchasePortion[]
        {
            new(12m, each.Id.Value, _locationId, new DateOnly(2026, 8, 21)),
            new(12m, each.Id.Value, garage.Id.Value, new DateOnly(2026, 8, 24)),
        };
        var original = new PurchaseBreakdown(2, 1, 12m, portions);
        Assert.True(line.Confirm(cartons.Id.Value, null, 24m, each.Id.Value, _locationId, null, 12m,
            format: new(12), breakdown: original).IsSuccess);
        await using (var setup = NewIntakeDb())
        {
            setup.Units.AddRange(each, litre);
            setup.Products.AddRange(cartons, milk);
            setup.Locations.Add(garage);
            setup.ImportSessions.Add(session);
            await setup.SaveChangesAsync();
        }

        var corrected = portions.Select(p => p with { UnitId = litre.Id.Value }).ToArray();
        await using (var review = NewIntakeDb())
        {
            var sessions = new ImportSessionRepository(review);
            var reference = new ReviewReferenceDataProvider(new ProductRepository(review), new UnitRepository(review),
                new LocationRepository(review), new CategoryRepository(review), new StoreRepository(review));
            var view = (await new GetSessionForReviewQuery(session.Id, sessions, reference, tenant).ExecuteAsync()).Value;
            var stockUnit = view.ReferenceData.Products.Single(p => p.Id == milk.Id.Value).DefaultUnitId;
            Assert.Equal(litre.Id.Value, stockUnit);
            Assert.Empty(await sessions.PacksAsync(_household, [milk.Id.Value], default));

            Task<Result> Save(Guid unit, PurchaseBreakdown breakdown) =>
                new ResolveLineCommand(session.Id, line.Id, milk.Id.Value, null, 24m, unit, _locationId, null, 12m,
                    sessions, tenant, format: new(12), reviewToken: view.ReviewToken, breakdown: breakdown,
                    stockingUnitId: stockUnit).ExecuteAsync();

            Assert.Equal("Intake.InvalidFormat", (await Save(each.Id.Value, original)).Error.Code);
            Assert.Equal("Intake.InvalidBreakdown", (await Save(stockUnit, original)).Error.Code);
            var unchanged = (await sessions.FindAsync(session.Id))!;
            Assert.Equal(view.ReviewToken, unchanged.ReviewToken);
            Assert.Equal(cartons.Id.Value, Assert.Single(unchanged.Lines).ProductId);
            Assert.Equal(portions, unchanged.Lines.Single().Breakdown!.Portions);
            Assert.True((await Save(stockUnit, original with { Portions = corrected })).IsSuccess);
        }

        Assert.True((await ExecuteCommitWithRealAdaptersAsync(session.Id, null)).IsSuccess);
        await using var verify = NewIntakeDb();
        var committed = await verify.ImportLines.Include(l => l.Allocations).SingleAsync();
        Assert.Equal(milk.Id.Value, committed.ProductId);
        Assert.Equal(litre.Id.Value, committed.UnitId);
        Assert.Equal(corrected, committed.Breakdown!.Portions);
        Assert.Equal(2, committed.Allocations.Count);
        var lots = await verify.StockEntries.OrderBy(l => l.ExpiryDate).ToListAsync();
        Assert.Equal(corrected.Select(p => (p.Quantity, p.UnitId, p.LocationId, p.ExpiryDate)),
            lots.Select(l => (l.Quantity, l.UnitId, l.LocationId, l.ExpiryDate)));
        var price = await verify.PriceObservations.SingleAsync();
        Assert.Equal(milk.Id.Value, price.ProductId);
        Assert.Equal(litre.Id.Value, price.UnitId);
        Assert.Equal(24m, price.Quantity);
        Assert.Equal(12m, price.Price);
    }

    [Fact]
    public async Task Reopening_a_rematch_restores_only_the_original_product_pack_and_measured_basis()
    {
        var tenant = new TestTenant(_household.Value);
        var unit = CatalogUnit.Create(_household, "ea", "each", Dimension.Count, 1m, isBase: true);
        var original = Product.Create(_household, "Lime", unit.Id, Clock);
        var replacement = Product.Create(_household, "Cherry", unit.Id, Clock);
        var store = Store.Create(_household, "Corner store", Clock);
        ImportSessionId id;
        await using (var setup = NewIntakeDb())
        {
            setup.Units.Add(unit);
            setup.Products.AddRange(original, replacement);
            setup.Stores.Add(store);
            foreach (var (product, size, count) in new[] { (original, 12, 8), (replacement, 6, 3) })
            {
                var receipt = ImportSession.Start(_household, ImportSourceType.Receipt, _userId, Clock);
                var cases = receipt.AddLine(1, product.Name + " CASE", SuggestedConfidence.None, null,
                    itemIdentifier: product.Id == original.Id ? "0017" : "0020", cases: 2);
                var measured = receipt.AddLine(2, product.Name + " WEIGHT", SuggestedConfidence.None, null,
                    receiptWeight: 1000m, receiptWeightUnitLabel: "g");
                receipt.MarkReady(store.Name, Clock.UtcNow);
                cases.Confirm(product.Id.Value, null, 2 * size, unit.Id.Value, _locationId, null, null,
                    format: new CaseFormat(size));
                measured.Confirm(product.Id.Value, null, count, unit.Id.Value, _locationId, null, null,
                    quantityEntered: true);
                cases.MarkCommitted(Guid.NewGuid(), null);
                measured.MarkCommitted(Guid.NewGuid(), null, receiptWeightUnitId: _gramsId.Value);
                receipt.MarkCommitted(Clock.UtcNow, store.Id.Value);
                setup.ImportSessions.Add(receipt);
            }
            await setup.SaveChangesAsync();
            var parsed = new ReceiptParseResult(store.Name,
            [
                new ParsedLine(1, "Lime CASE", null, null, 2m, "case", 12m, "none", "{}", ItemIdentifier: "0017", Cases: 2),
                new ParsedLine(2, "Lime WEIGHT", null, null, 1000m, "g", 4m, "none", "{}"),
                new ParsedLine(3, "Cherry CASE", null, null, 2m, "case", 10m, "none", "{}", Cases: 2)
            ]);
            id = (await new ParseSessionCommand([1], "image/jpeg", _userId, new ImportSessionRepository(setup),
                new FixedReceipt(parsed), new CatalogHintProvider(new ProductRepository(setup), new UnitRepository(setup)),
                Clock, tenant).ExecuteAsync()).Value;
        }

        await using (var review = NewIntakeDb())
        {
            var sessions = new ImportSessionRepository(review);
            var session = (await sessions.FindAsync(id))!;
            var cases = session.Lines.Single(l => l.LineNo == 1);
            var measured = session.Lines.Single(l => l.LineNo == 2);
            var other = session.Lines.Single(l => l.LineNo == 3);
            Assert.Equal(12, cases.Match!.Pack!.UnitsPerCase);
            Assert.Equal(8, measured.CountSuggestion!.Count);
            var unchanged = other.Match;
            Task<Result> Rematch(ImportLine line, decimal quantity, string? basis = null) =>
                new ResolveLineCommand(id, line.Id, replacement.Id.Value, null, quantity, unit.Id.Value,
                    _locationId, null, line.SuggestedPrice, sessions, tenant,
                    basisToken: basis, reviewToken: session.ReviewToken).ExecuteAsync();
            Assert.True((await Rematch(cases, 12)).IsSuccess);
            var sale = new MeasuredSale(measured.Id.Value, replacement.Id.Value, 1000m, "g", null);
            var preview = (await sessions.SuggestCountsAsync(_household, [sale], default))[measured.Id.Value];
            Assert.True((await Rematch(measured, 3, preview.BasisToken(measured.Id.Value))).IsSuccess);
            Assert.Equal(6, cases.Match!.Pack!.UnitsPerCase);
            Assert.Equal(3, measured.CountSuggestion!.Count);
            foreach (var line in new[] { cases, measured })
                Assert.True((await new ReopenLineCommand(id, line.Id, sessions, tenant,
                    reviewToken: session.ReviewToken).ExecuteAsync()).IsSuccess);
            Assert.Equal(unchanged, other.Match);
        }

        await using var reload = NewIntakeDb();
        var reference = new ReviewReferenceDataProvider(new ProductRepository(reload), new UnitRepository(reload),
            new LocationRepository(reload), new CategoryRepository(reload), new StoreRepository(reload));
        var view = (await new GetSessionForReviewQuery(id, new ImportSessionRepository(reload), reference, tenant)
            .ExecuteAsync()).Value;
        var rows = new IntakeReviewHydrationBuilder().Build(view, ReviewDate, Clock.UtcNow, TimeZoneInfo.Utc, "$").Lines;
        Assert.Equal(original.Id.ToString(), rows[0].Prefill.ProductId);
        Assert.Equal(unit.Id.ToString(), rows[0].Prefill.UnitId);
        Assert.Equal(24m, rows[0].Prefill.Quantity);
        Assert.Equal(12, rows[0].Pack!.UnitsPerCase);
        Assert.Equal("ApprovedPair", rows[0].ItemSource);
        Assert.Equal(original.Id.ToString(), rows[1].Prefill.ProductId);
        Assert.Equal(8m, rows[1].Prefill.Quantity);
        Assert.Equal("PurchaseHistory", rows[1].Estimate!.Source);
        Assert.Equal(1, rows[1].Estimate!.Purchases);
        Assert.All(rows, row =>
        {
            Assert.Equal("Pending", row.Line.Status);
            Assert.Null(row.ApprovedPerCase);
            Assert.Null(row.QuantityEntered);
            Assert.Null(row.StoreItemApproved);
        });
        Assert.Empty(await reload.StockEntries.ToListAsync());
        Assert.Empty(await reload.PriceObservations.ToListAsync());
    }

    [Fact]
    public async Task Receipt_recognition_uses_committed_pairs_and_independent_formats_and_refreshes_only_changed_inputs()
    {
        var tenant = new TestTenant(_household.Value);
        var unit = CatalogUnit.Create(_household, "ea", "each", Dimension.Count, 1m, isBase: true);
        var lime = Product.Create(_household, "Bubly Lime", unit.Id, Clock);
        var cherry = Product.Create(_household, "Bubly Cherry", unit.Id, Clock);
        lime.SetDefaultLocation(LocationId.From(_locationId), Clock);
        var store = Store.Create(_household, "Corner store", Clock);
        var other = Store.Create(_household, "Other store", Clock);
        Guid flagged;
        await using (var setup = NewIntakeDb())
        {
            setup.Units.Add(unit);
            setup.Products.AddRange(lime, cherry);
            setup.Stores.AddRange(store, other);

            Guid Teach(Store merchant, string description, string? identifier, Product product,
                int? format = null, bool flag = false, bool manual = false)
            {
                var receipt = ImportSession.Start(_household, manual ? ImportSourceType.Manual : ImportSourceType.Receipt,
                    _userId, Clock);
                var line = receipt.AddLine(1, description, SuggestedConfidence.None, null,
                    itemIdentifier: identifier, cases: format.HasValue ? 2 : null);
                receipt.MarkReady(merchant.Name, Clock.UtcNow);
                line.Confirm(product.Id.Value, null, 2 * (format ?? 12), unit.Id.Value, _locationId, null, null,
                    format: format is { } size ? new(size) : null);
                line.MarkCommitted(Guid.NewGuid(), null);
                if (flag)
                    line.FlagAssociation();
                receipt.MarkCommitted(Clock.UtcNow, merchant.Id.Value);
                setup.ImportSessions.Add(receipt);
                return line.Id.Value;
            }

            Teach(store, "LIME", "0017", lime, 12);
            Teach(store, "LIME MRJ", "0018", lime);
            Teach(store, "CHERRY", "0020", cherry);
            Teach(store, "MIX", "0001", lime);
            Teach(store, "MIX", "0002", cherry);
            Teach(store, "OLD", "0003", lime);
            flagged = Teach(store, "OLD", "0003", lime, 8, flag: true);
            Teach(store, "MANUAL", "0004", cherry, 8, manual: true);
            Teach(other, "LIME", "0017", cherry);
            await setup.SaveChangesAsync();
        }

        var parsed = new (string Text, string? Identifier)[]
        {
            ("LIME", "0017"), ("LIME", null), ("LIME", "0018"), ("LIME MRJ", "0017"),
            ("LIME", "0099"), ("MIX", null), ("OLD", "0003"), ("MANUAL", "0004"),
            ("CHERRY", "0020"), ("LIME MRJ", "0018")
        };
        var lines = parsed.Select((pair, index) => new ParsedLine(index + 1, pair.Text, null, null,
            2, "case", null, "none", "{}", ItemIdentifier: pair.Identifier, Cases: 2)).ToList();
        ImportSessionId id;
        var counter = new QueryCountingInterceptor();
        await using (var parse = new PlantryDbContext(new DbContextOptionsBuilder<PlantryDbContext>()
            .UseNpgsql(db.ConnectionString).AddInterceptors(counter).Options))
        {
            parse.SetHouseholdId(_household.Value);
            var repository = new ImportSessionRepository(parse);
            id = (await new ParseSessionCommand([1], "image/jpeg", _userId,
                repository, new FixedReceipt(new ReceiptParseResult("Corner store", lines)),
                new CatalogHintProvider(new ProductRepository(parse), new UnitRepository(parse)),
                Clock, tenant).ExecuteAsync()).Value;
            Assert.Equal(1, counter.CountMatching("l.observed_description = ANY"));
            Assert.Equal(1, counter.CountMatching("l.approved_per_case > 0"));
            Assert.Empty(await repository.StoreItemsAsync(HouseholdId.New(), store.Id.Value, ["LIME"], ["0017"], default));
            Assert.Empty(await repository.PacksAsync(HouseholdId.New(), [lime.Id.Value], default));
            Assert.Empty(await parse.StockEntries.ToListAsync());
        }

        await using (var changedHistory = NewIntakeDb())
        {
            var previous = await changedHistory.ImportLines.SingleAsync(l => l.Id == ImportLineId.From(flagged));
            Assert.True(previous.AssociationFlagged);
            var original = await changedHistory.ImportLines.SingleAsync(l => l.ObservedDescription == "LIME"
                && l.ProductId == lime.Id.Value && l.Status == LineStatus.Committed);
            original.FlagAssociation();
            await changedHistory.SaveChangesAsync();
        }

        await using var review = NewIntakeDb();
        var sessions = new ImportSessionRepository(review);
        var reference = new ReviewReferenceDataProvider(new ProductRepository(review), new UnitRepository(review),
            new LocationRepository(review), new CategoryRepository(review), new StoreRepository(review));
        var view = (await new GetSessionForReviewQuery(id, sessions, reference, tenant).ExecuteAsync()).Value;
        Assert.Equal(new[]
        {
            ItemSource.ApprovedPair, ItemSource.ApprovedDescription, ItemSource.Description, ItemSource.Description,
            ItemSource.Description, ItemSource.Ambiguous, ItemSource.Flagged, ItemSource.Unfamiliar,
            ItemSource.ApprovedPair, ItemSource.ApprovedPair
        }, view.Lines.Select(l => l.Match!.Source));
        Assert.Equal(12, view.Lines[0].Match!.Pack!.UnitsPerCase);
        Assert.Null(view.Lines[8].Match!.Pack!.UnitsPerCase);
        Assert.Null(view.Lines[6].Match!.ProductId);
        Assert.Null(view.Lines[7].Match!.ProductId);
        var confirm = new ConfirmLinesCommand(id, [ImportLineId.From(view.Lines[2].LineId)], sessions,
            reference, Clock, tenant, reviewToken: view.ReviewToken);
        Assert.Equal("Intake.LineNotConfirmable", (await confirm.ExecuteAsync()).Error.Code);

        var approved = new ConfirmLinesCommand(id, [ImportLineId.From(view.Lines[1].LineId)], sessions,
            reference, Clock, tenant, reviewToken: view.ReviewToken);
        Assert.True((await approved.ExecuteAsync()).IsSuccess);
        var confirmed = (await new GetSessionForReviewQuery(id, sessions, reference, tenant).ExecuteAsync()).Value;
        Assert.Equal(24, confirmed.Lines[1].Quantity);
        Assert.Null(confirmed.Lines[1].ApprovedPerCase);
        var clearedId = ImportLineId.From(confirmed.Lines[0].LineId);
        var clear = new ResolveLineCommand(id, clearedId, lime.Id.Value, null, null, unit.Id.Value,
            _locationId, null, 12m, sessions, tenant, reviewToken: confirmed.ReviewToken, format: new(null));
        Assert.True((await clear.ExecuteAsync()).IsSuccess);
        await using (var reload = NewIntakeDb())
        {
            var saved = await reload.ImportLines.SingleAsync(l => l.Id == clearedId);
            Assert.Equal(LineStatus.Pending, saved.Status);
            Assert.True(saved.Match!.Pack!.Cleared);
            Assert.Null(saved.ApprovedPerCase);
            Assert.Null(saved.Quantity);
            var prefill = ReviewPrefill.ComputePrefill(ReviewLineView.FromDomain(saved),
                ReviewPrefill.BuildLookups(view.ReferenceData), ReviewDate);
            Assert.Null(prefill.Qty);
            Assert.Equal(12m, prefill.Price);
        }
        var clearedToken = (await sessions.FindAsync(id))!.ReviewToken;
        var bypass = new ResolveLineCommand(id, clearedId, lime.Id.Value, null, 24, unit.Id.Value,
            _locationId, null, 13m, sessions, tenant, reviewToken: clearedToken);
        Assert.Equal("Intake.InvalidFormat", (await bypass.ExecuteAsync()).Error.Code);
        var priceOnly = new ResolveLineCommand(id, clearedId, lime.Id.Value, null, null, unit.Id.Value,
            _locationId, null, 13m, sessions, tenant, reviewToken: clearedToken);
        Assert.True((await priceOnly.ExecuteAsync()).IsSuccess);
        var afterPrice = (await sessions.FindAsync(id))!;
        var cleared = afterPrice.Lines.Single(l => l.Id == clearedId);
        Assert.True(cleared.Match!.Pack!.Cleared);
        Assert.Null(cleared.ApprovedPerCase);
        Assert.Equal(13m, cleared.Price);
        var dismissed = ImportLineId.From(confirmed.Lines[9].LineId);
        Assert.True((await new DismissLineCommand(id, dismissed, sessions, tenant,
            reviewToken: afterPrice.ReviewToken).ExecuteAsync()).IsSuccess);
        var afterDismiss = (await sessions.FindAsync(id))!.ReviewToken;
        var edit = new CorrectSessionHeaderCommand(id, other.Name, other.Id.Value, null, null,
            sessions, reference, Clock, tenant, reviewToken: afterDismiss);
        Assert.True((await edit.ExecuteAsync()).IsSuccess);
        Assert.Equal("Intake.StaleReview", (await edit.ExecuteAsync()).Error.Code);
        var afterSwitch = (await sessions.FindAsync(id))!.ReviewToken;
        Assert.True((await new RestoreLineCommand(id, dismissed, sessions, tenant,
            reviewToken: afterSwitch).ExecuteAsync()).IsSuccess);
        var switched = (await new GetSessionForReviewQuery(id, sessions, reference, tenant).ExecuteAsync()).Value;
        var staleBulk = new ConfirmLinesCommand(id, [dismissed], sessions, reference, Clock, tenant,
            reviewToken: switched.ReviewToken);
        Assert.Equal("Intake.LineNotConfirmable", (await staleBulk.ExecuteAsync()).Error.Code);
        Assert.Equal(cherry.Id.Value, switched.Lines[0].Match!.ProductId);
        Assert.Equal(lime.Id.Value, switched.Lines[0].ProductId);
        Assert.True(switched.Lines[0].Match!.Pack!.Cleared);
        Assert.Equal(13m, switched.Lines[0].Price);
        Assert.Null(switched.Lines[0].Quantity);
        Assert.False(switched.Lines[1].StoreItemApproved);
        Assert.Equal(24, switched.Lines[1].Quantity);
        Assert.Equal(ItemSource.Unfamiliar, switched.Lines[9].Match!.Source);
        Assert.Null(switched.Lines[9].Match!.Pack);
        Assert.Empty(await review.StockEntries.ToListAsync());
        Assert.Empty(await review.PriceObservations.ToListAsync());
    }

    [Fact]
    public async Task Unpriced_receipt_keeps_each_observed_pair_and_only_explicit_format_answers()
    {
        var tenant = new TestTenant(_household.Value);
        ImportSessionId id;
        await using (var parse = NewIntakeDb())
        {
            var receipt = GeminiReceiptParser.MapResponse("""
                {"merchant":"New Grocer","lines":[
                    {"receipt_text":"BUBLY LIME MRJ","item_id":"0017","quantity":2,"cases":2,"per_case":8},
                    {"receipt_text":"BUBLY LIME","quantity":24},
                    {"item_id":"0017","quantity":1}
                ]}
                """);
            id = (await new ParseSessionCommand([1], "image/jpeg", _userId,
                new ImportSessionRepository(parse), new FixedReceipt(receipt),
                new CatalogHintProvider(new ProductRepository(parse), new UnitRepository(parse)),
                Clock, tenant).ExecuteAsync()).Value;
        }

        await using (var review = NewIntakeDb())
        {
            var sessions = new ImportSessionRepository(review);
            var reference = new ReviewReferenceDataProvider(new ProductRepository(review), new UnitRepository(review),
                new LocationRepository(review), new CategoryRepository(review), new StoreRepository(review));
            var view = (await new GetSessionForReviewQuery(id, sessions, reference, tenant).ExecuteAsync()).Value;
            Assert.Null(view.EffectiveStoreId);
            Assert.Empty(await review.Stores.ToListAsync());
            var identifierOnly = Assert.Single(view.Lines, row => row.LineNo == 3);
            Assert.Equal("0017", identifierOnly.ItemIdentifier);
            Assert.Null(identifierOnly.ObservedDescription);
            Assert.Null(identifierOnly.StoreItemApproved);
            foreach (var row in view.Lines)
            {
                var format = row.LineNo == 1 ? new CaseFormat(12) : null;
                Assert.True((await new ResolveLineCommand(id, ImportLineId.From(row.LineId), _productId.Value,
                    null, 24, _gramsId.Value, _locationId, null, null, sessions, tenant, format: format,
                    reviewToken: (await sessions.FindAsync(id))!.ReviewToken,
                    stockingUnitId: view.ReferenceData.Products.Single(p => p.Id == _productId.Value).DefaultUnitId)
                    .ExecuteAsync()).IsSuccess);
            }
        }

        Assert.True((await ExecuteCommitWithRealAdaptersAsync(id, null)).IsSuccess);
        await using var verify = NewIntakeDb();
        var session = await verify.ImportSessions.Include(s => s.Lines).SingleAsync();
        var store = await verify.Stores.SingleAsync();
        Assert.Equal("New Grocer", store.Name);
        Assert.Equal(store.Id.Value, session.EffectiveStoreId);
        Assert.Null(session.SelectedStoreId);
        Assert.Empty(await verify.PriceObservations.ToListAsync());
        var first = Assert.Single(session.Lines, line => line.LineNo == 1);
        Assert.True(first.StoreItemApproved);
        Assert.Equal("BUBLY LIME MRJ", first.ObservedDescription);
        Assert.Equal("0017", first.ItemIdentifier);
        Assert.Equal(2, first.ObservedCases);
        Assert.Equal(8, first.PrintedPerCase);
        Assert.Equal(12, first.ApprovedPerCase);
        var second = Assert.Single(session.Lines, line => line.LineNo == 2);
        Assert.Equal("BUBLY LIME", second.ObservedDescription);
        Assert.Null(second.ItemIdentifier);
        Assert.Null(second.ObservedCases);
        Assert.Null(second.PrintedPerCase);
        Assert.Null(second.ApprovedPerCase);
        Assert.True(second.StoreItemApproved);
        var third = Assert.Single(session.Lines, line => line.LineNo == 3);
        Assert.Equal("0017", third.ItemIdentifier);
        Assert.Null(third.ObservedDescription);
        Assert.Null(third.StoreItemApproved);
    }

    private sealed class FixedReceipt(ReceiptParseResult receipt) : IReceiptParser
    {
        public Task<ReceiptParseResult> ParseAsync(byte[] imageBytes, string contentType,
            IReadOnlyList<ProductHint> catalogHints, CancellationToken ct = default) => Task.FromResult(receipt);
    }

    [Fact]
    public async Task Changing_store_invalidates_only_the_association_and_rejects_a_foreign_selection()
    {
        var tenant = new TestTenant(_household.Value);
        var first = Store.Create(_household, "Corner store", Clock);
        var second = Store.Create(_household, "Other", Clock);
        var foreign = Store.Create(HouseholdId.New(), "Elsewhere", Clock);
        await using (var other = NewIntakeDbFor(foreign.HouseholdId))
        {
            other.Stores.Add(foreign);
            await other.SaveChangesAsync();
        }

        ImportSessionId id;
        await using (var setup = NewIntakeDb())
        {
            setup.Stores.AddRange(first, second);
            var session = ImportSession.Start(_household, ImportSourceType.Receipt, _userId, Clock);
            var line = session.AddLine(1, "BUBLY LIME MRJ", SuggestedConfidence.None, null,
                itemIdentifier: "0017", cases: 2, printedPerCase: 8);
            session.MarkReady("Corner  store", Clock.UtcNow);
            line.Confirm(_productId.Value, null, 24, _gramsId.Value, _locationId, null, 12, format: new CaseFormat(12));
            setup.ImportSessions.Add(session);
            await setup.SaveChangesAsync();
            id = session.Id;
        }

        await using (var review = NewIntakeDb())
        {
            var sessions = new ImportSessionRepository(review);
            var reference = new ReviewReferenceDataProvider(new ProductRepository(review), new UnitRepository(review),
                new LocationRepository(review), new CategoryRepository(review), new StoreRepository(review));
            async Task<Result> Edit(Guid store) => await new CorrectSessionHeaderCommand(id, "Reviewed", store, null, null,
                sessions, reference, Clock, tenant, reviewToken: (await sessions.FindAsync(id))!.ReviewToken).ExecuteAsync();
            Assert.Equal("Intake.UnknownStore", (await Edit(foreign.Id.Value)).Error.Code);
            Assert.True((await Edit(first.Id.Value)).IsSuccess);
            Assert.True((await review.ImportLines.SingleAsync()).StoreItemApproved);
            Assert.True((await Edit(second.Id.Value)).IsSuccess);
        }

        await using (var reload = NewIntakeDb())
        {
            var session = await reload.ImportSessions.Include(s => s.Lines).SingleAsync();
            Assert.Equal("Corner  store", session.OriginalMerchantText);
            Assert.Equal("Reviewed", session.MerchantText);
            Assert.Equal(second.Id.Value, session.SelectedStoreId);
            var line = Assert.Single(session.Lines);
            Assert.False(line.StoreItemApproved);
            Assert.Equal("BUBLY LIME MRJ", line.ObservedDescription);
            Assert.Equal("0017", line.ItemIdentifier);
            Assert.Equal(2, line.ObservedCases);
            Assert.Equal(8, line.PrintedPerCase);
            Assert.Equal(12, line.ApprovedPerCase);
            Assert.Equal(_productId.Value, line.ProductId);
            Assert.Equal(24, line.Quantity);
        }

        Assert.True((await ExecuteCommitWithRealAdaptersAsync(id, null)).IsSuccess);
        await using var verify = NewIntakeDb();
        Assert.Equal(second.Id.Value, (await verify.ImportSessions.SingleAsync()).EffectiveStoreId);
        Assert.Equal(second.Id.Value, (await verify.PriceObservations.SingleAsync()).StoreId);
        Assert.False((await verify.ImportLines.SingleAsync()).StoreItemApproved);
        Assert.Equal(2, await verify.Stores.CountAsync());
    }

    [Theory]
    [InlineData("Unknown Store", true)]
    [InlineData("  ", false)]
    public async Task No_store_is_created_for_dismissed_or_blank_receipts(string merchant, bool dismissed)
    {
        await using var setup = NewIntakeDb();
        var session = ImportSession.Start(_household, ImportSourceType.Receipt, _userId, Clock);
        var line = session.AddLine(1, "BUBLY LIME", SuggestedConfidence.None, null);
        session.MarkReady(merchant, Clock.UtcNow);
        if (dismissed)
            line.Dismiss();
        else
            line.Confirm(_productId.Value, null, 24, _gramsId.Value, _locationId, null, null);
        setup.ImportSessions.Add(session);
        await setup.SaveChangesAsync();

        Assert.True((await ExecuteCommitWithRealAdaptersAsync(session.Id, null)).IsSuccess);
        await using var verify = NewIntakeDb();
        Assert.Null((await verify.ImportSessions.SingleAsync()).EffectiveStoreId);
        Assert.Empty(await verify.Stores.ToListAsync());
        Assert.NotEqual(true, (await verify.ImportLines.SingleAsync()).StoreItemApproved);
    }

    [Fact]
    public async Task A_stale_selected_store_cannot_commit_even_without_a_price()
    {
        await using var setup = NewIntakeDb();
        var store = Store.Create(_household, "Closed", Clock);
        var session = ImportSession.Start(_household, ImportSourceType.Receipt, _userId, Clock);
        session.MarkReady("Closed", Clock.UtcNow);
        session.CorrectHeader("Closed", store.Id.Value, null, null, Clock);
        session.AddLine(1, "BUBLY LIME", SuggestedConfidence.None, null)
            .Confirm(_productId.Value, null, 24, _gramsId.Value, _locationId, null, null);
        setup.Stores.Add(store);
        setup.ImportSessions.Add(session);
        await setup.SaveChangesAsync();

        store.Archive(Clock);
        await setup.SaveChangesAsync();
        var result = await ExecuteCommitWithRealAdaptersAsync(session.Id, null);
        Assert.Equal("Intake.UnknownStore", result.Error.Code);
        await using var verify = NewIntakeDb();
        var saved = await verify.ImportSessions.SingleAsync();
        Assert.Equal(ImportStatus.Ready, saved.Status);
        Assert.Null(saved.EffectiveStoreId);
        Assert.Empty(await verify.StockEntries.ToListAsync());
    }

    private sealed class MeasuredReceipt(ParsedLine line) : IReceiptParser
    {
        public Task<ReceiptParseResult> ParseAsync(byte[] imageBytes, string contentType,
            IReadOnlyList<ProductHint> catalogHints, CancellationToken ct = default) =>
            Task.FromResult(new ReceiptParseResult("Corner store", [line]));
    }

    [Theory]
    [InlineData(null, 8, false)] // unmatched at parse, count entered during review
    [InlineData(8, 8, false)]    // unchanged estimate
    [InlineData(8, 7, true)]     // corrected estimate, existing confirmed conversion
    public async Task Measured_receipt_preserves_weight_and_count_evidence_across_reload(
        int? estimate, int count, bool existingConversion)
    {
        var tenant = new TestTenant(_household.Value);
        var kg = CatalogUnit.Create(_household, "kg", "kilogram", Dimension.Mass, 1000m);
        var each = CatalogUnit.Create(_household, "ea", "each", Dimension.Count, 1m, isBase: true);
        var bananas = Product.Create(_household, "Bananas", each.Id, Clock);
        if (existingConversion)
            bananas.AddConversion(kg.Id, each.Id, 6m, Clock);

        ImportSessionId sessionId;
        await using (var setup = NewIntakeDb())
        {
            setup.Units.AddRange(kg, each);
            setup.Products.Add(bananas);
            await setup.SaveChangesAsync();
            var parser = new MeasuredReceipt(new ParsedLine(1, "BANANAS 1.5 kg", "Bananas",
                estimate.HasValue ? bananas.Id.Value : null, 1.5m, "kg", 3m, "high", "{}",
                EstimatedEachCount: estimate, EstimatedEachConfidence: estimate.HasValue ? "high" : null));
            var parsed = await new ParseSessionCommand([1], "image/jpeg", _userId,
                new ImportSessionRepository(setup), parser,
                new CatalogHintProvider(new ProductRepository(setup), new UnitRepository(setup)),
                Clock, tenant).ExecuteAsync();
            sessionId = parsed.Value;
        }

        await using (var review = NewIntakeDb())
        {
            var sessions = new ImportSessionRepository(review);
            var reference = new ReviewReferenceDataProvider(new ProductRepository(review), new UnitRepository(review),
                new LocationRepository(review), new CategoryRepository(review), new StoreRepository(review));
            var view = (await new GetSessionForReviewQuery(sessionId, sessions, reference, tenant).ExecuteAsync()).Value;
            var row = Assert.Single(view.Lines);
            Assert.Equal(1.5m, row.ReceiptWeight);
            Assert.Equal("kg", row.ReceiptWeightUnitLabel);
            var lookup = ReviewPrefill.BuildLookups(view.ReferenceData);
            var shown = ReviewPrefill.ComputePrefill(row, lookup, DateOnly.FromDateTime(Clock.UtcNow.UtcDateTime));
            Assert.Equal(estimate.HasValue ? each.Id.Value : kg.Id.Value, shown.UnitId);
            Assert.Equal(existingConversion ? 9m : (decimal?)estimate ?? 1.5m, shown.Qty);
            var preview = await sessions.SuggestCountsAsync(_household,
                [new MeasuredSale(row.LineId, bananas.Id.Value, 1.5m, "kg", null)], default);
            var result = await new ResolveLineCommand(sessionId, ImportLineId.From(row.LineId), bananas.Id.Value,
                null, count, each.Id.Value, _locationId, null, 3m, sessions, tenant,
                quantityEntered: shown.Qty != count, basisToken: preview[row.LineId].BasisToken(row.LineId),
                reviewToken: view.ReviewToken).ExecuteAsync();
            Assert.True(result.IsSuccess);
        }

        Assert.True((await ExecuteCommitWithRealAdaptersAsync(sessionId, null)).IsSuccess);
        await using var verify = NewIntakeDb();
        var line = await verify.ImportLines.SingleAsync();
        Assert.Equal(LineStatus.Committed, line.Status);
        Assert.Equal((decimal?)estimate, line.EstimatedEachCount);
        Assert.Equal(estimate != count, line.QuantityEntered);
        var session = await verify.ImportSessions.Include(s => s.Lines).SingleAsync();
        var detail = await new GetCommittedSessionDetailQuery(session, tenant).ExecuteAsync();
        Assert.Equal(estimate == count, Assert.Single(detail.Value.Lines).HasEachEstimate);
        Assert.Equal(1.5m, line.ReceiptWeight);
        Assert.Equal(kg.Id.Value, line.ReceiptWeightUnitId);
        var lot = await verify.StockEntries.SingleAsync();
        Assert.Equal((decimal)count, lot.Quantity);
        Assert.Equal(each.Id.Value, lot.UnitId);
        var price = await verify.PriceObservations.SingleAsync();
        var countSale = new MeasuredSale(line.Id.Value, bananas.Id.Value, 1.5m, "kg", null);
        var countRepo = new ImportSessionRepository(verify);
        var beforeRetry = await countRepo.SuggestCountsAsync(_household, [countSale], default);
        Assert.True((await BuildCommand(verify, sessionId, reviewToken: session.ReviewToken).ExecuteAsync()).IsSuccess);
        var afterRetry = await countRepo.SuggestCountsAsync(_household, [countSale], default);
        Assert.Equal(beforeRetry[line.Id.Value], afterRetry[line.Id.Value]);
        Assert.Equal(lot.Id, (await verify.StockEntries.SingleAsync()).Id);
        Assert.Equal(price.Id, (await verify.PriceObservations.SingleAsync()).Id);
        Assert.Equal(kg.Id.Value, price.UnitId);
        Assert.Equal(1.5m, price.Quantity);
        Assert.Equal(3m, price.Price);
        Assert.IsType<AmendPriceDecision.SkipWeightDenominated>(LineCommitDecision.DecidePriceAmendment(line, 6m));
        var product = await verify.Products.Include(p => p.Conversions).SingleAsync(p => p.Id == bananas.Id);
        if (existingConversion)
        {
            var conversion = Assert.Single(product.Conversions);
            Assert.Equal(6m, conversion.Factor);
            Assert.Equal(ConversionSource.UserConfirmed, conversion.Source);
        }
        else
            Assert.Empty(product.Conversions);
    }

    [Fact]
    public async Task Repeat_receipts_save_the_weighted_basis_and_never_learn_from_acceptance()
    {
        var tenant = new TestTenant(_household.Value);
        var kg = CatalogUnit.Create(_household, "kg", "kilogram", Dimension.Mass, 1000m);
        var each = CatalogUnit.Create(_household, "ea", "each", Dimension.Count, 1m, isBase: true);
        var bananas = Product.Create(_household, "Bananas", each.Id, Clock);
        bananas.SetDefaultLocation(LocationId.From(_locationId), Clock);
        bananas.AddConversion(kg.Id, each.Id, 20m, Clock, ConversionSource.AiSuggested);
        await using (var setup = NewIntakeDb())
        {
            setup.Units.AddRange(kg, each);
            setup.Products.Add(bananas);
            foreach (var (weight, unit, quantity, store) in new[]
                     { (300m, _gramsId, 2m, "A"), (1.6m, kg.Id, 8m, "B"), (1.9m, kg.Id, 10m, "C") })
            {
                var purchase = ImportSession.Start(_household, ImportSourceType.Receipt, _userId, Clock);
                var line = purchase.AddLine(1, "Bananas", SuggestedConfidence.High, null,
                    receiptWeight: weight, receiptWeightUnitLabel: unit == kg.Id ? "kg" : "g");
                purchase.MarkReady(store, Clock.UtcNow);
                line.Confirm(bananas.Id.Value, null, quantity, each.Id.Value, _locationId, null, null, quantityEntered: true);
                line.MarkCommitted(Guid.NewGuid(), null, receiptWeightUnitId: unit.Value);
                purchase.MarkCommitted(Clock.UtcNow);
                setup.ImportSessions.Add(purchase);
            }
            await setup.SaveChangesAsync();
        }

        async Task<ImportSessionId> ParseAsync()
        {
            await using var context = NewIntakeDb();
            var parser = new MeasuredReceipt(new ParsedLine(1, "BANANAS 1.5 kg", "Bananas",
                bananas.Id.Value, 1.5m, "kg", 3m, "high", "{}", EstimatedEachCount: 12m, EstimatedEachConfidence: "high"));
            return (await new ParseSessionCommand([1], "image/jpeg", _userId,
                new ImportSessionRepository(context), parser,
                new CatalogHintProvider(new ProductRepository(context), new UnitRepository(context)),
                Clock, tenant).ExecuteAsync()).Value;
        }

        var open = await ParseAsync();
        var later = await ParseAsync();
        await using (var review = NewIntakeDb())
        {
            var sessions = new ImportSessionRepository(review);
            var receipt = (await sessions.FindAsync(later))!;
            var row = Assert.Single(receipt.Lines);
            var resolve = new ResolveLineCommand(later, row.Id, bananas.Id.Value, null, 4m, each.Id.Value,
                _locationId, null, 3m, sessions, tenant, quantityEntered: true, reviewToken: receipt.ReviewToken);
            Assert.True((await resolve.ExecuteAsync()).IsSuccess);
        }
        Assert.True((await ExecuteCommitWithRealAdaptersAsync(later, null)).IsSuccess);
        await using (var review = NewIntakeDb())
        {
            var sessions = new ImportSessionRepository(review);
            var reference = new ReviewReferenceDataProvider(new ProductRepository(review), new UnitRepository(review),
                new LocationRepository(review), new CategoryRepository(review), new StoreRepository(review));
            var view = (await new GetSessionForReviewQuery(open, sessions, reference, tenant).ExecuteAsync()).Value;
            var line = Assert.Single(view.Lines);
            Assert.Equal(new MeasuredCount(bananas.Id.Value, each.Id.Value, CountSource.PurchaseHistory,
                8m, 3800m, 20m, 3), line.CountSuggestion);
            Assert.Equal(12m, line.EstimatedEachCount);
            var shown = ReviewPrefill.ComputePrefill(line, ReviewPrefill.BuildLookups(view.ReferenceData), DateOnly.FromDateTime(Clock.UtcNow.UtcDateTime));
            Assert.Equal(8m, shown.Qty);
            var bulk = new ConfirmLinesCommand(open, [ImportLineId.From(line.LineId)], sessions, reference, Clock, tenant,
                reviewToken: view.ReviewToken);
            Assert.True((await bulk.ExecuteAsync()).IsSuccess);
        }
        Assert.True((await ExecuteCommitWithRealAdaptersAsync(open, null)).IsSuccess);
        var next = await ParseAsync();
        await using var verify = NewIntakeDb();
        var accepted = await verify.ImportLines.SingleAsync(l => l.SessionId == open);
        Assert.False(accepted.QuantityEntered);
        Assert.Equal(8m, accepted.Quantity);
        var fresh = await verify.ImportLines.SingleAsync(l => l.SessionId == next);
        Assert.Equal(new MeasuredCount(bananas.Id.Value, each.Id.Value, CountSource.PurchaseHistory,
            7m, 5300m, 24m, 4), fresh.CountSuggestion);
        Assert.Single((await verify.Products.Include(p => p.Conversions).SingleAsync(p => p.Id == bananas.Id)).Conversions);
    }

    [Fact]
    public async Task Sparse_history_filters_before_ranking_and_refills_after_a_flag()
    {
        var each = CatalogUnit.Create(_household, "ea", "each", Dimension.Count, 1m, isBase: true);
        var apples = Product.Create(_household, "Apples", each.Id, Clock);
        var pears = Product.Create(_household, "Pears", each.Id, Clock);
        var start = new DateOnly(2026, 1, 1);
        await using var setup = NewIntakeDb();
        setup.Units.Add(each);
        setup.Products.AddRange(apples, pears);
        ImportLine Purchase(int day, decimal count, bool entered, bool created = false)
        {
            var session = ImportSession.Start(_household, ImportSourceType.Receipt, _userId, Clock);
            var line = session.AddLine(1, "Apples", SuggestedConfidence.High, null,
                receiptWeight: 1000m, receiptWeightUnitLabel: "g", estimatedEachCount: 99m);
            session.MarkReady("Shop", Clock.UtcNow, new ReceiptMetadata(PurchaseDate: start.AddDays(day)));
            if (created)
                line.ConfirmAsNew("Apples", null, null, count, each.Id.Value, each.Id.Value, _locationId, null, null,
                    quantityEntered: entered);
            else
                line.Confirm(apples.Id.Value, null, count, each.Id.Value, _locationId, null, null, quantityEntered: entered);
            line.MarkCommitted(Guid.NewGuid(), null, created ? apples.Id.Value : null, _gramsId.Value);
            session.MarkCommitted(Clock.UtcNow);
            setup.ImportSessions.Add(session);
            return line;
        }
        var latest = Purchase(5, 6m, true);
        for (var day = 4; day >= 0; day--)
            Purchase(day, day + 1, true, created: day == 2);
        for (var day = 6; day < 106; day++)
            Purchase(day, 99m, false);
        await setup.SaveChangesAsync();

        var counter = new QueryCountingInterceptor();
        await using var reader = new PlantryDbContext(new DbContextOptionsBuilder<PlantryDbContext>()
            .UseNpgsql(db.ConnectionString).AddInterceptors(counter).Options);
        reader.SetHouseholdId(_household.Value);
        var repository = new ImportSessionRepository(reader);
        var appleSale = new MeasuredSale(Guid.NewGuid(), apples.Id.Value, 1000m, "g", null);
        var pearSale = new MeasuredSale(Guid.NewGuid(), pears.Id.Value, 1000m, "g", 3m);
        var suggestions = await repository.SuggestCountsAsync(_household, [appleSale, pearSale], default);
        Assert.Equal(1, counter.CountMatching("ROW_NUMBER"));
        Assert.Equal(new MeasuredCount(apples.Id.Value, each.Id.Value, CountSource.PurchaseHistory,
            4m, 5000m, 20m, 5), suggestions[appleSale.LineId]);
        Assert.Equal(CountSource.Ai, suggestions[pearSale.LineId].Source);
        Assert.Empty(await repository.SuggestCountsAsync(HouseholdId.New(), [appleSale], default));
        Assert.True(latest.FlagAssociation().IsSuccess);
        await setup.SaveChangesAsync();
        var revised = await repository.SuggestCountsAsync(_household, [appleSale], default);
        Assert.Equal(15m, revised[appleSale.LineId].TotalCount);
        Assert.Equal(3m, revised[appleSale.LineId].Count);
        Assert.Null((await repository.SuggestCountsAsync(_household, [appleSale with { Weight = 60m }], default))
            [appleSale.LineId].Count);

        // A measured line re-matched from pears to apples must use the new product's basis.
        var session = ImportSession.Start(_household, ImportSourceType.Receipt, _userId, Clock);
        var line = session.AddLine(1, "Fruit", SuggestedConfidence.High, null, suggestedProductId: pears.Id.Value,
            receiptWeight: 1000m, receiptWeightUnitLabel: "g", estimatedEachCount: 6m);
        session.MarkReady("Shop", Clock.UtcNow);
        setup.ImportSessions.Add(session);
        await setup.SaveChangesAsync();
        var tenant = new TestTenant(_household.Value);
        var token = revised[appleSale.LineId].BasisToken(line.Id.Value);
        var wrong = new ResolveLineCommand(session.Id, line.Id, apples.Id.Value, null, 6m, each.Id.Value,
            _locationId, null, null, repository, tenant, basisToken: token, reviewToken: session.ReviewToken);
        Assert.Equal("Intake.SuggestionChanged", (await wrong.ExecuteAsync()).Error.Code);
        var rematch = new ResolveLineCommand(session.Id, line.Id, apples.Id.Value, null, 3m, each.Id.Value,
            _locationId, null, null, repository, tenant, basisToken: token, reviewToken: session.ReviewToken);
        Assert.True((await rematch.ExecuteAsync()).IsSuccess);
        await using var reload = NewIntakeDb();
        var saved = await reload.ImportLines.SingleAsync(l => l.Id == line.Id);
        Assert.Equal(apples.Id.Value, saved.ProductId);
        Assert.Equal(15m, saved.CountSuggestion!.TotalCount);
        Assert.False(saved.QuantityEntered);
    }

    [Fact]
    public async Task Rematching_the_same_number_uses_the_new_products_provenance_and_checks_the_shown_basis()
    {
        var tenant = new TestTenant(_household.Value);
        var each = CatalogUnit.Create(_household, "ea", "each", Dimension.Count, 1m, isBase: true);
        var apples = Product.Create(_household, "Apples", each.Id, Clock);
        var pears = Product.Create(_household, "Pears", each.Id, Clock);
        await using var context = NewIntakeDb();
        context.Units.Add(each);
        context.Products.AddRange(apples, pears);
        await context.SaveChangesAsync();
        var sessions = new ImportSessionRepository(context);

        async Task<ImportLine> AcceptedApplesAsync()
        {
            var session = ImportSession.Start(_household, ImportSourceType.Receipt, _userId, Clock);
            var line = session.AddLine(1, "Fruit", SuggestedConfidence.High, null, suggestedProductId: apples.Id.Value,
                receiptWeight: 1500m, receiptWeightUnitLabel: "g", estimatedEachCount: 8m,
                estimatedEachConfidence: SuggestedConfidence.High);
            session.MarkReady("Shop", Clock.UtcNow);
            line.Confirm(apples.Id.Value, null, 8m, each.Id.Value, _locationId, null, null);
            Assert.False(line.QuantityEntered);
            context.ImportSessions.Add(session);
            await context.SaveChangesAsync();
            return line;
        }

        async Task<MeasuredCount> PreviewAsync(ImportLine line, Product product)
        {
            var sale = new MeasuredSale(line.Id.Value, product.Id.Value, 1500m, "g", null);
            return (await sessions.SuggestCountsAsync(_household, [sale], default))[line.Id.Value];
        }

        Task<Result> MatchAsync(ImportLine line, MeasuredCount preview, bool entered) =>
            new ResolveLineCommand(line.SessionId, line.Id, pears.Id.Value, null, 8m, each.Id.Value,
                _locationId, null, null, sessions, tenant, quantityEntered: entered,
                basisToken: preview.BasisToken(line.Id.Value),
                reviewToken: context.ImportSessions.Local.Single(s => s.Id == line.SessionId).ReviewToken).ExecuteAsync();

        var first = await AcceptedApplesAsync();
        var required = await PreviewAsync(first, pears);
        Assert.Equal(CountSource.Required, required.Source);
        Assert.True((await MatchAsync(first, required, entered: true)).IsSuccess);
        Assert.True(first.QuantityEntered);
        Assert.True((await ExecuteCommitWithRealAdaptersAsync(first.SessionId, null)).IsSuccess);

        var second = await AcceptedApplesAsync();
        var shown = await PreviewAsync(second, pears);
        Assert.Equal(8m, shown.Count);
        Assert.Equal(1, shown.Purchases);
        Assert.Equal(CountSource.Required, (await PreviewAsync(second, apples)).Source);
        Assert.True((await MatchAsync(second, shown, entered: false)).IsSuccess);
        Assert.False(second.QuantityEntered);
        Assert.True((await ExecuteCommitWithRealAdaptersAsync(second.SessionId, null)).IsSuccess);
        Assert.Equal(shown, await PreviewAsync(second, pears));

        var open = await AcceptedApplesAsync();
        var before = await PreviewAsync(open, pears);
        // A second deliberate purchase leaves the rounded count unchanged but changes the basis.
        var additional = ImportSession.Start(_household, ImportSourceType.Receipt, _userId, Clock);
        var purchase = additional.AddLine(1, "Pears", SuggestedConfidence.High, null, receiptWeight: 1500m,
            receiptWeightUnitLabel: "g");
        additional.MarkReady("Shop", Clock.UtcNow);
        purchase.Confirm(pears.Id.Value, null, 8m, each.Id.Value, _locationId, null, null, quantityEntered: true);
        context.ImportSessions.Add(additional);
        await context.SaveChangesAsync();
        Assert.True((await ExecuteCommitWithRealAdaptersAsync(additional.Id, null)).IsSuccess);
        var after = await PreviewAsync(open, pears);
        Assert.Equal(before.Count, after.Count);
        Assert.Equal(2, after.Purchases);
        Assert.Equal("Intake.SuggestionChanged", (await MatchAsync(open, before, entered: false)).Error.Code);
        Assert.Equal(apples.Id.Value, open.ProductId);
        Assert.True((await MatchAsync(open, after, entered: false)).IsSuccess);
        await using var verify = NewIntakeDb();
        var saved = await verify.ImportLines.SingleAsync(line => line.Id == open.Id);
        Assert.Equal(after, saved.CountSuggestion);
        Assert.False(saved.QuantityEntered);
    }

    private async Task<ImportSessionId> SeedWeightedSessionAsync()
    {
        await using var setup = NewIntakeDb();
        var each = CatalogUnit.Create(_household, "ea", "each", Dimension.Count, 1m, isBase: true);
        setup.Units.Add(each);
        var session = ImportSession.Start(_household, ImportSourceType.Receipt, _userId, Clock);
        var line = session.AddLine(1, "Flour", SuggestedConfidence.High, null,
            receiptWeight: 500m, receiptWeightUnitLabel: "g", estimatedEachCount: 2m);
        session.MarkReady("Corner store", Clock.UtcNow);
        Assert.True(line.Confirm(_productId.Value, null, 2m, each.Id.Value, _locationId, null, 5m).IsSuccess);
        setup.ImportSessions.Add(session);
        await setup.SaveChangesAsync();
        return session.Id;
    }

    [Theory]
    [InlineData("stock")]
    [InlineData("price")]
    [InlineData("finalize")]
    [InlineData("cancel")]
    public async Task Atomic_intake_reverts_all_changes_and_allows_fresh_retry(string fault)
    {
        var sessionId = await SeedWeightedSessionAsync();
        await using (var attempt = NewIntakeDb())
        {
            using var cancellation = new CancellationTokenSource();
            void FailAfterFlush(object? sender, SavedChangesEventArgs args)
            {
                if (attempt.ImportSessions.Local.Single().Status == ImportStatus.Committed)
                {
                    if (fault == "finalize") throw new InvalidOperationException("finalize");
                    if (fault == "cancel") cancellation.Cancel();
                }
                if (fault == "price" && attempt.PriceObservations.Local.Any())
                    throw new InvalidOperationException("price");
                if (fault == "stock" && attempt.StockEntries.Local.Any() && !attempt.PriceObservations.Local.Any())
                    throw new InvalidOperationException("stock");
            }
            attempt.SavedChanges += FailAfterFlush;
            var log = new RecordingLogger<CommitSessionCommand>();
            var command = BuildCommand(attempt, sessionId,
                reviewToken: await attempt.ImportSessions.Select(s => s.ReviewToken).SingleAsync(), commitLog: log);
            if (fault == "cancel")
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => command.ExecuteAsync(cancellation.Token));
            else if (fault == "finalize")
            {
                var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => command.ExecuteAsync());
                Assert.Equal(fault, exception.Message);
                var entry = Assert.Single(log.Errors);
                Assert.Same(exception, entry.Exception);
                Assert.Contains(sessionId.Value.ToString(), entry.Message);
                Assert.Contains("save committed session", entry.Message);
            }
            else
            {
                var failure = await command.ExecuteAsync();
                Assert.True(failure.IsFailure);
                Assert.Equal(fault, failure.Error.Description);
            }

            attempt.SavedChanges -= FailAfterFlush;
            Assert.Empty(attempt.ChangeTracker.Entries());
            await attempt.SaveChangesAsync();
        }

        Assert.Empty(_priceLog.SuccessMessages);
        await using (var verify = NewIntakeDb())
        {
            Assert.Empty(await verify.StockEntries.ToListAsync());
            Assert.Empty(await verify.StockJournalEntries.ToListAsync());
            Assert.Empty(await verify.PriceObservations.ToListAsync());
            Assert.Empty(await verify.Stores.ToListAsync());
            Assert.Empty((await verify.Products.Include(p => p.Conversions).SingleAsync()).Conversions);
            Assert.Equal(ImportStatus.Ready, (await verify.ImportSessions.SingleAsync()).Status);
            Assert.Equal(LineStatus.Confirmed, (await verify.ImportLines.SingleAsync()).Status);
        }
        Assert.True((await ExecuteCommitWithRealAdaptersAsync(sessionId, null)).IsSuccess);
        Assert.Contains("recorded", Assert.Single(_priceLog.SuccessMessages));
        await VerifySinglePurchaseAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Archived_shared_location_is_ignored_when_all_portions_have_active_destinations(bool manual)
    {
        await using var context = NewIntakeDb();
        var old = Location.Create(_household, "Old pantry", LocationType.Ambient);
        var garage = Location.Create(_household, "Garage", LocationType.Ambient);
        context.Locations.AddRange(old, garage);
        var breakdown = new PurchaseBreakdown(2, 1, 12m,
        [
            new(12m, _gramsId.Value, _locationId, ReviewDate),
            new(12m, _gramsId.Value, garage.Id.Value, ReviewDate.AddDays(1))
        ]);
        var id = ImportSessionId.New();
        if (!manual)
        {
            var session = ImportSession.Start(_household, ImportSourceType.Receipt, _userId, Clock);
            session.MarkReady("Shop", Clock.UtcNow);
            var line = session.AddLine(1, "Flour", SuggestedConfidence.High, null);
            Assert.True(line.Confirm(_productId.Value, null, 24m, _gramsId.Value, old.Id.Value,
                ReviewDate.AddDays(-1), 12m, breakdown: breakdown).IsSuccess);
            context.ImportSessions.Add(session);
            id = session.Id;
        }
        await context.SaveChangesAsync();
        old.Archive(Clock);
        await context.SaveChangesAsync();
        if (manual)
        {
            var input = new ManualPurchaseLineInput(_productId.Value, null, null, 24m, _gramsId.Value, old.Id.Value,
                12m, ReviewDate.AddDays(-1), breakdown);
            Assert.Equal(id, (await Manual(context, id, [input]).ExecuteAsync()).Value);
        }
        else
            Assert.True((await ExecuteCommitWithRealAdaptersAsync(id, null)).IsSuccess);

        await using var verify = NewIntakeDb();
        var lots = await verify.StockEntries.OrderBy(l => l.ExpiryDate).ToListAsync();
        Assert.Equal(new[] { _locationId, garage.Id.Value }, lots.Select(l => l.LocationId));
        Assert.Equal(new DateOnly?[] { ReviewDate, ReviewDate.AddDays(1) }, lots.Select(l => l.ExpiryDate));
        Assert.Equal(2, await verify.StockMovements.CountAsync());
        Assert.Equal(12m, (await verify.PriceObservations.SingleAsync()).Price);
        var summary = await new GetCommittedSessionSummaryQuery(id, new ImportSessionRepository(verify),
            new TestTenant(_household.Value)).ExecuteAsync();
        Assert.Equal(ReviewDate, summary.Value.SoonestExpiry);
    }

    [Fact]
    public async Task Archived_destination_is_logged_and_blocks_the_entire_purchase()
    {
        await using var setup = NewIntakeDb();
        var garage = Location.Create(_household, "Garage", LocationType.Ambient);
        setup.Locations.Add(garage);
        var session = ImportSession.Start(_household, ImportSourceType.Receipt, _userId, Clock);
        session.MarkReady(null, Clock.UtcNow);
        var line = session.AddLine(1, "Flour", SuggestedConfidence.High, null);
        Assert.True(line.Confirm(_productId.Value, null, 24m, _gramsId.Value, _locationId, null, 12m,
            breakdown: new(2, 1, 12m, [new(12m, _gramsId.Value, _locationId), new(12m, _gramsId.Value, garage.Id.Value)])).IsSuccess);
        setup.ImportSessions.Add(session);
        await setup.SaveChangesAsync();
        garage.Archive(Clock);
        await setup.SaveChangesAsync();

        var log = new RecordingLogger<CommitSessionCommand>();
        var result = await BuildCommand(setup, session.Id, reviewToken: session.ReviewToken, commitLog: log).ExecuteAsync();
        Assert.Equal("Intake.InvalidBreakdown", result.Error.Code);
        var warning = Assert.Single(log.Warnings);
        Assert.Contains(session.Id.Value.ToString(), warning);
        Assert.Contains(line.Id.Value.ToString(), warning);
        Assert.Contains(result.Error.Code, warning);
        Assert.Empty(await setup.StockEntries.ToListAsync());
        Assert.Empty(await setup.PriceObservations.ToListAsync());
        Assert.Equal(ImportStatus.Ready, (await setup.ImportSessions.SingleAsync()).Status);
    }

    [Fact]
    public async Task Session_lock_failure_is_logged_before_rethrow()
    {
        var sessionId = await SeedWeightedSessionAsync();
        var fault = new InvalidOperationException("Synthetic lock failure");
        var options = new DbContextOptionsBuilder<PlantryDbContext>().UseNpgsql(db.ConnectionString)
            .AddInterceptors(new FailingIntakeCommand("FOR UPDATE", fault)).Options;
        await using var setup = new PlantryDbContext(options);
        setup.SetHouseholdId(_household.Value);
        var log = new RecordingLogger<CommitSessionCommand>();
        var command = BuildCommand(setup, sessionId, reviewToken: await setup.ImportSessions.Select(s => s.ReviewToken).SingleAsync(),
            commitLog: log);
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => command.ExecuteAsync());
        Assert.Same(fault, exception);
        var entry = Assert.Single(log.Errors);
        Assert.Same(exception, entry.Exception);
        Assert.Contains(sessionId.Value.ToString(), entry.Message);
        Assert.Contains("lock session", entry.Message);
        Assert.Equal(ImportStatus.Ready, (await setup.ImportSessions.SingleAsync()).Status);
        Assert.Empty(await setup.StockEntries.ToListAsync());
    }

    [Fact]
    public async Task Concurrent_commits_with_preloaded_ready_sessions_write_only_once()
    {
        var id = await SeedWeightedSessionAsync();
        await using var first = NewIntakeDb();
        await using var second = NewIntakeDb();
        await first.ImportSessions.Include(s => s.Lines).LoadAsync();
        await second.ImportSessions.Include(s => s.Lines).LoadAsync();
        var token = first.ImportSessions.Local.Single().ReviewToken;
        var results = await Task.WhenAll(BuildCommand(first, id, reviewToken: token).ExecuteAsync(),
            BuildCommand(second, id, reviewToken: token).ExecuteAsync());
        Assert.All(results, result => Assert.True(result.IsSuccess));
        Assert.Equal("Intake.StaleReview", (await BuildCommand(first, id, reviewToken: Guid.NewGuid()).ExecuteAsync()).Error.Code);
        Assert.Equal("Intake.StaleReview", (await BuildCommand(first, id).ExecuteAsync()).Error.Code);
        await VerifySinglePurchaseAsync();
    }

    [Fact]
    public async Task OverlappingReceiptsLockProductsBeforeWritingInOppositeLineOrder()
    {
        await using var setup = NewIntakeDb();
        var secondProduct = Product.Create(_household, "Sugar", _gramsId, Clock);
        setup.Products.Add(secondProduct);

        ImportSession AddReceipt(Guid first, Guid second)
        {
            var session = ImportSession.Start(_household, ImportSourceType.Receipt, _userId, Clock);
            var a = session.AddLine(1, "First", SuggestedConfidence.High, null);
            var b = session.AddLine(2, "Second", SuggestedConfidence.High, null);
            session.MarkReady(null, Clock.UtcNow);
            a.Confirm(first, null, 1m, _gramsId.Value, _locationId, null, null);
            b.Confirm(second, null, 2m, _gramsId.Value, _locationId, null, null);
            setup.ImportSessions.Add(session);
            return session;
        }

        var left = AddReceipt(_productId.Value, secondProduct.Id.Value);
        var right = AddReceipt(secondProduct.Id.Value, _productId.Value);
        await setup.SaveChangesAsync();

        await using var firstDb = NewIntakeDb();
        await using var secondDb = NewIntakeDb();
        var rendezvous = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var count = 0;
        async Task MeetAsync(CancellationToken ct)
        {
            if (Interlocked.Increment(ref count) == 2) rendezvous.SetResult();
            await rendezvous.Task.WaitAsync(ct);
        }

        var first = BuildCommand(firstDb, left.Id, reviewToken: left.ReviewToken,
            transaction: new SynchronizedTransaction(firstDb, MeetAsync));
        var second = BuildCommand(secondDb, right.Id, reviewToken: right.ReviewToken,
            transaction: new SynchronizedTransaction(secondDb, MeetAsync));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var results = await Task.WhenAll(first.ExecuteAsync(timeout.Token), second.ExecuteAsync(timeout.Token));
        Assert.All(results, result => Assert.True(result.IsSuccess));
        Assert.Equal(2, count);

        await using var verify = NewIntakeDb();
        var lines = await verify.ImportLines.Include(l => l.Allocations).ToListAsync();
        var movements = await verify.StockMovements.ToListAsync();
        Assert.Equal(4, lines.Count);
        Assert.Equal(4, movements.Count);
        Assert.Equal(4, await verify.StockEntries.CountAsync());
        foreach (var line in lines)
        {
            Assert.Equal(LineStatus.Committed, line.Status);
            var allocation = Assert.Single(line.Allocations);
            var movement = Assert.Single(movements, m => m.SourceRef == line.Id.Value);
            Assert.Equal(allocation.Id, movement.PurchaseAllocationId);
            Assert.Equal(line.ProductId, movement.ProductId);
            Assert.Equal(line.Quantity, movement.Delta);
        }
    }

    [Fact]
    public async Task IntakeStockLogsFailureWithLineAndProductAndPublishesSuccessAfterCommit()
    {
        await using var setup = NewIntakeDb();
        var session = ImportSession.Start(_household, ImportSourceType.Receipt, _userId, Clock);
        var line = session.AddLine(1, "FLOUR", SuggestedConfidence.High, null);
        session.MarkReady(null, Clock.UtcNow);
        line.Confirm(Guid.CreateVersion7(), null, 1m, _gramsId.Value, _locationId, null, null);
        setup.ImportSessions.Add(session);
        await setup.SaveChangesAsync();

        var log = new RecordingLogger<AddStockCommand>();
        var failed = await BuildCommand(setup, session.Id, reviewToken: session.ReviewToken, stockLog: log).ExecuteAsync();
        Assert.True(failed.IsFailure);
        var error = Assert.Single(log.Errors);
        Assert.IsType<InvalidOperationException>(error.Exception);
        Assert.Contains(line.ProductId!.Value.ToString(), error.Message);
        Assert.Contains(line.Id.Value.ToString(), error.Message);
        Assert.Empty(log.SuccessMessages);

        var ready = await setup.ImportSessions.Include(s => s.Lines).SingleAsync();
        var retry = Assert.Single(ready.Lines);
        retry.Confirm(_productId.Value, null, 1m, _gramsId.Value, _locationId, null, null);
        await setup.SaveChangesAsync();
        var committed = await BuildCommand(setup, session.Id, reviewToken: ready.ReviewToken, stockLog: log).ExecuteAsync();
        Assert.True(committed.IsSuccess);
        Assert.Contains(_productId.Value.ToString(), Assert.Single(log.SuccessMessages));
    }

    private sealed class SynchronizedTransaction(PlantryDbContext db, Func<CancellationToken, Task> meet)
        : ICommandTransaction
    {
        public Task<T> RunAsync<T>(Func<CancellationToken, Task<T>> execute, CancellationToken ct)
            where T : IResultOutcome => db.RunAsync(execute, ct);

        public async Task LockInventoryProductsAsync(HouseholdId household, IEnumerable<Guid> productIds, CancellationToken ct)
        {
            var ids = productIds.ToArray();
            Assert.Equal(2, ids.Distinct().Count());
            await meet(ct);
            await db.LockInventoryProductsAsync(household, ids, ct);
        }
    }

    private async Task VerifySinglePurchaseAsync()
    {
        await using var verify = NewIntakeDb();
        Assert.Equal(ImportStatus.Committed, (await verify.ImportSessions.SingleAsync()).Status);
        var line = await verify.ImportLines.SingleAsync();
        Assert.Equal(LineStatus.Committed, line.Status);
        Assert.Equal(line.Id.Value, (await verify.StockJournalEntries.SingleAsync()).SourceRef);
        Assert.Equal(2m, (await verify.StockEntries.SingleAsync()).Quantity);
        var price = await verify.PriceObservations.SingleAsync();
        Assert.Equal(price.Id.Value, line.PriceObservationId);
        Assert.Empty((await verify.Products.Include(p => p.Conversions).SingleAsync()).Conversions);
    }

    private async Task<Result> ExecuteCommitWithRealAdaptersAsync(ImportSessionId sessionId, int? failAddStockOnCall)
    {
        await using var intakeDb = NewIntakeDb();
        var token = await intakeDb.ImportSessions.Where(s => s.Id == sessionId).Select(s => s.ReviewToken).SingleAsync();
        return await BuildCommand(intakeDb, sessionId, failAddStockOnCall, token).ExecuteAsync();
    }

    private CommitSessionCommand BuildCommand(PlantryDbContext intakeDb, ImportSessionId sessionId,
        int? failAddStockOnCall = null, Guid? reviewToken = null, ICommandTransaction? transaction = null,
        RecordingLogger<AddStockCommand>? stockLog = null, RecordingLogger<CommitSessionCommand>? commitLog = null)
    {
        var tenant = new TestTenant(_household.Value);
        var products = new ProductRepository(intakeDb);
        var units = new UnitRepository(intakeDb);
        var categories = new CategoryRepository(intakeDb);
        var locations = new LocationRepository(intakeDb);
        var catalogFacade = new CatalogReadFacade(
            products, new UnitCodesAccessor(units), categories, locations,
            new FakeHouseholdExpiryDefaultsReader());
        var realAddStock = new IntakeAddStockService(
            new ProductStockRepository(intakeDb), catalogFacade, Clock, tenant,
            stockLog is null ? NullLogger<AddStockCommand>.Instance : stockLog);
        IAddStockPort addStock = failAddStockOnCall is { } fail
            ? new FailOnCallAddStockPort(realAddStock, fail)
            : realAddStock;

        return new CommitSessionCommand(
            sessionId,
            new ImportSessionRepository(intakeDb),
            new IntakeCreateProductService(products, units, categories, locations, Clock, tenant),
            addStock,
            new IntakeRecordPriceService(
                new PriceObservationRepository(intakeDb), new UnitPriceCalculator(units), tenant,
                _priceLog),
            new IntakeEnsurePurchaseStoreService(new StoreRepository(intakeDb), tenant, Clock),
            new ReviewReferenceDataProvider(products, units, locations, categories, new StoreRepository(intakeDb)),
            Clock, tenant, transaction ?? intakeDb,
            commitLog is null ? NullLogger<CommitSessionCommand>.Instance : commitLog, reviewToken);
    }

    private PlantryDbContext NewIntakeDb() => NewIntakeDbFor(_household);

    private PlantryDbContext NewIntakeDbFor(HouseholdId household)
    {
        var ctx = new PlantryDbContext(
            new DbContextOptionsBuilder<PlantryDbContext>().UseNpgsql(db.ConnectionString).Options);
        ctx.SetHouseholdId(household.Value);
        return ctx;
    }

    private sealed class TestTenant(Guid household) : ITenantContext
    {
        public Guid? HouseholdId { get; } = household;
    }

    private sealed class FailOnCallAddStockPort(IAddStockPort inner, int failOnCall) : IAddStockPort
    {
        private int _added;

        public async Task<Guid> AddStockAsync(IReadOnlyList<PurchaseAllocation> allocations, Guid? skuId,
            DateOnly purchasedAt, Guid userId, CancellationToken ct = default)
        {
            var beforeFailure = failOnCall - _added - 1;
            if (beforeFailure < allocations.Count)
            {
                // Flush the earlier Lots inside the receipt transaction before failing
                // on the requested Lot, including when both are from the same line.
                if (beforeFailure > 0)
                    await inner.AddStockAsync(allocations.Take(beforeFailure).ToList(), skuId, purchasedAt, userId, ct);
                throw new InvalidOperationException("synthetic mid-batch failure");
            }
            _added += allocations.Count;
            return await inner.AddStockAsync(allocations, skuId, purchasedAt, userId, ct);
        }
    }
}
