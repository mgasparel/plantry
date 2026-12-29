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
using Plantry.Pantry.Application;
using Plantry.Market.Application;
using Plantry.Market.Domain;
using Plantry.Market.Infrastructure;
using Plantry.SharedKernel;
using Plantry.SharedKernel.Domain;
using Plantry.SharedKernel.Tenancy;
using Plantry.Tests.Integration.Infrastructure;
using Plantry.Web.Intake;
using Plantry.Web.Pricing;
using Xunit;
using CatalogUnit = Plantry.Pantry.Domain.Unit;

namespace Plantry.Tests.Integration.Intake;

/// <summary>
/// L3 test for <see cref="AmendCommittedLineCommand"/> wired over the REAL cross-context adapters
/// (<see cref="IntakeAmendStockService"/>/<see cref="IntakeAmendPriceService"/>) against a real Postgres schema
/// (ADR-023, spec A8-A10, origin plantry-x3dy). Covers the §3 worked example end to end, the A10
/// resumability re-run, and the A8 weight-priced no-touch case (spec acceptance #1/#2/#5/#7).
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class AmendCommittedLineTests(PostgresFixture db) : IAsyncLifetime
{
    private static readonly IClock Clock = new FixedClock(new DateOnly(2026, 1, 1));
    private HouseholdId _household;
    private readonly Guid _userId = Guid.CreateVersion7();
    private readonly Guid _locationId = Guid.CreateVersion7();
    private UnitId _lbUnitId;
    private UnitId _eachUnitId;
    private ProductId _onionsId;
    private ProductId _bananasId;

    public async Task InitializeAsync()
    {
        await db.ResetAsync();
        _household = HouseholdId.New();

        await using var catalog = NewCatalogDb();
        var lb = CatalogUnit.Create(_household, "lb", "pound", Dimension.Mass, 1m, isBase: true);
        var each = CatalogUnit.Create(_household, "each", "each", Dimension.Count, 1m, isBase: true);
        await catalog.Units.AddRangeAsync(lb, each);
        var onions = Product.Create(_household, "Onions", lb.Id, Clock);
        var bananas = Product.Create(_household, "Bananas", each.Id, Clock);
        await catalog.Products.AddRangeAsync(onions, bananas);
        await catalog.SaveChangesAsync();

        _lbUnitId = lb.Id;
        _eachUnitId = each.Id;
        _onionsId = onions.Id;
        _bananasId = bananas.Id;
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Theory]
    [InlineData("UnprovenPurchase", "Intake.UnprovenPurchase")]
    [InlineData("UnprovenConversion", "Intake.UnprovenPurchase")]
    [InlineData("LegacyCorrection", "Inventory.AmendmentClosedByCorrection")]
    public async Task LegacyRestrictionBlocksStockAmendmentBeforeWritingAnyEffects(string restriction, string error)
    {
        var tenant = new TestTenant(_household.Value);
        var (_, lineId, _) = await CommitOneLine(
            tenant, "ONIONS YELLOW 1 LB", _onionsId.Value, 1m, _lbUnitId.Value, price: 3.98m);
        await using var db = NewIntakeDb();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE intake.import_line SET stock_restriction = {restriction}
            WHERE household_id = {_household.Value} AND line_id = {lineId}
            """);

        var result = await RunAmend(tenant, lineId, 3m);
        Assert.Equal(error, result.Error.Code);
        Assert.Equal(1m, (await db.StockEntries.SingleAsync()).Quantity);
        Assert.Equal(StockReason.Purchase, (await db.StockMovements.SingleAsync()).Reason);
        Assert.Single(await db.PriceObservations.ToListAsync());
        Assert.Null((await db.ImportLines.SingleAsync()).AmendedQuantity);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IncompatibleLivePriceUnitBlocksStockBeforeAmendment(bool superseded)
    {
        var tenant = new TestTenant(_household.Value);
        var (_, lineId, priceId) = await CommitOneLine(
            tenant, "ONIONS YELLOW 1 LB", _onionsId.Value, 1m, _lbUnitId.Value, price: 3.98m);
        await using var db = NewIntakeDb();
        if (superseded)
        {
            var amend = new RecordAmendedObservationCommand(
                PriceObservationId.From(priceId), 2m, _userId, new PriceObservationRepository(db),
                new UnitPriceCalculator(new UnitRepository(db)), tenant, NullLogger<RecordAmendedObservationCommand>.Instance);
            priceId = (await amend.ExecuteAsync()).Value.Value;
        }

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE pricing.price_observation SET unit_id = {_eachUnitId.Value}
            WHERE household_id = {_household.Value} AND observation_id = {priceId}
            """);

        var result = await RunAmend(tenant, lineId, 3m);
        Assert.Equal("Intake.UnprovenPriceBasis", result.Error.Code);
        db.ChangeTracker.Clear();
        Assert.Equal(1m, (await db.StockEntries.SingleAsync()).Quantity);
        Assert.Equal(StockReason.Purchase, (await db.StockMovements.SingleAsync()).Reason);
        Assert.Equal(superseded ? 2 : 1, await db.PriceObservations.CountAsync());
        Assert.Null((await db.ImportLines.SingleAsync()).AmendedQuantity);
        var live = await db.PriceObservations.SingleAsync(p => p.SupersededById == null);
        Assert.Equal(_eachUnitId.Value, live.UnitId);
        Assert.Equal(superseded ? 2m : 1m, live.Quantity);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PriceFromAnotherReceiptCannotBeAmendedEvenWhenProductAndUnitMatch(bool superseded)
    {
        var tenant = new TestTenant(_household.Value);
        var (firstSession, lineId, firstPrice) = await CommitOneLine(
            tenant, "ONIONS", _onionsId.Value, 1m, _lbUnitId.Value, 3.98m);
        var (secondSession, _, secondPrice) = await CommitOneLine(
            tenant, "ONIONS", _onionsId.Value, 2m, _lbUnitId.Value, 5.98m);
        await using var db = NewIntakeDb();
        if (superseded)
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE pricing.price_observation SET amends_id = {firstPrice}
                WHERE household_id = {_household.Value} AND observation_id = {secondPrice};
                UPDATE pricing.price_observation SET superseded_by_id = {secondPrice}
                WHERE household_id = {_household.Value} AND observation_id = {firstPrice}
                """);
        else
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE intake.import_line SET price_observation_id = {secondPrice}
                WHERE household_id = {_household.Value} AND line_id = {lineId}
                """);

        var result = await RunAmend(tenant, lineId, 3m);
        Assert.Equal("Intake.UnprovenPriceBasis", result.Error.Code);
        var prices = await db.PriceObservations.OrderBy(p => p.Quantity).ToListAsync();
        Assert.Equal(2, prices.Count);
        Assert.Equal(firstSession, prices[0].SourceRef);
        Assert.Equal(secondSession, prices[1].SourceRef);
        Assert.Equal(1m, prices[0].Quantity);
        Assert.Equal(2m, prices[1].Quantity);
        Assert.Equal(3.98m, prices[0].Price);
        Assert.Equal(5.98m, prices[1].Price);
        Assert.Equal(superseded ? secondPrice : null, prices[0].SupersededById?.Value);
        Assert.Null(prices[1].SupersededById);
        Assert.Equal(new[] { 1m, 2m }, await db.StockEntries.OrderBy(l => l.Quantity).Select(l => l.Quantity).ToArrayAsync());
        var movements = await db.StockMovements.ToListAsync();
        Assert.Equal(2, movements.Count);
        Assert.All(movements, movement => Assert.Equal(StockReason.Purchase, movement.Reason));
        Assert.All(await db.ImportLines.ToListAsync(), line => Assert.Null(line.AmendedQuantity));
    }

    [Theory]
    [InlineData("shared")]
    [InlineData("convergent")]
    [InlineData("distinct")]
    public async Task SameReceiptPriceClaimsMustBeExclusiveBeforeStockChanges(string claims)
    {
        var tenant = new TestTenant(_household.Value);
        var session = ImportSession.Start(_household, ImportSourceType.Receipt, _userId, Clock);
        var first = session.AddLine(1, "ONIONS A", SuggestedConfidence.High, null);
        var second = session.AddLine(2, "ONIONS B", SuggestedConfidence.High, null);
        session.MarkReady("Superstore", Clock.UtcNow);
        first.Confirm(_onionsId.Value, null, 1m, _lbUnitId.Value, _locationId, null, 3.98m);
        second.Confirm(_onionsId.Value, null, 1m, _lbUnitId.Value, _locationId, null, 5.98m);
        await using var db = NewIntakeDb();
        db.ImportSessions.Add(session);
        await db.SaveChangesAsync();
        Assert.True(await CommitSession(tenant, session.Id.Value));
        db.ChangeTracker.Clear();
        var lines = await db.ImportLines.OrderBy(l => l.LineNo).ToListAsync();
        var firstPrice = lines[0].PriceObservationId!.Value;
        var secondPrice = lines[1].PriceObservationId!.Value;
        Assert.NotEqual(firstPrice, secondPrice);
        Assert.NotEqual(lines[0].JournalId, lines[1].JournalId);
        Guid? tail = null;
        if (claims == "shared")
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE intake.import_line SET price_observation_id = {firstPrice}
                WHERE household_id = {_household.Value} AND line_id = {second.Id.Value}
                """);
        if (claims == "convergent")
        {
            var amend = new RecordAmendedObservationCommand(
                PriceObservationId.From(firstPrice), 2m, _userId, new PriceObservationRepository(db),
                new UnitPriceCalculator(new UnitRepository(db)), tenant, NullLogger<RecordAmendedObservationCommand>.Instance);
            tail = (await amend.ExecuteAsync()).Value.Value;
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE pricing.price_observation SET superseded_by_id = {tail}
                WHERE household_id = {_household.Value} AND observation_id = {secondPrice}
                """);
        }

        var counter = new QueryCountingInterceptor();
        await using var lookup = NewIntakeDb(counter);
        var owned = await new ImportSessionRepository(lookup).FindOwnedPriceAsync(
            lines[0], _onionsId.Value, _lbUnitId.Value, default);
        Assert.Equal(claims == "distinct" ? firstPrice : (Guid?)null, owned);
        Assert.Equal(1, counter.Count);

        if (claims == "distinct")
        {
            Assert.True((await RunAmend(tenant, first.Id.Value, 3m)).IsSuccess);
            db.ChangeTracker.Clear();
            Assert.Equal(3m, (await db.StockEntries.SingleAsync(l => l.Id == StockEntryId.From(lines[0].JournalId!.Value))).Quantity);
            Assert.Equal(1m, (await db.StockEntries.SingleAsync(l => l.Id == StockEntryId.From(lines[1].JournalId!.Value))).Quantity);
            Assert.Equal(3, await db.PriceObservations.CountAsync());
            Assert.Null((await db.PriceObservations.SingleAsync(p => p.Id == PriceObservationId.From(secondPrice))).SupersededById);
            return;
        }

        foreach (var line in lines)
            Assert.Equal("Intake.UnprovenPriceBasis", (await RunAmend(tenant, line.Id.Value, 3m)).Error.Code);

        db.ChangeTracker.Clear();
        var unchanged = await db.ImportLines.OrderBy(l => l.LineNo).ToListAsync();
        Assert.All(unchanged, line => Assert.Null(line.AmendedQuantity));
        Assert.Equal(firstPrice, unchanged[0].PriceObservationId);
        Assert.Equal(claims == "shared" ? firstPrice : secondPrice, unchanged[1].PriceObservationId);
        var lots = await db.StockEntries.ToListAsync();
        Assert.Equal(2, lots.Count);
        Assert.All(lots, l => Assert.Equal(1m, l.Quantity));
        var movements = await db.StockMovements.ToListAsync();
        Assert.Equal(2, movements.Count);
        Assert.All(movements, m => Assert.Equal(StockReason.Purchase, m.Reason));
        var prices = await db.PriceObservations.ToListAsync();
        Assert.Equal(tail is null ? 2 : 3, prices.Count);
        foreach (var id in new[] { firstPrice, secondPrice })
        {
            var price = prices.Single(p => p.Id.Value == id);
            Assert.Equal(1m, price.Quantity);
            Assert.Equal(tail, price.SupersededById?.Value);
        }
        if (tail is { } target)
            Assert.Equal(2m, prices.Single(p => p.Id.Value == target).Quantity);
    }

    [Theory]
    [InlineData(10, 1, null)]
    [InlineData(40, 4, 995000)]
    [InlineData(36, 4, 995000)]
    public async Task AmendmentPreservesPurchaseWhenUnitPriceMayExceedStorage(
        int requestedTenMillionths, int postedMillionths, int? expectedUnitPrice)
    {
        var tenant = new TestTenant(_household.Value);
        var (_, lineId, originalId) = await CommitOneLine(
            tenant, "ONIONS YELLOW 1 LB", _onionsId.Value, 1m, _lbUnitId.Value, price: 3.98m);
        var requested = requestedTenMillionths / 10_000_000m;
        var quantity = postedMillionths / 1_000_000m;

        Assert.True((await RunAmend(tenant, lineId, requested)).IsSuccess);
        Assert.True((await RunAmend(tenant, lineId, requested)).IsSuccess);

        await using var db = NewIntakeDb();
        var stock = await db.ProductStocks.Include(p => p.Entries).Include(p => p.Journal).SingleAsync();
        Assert.Equal(quantity, Assert.Single(stock.Entries).Quantity);
        Assert.Equal(2, stock.Journal.Count);
        Assert.Equal(1m, Assert.Single(stock.Journal, j => j.Reason == StockReason.Purchase).Delta);
        Assert.Equal(quantity - 1m, Assert.Single(stock.Journal, j => j.Reason == StockReason.Amendment).Delta);

        var prices = await db.PriceObservations.ToListAsync();
        Assert.Equal(2, prices.Count);
        var original = Assert.Single(prices, p => p.Id.Value == originalId);
        var live = Assert.Single(prices, p => p.SupersededById is null);
        Assert.Equal(live.Id, original.SupersededById);
        Assert.Equal(original.Id, live.AmendsId);
        Assert.Equal(1m, original.Quantity);
        Assert.Equal(3.98m, original.Price);
        Assert.Equal(3.98m, original.UnitPrice);
        Assert.Equal(original.Price, live.Price);
        Assert.Equal(_lbUnitId.Value, live.UnitId);
        Assert.Equal(quantity, live.Quantity);
        Assert.Equal((decimal?)expectedUnitPrice, live.UnitPrice);

        var line = await db.ImportLines.SingleAsync();
        Assert.Equal(1m, line.Quantity);
        Assert.Equal(quantity, line.AmendedQuantity);
        Assert.Equal(live.Id.Value, line.PriceObservationId);
    }

    [Fact]
    public async Task AmendmentRejectsQuantitiesThatCannotPostPositiveStock()
    {
        var tenant = new TestTenant(_household.Value);
        var (_, lineId, originalId) = await CommitOneLine(
            tenant, "ONIONS YELLOW 1 LB", _onionsId.Value, 1m, _lbUnitId.Value, price: 3.98m);

        foreach (var invalid in new[] { -1m, 0m, 0.0000004m })
            Assert.Equal("Inventory.InvalidAmendQuantity", (await RunAmend(tenant, lineId, invalid)).Error.Code);

        await using var db = NewIntakeDb();
        var stock = await db.ProductStocks.Include(p => p.Entries).Include(p => p.Journal).SingleAsync();
        Assert.Equal(1m, Assert.Single(stock.Entries).Quantity);
        Assert.Equal(StockReason.Purchase, Assert.Single(stock.Journal).Reason);
        Assert.Equal(originalId, (await db.PriceObservations.SingleAsync()).Id.Value);
        Assert.Null((await db.ImportLines.SingleAsync()).AmendedQuantity);
    }

    [Fact(DisplayName = "Worked example (spec §3): 1 lb -> 3 lb -> 2.5 lb chains Amendment rows and supersedes price each time")]
    public async Task WorkedExample_Two_Successive_Amendments()
    {
        var tenant = new TestTenant(_household.Value);
        var (sessionId, lineId, originalObservationId) = await CommitOneLine(
            tenant, "ONIONS YELLOW 1 LB", _onionsId.Value, 1m, _lbUnitId.Value, price: 3.98m);

        // ── First amendment: 1 lb -> 3 lb ───────────────────────────────────────────────────────
        var firstResult = await RunAmend(tenant, lineId, 3m);
        Assert.True(firstResult.IsSuccess);

        await using (var verifyInventory = NewInventoryDb())
        {
            var stock = await verifyInventory.ProductStocks
                .Include(p => p.Journal).Include(p => p.Entries)
                .SingleAsync(p => p.ProductId == _onionsId.Value);
            var lot = Assert.Single(stock.Entries);
            Assert.Equal(3m, lot.Quantity); // the SAME lot, adjusted in place — never a new one (A2)
            Assert.Equal(2, stock.Journal.Count);
            var purchaseRow = Assert.Single(stock.Journal, j => j.Reason == StockReason.Purchase);
            Assert.Equal(1m, purchaseRow.Delta); // Purchase row itself is NEVER mutated
            var amendRow = Assert.Single(stock.Journal, j => j.Reason == StockReason.Amendment);
            Assert.Equal(2m, amendRow.Delta);
            Assert.Equal(StockSourceType.Intake, amendRow.SourceType);
        }

        Guid liveObservationIdAfterFirst;
        await using (var verifyPricing = NewPricingDb())
        {
            var original = await verifyPricing.PriceObservations.SingleAsync(o => o.Id == PriceObservationId.From(originalObservationId));
            Assert.NotNull(original.SupersededById); // superseded, never mutated in place (A7)
            var live = await verifyPricing.PriceObservations.SingleAsync(o => o.Id == original.SupersededById);
            Assert.Equal(3.98m, live.Price);         // same Price ...
            Assert.Equal(original.ObservedAt, live.ObservedAt); // ... and same ObservedAt (A7)
            Assert.Equal(3m, live.Quantity);
            Assert.Equal(Math.Round(3.98m / 3m, 6), live.UnitPrice); // re-derived, not naively scaled (A8); column is numeric(12,6)
            Assert.Equal(original.Id, live.AmendsId);
            liveObservationIdAfterFirst = live.Id.Value;
        }

        await using (var verifyIntake = NewIntakeDb())
        {
            var line = await verifyIntake.ImportLines.SingleAsync(l => l.Id == ImportLineId.From(lineId));
            Assert.Equal(3m, line.AmendedQuantity);
            Assert.NotNull(line.AmendedAt);
            Assert.Equal(liveObservationIdAfterFirst, line.PriceObservationId); // advanced to the live row
        }

        // ── Second amendment: 3 lb -> 2.5 lb (A3: repeats chain off the live row) ───────────────
        var secondResult = await RunAmend(tenant, lineId, 2.5m);
        Assert.True(secondResult.IsSuccess);

        await using (var verifyInventory = NewInventoryDb())
        {
            var stock = await verifyInventory.ProductStocks
                .Include(p => p.Journal).Include(p => p.Entries)
                .SingleAsync(p => p.ProductId == _onionsId.Value);
            Assert.Equal(2.5m, Assert.Single(stock.Entries).Quantity);
            Assert.Equal(3, stock.Journal.Count); // Purchase + two Amendment rows
            var amendments = stock.Journal.Where(j => j.Reason == StockReason.Amendment).OrderBy(j => j.OccurredAt).ToList();
            Assert.Equal(2, amendments.Count);
            Assert.Equal(2m, amendments[0].Delta);
            Assert.Equal(-0.5m, amendments[1].Delta);
        }

        await using (var verifyPricing = NewPricingDb())
        {
            Assert.Equal(3, await verifyPricing.PriceObservations.CountAsync());
            var liveRows = await verifyPricing.PriceObservations.Where(o => o.SupersededById == null).ToListAsync();
            var live = Assert.Single(liveRows);
            Assert.Equal(2.5m, live.Quantity);
            Assert.Equal(Math.Round(3.98m / 2.5m, 6), live.UnitPrice);
            Assert.Equal(liveObservationIdAfterFirst, live.AmendsId!.Value.Value); // chained off the FIRST amendment, not the original
        }
    }

    [Fact(DisplayName = "Resumability (A10, acceptance #7): re-running the SAME correction is a no-op on both legs")]
    public async Task Resumability_ReRun_With_The_Same_Corrected_Quantity_Does_Not_Double_Write()
    {
        var tenant = new TestTenant(_household.Value);
        var (_, lineId, _) = await CommitOneLine(
            tenant, "ONIONS YELLOW 1 LB", _onionsId.Value, 1m, _lbUnitId.Value, price: 3.98m);

        var first = await RunAmend(tenant, lineId, 3m);
        Assert.True(first.IsSuccess);

        // Re-drive with the SAME corrected quantity — as if the first attempt's caller retried after an
        // ambiguous response, or the process crashed right after this succeeded.
        var second = await RunAmend(tenant, lineId, 3m);
        Assert.True(second.IsSuccess);

        await using var verifyInventory = NewInventoryDb();
        var stock = await verifyInventory.ProductStocks
            .Include(p => p.Journal).Include(p => p.Entries)
            .SingleAsync(p => p.ProductId == _onionsId.Value);
        Assert.Equal(3m, Assert.Single(stock.Entries).Quantity);
        Assert.Equal(2, stock.Journal.Count); // Purchase + exactly ONE Amendment row — the retry wrote nothing new
        Assert.Single(stock.Journal, j => j.Reason == StockReason.Amendment);

        await using var verifyPricing = NewPricingDb();
        Assert.Equal(2, await verifyPricing.PriceObservations.CountAsync()); // original + ONE amending row, not two
        var liveRows = await verifyPricing.PriceObservations.Where(o => o.SupersededById == null).ToListAsync();
        var live = Assert.Single(liveRows);
        Assert.Equal(3m, live.Quantity);
    }

    [Fact(DisplayName = "A10 stale-id forward-walk: IntakeAmendPriceService chains a NEW correction off the live tail, not the stale id ImportLine still holds")]
    public async Task StaleObservationId_ForwardWalks_To_Live_Tail_Before_Recording_A_New_Amendment()
    {
        var tenant = new TestTenant(_household.Value);
        var (_, lineId, originalObservationId) = await CommitOneLine(
            tenant, "ONIONS YELLOW 1 LB", _onionsId.Value, 1m, _lbUnitId.Value, price: 3.98m);

        // Manufacture the exact A10 gap the documented production path describes: the price leg of a prior
        // amend attempt landed in Pricing (superseding the original observation) but the Intake side's save
        // was lost before ImportLine.PriceObservationId could advance to the new row — done here by driving
        // Pricing's OWN command directly, out-of-band of AmendCommittedLineCommand, so the Intake line is
        // left holding `originalObservationId`, which is now stale (superseded).
        Guid intermediateObservationId;
        await using (var catalogDb = NewCatalogDb())
        await using (var pricingDb = NewPricingDb())
        {
            var outOfBandAmend = new RecordAmendedObservationCommand(
                PriceObservationId.From(originalObservationId), 3m, _userId,
                new PriceObservationRepository(pricingDb), new UnitPriceCalculator(new UnitRepository(catalogDb)),
                tenant, NullLogger<RecordAmendedObservationCommand>.Instance);
            var outOfBandResult = await outOfBandAmend.ExecuteAsync();
            Assert.True(outOfBandResult.IsSuccess);
            intermediateObservationId = outOfBandResult.Value.Value;
        }

        await using (var verifyStale = NewIntakeDb())
        {
            var line = await verifyStale.ImportLines.SingleAsync(l => l.Id == ImportLineId.From(lineId));
            Assert.Equal(originalObservationId, line.PriceObservationId); // still stale — nothing touched Intake yet
        }

        // Drive a genuinely NEW correction through the real orchestrator, handing IntakeAmendPriceService the
        // STALE id. If the adapter used it as-is, PriceObservation.Supersede would throw (it's already
        // superseded) and this would fail; the forward-walk must resolve it to the live tail first.
        var result = await RunAmend(tenant, lineId, 5m);
        Assert.True(result.IsSuccess);

        await using (var verifyPricing = NewPricingDb())
        {
            Assert.Equal(3, await verifyPricing.PriceObservations.CountAsync()); // exactly ONE new row was added

            var original = await verifyPricing.PriceObservations.SingleAsync(o => o.Id == PriceObservationId.From(originalObservationId));
            Assert.Equal(intermediateObservationId, original.SupersededById!.Value.Value); // untouched by the walk

            var intermediate = await verifyPricing.PriceObservations.SingleAsync(o => o.Id == PriceObservationId.From(intermediateObservationId));
            Assert.NotNull(intermediate.SupersededById); // the LIVE TAIL is what got superseded this time...

            var live = Assert.Single(await verifyPricing.PriceObservations.Where(o => o.SupersededById == null).ToListAsync());
            Assert.Equal(intermediate.SupersededById, live.Id); // ...consistent view: tail's successor IS the live row
            Assert.Equal(intermediateObservationId, live.AmendsId!.Value.Value); // chained off the TAIL, not the stale original
            Assert.Equal(5m, live.Quantity);
        }

        await using (var verifyInventory = NewInventoryDb())
        {
            var stock = await verifyInventory.ProductStocks
                .Include(p => p.Entries)
                .SingleAsync(p => p.ProductId == _onionsId.Value);
            Assert.Equal(5m, Assert.Single(stock.Entries).Quantity); // the stock leg amended independently, as normal
        }

        await using (var verifyIntake = NewIntakeDb())
        {
            var line = await verifyIntake.ImportLines.SingleAsync(l => l.Id == ImportLineId.From(lineId));
            Assert.Equal(5m, line.AmendedQuantity);
            Assert.NotEqual(originalObservationId, line.PriceObservationId);
            Assert.NotEqual(intermediateObservationId, line.PriceObservationId); // advanced past the walked-through row too
        }
    }

    [Fact(DisplayName = "Weight-priced line (spec acceptance #5, A8): an each-count fix leaves the weight-denominated observation untouched")]
    public async Task WeightPricedLine_EachCount_Amendment_Leaves_Price_Untouched()
    {
        var tenant = new TestTenant(_household.Value);

        Guid sessionId, lineId;
        Guid stockEntryId;
        Guid priceObservationId;
        await using (var intakeDb = NewIntakeDb())
        {
            var session = ImportSession.Start(_household, ImportSourceType.Receipt, _userId, Clock);
            var line = session.AddLine(1, "ORG BANANAS 1.34 lb", SuggestedConfidence.High, """{"x":1}""",
                suggestedProductId: _bananasId.Value, suggestedQuantity: 1.34m, suggestedUnitLabel: "lb", suggestedPrice: 0.79m,
                receiptWeight: 1.34m, receiptWeightUnitLabel: "lb",
                estimatedEachCount: 8m, estimatedEachConfidence: SuggestedConfidence.High);
            session.MarkReady("Superstore", Clock.UtcNow);
            line.Confirm(_bananasId.Value, skuId: null, 8m, _eachUnitId.Value, _locationId, expiryDate: null, price: 0.79m);
            line.Confirm(_bananasId.Value, skuId: null, 8m, _eachUnitId.Value, _locationId, expiryDate: null, price: 0.85m);
            await intakeDb.ImportSessions.AddAsync(session);
            await intakeDb.SaveChangesAsync();
            sessionId = session.Id.Value;
            lineId = line.Id.Value;
        }

        var resultOk = await CommitSession(tenant, sessionId);
        Assert.True(resultOk);

        await using (var verifyIntake0 = NewIntakeDb())
        {
            var line = await verifyIntake0.ImportLines.SingleAsync(l => l.Id == ImportLineId.From(lineId));
            stockEntryId = line.JournalId!.Value;
            priceObservationId = line.PriceObservationId!.Value;
        }
        await using (var verifyPricing0 = NewPricingDb())
        {
            var obs = await verifyPricing0.PriceObservations.SingleAsync(o => o.Id == PriceObservationId.From(priceObservationId));
            Assert.Equal(1.34m, obs.Quantity);       // recorded in the receipt's TRUE weight, not the each-count
            Assert.Equal(_lbUnitId.Value, obs.UnitId);
        }

        var sale = new MeasuredSale(Guid.NewGuid(), _bananasId.Value, 1.34m, "lb", null);
        await using (var before = NewIntakeDb())
        {
            var suggestions = await new ImportSessionRepository(before).SuggestCountsAsync(_household, [sale], default);
            Assert.Equal(CountSource.Required, suggestions[sale.LineId].Source);
        }

        // Correcting the accepted estimate supplies one observation, even on retry.
        var amendResult = await RunAmend(tenant, lineId, 7m);
        Assert.True(amendResult.IsSuccess);
        Assert.True((await RunAmend(tenant, lineId, 7m)).IsSuccess);

        await using (var verifyInventory = NewInventoryDb())
        {
            var stock = await verifyInventory.ProductStocks
                .Include(p => p.Journal).Include(p => p.Entries)
                .SingleAsync(p => p.ProductId == _bananasId.Value);
            Assert.Equal(7m, Assert.Single(stock.Entries).Quantity); // stock DOES amend the each-count
            Assert.Single(stock.Journal, j => j.Reason == StockReason.Amendment);
        }

        await using (var verifyPricing = NewPricingDb())
        {
            // Still exactly one observation — never superseded, never touched.
            var obs = Assert.Single(await verifyPricing.PriceObservations.ToListAsync());
            Assert.Null(obs.SupersededById);
            Assert.Equal(1.34m, obs.Quantity);
            Assert.Equal(_lbUnitId.Value, obs.UnitId);
            Assert.Equal(0.85m, obs.Price);
        }

        await using (var verifyIntake = NewIntakeDb())
        {
            var line = await verifyIntake.ImportLines.SingleAsync(l => l.Id == ImportLineId.From(lineId));
            Assert.Equal(7m, line.AmendedQuantity);
            Assert.Equal(priceObservationId, line.PriceObservationId); // untouched (A8)
            var suggestions = await new ImportSessionRepository(verifyIntake).SuggestCountsAsync(_household, [sale], default);
            Assert.Equal(new MeasuredCount(_bananasId.Value, _eachUnitId.Value, CountSource.PurchaseHistory,
                7m, 1.34m, 7m, 1), suggestions[sale.LineId]);
        }
    }

    // ── Shared setup / SUT wiring ────────────────────────────────────────────────────────────────

    private async Task<(Guid SessionId, Guid LineId, Guid PriceObservationId)> CommitOneLine(
        ITenantContext tenant, string receiptText, Guid productId, decimal quantity, Guid unitId, decimal price)
    {
        Guid sessionId, lineId;
        await using (var setup = NewIntakeDb())
        {
            var session = ImportSession.Start(_household, ImportSourceType.Receipt, _userId, Clock);
            var line = session.AddLine(1, receiptText, SuggestedConfidence.High, """{"x":1}""");
            session.MarkReady("Superstore", Clock.UtcNow);
            line.Confirm(productId, skuId: null, quantity, unitId, _locationId, expiryDate: null, price: price);
            await setup.ImportSessions.AddAsync(session);
            await setup.SaveChangesAsync();
            sessionId = session.Id.Value;
            lineId = line.Id.Value;
        }

        var ok = await CommitSession(tenant, sessionId);
        Assert.True(ok);

        await using var verifyIntake = NewIntakeDb();
        var committedLine = await verifyIntake.ImportLines.SingleAsync(l => l.Id == ImportLineId.From(lineId));
        return (sessionId, lineId, committedLine.PriceObservationId!.Value);
    }

    /// <summary>Runs the real <see cref="CommitSessionCommand"/> (mirrors <c>IntakeCommitTests</c>) so the
    /// amendment tests exercise a genuinely committed line, not a hand-seeded one. Weight-unit resolution
    /// (a weight-priced line's "lb" receipt label) runs for real too — the seeded Catalog unit's Code
    /// matches the label, so <see cref="ReviewReferenceDataProvider"/> resolves it without any test-side help.</summary>
    private async Task<bool> CommitSession(ITenantContext tenant, Guid sessionId)
    {
        await using var intakeDb = NewIntakeDb();

        var products = new ProductRepository(intakeDb);
        var units = new UnitRepository(intakeDb);
        var categories = new CategoryRepository(intakeDb);
        var locations = new LocationRepository(intakeDb);
        var catalogFacade = new CatalogReadFacade(products, new UnitCodesAccessor(units), categories, locations, new FakeHouseholdExpiryDefaultsReader());

        var createProduct = new IntakeCreateProductService(products, units, categories, locations, Clock, tenant);
        var addStock = new IntakeAddStockService(new ProductStockRepository(intakeDb), catalogFacade, Clock, tenant,
            NullLogger<AddStockCommand>.Instance);
        var recordPrice = new IntakeRecordPriceService(
            new PriceObservationRepository(intakeDb), new UnitPriceCalculator(units), tenant,
            NullLogger<RecordObservationCommand>.Instance);
        var ensureStore = new IntakeEnsurePurchaseStoreService(new StoreRepository(intakeDb), tenant, Clock);
        var referenceData = new ReviewReferenceDataProvider(products, units, locations, categories, new StoreRepository(intakeDb));

        var command = new CommitSessionCommand(
            ImportSessionId.From(sessionId), new ImportSessionRepository(intakeDb), createProduct, addStock,
            recordPrice, ensureStore, referenceData, Clock, tenant,
            intakeDb, NullLogger<CommitSessionCommand>.Instance,
            await intakeDb.ImportSessions.Where(s => s.Id == ImportSessionId.From(sessionId)).Select(s => s.ReviewToken).SingleAsync());

        return (await command.ExecuteAsync()).IsSuccess;
    }

    private async Task<Result> RunAmend(ITenantContext tenant, Guid lineId, decimal correctedQuantity)
    {
        await using var intakeDb = NewIntakeDb();

        var amendStock = new IntakeAmendStockService(new ProductStockRepository(intakeDb), Clock, tenant, NullLogger<AmendPurchaseCommand>.Instance);
        var amendPrice = new IntakeAmendPriceService(
            new PriceObservationRepository(intakeDb), new UnitPriceCalculator(new UnitRepository(intakeDb)),
            tenant, NullLogger<RecordAmendedObservationCommand>.Instance);

        var command = new AmendCommittedLineCommand(
            lineId, correctedQuantity, _userId, new ImportSessionRepository(intakeDb), amendStock, amendPrice,
            Clock, tenant, NullLogger<AmendCommittedLineCommand>.Instance);

        return await command.ExecuteAsync();
    }

    private PlantryDbContext NewCatalogDb()
    {
        var ctx = new PlantryDbContext(
            new DbContextOptionsBuilder<PlantryDbContext>().UseNpgsql(db.ConnectionString).Options);
        ctx.SetHouseholdId(_household.Value);
        return ctx;
    }

    private PlantryDbContext NewInventoryDb()
    {
        var ctx = new PlantryDbContext(
            new DbContextOptionsBuilder<PlantryDbContext>().UseNpgsql(db.ConnectionString).Options);
        ctx.SetHouseholdId(_household.Value);
        return ctx;
    }

    private PlantryDbContext NewPricingDb()
    {
        var ctx = new PlantryDbContext(
            new DbContextOptionsBuilder<PlantryDbContext>().UseNpgsql(db.ConnectionString).Options);
        ctx.SetHouseholdId(_household.Value);
        return ctx;
    }

    private PlantryDbContext NewIntakeDb(QueryCountingInterceptor? counter = null)
    {
        var builder = new DbContextOptionsBuilder<PlantryDbContext>().UseNpgsql(db.ConnectionString);
        if (counter is not null) builder.AddInterceptors(counter);
        var ctx = new PlantryDbContext(builder.Options);
        ctx.SetHouseholdId(_household.Value);
        return ctx;
    }

    private sealed class TestTenant(Guid household) : ITenantContext
    {
        public Guid? HouseholdId { get; } = household;
    }
}
