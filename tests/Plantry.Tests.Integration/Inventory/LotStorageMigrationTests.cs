using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Plantry.Intake.Application;
using Plantry.Intake.Infrastructure;
using Plantry.Intake.Services;
using Plantry.Market.Application;
using Plantry.Market.Domain;
using Plantry.Market.Infrastructure;
using Plantry.Market.Services;
using Plantry.Pantry.Application;
using Plantry.Pantry.Infrastructure;
using Plantry.Pantry.Services;
using Plantry.Recipes.Infrastructure;
using Plantry.SharedKernel.Tenancy;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Plantry.Infrastructure;
using Plantry.Infrastructure.Migrations;
using Plantry.Intake.Domain;
using Plantry.Migrator;
using Plantry.Pantry.Domain;
using Plantry.Tests.Integration.Infrastructure;
using Xunit;

namespace Plantry.Tests.Integration.Inventory;

[Collection(nameof(PostgresCollection))]
public sealed class LotStorageMigrationTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly string _database = $"upgrade_{Guid.NewGuid():N}";
    private PlantryDbContext _db = null!;
    private readonly List<string> _notices = [];
    private const string Previous = "20261228155246_IntakeReceiptReviewSuggestions";

    public async Task InitializeAsync()
    {
        await using var owner = new NpgsqlConnection(fixture.ConnectionString);
        await owner.OpenAsync();
        await new NpgsqlCommand($"CREATE DATABASE {_database}", owner).ExecuteNonQueryAsync();
        var connection = new NpgsqlConnectionStringBuilder(fixture.ConnectionString) { Database = _database };
        _db = (PlantryDbContext)MigrationTargets.All.Single().CreateContext(connection.ConnectionString);
        ((NpgsqlConnection)_db.Database.GetDbConnection()).Notice += (_, args) => _notices.Add(args.Notice.MessageText);
        await _db.GetService<IMigrator>().MigrateAsync(Previous);
        await _db.Database.ExecuteSqlRawAsync(Seed);
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await using var owner = new NpgsqlConnection(fixture.ConnectionString);
        await owner.OpenAsync();
        await new NpgsqlCommand($"DROP DATABASE {_database} WITH (FORCE)", owner).ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task UpgradePreservesEvidenceAndReportsDiscrepancies()
    {
        var oid = await _db.Database.SqlQueryRaw<long>(
            """SELECT 'inventory.stock_entry'::regclass::oid::bigint AS "Value" """).SingleAsync();
        await _db.Database.MigrateAsync();
        Assert.Equal(oid, await _db.Database.SqlQueryRaw<long>(
            """SELECT 'inventory.lot'::regclass::oid::bigint AS "Value" """).SingleAsync());
        Assert.False(await _db.Database.SqlQueryRaw<bool>(
            """SELECT to_regclass('inventory.product_stock') IS NOT NULL AS "Value" """).SingleAsync());

        _db.SetHouseholdId(Id(1));
        var lots = await _db.StockEntries.OrderBy(l => l.Quantity).ToListAsync();
        var depleted = lots[0];
        Assert.Equal(Id(11), depleted.Id.Value);
        Assert.True(depleted.IsDepleted);
        Assert.True(depleted.IsOpen);
        Assert.NotNull(depleted.FrozenAt);
        Assert.NotNull(depleted.ThawedAt);
        Assert.Equal(new DateOnly(2026, 1, 10), depleted.BaseExpiryDate);
        Assert.Equal(depleted.BaseExpiryDate, depleted.ExpiryDate);
        Assert.Equal(ExpiryBasis.Unknown, depleted.ExpiryBasis);
        Assert.Equal(AcquisitionCondition.Unknown, depleted.AcquisitionCondition);
        Assert.Null(depleted.ExpiryDays);
        Assert.Null(depleted.OpeningLimit);
        Assert.Equal(0.150m, lots.Single(l => l.Id.Value == Id(12)).Quantity);

        var movements = await _db.StockMovements.ToListAsync();
        Assert.Equal(6, movements.Count);
        Assert.Single(movements, m => m.Delta == 0m);
        Assert.All(movements, movement => Assert.Null(movement.RequestCovered));
        var original = movements.Single(m => m.Id.Value == Id(21));
        Assert.Null(original.SourceRef);
        var allocations = await _db.PurchaseAllocations.ToListAsync();
        Assert.Equal(4, allocations.Count);
        var allocation = allocations.Single(a => a.Id == original.PurchaseAllocationId);
        Assert.Equal(Id(31), allocation.LineId.Value);
        Assert.Equal(Id(8), allocation.DestinationId);
        Assert.Equal(Id(9), depleted.LocationId);
        Assert.Equal(2m, allocation.Quantity);
        var mismatch = movements.Single(m => m.Id.Value == Id(22));
        Assert.Equal(Id(32), mismatch.PurchaseAllocationId);
        Assert.Equal(Id(7), mismatch.UnitId);
        Assert.Equal(Id(6), allocations.Single(a => a.Id == mismatch.PurchaseAllocationId).UnitId);
        Assert.Null(movements.Single(m => m.Id.Value == Id(23)).PurchaseAllocationId);
        Assert.Contains(allocations, a => a.LineId.Value == Id(33));
        Assert.Contains(allocations, a => a.LineId.Value == Id(34));

        var lines = await _db.ImportLines.ToListAsync();
        var corrected = lines.Single(l => l.Id.Value == Id(31));
        Assert.Equal(StockAmendmentRestriction.LegacyCorrection, corrected.StockRestriction);
        Assert.Equal(1m, corrected.AmendedQuantity);
        Assert.Equal(Id(52), corrected.PriceObservationId);
        Assert.Equal(StockAmendmentRestriction.UnprovenConversion, lines.Single(l => l.Id.Value == Id(32)).StockRestriction);
        Assert.All(lines.Where(l => l.JournalId == Id(13)),
            l => Assert.Equal(StockAmendmentRestriction.UnprovenPurchase, l.StockRestriction));
        Assert.True((await _db.ImportSessions.SingleAsync(s => s.Id == ImportSessionId.From(Id(42)))).RequiresPurchaseReview);
        Assert.Equal(2, await _db.PriceObservations.CountAsync());
        Assert.Contains(_notices, n => n.Contains("Historical balance difference") && n.Contains(Id(12).ToString()));
        Assert.Contains(_notices, n => n.Contains("UnprovenConversion"));
        Assert.Contains(_notices, n => n.Contains("Partial or ambiguous"));
        Assert.Contains(_notices, n => n.Contains("Verified historical stock"));
        _db.SetHouseholdId(Id(2));
        Assert.Equal(Id(36), (await _db.PurchaseAllocations.SingleAsync()).LineId.Value);
        Assert.Single(await _db.StockEntries.ToListAsync());
        Assert.Empty(await _db.StockMovements.ToListAsync());

        await using var app = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(fixture.AppUserConnectionString)
            { Database = _database }.ConnectionString);
        await app.OpenAsync();
        await using var query = new NpgsqlCommand("SELECT count(*) FROM intake.purchase_allocation", app);
        Assert.Equal(0L, await query.ExecuteScalarAsync());
        await new NpgsqlCommand($"SET app.household_id = '{Id(1)}'", app).ExecuteNonQueryAsync();
        Assert.Equal(4L, await query.ExecuteScalarAsync());
    }

    [Theory]
    [InlineData("lot")]
    [InlineData("amendment")]
    [InlineData("checkpoint")]
    [InlineData("source")]
    [InlineData("price")]
    [InlineData("superseded-price")]
    [InlineData("other-session")]
    [InlineData("superseded-session")]
    [InlineData("consumed")]
    [InlineData("discarded")]
    public async Task ProvenPurchaseKeepsItsLinkButIncompatibleUnitsBlockStockAmendments(string evidence)
    {
        // Use the active purchase with its original line, price and movement in the same unit.
        await _db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE intake.import_line SET quantity = 0.370, unit_id = {Id(7)}, price_observation_id = {Id(53)}
            WHERE line_id = {Id(32)};
            INSERT INTO pricing.price_observation
                (observation_id, household_id, product_id, price, quantity, unit_id, source, source_ref, observed_at, user_id)
            VALUES ({Id(53)}, {Id(1)}, {Id(3)}, 5.00, 0.370, {Id(7)}, 'Purchase', {Id(41)}, '2026-01-01', {Id(4)});
            """);
        switch (evidence)
        {
            case "lot":
                await _db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE inventory.stock_entry SET unit_id = {Id(6)} WHERE entry_id = {Id(12)}
                    """);
                break;
            case "amendment":
                await _db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO inventory.stock_journal_entry
                        (journal_id, household_id, product_id, entry_id, delta, unit_id, reason, source_type, source_ref, occurred_at, user_id)
                    VALUES ({Id(27)}, {Id(1)}, {Id(3)}, {Id(12)}, -0.1, {Id(6)}, 'Amendment', 'Intake', {Id(32)}, '2026-01-02', {Id(4)})
                    """);
                break;
            case "price":
                await _db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE pricing.price_observation SET unit_id = {Id(6)} WHERE observation_id = {Id(53)}
                    """);
                break;
            case "superseded-price":
                await _db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO pricing.price_observation
                        (observation_id, household_id, product_id, price, quantity, unit_id, source, source_ref, observed_at, user_id, amends_id)
                    VALUES ({Id(54)}, {Id(1)}, {Id(3)}, 5.00, 1, {Id(6)}, 'Purchase', {Id(41)}, '2026-01-02', {Id(4)}, {Id(53)});
                    UPDATE pricing.price_observation SET superseded_by_id = {Id(54)} WHERE observation_id = {Id(53)}
                    """);
                break;
            case "other-session":
            case "superseded-session":
                await _db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO intake.import_session
                        (session_id, household_id, source_type, user_id, status, created_at, updated_at)
                    VALUES ({Id(44)}, {Id(1)}, 'Receipt', {Id(4)}, 'Committed', '2026-01-02', '2026-01-02');
                    INSERT INTO pricing.price_observation
                        (observation_id, household_id, product_id, price, quantity, unit_id, source, source_ref, observed_at, user_id)
                    VALUES ({Id(54)}, {Id(1)}, {Id(3)}, 6.00, 0.370, {Id(7)}, 'Purchase', {Id(44)}, '2026-01-02', {Id(4)});
                    """);
                if (evidence == "other-session")
                    await _db.Database.ExecuteSqlInterpolatedAsync($"""
                        UPDATE intake.import_line SET price_observation_id = {Id(54)} WHERE line_id = {Id(32)}
                        """);
                else
                    await _db.Database.ExecuteSqlInterpolatedAsync($"""
                        UPDATE pricing.price_observation SET amends_id = {Id(53)} WHERE observation_id = {Id(54)};
                        UPDATE pricing.price_observation SET superseded_by_id = {Id(54)} WHERE observation_id = {Id(53)}
                        """);
                break;
            case "consumed":
            case "discarded":
                var reason = evidence == "consumed" ? "Consumed" : "Discarded";
                await _db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE intake.import_line SET quantity = 10 WHERE line_id = {Id(32)};
                    UPDATE pricing.price_observation SET quantity = 10 WHERE observation_id = {Id(53)};
                    UPDATE inventory.stock_entry SET quantity = 8 WHERE entry_id = {Id(12)};
                    UPDATE inventory.stock_journal_entry SET delta = 10 WHERE journal_id = {Id(22)};
                    INSERT INTO inventory.stock_journal_entry
                        (journal_id, household_id, product_id, entry_id, delta, unit_id, reason, source_type, occurred_at, user_id)
                    VALUES ({Id(27)}, {Id(1)}, {Id(3)}, {Id(12)}, -1, {Id(6)}, {reason}, 'Manual', '2026-01-02', {Id(4)})
                    """);
                break;
            case "checkpoint":
                await _db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE inventory.stock_journal_entry SET source_ref = NULL WHERE journal_id = {Id(22)};
                    UPDATE intake.import_line SET quantity = 1, unit_id = {Id(6)} WHERE line_id = {Id(32)}
                    """);
                break;
            case "source":
                await _db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE intake.import_line SET journal_id = NULL, quantity = 1, unit_id = {Id(6)} WHERE line_id = {Id(32)}
                    """);
                break;
        }

        await _db.Database.MigrateAsync();
        _db.SetHouseholdId(Id(1));
        var original = await _db.StockMovements.SingleAsync(m => m.Id == JournalId.From(Id(22)));
        Assert.Equal(Id(32), original.PurchaseAllocationId);
        var line = await _db.ImportLines.SingleAsync(l => l.Id == ImportLineId.From(Id(32)));
        Assert.Equal(StockAmendmentRestriction.UnprovenConversion, line.StockRestriction);
        Assert.Contains(_notices, n => n.Contains(Id(32).ToString()) && n.Contains("UnprovenConversion"));

        var clock = new FixedClock(new DateOnly(2026, 1, 5));
        await AssertAmendmentBlockedAsync(Id(32));
        _db.ChangeTracker.Clear();
        var wrongUnit = evidence is "consumed" or "discarded";
        Assert.Equal(wrongUnit ? 8m : 0.150m, (await _db.StockEntries.SingleAsync(l => l.Id == StockEntryId.From(Id(12)))).Quantity);
        Assert.Equal(wrongUnit || evidence == "amendment" ? 7 : 6, await _db.StockMovements.CountAsync());
        var prices = await _db.PriceObservations.ToListAsync();
        Assert.Equal(evidence is "superseded-price" or "other-session" or "superseded-session" ? 4 : 3, prices.Count);
        if (evidence is "price" or "superseded-price" or "other-session" or "superseded-session")
            Assert.Contains(_notices, n => n.Contains("price basis discrepancy") && n.Contains(Id(32).ToString()));
        if (evidence is "other-session" or "superseded-session")
        {
            var firstPrice = prices.Single(p => p.Id.Value == Id(53));
            var otherPrice = prices.Single(p => p.Id.Value == Id(54));
            Assert.Equal(Id(41), firstPrice.SourceRef);
            Assert.Equal(Id(44), otherPrice.SourceRef);
            Assert.Equal(0.370m, firstPrice.Quantity);
            Assert.Equal(0.370m, otherPrice.Quantity);
            Assert.Equal(5m, firstPrice.Price);
            Assert.Equal(6m, otherPrice.Price);
            Assert.Null(otherPrice.SupersededById);
        }
        if (wrongUnit)
        {
            var movement = await _db.StockMovements.SingleAsync(m => m.Id == JournalId.From(Id(27)));
            Assert.Equal(-1m, movement.Delta);
            Assert.Equal(Id(6), movement.UnitId);
            Assert.Equal(10m, original.Delta);
            Assert.Contains(_notices, n => n.Contains("movement unit discrepancy") && n.Contains(Id(27).ToString()));
            Assert.Contains(_notices, n => n.Contains(Id(12).ToString()) && n.Contains("balance 8.000, movements 10.000"));
            var aggregate = await new ProductStockRepository(_db).FindWithHistoryAsync(
                Plantry.SharedKernel.HouseholdId.From(Id(1)), Id(3));
            Assert.Equal("Inventory.UnprovenMovementUnits",
                aggregate!.AmendPurchase(StockEntryId.From(Id(12)), 2m, Id(32), Id(4), clock).Error.Code);
            Assert.False(_db.ChangeTracker.HasChanges());
        }
        Assert.Null((await _db.ImportLines.SingleAsync(l => l.Id == ImportLineId.From(Id(32)))).AmendedQuantity);
    }

    private async Task AssertAmendmentBlockedAsync(Guid lineId)
    {
        var tenant = new TenantContext();
        tenant.Set(Id(1));
        var clock = new FixedClock(new DateOnly(2026, 1, 5));
        var stock = new IntakeAmendStockService(new ProductStockRepository(_db), clock, tenant,
            NullLogger<AmendPurchaseCommand>.Instance);
        var pricing = new IntakeAmendPriceService(new PriceObservationRepository(_db),
            new UnitPriceCalculator(new UnitRepository(_db)), tenant, NullLogger<RecordAmendedObservationCommand>.Instance);
        var command = new AmendCommittedLineCommand(lineId, 2m, Id(4), new ImportSessionRepository(_db),
            stock, pricing, clock, tenant, NullLogger<AmendCommittedLineCommand>.Instance);
        Assert.Equal("Intake.UnprovenPurchase", (await command.ExecuteAsync()).Error.Code);
        Assert.False(_db.ChangeTracker.HasChanges());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SharedPriceClaimsGuardBothLinesWithoutLosingTheirDistinctLots(bool convergent)
    {
        await _db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE intake.import_line SET journal_id = NULL WHERE line_id = {Id(34)};
            UPDATE intake.import_line SET quantity = 0.370, unit_id = {Id(7)}, price_observation_id = {Id(53)}
            WHERE line_id IN ({Id(32)}, {Id(33)});
            UPDATE inventory.stock_entry SET quantity = 0.370, unit_id = {Id(7)}
            WHERE entry_id IN ({Id(12)}, {Id(13)});
            UPDATE inventory.stock_journal_entry SET delta = 0.370, unit_id = {Id(7)}, occurred_at = '2026-01-05'
            WHERE journal_id IN ({Id(22)}, {Id(23)});
            INSERT INTO pricing.price_observation
                (observation_id, household_id, product_id, price, quantity, unit_id, source, source_ref, observed_at, user_id)
            VALUES ({Id(53)}, {Id(1)}, {Id(3)}, 5.00, 0.370, {Id(7)}, 'Purchase', {Id(41)}, '2026-01-05', {Id(4)});
            """);
        if (convergent)
            await _db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO pricing.price_observation
                    (observation_id, household_id, product_id, price, quantity, unit_id, source, source_ref, observed_at, user_id)
                VALUES
                    ({Id(54)}, {Id(1)}, {Id(3)}, 6.00, 0.370, {Id(7)}, 'Purchase', {Id(41)}, '2026-01-05', {Id(4)}),
                    ({Id(55)}, {Id(1)}, {Id(3)}, 5.00, 0.370, {Id(7)}, 'Purchase', {Id(41)}, '2026-01-06', {Id(4)});
                UPDATE pricing.price_observation SET superseded_by_id = {Id(55)}
                WHERE observation_id IN ({Id(53)}, {Id(54)});
                UPDATE intake.import_line SET price_observation_id = {Id(54)} WHERE line_id = {Id(33)}
                """);

        await _db.Database.MigrateAsync();
        _db.SetHouseholdId(Id(1));
        foreach (var number in new[] { 32, 33 })
        {
            var line = await _db.ImportLines.SingleAsync(l => l.Id == ImportLineId.From(Id(number)));
            Assert.Equal(StockAmendmentRestriction.UnprovenPurchase, line.StockRestriction);
            Assert.Equal(number == 33 && convergent ? Id(54) : Id(53), line.PriceObservationId);
            var posting = await _db.StockMovements.SingleAsync(m => m.SourceRef == line.Id.Value && m.Reason == StockReason.Purchase);
            Assert.Equal(line.JournalId, posting.StockEntryId.Value);
            Assert.Equal(line.Id.Value, posting.PurchaseAllocationId);
            Assert.Contains(_notices, n => n.Contains("price claim conflict") && n.Contains(line.Id.Value.ToString()));
            await AssertAmendmentBlockedAsync(line.Id.Value);
        }

        _db.ChangeTracker.Clear();
        Assert.Equal(6, await _db.StockMovements.CountAsync());
        Assert.Equal(2, await _db.StockEntries.CountAsync(l => l.Quantity == 0.370m));
        Assert.Equal(convergent ? 5 : 3, await _db.PriceObservations.CountAsync());
        var prices = await _db.PriceObservations.Where(p => p.Id == PriceObservationId.From(Id(53))
            || p.Id == PriceObservationId.From(Id(54))).ToListAsync();
        Assert.All(prices, p => Assert.Equal(convergent ? Id(55) : null, p.SupersededById?.Value));
    }

    [Fact]
    public async Task SameUnitDeductionAllowsAnAmendmentAndMatchesTheBalance()
    {
        await _db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE intake.import_line SET quantity = 10, unit_id = {Id(7)} WHERE line_id = {Id(32)};
            UPDATE inventory.stock_entry SET quantity = 8 WHERE entry_id = {Id(12)};
            UPDATE inventory.stock_journal_entry SET delta = 10, occurred_at = '2026-01-05' WHERE journal_id = {Id(22)};
            INSERT INTO inventory.stock_journal_entry
                (journal_id, household_id, product_id, entry_id, delta, unit_id, reason, source_type, occurred_at, user_id)
            VALUES ({Id(27)}, {Id(1)}, {Id(3)}, {Id(12)}, -2, {Id(7)}, 'Consumed', 'Manual', '2026-01-06', {Id(4)})
            """);
        await _db.Database.MigrateAsync();
        _db.SetHouseholdId(Id(1));
        var line = await _db.ImportLines.SingleAsync(l => l.Id == ImportLineId.From(Id(32)));
        Assert.Null(line.StockRestriction);
        Assert.DoesNotContain(_notices, n => n.Contains(Id(12).ToString()) && n.Contains("Historical balance difference"));
        var stock = await new ProductStockRepository(_db).FindWithHistoryAsync(line.HouseholdId, Id(3));
        var clock = new FixedClock(new DateOnly(2026, 1, 7));
        var amendment = stock!.AmendPurchase(StockEntryId.From(Id(12)), 9m, Id(32), Id(4), clock);
        Assert.Equal(-1m, amendment.Value);
        Assert.Equal(7m, stock.Entries.Single(l => l.Id.Value == Id(12)).Quantity);
    }

    [Fact]
    public async Task DistinctMeasuredSaleUnitDoesNotInvalidateAProvenPurchase()
    {
        await _db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE intake.import_line SET quantity = 0.370, unit_id = {Id(7)}, receipt_weight = 1,
                receipt_weight_unit_id = {Id(6)}, price_observation_id = {Id(53)} WHERE line_id = {Id(32)};
            UPDATE inventory.stock_journal_entry SET occurred_at = '2026-01-05' WHERE journal_id = {Id(22)};
            INSERT INTO pricing.price_observation
                (observation_id, household_id, product_id, price, quantity, unit_id, source, source_ref, observed_at, user_id)
            VALUES ({Id(53)}, {Id(1)}, {Id(3)}, 5.00, 1, {Id(6)}, 'Purchase', {Id(41)}, '2026-01-01', {Id(4)});
            """);

        await _db.Database.MigrateAsync();
        _db.SetHouseholdId(Id(1));
        var line = await _db.ImportLines.SingleAsync(l => l.Id == ImportLineId.From(Id(32)));
        Assert.Null(line.StockRestriction);
        Assert.Equal(Id(32), (await _db.StockMovements.SingleAsync(m => m.Id == JournalId.From(Id(22)))).PurchaseAllocationId);
        Assert.DoesNotContain(_notices, n => n.Contains("price basis discrepancy") && n.Contains(Id(32).ToString()));
    }

    [Fact]
    public async Task ConflictingProductIdsPreserveTheLineWithoutInventingAnAllocation()
    {
        await _db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE intake.import_line SET quantity = 0.370, unit_id = {Id(7)}, created_product_id = {Id(5)}
            WHERE line_id = {Id(32)}
            """);

        await _db.Database.MigrateAsync();
        _db.SetHouseholdId(Id(1));
        var line = await _db.ImportLines.SingleAsync(l => l.Id == ImportLineId.From(Id(32)));
        Assert.Equal(Id(3), line.ProductId);
        Assert.Equal(Id(5), line.CreatedProductId);
        Assert.Equal(StockAmendmentRestriction.UnprovenPurchase, line.StockRestriction);
        Assert.False(await _db.PurchaseAllocations.AnyAsync(a => a.LineId == line.Id));
        Assert.Null((await _db.StockMovements.SingleAsync(m => m.Id == JournalId.From(Id(22)))).PurchaseAllocationId);
        Assert.Contains(_notices, n => n.Contains(Id(32).ToString()) && n.Contains("UnprovenPurchase"));
    }

    [Fact]
    public async Task ReadyLineClaimPreventsAnOtherwiseCorroboratedCheckpointLink()
    {
        await _db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE intake.import_line SET journal_id = {Id(12)}, quantity = 0.370, unit_id = {Id(7)}
            WHERE line_id IN ({Id(32)}, {Id(35)});
            UPDATE inventory.stock_journal_entry SET source_ref = NULL, occurred_at = '2026-01-05'
            WHERE journal_id = {Id(22)};
            """);
        await _db.Database.MigrateAsync();
        _db.SetHouseholdId(Id(1));
        var lines = await _db.ImportLines.Where(l => l.JournalId == Id(12)).ToListAsync();
        Assert.Equal(2, lines.Count);
        var committed = Assert.Single(lines, l => l.Status == LineStatus.Committed);
        Assert.Equal(Id(32), committed.Id.Value);
        Assert.Equal(StockAmendmentRestriction.UnprovenPurchase, committed.StockRestriction);
        Assert.Equal(Id(35), Assert.Single(lines, l => l.Status == LineStatus.Confirmed).Id.Value);
        var ready = await _db.ImportSessions.SingleAsync(s => s.Id == ImportSessionId.From(Id(42)));
        Assert.True(ready.RequiresPurchaseReview);
        var allocation = await _db.PurchaseAllocations.SingleAsync(a => a.LineId == committed.Id);
        Assert.Equal(0.370m, allocation.Quantity);
        Assert.Equal(Id(7), allocation.UnitId);
        Assert.Equal(Id(8), allocation.DestinationId);
        Assert.False(await _db.PurchaseAllocations.AnyAsync(a => a.LineId == ImportLineId.From(Id(35))));
        var movement = await _db.StockMovements.SingleAsync(m => m.Id == JournalId.From(Id(22)));
        Assert.Null(movement.SourceRef);
        Assert.Null(movement.PurchaseAllocationId);
        Assert.Contains(_notices, n => n.Contains("lot checkpoint conflict") && n.Contains(Id(12).ToString()));
        var tenant = new TenantContext();
        tenant.Set(Id(1));
        var sessions = new ImportSessionRepository(_db);
        var reader = new StockProvenanceReader(sessions, new CookEventRepository(_db), new RecipeRepository(_db),
            tenant, new FixedClock(new DateOnly(2026, 1, 5)));
        Assert.Empty(await reader.ResolveAsync([(movement.Id.Value, movement.SourceType, movement.SourceRef)]));
        Assert.Null(await sessions.FindCommittedLineByJournalIdAsync(committed.HouseholdId, Id(12)));
        Assert.Empty(await sessions.FindCommittedLineIdsByJournalIdsAsync(committed.HouseholdId, [Id(12)]));
        await AssertAmendmentBlockedAsync(Id(32));
        _db.ChangeTracker.Clear();
        Assert.Equal(0.150m, (await _db.StockEntries.SingleAsync(l => l.Id == StockEntryId.From(Id(12)))).Quantity);
        Assert.Equal(6, await _db.StockMovements.CountAsync());
        Assert.Equal(2, await _db.PriceObservations.CountAsync());
        Assert.Equal(Id(52), (await _db.PriceObservations.SingleAsync(p => p.Id == PriceObservationId.From(Id(51)))).SupersededById?.Value);
    }

    [Fact]
    public async Task Purchase_frequency_and_dates_do_not_attribute_an_unproven_movement_to_its_source_ref()
    {
        await _db.Database.MigrateAsync();
        _db.SetHouseholdId(Id(1));
        var reader = new PurchaseJournalReader(_db);
        var when = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        async Task Check(int count)
        {
            var counts = await reader.CountPurchasesSinceAsync(when);
            var dates = await reader.PurchaseDatesForProductsAsync([Id(3)]);
            Assert.Equal(count, counts[Id(3)]);
            Assert.Equal(Enumerable.Repeat(when, count), dates[Id(3)]);
        }

        // Movements 21 and 22 belong to session 41. Movement 23 is disputed
        // between lines 33 and 34, despite the source reference to line 33.
        var disputed = await _db.StockMovements.SingleAsync(m => m.Id == JournalId.From(Id(23)));
        Assert.Null(disputed.PurchaseAllocationId);
        Assert.Equal(Id(33), disputed.SourceRef);
        await Check(2);
        var line = await _db.ImportLines.SingleAsync(l => l.Id == ImportLineId.From(Id(33)));
        Assert.True(line.FlagAssociation().IsSuccess);
        await _db.SaveChangesAsync();
        await Check(2);
        var proven = await _db.ImportLines.Where(l => l.Id == ImportLineId.From(Id(31)) ||
            l.Id == ImportLineId.From(Id(32))).ToListAsync();
        Assert.All(proven, l => Assert.True(l.FlagAssociation().IsSuccess));
        await _db.SaveChangesAsync();
        await Check(1);
    }

    [Fact]
    public async Task HistoryResolvesOnlyProvenPurchaseLinksAndExplicitAmendmentOrigins()
    {
        await _db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE intake.import_line SET journal_id = NULL WHERE line_id = {Id(32)};
            INSERT INTO inventory.stock_entry
                (entry_id, household_id, product_id, quantity, unit_id, location_id, is_open, created_at, updated_at)
            VALUES ({Id(15)}, {Id(1)}, {Id(3)}, 1, {Id(6)}, {Id(8)}, false, '2026-01-01', '2026-01-01');
            INSERT INTO inventory.stock_journal_entry
                (journal_id, household_id, product_id, entry_id, delta, unit_id, reason, source_type, source_ref, occurred_at, user_id)
            VALUES ({Id(27)}, {Id(1)}, {Id(3)}, {Id(15)}, 1, {Id(6)}, 'Purchase', 'Intake', {Id(34)}, '2026-01-01', {Id(4)})
            """);
        await _db.Database.MigrateAsync();
        _db.SetHouseholdId(Id(1));
        var tenant = new TenantContext();
        tenant.Set(Id(1));
        var reader = new StockProvenanceReader(new ImportSessionRepository(_db), new CookEventRepository(_db),
            new RecipeRepository(_db), tenant, new FixedClock(new DateOnly(2026, 1, 5)));
        var rows = await _db.StockMovements.Where(m => m.SourceType == StockSourceType.Intake).ToListAsync();
        var chips = await reader.ResolveAsync(rows.Select(m => (m.Id.Value, m.SourceType, m.SourceRef)).ToList());
        Assert.Equal(3, chips.Count);
        Assert.Equal(Id(31), chips[Id(21)].LineAnchorId);
        Assert.Equal(Id(32), chips[Id(22)].LineAnchorId);
        Assert.Equal(Id(31), chips[Id(24)].LineAnchorId);
        Assert.DoesNotContain(Id(23), chips.Keys);
        Assert.DoesNotContain(Id(27), chips.Keys);
        Assert.DoesNotContain(Id(11), chips.Keys);
        Assert.DoesNotContain(Id(12), chips.Keys);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ConflictingReferenceOrUncorroboratedUnknownOriginStaysUnlinked(bool conflict)
    {
        if (conflict)
            await _db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE inventory.stock_journal_entry SET source_ref = {Id(35)} WHERE journal_id = {Id(22)}
                """);
        else
            await _db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE inventory.stock_journal_entry SET source_type = NULL, source_ref = NULL WHERE journal_id = {Id(22)}
                """);

        await _db.Database.MigrateAsync();
        _db.SetHouseholdId(Id(1));
        var movement = await _db.StockMovements.SingleAsync(m => m.Id == JournalId.From(Id(22)));
        Assert.Null(movement.PurchaseAllocationId);
        var line = await _db.ImportLines.SingleAsync(l => l.Id == ImportLineId.From(Id(32)));
        Assert.Equal(StockAmendmentRestriction.UnprovenPurchase, line.StockRestriction);
        Assert.Equal(Id(32), (await _db.PurchaseAllocations.SingleAsync(a => a.LineId == line.Id)).Id);
    }

    [Theory]
    [InlineData("UPDATE inventory.lot SET quantity = 0", "historical facts")]
    [InlineData("DELETE FROM inventory.stock_journal_entry WHERE delta = 0", "historical facts")]
    [InlineData("UPDATE intake.import_line SET amended_quantity = NULL", "historical facts")]
    [InlineData("UPDATE pricing.price_observation SET superseded_by_id = NULL", "historical facts")]
    [InlineData("UPDATE inventory.stock_journal_entry SET allocation_id = NULL", "purchase links")]
    [InlineData("UPDATE intake.import_line SET stock_restriction = NULL", "purchase safeguards")]
    [InlineData("UPDATE intake.import_session SET requires_purchase_review = false", "purchase safeguards")]
    public async Task ComparisonRejectsChangedEvidence(string change, string expected)
    {
        await using var transaction = await _db.Database.BeginTransactionAsync();
        await _db.Database.ExecuteSqlRawAsync(PrepareLotStorage.Capture);
        await _db.Database.ExecuteSqlRawAsync(PrepareLotStorage.ConvertStorage);
        await _db.Database.ExecuteSqlRawAsync(change);
        var error = await Assert.ThrowsAsync<PostgresException>(() => _db.Database.ExecuteSqlRawAsync(PrepareLotStorage.Verify));
        Assert.Contains(expected, error.MessageText);
        await transaction.RollbackAsync();
        Assert.Equal(Previous, (await _db.Database.GetAppliedMigrationsAsync()).Last());
    }

    private static Guid Id(int value) => Guid.Parse($"00000000-0000-7000-8000-{value:D12}");

    private static readonly string Seed = $"""
        INSERT INTO inventory.product_stock VALUES
            ('{Id(1)}','{Id(3)}','2026-01-01','2026-01-02'),
            ('{Id(2)}','{Id(3)}','2026-01-01','2026-01-02');
        INSERT INTO inventory.stock_entry
            (entry_id, household_id, product_id, quantity, unit_id, location_id, expiry_date, is_open,
             frozen_at, thawed_at, purchased_at, depleted_at, created_at, updated_at)
        VALUES
            ('{Id(11)}','{Id(1)}','{Id(3)}',0,'{Id(6)}','{Id(9)}','2026-01-10',true,
             '2026-01-02','2026-01-03','2026-01-01','2026-01-04','2026-01-01','2026-01-04'),
            ('{Id(12)}','{Id(1)}','{Id(3)}',0.150,'{Id(7)}','{Id(8)}',null,false,
             null,null,'2026-01-01',null,'2026-01-01','2026-01-01'),
            ('{Id(13)}','{Id(1)}','{Id(3)}',1,'{Id(6)}','{Id(8)}',null,false,
             null,null,'2026-01-01',null,'2026-01-01','2026-01-01'),
            ('{Id(14)}','{Id(2)}','{Id(3)}',1,'{Id(6)}','{Id(8)}',null,false,
             null,null,'2026-01-01',null,'2026-01-01','2026-01-01');
        INSERT INTO inventory.stock_journal_entry
            (journal_id, household_id, product_id, entry_id, delta, unit_id, reason, source_type,
             source_ref, source_line_ref, occurred_at, user_id)
        VALUES
            ('{Id(21)}','{Id(1)}','{Id(3)}','{Id(11)}',2,'{Id(6)}','Purchase','Intake',null,null,'2026-01-01','{Id(4)}'),
            ('{Id(22)}','{Id(1)}','{Id(3)}','{Id(12)}',0.370,'{Id(7)}','Purchase','Intake','{Id(32)}',null,'2026-01-01','{Id(4)}'),
            ('{Id(23)}','{Id(1)}','{Id(3)}','{Id(13)}',1,'{Id(6)}','Purchase','Intake','{Id(33)}',null,'2026-01-01','{Id(4)}'),
            ('{Id(24)}','{Id(1)}','{Id(3)}','{Id(11)}',-1,'{Id(6)}','Amendment','Intake','{Id(31)}',null,'2026-01-02','{Id(4)}'),
            ('{Id(25)}','{Id(1)}','{Id(3)}','{Id(11)}',-1,'{Id(6)}','Consumed','Cook','{Id(60)}','{Id(61)}','2026-01-03','{Id(4)}'),
            ('{Id(26)}','{Id(1)}','{Id(3)}','{Id(13)}',0,'{Id(6)}','Correction','Manual',null,null,'2026-01-04','{Id(4)}');
        INSERT INTO intake.import_session
            (session_id, household_id, source_type, user_id, status, created_at, updated_at)
        VALUES
            ('{Id(41)}','{Id(1)}','Receipt','{Id(4)}','Committed','2026-01-01','2026-01-01'),
            ('{Id(42)}','{Id(1)}','Receipt','{Id(4)}','Ready','2026-01-01','2026-01-01'),
            ('{Id(43)}','{Id(2)}','Receipt','{Id(4)}','Committed','2026-01-01','2026-01-01');
        INSERT INTO intake.import_line
            (line_id, session_id, household_id, line_no, receipt_text, suggested_confidence, product_id,
             quantity, unit_id, location_id, status, journal_id, amended_quantity, price_observation_id)
        VALUES
            ('{Id(31)}','{Id(41)}','{Id(1)}',1,'A','High','{Id(3)}',2,'{Id(6)}','{Id(8)}','Committed','{Id(11)}',1,'{Id(52)}'),
            ('{Id(32)}','{Id(41)}','{Id(1)}',2,'B','High','{Id(3)}',1,'{Id(6)}','{Id(8)}','Committed','{Id(12)}',null,null),
            ('{Id(33)}','{Id(41)}','{Id(1)}',3,'C','High','{Id(3)}',1,'{Id(6)}','{Id(8)}','Committed','{Id(13)}',null,null),
            ('{Id(34)}','{Id(42)}','{Id(1)}',1,'D','High','{Id(3)}',1,'{Id(6)}','{Id(8)}','Committed','{Id(13)}',null,null),
            ('{Id(35)}','{Id(42)}','{Id(1)}',2,'E','High','{Id(3)}',1,'{Id(6)}','{Id(8)}','Confirmed',null,null,null),
            ('{Id(36)}','{Id(43)}','{Id(2)}',1,'F','High','{Id(3)}',2,'{Id(6)}','{Id(8)}','Committed','{Id(11)}',null,null);
        INSERT INTO pricing.price_observation
            (observation_id, household_id, product_id, price, quantity, unit_id, source, source_ref, observed_at, user_id, amends_id)
        VALUES
            ('{Id(51)}','{Id(1)}','{Id(3)}',2,2,'{Id(6)}','Purchase','{Id(41)}','2026-01-01','{Id(4)}',null),
            ('{Id(52)}','{Id(1)}','{Id(3)}',2,1,'{Id(6)}','Purchase','{Id(41)}','2026-01-02','{Id(4)}','{Id(51)}');
        UPDATE pricing.price_observation SET superseded_by_id = '{Id(52)}' WHERE observation_id = '{Id(51)}';
        """;
}
