using Plantry.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Plantry.Pantry.Application;
using Plantry.SharedKernel.Tenancy;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Plantry.Pantry.Domain;
using Plantry.Pantry.Infrastructure;
using Plantry.SharedKernel;
using Plantry.SharedKernel.Domain;
using Plantry.Tests.Integration.Infrastructure;
using Xunit;

namespace Plantry.Tests.Integration.Inventory;

/// <summary>
/// L3 integration tests proving the <see cref="ProductStock"/> aggregate — its composite
/// <c>(household_id, product_id)</c> key, its <see cref="StockEntry"/> lots, and the append-only
/// <see cref="StockJournalEntry"/> rows — round-trips through EF against a real Postgres schema, and
/// that the journal → lot FK is physically enforced
/// (PHASE-1-PLAN.md Slice 2, Stage B; inventory.md; DM-14).
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class StockRoundTripTests(PostgresFixture db) : IAsyncLifetime
{
    private HouseholdId _household;
    private readonly Guid _productId = Guid.CreateVersion7();
    private readonly Guid _unitId = Guid.CreateVersion7();
    private readonly Guid _locationId = Guid.CreateVersion7();
    private readonly Guid _userId = Guid.CreateVersion7();

    public async Task InitializeAsync()
    {
        await db.ResetAsync();
        _household = HouseholdId.New();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact(DisplayName = "ProductStock round-trips with its lots and journal rows through EF")]
    public async Task ProductStock_RoundTrips_With_Lots_And_Journal()
    {
        await using (var db1 = NewInventoryDb())
        {
            var stock = ProductStock.Start(_household, _productId, SystemClock.Instance);
            stock.AddStock(500m, _unitId, _locationId, _userId, SystemClock.Instance,
                expiryDate: new DateOnly(2026, 7, 1), purchasedAt: new DateOnly(2026, 6, 1));
            stock.AddStock(250m, _unitId, _locationId, _userId, SystemClock.Instance,
                expiryDate: new DateOnly(2026, 6, 20));
            db1.AddStock(stock);
            await db1.SaveChangesAsync();
        }

        await using var db2 = NewInventoryDb();
        var loaded = await db2.ProductStocks
            .Include(p => p.Entries)
            .Include(p => p.Journal)
            .SingleAsync(p => p.HouseholdId == _household && p.ProductId == _productId);

        Assert.Equal(_household, loaded.HouseholdId);
        Assert.Equal(_productId, loaded.ProductId);
        Assert.Equal(2, loaded.Entries.Count);
        Assert.All(loaded.Entries, e => Assert.Equal(_household, e.HouseholdId));
        Assert.All(loaded.Entries, e => Assert.True(e.IsActive));

        // Both intakes wrote a positive Purchase journal row.
        Assert.Equal(2, loaded.Journal.Count);
        Assert.All(loaded.Journal, j => Assert.Equal(StockReason.Purchase, j.Reason));
        Assert.All(loaded.Journal, j => Assert.True(j.Delta > 0m));
        Assert.Equal(750m, loaded.Journal.Sum(j => j.Delta));
    }

    [Fact(DisplayName = "FEFO ordering survives the EF round-trip (soonest expiry first)")]
    public async Task ActiveLotsFefo_Returns_SoonestExpiry_First_AfterReload()
    {
        StockEntryId soonId, midId, noExpiryId;

        await using (var db1 = NewInventoryDb())
        {
            var stock = ProductStock.Start(_household, _productId, SystemClock.Instance);
            var noExpiry = stock.AddStock(10m, _unitId, _locationId, _userId, SystemClock.Instance);
            var mid = stock.AddStock(10m, _unitId, _locationId, _userId, SystemClock.Instance,
                expiryDate: new DateOnly(2026, 8, 1));
            var soon = stock.AddStock(10m, _unitId, _locationId, _userId, SystemClock.Instance,
                expiryDate: new DateOnly(2026, 7, 1));
            db1.AddStock(stock);
            await db1.SaveChangesAsync();
            soonId = soon.Id;
            midId = mid.Id;
            noExpiryId = noExpiry.Id;
        }

        await using var db2 = NewInventoryDb();
        var loaded = await db2.ProductStocks
            .Include(p => p.Entries)
            .SingleAsync(p => p.HouseholdId == _household && p.ProductId == _productId);

        var fefo = loaded.ActiveLotsFefo().Select(e => e.Id).ToList();
        Assert.Equal([soonId, midId, noExpiryId], fefo); // nulls (no expiry) consumed last
    }

    [Fact(DisplayName = "A lot establishes stock without a separate root")]
    public async Task Lot_ProjectsStockWithoutRoot()
    {
        await using var conn = new NpgsqlConnection(db.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO inventory.lot
                (entry_id, household_id, product_id, quantity, unit_id, location_id,
                 is_open, created_at, updated_at)
            VALUES (@id, @hid, @pid, 1, @unit, @loc, false, now(), now())
            """;
        cmd.Parameters.AddWithValue("id", Guid.CreateVersion7());
        cmd.Parameters.AddWithValue("hid", _household.Value);
        cmd.Parameters.AddWithValue("pid", _productId);
        cmd.Parameters.AddWithValue("unit", _unitId);
        cmd.Parameters.AddWithValue("loc", _locationId);

        Assert.Equal(1, await cmd.ExecuteNonQueryAsync());
        await using var verify = NewInventoryDb();
        var loaded = await new ProductStockRepository(verify).FindAsync(_household, _productId);
        Assert.Equal(1m, Assert.Single(loaded!.Entries).Quantity);
    }

    [Fact(DisplayName = "Journal FK rejects a row pointing at a non-existent lot (DM-14)")]
    public async Task JournalForeignKey_Rejects_Orphan_EntryId()
    {
        // A real root + lot exists, isolating the entry_id FK: the journal row carries a valid
        // (household_id, product_id) but a bogus entry_id.
        await using (var db1 = NewInventoryDb())
        {
            var stock = ProductStock.Start(_household, _productId, SystemClock.Instance);
            stock.AddStock(5m, _unitId, _locationId, _userId, SystemClock.Instance);
            db1.AddStock(stock);
            await db1.SaveChangesAsync();
        }

        await using var conn = new NpgsqlConnection(db.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO inventory.stock_journal_entry
                (journal_id, household_id, product_id, entry_id, delta, unit_id,
                 reason, occurred_at, user_id)
            VALUES (@id, @hid, @pid, @entry, -1, @unit, 'Consumed', now(), @user)
            """;
        cmd.Parameters.AddWithValue("id", Guid.CreateVersion7());
        cmd.Parameters.AddWithValue("hid", _household.Value);
        cmd.Parameters.AddWithValue("pid", _productId);
        cmd.Parameters.AddWithValue("entry", Guid.CreateVersion7()); // no such lot
        cmd.Parameters.AddWithValue("unit", _unitId);
        cmd.Parameters.AddWithValue("user", _userId);

        var ex = await Assert.ThrowsAsync<PostgresException>(() => cmd.ExecuteNonQueryAsync());
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, ex.SqlState);
    }

    [Fact(DisplayName = "Reason CHECK constraint rejects an unknown journal reason")]
    public async Task ReasonCheckConstraint_Rejects_Unknown_Reason()
    {
        await using (var db1 = NewInventoryDb())
        {
            var stock = ProductStock.Start(_household, _productId, SystemClock.Instance);
            stock.AddStock(5m, _unitId, _locationId, _userId, SystemClock.Instance);
            db1.AddStock(stock);
            await db1.SaveChangesAsync();
        }

        await using var conn = new NpgsqlConnection(db.ConnectionString);
        await conn.OpenAsync();

        Guid entryId;
        await using (var read = conn.CreateCommand())
        {
            read.CommandText = "SELECT entry_id FROM inventory.lot WHERE product_id = @pid LIMIT 1";
            read.Parameters.AddWithValue("pid", _productId);
            entryId = (Guid)(await read.ExecuteScalarAsync())!;
        }

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO inventory.stock_journal_entry
                (journal_id, household_id, product_id, entry_id, delta, unit_id,
                 reason, occurred_at, user_id)
            VALUES (@id, @hid, @pid, @entry, -1, @unit, 'Teleported', now(), @user)
            """;
        cmd.Parameters.AddWithValue("id", Guid.CreateVersion7());
        cmd.Parameters.AddWithValue("hid", _household.Value);
        cmd.Parameters.AddWithValue("pid", _productId);
        cmd.Parameters.AddWithValue("entry", entryId);
        cmd.Parameters.AddWithValue("unit", _unitId);
        cmd.Parameters.AddWithValue("user", _userId);

        var ex = await Assert.ThrowsAsync<PostgresException>(() => cmd.ExecuteNonQueryAsync());
        Assert.Equal(PostgresErrorCodes.CheckViolation, ex.SqlState);
    }

    // ── ListProductIdsWithStockAsync (plantry-ubqb: batch stock-existence for the Intake Session
    // detail line grid, no aggregate/lot materialization) ──────────────────────────────────────

    [Fact(DisplayName = "ListProductIdsWithStockAsync: empty input returns an empty result")]
    public async Task ListProductIdsWithStockAsync_EmptyInput_ReturnsEmpty()
    {
        await using var db1 = NewInventoryDb();
        var repo = new ProductStockRepository(db1);

        var result = await repo.ListProductIdsWithStockAsync(_household, []);

        Assert.Empty(result);
    }

    [Fact(DisplayName = "ListProductIdsWithStockAsync: returns only the ids that hold a stock record, mixed with unknown ids")]
    public async Task ListProductIdsWithStockAsync_MixedFoundAndMissingIds_ReturnsOnlyFound()
    {
        var stockedProductId = Guid.CreateVersion7();
        var unstockedProductId = Guid.CreateVersion7(); // never given a stock record
        var unknownProductId = Guid.CreateVersion7();   // doesn't exist at all

        await using (var db1 = NewInventoryDb())
        {
            var stock = ProductStock.Start(_household, stockedProductId, SystemClock.Instance);
            stock.AddStock(5m, _unitId, _locationId, _userId, SystemClock.Instance);
            db1.AddStock(stock);
            await db1.SaveChangesAsync();
        }

        await using var db2 = NewInventoryDb();
        var repo = new ProductStockRepository(db2);

        var result = await repo.ListProductIdsWithStockAsync(
            _household, [stockedProductId, unstockedProductId, unknownProductId]);

        Assert.Equal([stockedProductId], result);
    }

    [Fact(DisplayName = "ListProductIdsWithStockAsync: household isolation — another household's stock for the same product id is invisible")]
    public async Task ListProductIdsWithStockAsync_HouseholdIsolation_DoesNotSeeOtherHouseholdsStock()
    {
        var otherHousehold = HouseholdId.New();
        var sharedProductId = Guid.CreateVersion7(); // same product id "coincidentally" stocked by another household

        await using (var seedDb = new PlantryDbContext(InventoryOptions()))
        {
            seedDb.SetHouseholdId(otherHousehold.Value);
            var stock = ProductStock.Start(otherHousehold, sharedProductId, SystemClock.Instance);
            stock.AddStock(5m, _unitId, _locationId, _userId, SystemClock.Instance);
            seedDb.AddStock(stock);
            await seedDb.SaveChangesAsync();
        }

        await using var db2 = NewInventoryDb(); // scoped to _household, not otherHousehold
        var repo = new ProductStockRepository(db2);

        var result = await repo.ListProductIdsWithStockAsync(_household, [sharedProductId]);

        Assert.Empty(result);
    }

    [Fact(DisplayName = "ListWithHistoryForProductsAsync: fresh context loads depleted history and filters ids and household")]
    public async Task ListWithHistoryForProductsAsync_LoadsRequestedDepletedHistoryWithinHousehold()
    {
        var depletedProductId = Guid.CreateVersion7();
        var unrequestedProductId = Guid.CreateVersion7();
        var foreignProductId = Guid.CreateVersion7();
        var otherHousehold = HouseholdId.New();

        await using (var seedDb = NewInventoryDb())
        {
            var depleted = ProductStock.Start(_household, depletedProductId, SystemClock.Instance);
            depleted.AddStock(3m, _unitId, _locationId, _userId, SystemClock.Instance);
            depleted.Consume(3m, _unitId, StockReason.Discarded, new SameUnitConverter(),
                _userId, SystemClock.Instance);
            seedDb.AddStock(depleted);

            var unrequested = ProductStock.Start(_household, unrequestedProductId, SystemClock.Instance);
            unrequested.AddStock(7m, _unitId, _locationId, _userId, SystemClock.Instance);
            seedDb.AddStock(unrequested);
            await seedDb.SaveChangesAsync();
        }

        await using (var foreignDb = new PlantryDbContext(InventoryOptions()))
        {
            foreignDb.SetHouseholdId(otherHousehold.Value);
            var foreign = ProductStock.Start(otherHousehold, foreignProductId, SystemClock.Instance);
            foreign.AddStock(11m, _unitId, _locationId, _userId, SystemClock.Instance);
            foreignDb.AddStock(foreign);
            await foreignDb.SaveChangesAsync();
        }

        // A new context ensures EF relationship fixup/tracking cannot supply missing collections.
        await using var readDb = NewInventoryDb();
        var repo = new ProductStockRepository(readDb);
        var loaded = await repo.ListWithHistoryForProductsAsync(
            _household, [depletedProductId, foreignProductId]);

        var onlyStock = Assert.Single(loaded);
        Assert.Equal(depletedProductId, onlyStock.ProductId);
        Assert.Empty(onlyStock.ActiveLotsFefo());
        Assert.Single(onlyStock.Entries);
        Assert.Equal([StockReason.Purchase, StockReason.Discarded],
            onlyStock.Journal.OrderBy(j => j.Reason).Select(j => j.Reason).ToArray());
    }

    [Fact]
    public async Task LifecycleAndMovementShareAnActionButOnlyTheMovementProvesConsumption()
    {
        var action = Guid.CreateVersion7();
        var line = Guid.CreateVersion7();
        var clock = new FixedClock(new DateOnly(2026, 1, 1));
        var expiry = new DateOnly(2026, 1, 10);
        await using (var seed = NewInventoryDb())
        {
            var stock = ProductStock.Start(_household, _productId, clock);
            var lot = stock.AddStock(1.123456m, _unitId, _locationId, _userId, clock, expiryDate: expiry);
            stock.MarkOpened(lot.Id, null, clock);
            seed.AddStock(stock);
            seed.StockJournalEntries.Add(new LotLifecycleChange(lot, LifecycleAction.Opened, expiry,
                StockSourceType.Cook, action, line, clock.UtcNow, _userId));
            await seed.SaveChangesAsync();
        }

        await using (var consume = NewInventoryDb())
        {
            var stock = await new ProductStockRepository(consume).FindWithHistoryAsync(_household, _productId);
            Assert.Single(stock!.Journal);
            var result = stock.Consume(0.3333335m, _unitId, StockReason.Consumed, new SameUnitConverter(),
                _userId, clock, action, StockSourceType.Cook, sourceLineRef: line);
            Assert.Equal(0.333334m, Assert.Single(result.Value.Deductions).Amount);
            await consume.SaveChangesAsync();
        }

        await using var verify = NewInventoryDb();
        var entries = await verify.StockJournalEntries.Where(j => j.SourceRef == action).ToListAsync();
        Assert.Equal(2, entries.Count);
        var change = Assert.Single(entries.OfType<LotLifecycleChange>());
        Assert.Equal(expiry, change.PreviousExpiryDate);
        Assert.Equal(expiry, change.ResultingExpiryDate);
        var movement = Assert.Single(entries.OfType<StockMovement>());
        Assert.Equal(-0.333334m, movement.Delta);
        var rows = await new JournalEntriesBySourceRefReader(verify).ListBySourceRefsAsync([action]);
        Assert.Equal(movement.Delta, Assert.Single(rows[action]).Delta);
        var reloaded = await new ProductStockRepository(verify).FindWithHistoryAsync(_household, _productId);
        Assert.Equal(0.790122m, Assert.Single(reloaded!.Entries).Quantity);
        Assert.Equal(0.790122m, reloaded.Journal.Sum(j => j.Delta));
        var retry = reloaded.Consume(0.3333335m, _unitId, StockReason.Consumed, new SameUnitConverter(),
            _userId, clock, action, StockSourceType.Cook, sourceLineRef: line);
        Assert.Empty(retry.Value.Deductions);
        Assert.False(retry.Value.HasShortfall);
        Assert.True(retry.Value.ReplayedDeduction);
        Assert.False(verify.ChangeTracker.HasChanges());
    }

    [Fact]
    public async Task JournalRejectsWrongHouseholdProductAndLifecycleReversal()
    {
        await using var seed = NewInventoryDb();
        var clock = new FixedClock(new DateOnly(2026, 1, 1));
        var stock = ProductStock.Start(_household, _productId, clock);
        var lot = stock.AddStock(1m, _unitId, _locationId, _userId, clock);
        var action = Guid.CreateVersion7();
        stock.Consume(0.333334m, _unitId, StockReason.Consumed, new SameUnitConverter(),
            _userId, clock, action, StockSourceType.Eat);
        var original = stock.Journal.Single(j => j.Delta < 0m);
        var lifecycle = new LotLifecycleChange(lot, LifecycleAction.Opened, null,
            StockSourceType.Eat, action, null, clock.UtcNow, _userId);
        seed.AddStock(stock);
        seed.StockJournalEntries.Add(lifecycle);
        await seed.SaveChangesAsync();

        Task<int> Reverse(Guid household, Guid product, Guid target, decimal amount = 0.333334m) =>
            seed.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO inventory.stock_journal_entry
                    (journal_id, household_id, product_id, entry_id, delta, unit_id, reason, source_type,
                     source_ref, occurred_at, user_id, reverses_journal_id)
                VALUES ({Guid.CreateVersion7()}, {household}, {product}, {lot.Id.Value}, {amount},
                    {_unitId}, 'Reversal', 'Eat', {action}, {clock.UtcNow}, {_userId}, {target})
                """);

        async Task<Guid> AddMovement(string reason, decimal delta)
        {
            var id = Guid.CreateVersion7();
            await seed.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO inventory.stock_journal_entry
                    (journal_id, household_id, product_id, entry_id, delta, unit_id, reason, source_type,
                     source_ref, occurred_at, user_id)
                VALUES ({id}, {_household.Value}, {_productId}, {lot.Id.Value}, {delta}, {_unitId}, {reason},
                        'Eat', {action}, {clock.UtcNow}, {_userId})
                """);
            return id;
        }

        var correction = await AddMovement("Correction", 0.333334m);
        var zero = await AddMovement("Consumed", 0m);
        foreach (var target in new[] { correction, zero })
        {
            var error = await Assert.ThrowsAsync<PostgresException>(() => Reverse(_household.Value, _productId, target));
            Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, error.SqlState);
        }
        var wrongAmount = await Assert.ThrowsAsync<PostgresException>(() =>
            Reverse(_household.Value, _productId, original.Id.Value, 0.333333m));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, wrongAmount.SqlState);
        var noAmount = await Assert.ThrowsAsync<PostgresException>(() =>
            Reverse(_household.Value, _productId, original.Id.Value, 0m));
        Assert.Equal(PostgresErrorCodes.CheckViolation, noAmount.SqlState);

        var foreign = await Assert.ThrowsAsync<PostgresException>(() => Reverse(Guid.CreateVersion7(), _productId, original.Id.Value));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, foreign.SqlState);
        var wrongProduct = await Assert.ThrowsAsync<PostgresException>(() => Reverse(_household.Value, Guid.CreateVersion7(), original.Id.Value));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, wrongProduct.SqlState);
        var wrongKind = await Assert.ThrowsAsync<PostgresException>(() => Reverse(_household.Value, _productId, lifecycle.Id.Value));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, wrongKind.SqlState);
        Assert.Equal(1, await Reverse(_household.Value, _productId, original.Id.Value));
        var duplicate = await Assert.ThrowsAsync<PostgresException>(() => Reverse(_household.Value, _productId, original.Id.Value));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, duplicate.SqlState);
        var reversal = await seed.StockMovements.SingleAsync(m => m.Reason == StockReason.Reversal);
        Assert.Equal(0m, original.Delta + reversal.Delta);
        Assert.Equal(original.Id, reversal.ReversesJournalEntryId);
        var twice = await Assert.ThrowsAsync<PostgresException>(() =>
            Reverse(_household.Value, _productId, reversal.Id.Value));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, twice.SqlState);
    }

    [Fact]
    public async Task ReversalLeavesHistoryButExcludesTheDeductionFromStatsAndAmendmentFloor()
    {
        var clock = new FixedClock(new DateOnly(2026, 1, 1));
        var unit = Unit.Create(_household, "g", "grams", Dimension.Mass, 1m, isBase: true);
        var product = Product.Create(_household, "Flour", unit.Id, clock);
        var stock = ProductStock.Start(_household, product.Id.Value, clock);
        var lot = stock.AddStock(10m, unit.Id.Value, _locationId, _userId, clock);
        var action = Guid.CreateVersion7();
        var converter = new SameUnitConverter();
        stock.Consume(2m, unit.Id.Value, StockReason.Consumed, converter, _userId, clock, action, StockSourceType.Eat);
        stock.Consume(1m, unit.Id.Value, StockReason.Consumed, converter, _userId, clock);
        stock.Consume(1m, unit.Id.Value, StockReason.Discarded, converter, _userId, clock);
        var original = stock.Journal.Single(j => j.SourceRef == action);

        await using (var seed = NewInventoryDb())
        {
            seed.Units.Add(unit);
            seed.Products.Add(product);
            seed.AddStock(stock);
            await seed.SaveChangesAsync();
            await seed.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE inventory.lot SET quantity = quantity + 2
                WHERE household_id = {_household.Value} AND entry_id = {lot.Id.Value};
                INSERT INTO inventory.stock_journal_entry
                    (journal_id, household_id, product_id, entry_id, delta, unit_id, reason, source_type,
                     source_ref, occurred_at, user_id, reverses_journal_id)
                VALUES ({Guid.CreateVersion7()}, {_household.Value}, {product.Id.Value}, {lot.Id.Value}, 2,
                    {unit.Id.Value}, 'Reversal', 'Eat', {action}, {clock.UtcNow}, {_userId}, {original.Id.Value})
                """);
        }

        await using var verify = NewInventoryDb();
        var tenant = new TenantContext();
        tenant.Set(_household.Value);
        var stocks = new ProductStockRepository(verify);
        var products = new ProductRepository(verify);
        var units = new UnitRepository(verify);
        var conversions = new CatalogConversionProvider(products, units);
        var catalog = new CatalogReadFacade(products, new UnitCodesAccessor(units),
            new CategoryRepository(verify), new LocationRepository(verify), new FakeHouseholdExpiryDefaultsReader());
        var horizon = new ExpiringSoonSettingsService(new HouseholdInventorySettingsRepository(verify), tenant,
            NullLogger<ExpiringSoonSettingsService>.Instance);
        var queries = new InventoryQueryService(stocks, new LowStockRuleRepository(verify), catalog, conversions,
            horizon, clock, tenant, new OnHandRollupQuery(stocks, catalog, conversions, tenant));

        var detail = await queries.FindDetailAsync(product.Id.Value);
        Assert.Equal(5, detail!.History.Count);
        Assert.Contains(detail.History, h => h.JournalId == original.Id.Value);
        Assert.Contains(detail.History, h => h.Reason == StockReason.Reversal);
        var stats = await queries.GetConsumptionStatsAsync(product.Id.Value);
        Assert.Equal(0.5m, stats!.WasteRate);
        Assert.Null(stats.DaysOfSupply);
        var eligibility = await queries.GetAmendEligibilityAsync(product.Id.Value, lot.Id.Value);
        Assert.Equal(2m, eligibility!.ConsumedTotal);
        Assert.False(eligibility.ClosedByCorrection);
        var reloaded = await stocks.FindWithHistoryAsync(_household, product.Id.Value);
        Assert.Equal("Inventory.AmendBelowConsumed", reloaded!.AmendPurchase(lot.Id, 1m, Guid.CreateVersion7(), _userId, clock).Error.Code);
        Assert.True(reloaded.AmendPurchase(lot.Id, 2m, Guid.CreateVersion7(), _userId, clock).IsSuccess);
        Assert.Equal(0m, Assert.Single(reloaded.Entries).Quantity);
    }

    private sealed class SameUnitConverter : IQuantityConverter
    {
        public Result<decimal> Convert(decimal amount, Guid fromUnitId, Guid toUnitId) => amount;
    }

    private DbContextOptions<PlantryDbContext> InventoryOptions() =>
        new DbContextOptionsBuilder<PlantryDbContext>().UseNpgsql(db.ConnectionString).Options;

    private PlantryDbContext NewInventoryDb()
    {
        var ctx = new PlantryDbContext(InventoryOptions());
        ctx.SetHouseholdId(_household.Value);
        return ctx;
    }
}
