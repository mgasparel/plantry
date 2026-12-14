using Plantry.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Plantry.Market.Application;
using Plantry.Market.Domain;
using Plantry.Market.Infrastructure;
using Plantry.SharedKernel;
using Plantry.Tests.Integration.Infrastructure;
using Xunit;

namespace Plantry.Tests.Integration.Market.Prices;

/// <summary>
/// L3 integration tests proving <see cref="PriceObservation"/> round-trips through EF against a
/// real Postgres schema, the latest-price read model returns the most recent row, and RLS prevents
/// household B from reading household A's observations.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class PricingRepositoryTests(PostgresFixture db) : IAsyncLifetime
{
    private HouseholdId _household;
    private readonly Guid _productId = Guid.CreateVersion7();
    private readonly Guid _unitId = Guid.CreateVersion7();
    private readonly Guid _userId = Guid.CreateVersion7();
    private readonly Guid _sourceRef = Guid.CreateVersion7();

    public async Task InitializeAsync()
    {
        await db.ResetAsync();
        _household = HouseholdId.New();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact(DisplayName = "PriceObservation round-trips all fields through EF")]
    public async Task PriceObservation_RoundTrips_All_Fields()
    {
        var observedAt = DateTimeOffset.UtcNow;

        await using (var ctx = NewPricingDb())
        {
            var obs = PriceObservation.Record(
                _household, _productId, null,
                price: 3.99m, quantity: 500m, unitId: _unitId,
                unitPrice: 0.00798m,
                source: PriceSource.Purchase,
                merchantText: "Superstore",
                sourceRef: _sourceRef,
                observedAt: observedAt,
                userId: _userId);
            await ctx.PriceObservations.AddAsync(obs);
            await ctx.SaveChangesAsync();
        }

        await using var ctx2 = NewPricingDb();
        var loaded = await ctx2.PriceObservations.SingleAsync(p => p.ProductId == _productId);

        Assert.Equal(_household, loaded.HouseholdId);
        Assert.Equal(_productId, loaded.ProductId);
        Assert.Null(loaded.SkuId);
        Assert.Equal(3.99m, loaded.Price);
        Assert.Equal(500m, loaded.Quantity);
        Assert.Equal(_unitId, loaded.UnitId);
        Assert.Equal(0.00798m, loaded.UnitPrice);
        Assert.Equal(PriceSource.Purchase, loaded.Source);
        Assert.Equal("Superstore", loaded.MerchantText);
        Assert.Equal(_sourceRef, loaded.SourceRef);
        Assert.Equal(_userId, loaded.UserId);
    }

    [Fact(DisplayName = "LatestForProduct returns the most recent observation by observed_at")]
    public async Task LatestForProduct_Returns_Most_Recent()
    {
        var earlier = DateTimeOffset.UtcNow.AddDays(-2);
        var later = DateTimeOffset.UtcNow.AddDays(-1);

        await using (var ctx = NewPricingDb())
        {
            await ctx.PriceObservations.AddAsync(PriceObservation.Record(
                _household, _productId, null, 2m, 1m, _unitId, 2m,
                PriceSource.Purchase, null, _sourceRef, earlier, _userId));
            await ctx.PriceObservations.AddAsync(PriceObservation.Record(
                _household, _productId, null, 3m, 1m, _unitId, 3m,
                PriceSource.Purchase, null, _sourceRef, later, _userId));
            await ctx.SaveChangesAsync();
        }

        await using var ctx2 = NewPricingDb();
        var repo = new PriceObservationRepository(ctx2);
        var latest = await repo.LatestForProductAsync(_productId);

        Assert.NotNull(latest);
        Assert.Equal(3m, latest.Price);
    }

    [Fact(DisplayName = "LatestForSku returns the most recent observation by observed_at for that SKU")]
    public async Task LatestForSku_Returns_Most_Recent_For_Sku()
    {
        var skuId = Guid.CreateVersion7();
        var earlier = DateTimeOffset.UtcNow.AddDays(-3);
        var later = DateTimeOffset.UtcNow.AddDays(-1);

        await using (var ctx = NewPricingDb())
        {
            await ctx.PriceObservations.AddAsync(PriceObservation.Record(
                _household, _productId, skuId, 1.50m, 1m, _unitId, null,
                PriceSource.Purchase, null, _sourceRef, earlier, _userId));
            await ctx.PriceObservations.AddAsync(PriceObservation.Record(
                _household, _productId, skuId, 1.80m, 1m, _unitId, null,
                PriceSource.Purchase, null, _sourceRef, later, _userId));
            await ctx.SaveChangesAsync();
        }

        await using var ctx2 = NewPricingDb();
        var repo = new PriceObservationRepository(ctx2);
        var latest = await repo.LatestForSkuAsync(skuId);

        Assert.NotNull(latest);
        Assert.Equal(1.80m, latest.Price);
    }

    [Fact(DisplayName = "Deal observation round-trips validity window + store_id through EF")]
    public async Task Deal_Observation_RoundTrips_Window_And_Store()
    {
        var storeId = Guid.CreateVersion7();
        var from = new DateOnly(2026, 7, 1);
        var to = new DateOnly(2026, 7, 7);

        await using (var ctx = NewPricingDb())
        {
            var obs = PriceObservation.Record(
                _household, _productId, null, 2.50m, 1m, _unitId, 2.50m,
                PriceSource.Deal, "Flyer", _sourceRef, DateTimeOffset.UtcNow, _userId,
                validFrom: from, validTo: to, storeId: storeId);
            await ctx.PriceObservations.AddAsync(obs);
            await ctx.SaveChangesAsync();
        }

        await using var ctx2 = NewPricingDb();
        var loaded = await ctx2.PriceObservations.SingleAsync(p => p.ProductId == _productId);

        Assert.Equal(PriceSource.Deal, loaded.Source);
        Assert.Equal(from, loaded.ValidFrom);
        Assert.Equal(to, loaded.ValidTo);
        Assert.Equal(storeId, loaded.StoreId);
    }

    [Fact(DisplayName = "CheapestActiveDeal returns MIN(unit_price) among in-window deals against the supplied clock")]
    public async Task CheapestActiveDeal_Returns_Min_UnitPrice_In_Window()
    {
        var today = new DateOnly(2026, 7, 4);

        await using (var ctx = NewPricingDb())
        {
            // Active, cheapest.
            await ctx.PriceObservations.AddAsync(PriceObservation.Record(
                _household, _productId, null, 2m, 1m, _unitId, 2m,
                PriceSource.Deal, "Flyer", _sourceRef, DateTimeOffset.UtcNow, _userId,
                validFrom: new(2026, 7, 1), validTo: new(2026, 7, 7)));
            // Active, dearer.
            await ctx.PriceObservations.AddAsync(PriceObservation.Record(
                _household, _productId, null, 3m, 1m, _unitId, 3m,
                PriceSource.Deal, "Flyer", _sourceRef, DateTimeOffset.UtcNow, _userId,
                validFrom: new(2026, 7, 2), validTo: new(2026, 7, 6)));
            // Cheaper but expired — must be excluded.
            await ctx.PriceObservations.AddAsync(PriceObservation.Record(
                _household, _productId, null, 1m, 1m, _unitId, 1m,
                PriceSource.Deal, "Flyer", _sourceRef, DateTimeOffset.UtcNow, _userId,
                validFrom: new(2026, 6, 1), validTo: new(2026, 6, 7)));
            await ctx.SaveChangesAsync();
        }

        await using var ctx2 = NewPricingDb();
        var repo = new PriceObservationRepository(ctx2);
        var cheapest = await repo.CheapestActiveDealForProductAsync(_productId, today);

        Assert.NotNull(cheapest);
        Assert.Equal(2m, cheapest.UnitPrice);
    }

    [Fact(DisplayName = "CheapestActiveDeal returns null when no deal is active for the supplied clock")]
    public async Task CheapestActiveDeal_Returns_Null_When_None_Active()
    {
        var today = new DateOnly(2026, 7, 4);

        await using (var ctx = NewPricingDb())
        {
            await ctx.PriceObservations.AddAsync(PriceObservation.Record(
                _household, _productId, null, 1m, 1m, _unitId, 1m,
                PriceSource.Deal, "Flyer", _sourceRef, DateTimeOffset.UtcNow, _userId,
                validFrom: new(2026, 6, 1), validTo: new(2026, 6, 7)));
            await ctx.SaveChangesAsync();
        }

        await using var ctx2 = NewPricingDb();
        var repo = new PriceObservationRepository(ctx2);
        Assert.Null(await repo.CheapestActiveDealForProductAsync(_productId, today));
    }

    [Fact(DisplayName = "LatestForProduct is source-filtered — a deal row never contaminates a purchase-cost query")]
    public async Task LatestForProduct_Excludes_Deal_Rows()
    {
        await using (var ctx = NewPricingDb())
        {
            // Older purchase.
            await ctx.PriceObservations.AddAsync(PriceObservation.Record(
                _household, _productId, null, 4m, 1m, _unitId, 4m,
                PriceSource.Purchase, null, _sourceRef, DateTimeOffset.UtcNow.AddDays(-2), _userId));
            // Newer DEAL row — would win a naive "latest" query, must be excluded.
            await ctx.PriceObservations.AddAsync(PriceObservation.Record(
                _household, _productId, null, 2m, 1m, _unitId, 2m,
                PriceSource.Deal, "Flyer", _sourceRef, DateTimeOffset.UtcNow, _userId,
                validFrom: new(2026, 7, 1), validTo: new(2026, 7, 7)));
            await ctx.SaveChangesAsync();
        }

        await using var ctx2 = NewPricingDb();
        var repo = new PriceObservationRepository(ctx2);
        var latest = await repo.LatestForProductAsync(_productId);

        Assert.NotNull(latest);
        Assert.Equal(PriceSource.Purchase, latest.Source);
        Assert.Equal(4m, latest.Price);
    }

    [Fact(DisplayName = "LatestForProduct includes a Manual observation, and the newest of Purchase/Manual wins")]
    public async Task LatestForProduct_Includes_Manual_Rows()
    {
        await using (var ctx = NewPricingDb())
        {
            // Older purchase.
            await ctx.PriceObservations.AddAsync(PriceObservation.Record(
                _household, _productId, null, 4m, 1m, _unitId, 4m,
                PriceSource.Purchase, "Superstore", _sourceRef, DateTimeOffset.UtcNow.AddDays(-2), _userId));
            // Newer MANUAL row — a household estimate, no source_ref — must win (plantry-3fqm).
            await ctx.PriceObservations.AddAsync(PriceObservation.Record(
                _household, _productId, null, 3m, 1m, _unitId, 3m,
                PriceSource.Manual, null, null, DateTimeOffset.UtcNow.AddDays(-1), _userId));
            await ctx.SaveChangesAsync();
        }

        await using var ctx2 = NewPricingDb();
        var repo = new PriceObservationRepository(ctx2);
        var latest = await repo.LatestForProductAsync(_productId);

        Assert.NotNull(latest);
        Assert.Equal(PriceSource.Manual, latest.Source);
        Assert.Equal(3m, latest.Price);
        Assert.Null(latest.SourceRef);
    }

    [Fact(DisplayName = "LatestForSku includes a Manual observation, and the newest of Purchase/Manual wins")]
    public async Task LatestForSku_Includes_Manual_Rows()
    {
        var skuId = Guid.CreateVersion7();

        await using (var ctx = NewPricingDb())
        {
            await ctx.PriceObservations.AddAsync(PriceObservation.Record(
                _household, _productId, skuId, 4m, 1m, _unitId, 4m,
                PriceSource.Purchase, "Superstore", _sourceRef, DateTimeOffset.UtcNow.AddDays(-2), _userId));
            await ctx.PriceObservations.AddAsync(PriceObservation.Record(
                _household, _productId, skuId, 3m, 1m, _unitId, 3m,
                PriceSource.Manual, null, null, DateTimeOffset.UtcNow.AddDays(-1), _userId));
            await ctx.SaveChangesAsync();
        }

        await using var ctx2 = NewPricingDb();
        var repo = new PriceObservationRepository(ctx2);
        var latest = await repo.LatestForSkuAsync(skuId);

        Assert.NotNull(latest);
        Assert.Equal(PriceSource.Manual, latest.Source);
        Assert.Equal(3m, latest.Price);
    }

    [Fact(DisplayName = "ListPurchasesAwaitingStore stays Purchase-only — a Manual row is never eligible for the DM-16 sweep")]
    public async Task ListPurchasesAwaitingStore_Excludes_Manual_Rows()
    {
        await using (var ctx = NewPricingDb())
        {
            // A purchase with a merchant and no store — eligible for backfill.
            await ctx.PriceObservations.AddAsync(PriceObservation.Record(
                _household, _productId, null, 4m, 1m, _unitId, 4m,
                PriceSource.Purchase, "Superstore", _sourceRef, DateTimeOffset.UtcNow, _userId));
            // A Manual row has no merchant and no store — must never surface in the sweep even though
            // store_id is also null here.
            await ctx.PriceObservations.AddAsync(PriceObservation.Record(
                _household, _productId, null, 3m, 1m, _unitId, 3m,
                PriceSource.Manual, null, null, DateTimeOffset.UtcNow, _userId));
            await ctx.SaveChangesAsync();
        }

        await using var ctx2 = NewPricingDb();
        var repo = new PriceObservationRepository(ctx2);
        var awaiting = await repo.ListPurchasesAwaitingStoreAsync();

        var row = Assert.Single(awaiting);
        Assert.Equal(PriceSource.Purchase, row.Source);
        Assert.Equal(4m, row.Price);
    }

    [Fact(DisplayName = "A Manual observation round-trips a null source_ref through EF")]
    public async Task Manual_Observation_RoundTrips_Null_SourceRef()
    {
        await using (var ctx = NewPricingDb())
        {
            var obs = PriceObservation.Record(
                _household, _productId, null, 2.99m, 1m, _unitId, 2.99m,
                PriceSource.Manual, merchantText: null, sourceRef: null, DateTimeOffset.UtcNow, _userId);
            await ctx.PriceObservations.AddAsync(obs);
            await ctx.SaveChangesAsync();
        }

        await using var ctx2 = NewPricingDb();
        var loaded = await ctx2.PriceObservations.SingleAsync(p => p.ProductId == _productId);

        Assert.Equal(PriceSource.Manual, loaded.Source);
        Assert.Null(loaded.SourceRef);
        Assert.Null(loaded.MerchantText);
        Assert.Null(loaded.StoreId);
    }

    [Fact(DisplayName = "LatestForSku is source-filtered — a deal row never contaminates a purchase-cost query")]
    public async Task LatestForSku_Excludes_Deal_Rows()
    {
        var skuId = Guid.CreateVersion7();

        await using (var ctx = NewPricingDb())
        {
            await ctx.PriceObservations.AddAsync(PriceObservation.Record(
                _household, _productId, skuId, 4m, 1m, _unitId, 4m,
                PriceSource.Purchase, null, _sourceRef, DateTimeOffset.UtcNow.AddDays(-2), _userId));
            await ctx.PriceObservations.AddAsync(PriceObservation.Record(
                _household, _productId, skuId, 2m, 1m, _unitId, 2m,
                PriceSource.Deal, "Flyer", _sourceRef, DateTimeOffset.UtcNow, _userId,
                validFrom: new(2026, 7, 1), validTo: new(2026, 7, 7)));
            await ctx.SaveChangesAsync();
        }

        await using var ctx2 = NewPricingDb();
        var repo = new PriceObservationRepository(ctx2);
        var latest = await repo.LatestForSkuAsync(skuId);

        Assert.NotNull(latest);
        Assert.Equal(PriceSource.Purchase, latest.Source);
        Assert.Equal(4m, latest.Price);
    }

    [Fact(DisplayName = "Check constraint rejects an inverted deal validity window (valid_from > valid_to)")]
    public async Task Inverted_Validity_Window_Is_Rejected_By_Check_Constraint()
    {
        await using var ctx = NewPricingDb();
        await ctx.PriceObservations.AddAsync(PriceObservation.Record(
            _household, _productId, null, 2m, 1m, _unitId, 2m,
            PriceSource.Deal, "Flyer", _sourceRef, DateTimeOffset.UtcNow, _userId,
            validFrom: new(2026, 7, 7), validTo: new(2026, 7, 1)));

        await Assert.ThrowsAsync<DbUpdateException>(() => ctx.SaveChangesAsync());
    }

    // ── ADR-023 A7: every pricing read path filters SupersededById IS NULL ─────────────────────────

    [Fact(DisplayName = "PriceObservation round-trips AmendsId/SupersededById through EF (ADR-023 A7)")]
    public async Task PriceObservation_RoundTrips_Amendment_SelfFks()
    {
        var original = PriceObservation.Record(
            _household, _productId, null, 3.98m, 1m, _unitId, 3.98m,
            PriceSource.Purchase, "Superstore", _sourceRef, DateTimeOffset.UtcNow, _userId);
        var (originalId, amendmentId) = await SeedAmendmentPairAsync(
            original, correctedQuantity: 3m, unitPrice: 1.33m);

        await using var ctx2 = NewPricingDb();
        var loadedOriginal = await ctx2.PriceObservations.SingleAsync(p => p.Id == originalId);
        var loadedAmendment = await ctx2.PriceObservations.SingleAsync(p => p.Id == amendmentId);

        Assert.Equal(amendmentId, loadedOriginal.SupersededById);
        Assert.Null(loadedOriginal.AmendsId);
        Assert.Equal(originalId, loadedAmendment.AmendsId);
        Assert.Null(loadedAmendment.SupersededById);
    }

    [Fact(DisplayName = "FindAsync returns a superseded row (unfiltered) so Supersede's own guard can fire")]
    public async Task FindAsync_Returns_Superseded_Row()
    {
        var original = PriceObservation.Record(
            _household, _productId, null, 3.98m, 1m, _unitId, 3.98m,
            PriceSource.Purchase, "Superstore", _sourceRef, DateTimeOffset.UtcNow, _userId);
        var (originalId, _) = await SeedAmendmentPairAsync(original, 3m, 1.33m);

        await using var ctx2 = NewPricingDb();
        var repo = new PriceObservationRepository(ctx2);
        var found = await repo.FindAsync(originalId);

        Assert.NotNull(found);
        Assert.NotNull(found.SupersededById);
    }

    [Fact(DisplayName = "LatestForProduct never sees a superseded observation (ADR-023 A7) — the live amendment wins")]
    public async Task LatestForProduct_Excludes_Superseded_Rows()
    {
        var original = PriceObservation.Record(
            _household, _productId, null, 3.98m, 1m, _unitId, 3.98m,
            PriceSource.Purchase, "Superstore", _sourceRef, DateTimeOffset.UtcNow.AddDays(-1), _userId);
        await SeedAmendmentPairAsync(original, correctedQuantity: 3m, unitPrice: 1.33m);

        await using var ctx2 = NewPricingDb();
        var repo = new PriceObservationRepository(ctx2);
        var latest = await repo.LatestForProductAsync(_productId);

        Assert.NotNull(latest);
        Assert.Equal(3m, latest.Quantity); // the amending row, never the superseded original
        Assert.Null(latest.SupersededById);
    }

    [Fact(DisplayName = "LatestForSku never sees a superseded observation (ADR-023 A7)")]
    public async Task LatestForSku_Excludes_Superseded_Rows()
    {
        var skuId = Guid.CreateVersion7();
        var original = PriceObservation.Record(
            _household, _productId, skuId, 3.98m, 1m, _unitId, 3.98m,
            PriceSource.Purchase, "Superstore", _sourceRef, DateTimeOffset.UtcNow.AddDays(-1), _userId);
        await SeedAmendmentPairAsync(original, correctedQuantity: 3m, unitPrice: 1.33m);

        await using var ctx2 = NewPricingDb();
        var repo = new PriceObservationRepository(ctx2);
        var latest = await repo.LatestForSkuAsync(skuId);

        Assert.NotNull(latest);
        Assert.Equal(3m, latest.Quantity);
        Assert.Null(latest.SupersededById);
    }

    [Fact(DisplayName = "CheapestActiveDeal never sees a superseded observation (ADR-023 A7) — even if it was the cheapest")]
    public async Task CheapestActiveDeal_Excludes_Superseded_Rows()
    {
        var today = new DateOnly(2026, 7, 4);

        // Cheapest, but superseded — must be excluded even though it would otherwise win.
        var original = PriceObservation.Record(
            _household, _productId, null, 1m, 1m, _unitId, 1m,
            PriceSource.Deal, "Flyer", _sourceRef, DateTimeOffset.UtcNow, _userId,
            validFrom: new(2026, 7, 1), validTo: new(2026, 7, 7));
        await SeedAmendmentPairAsync(original, correctedQuantity: 1m, unitPrice: 5m);

        // Dearer, live — must win once the cheaper row is excluded.
        await using (var ctx = NewPricingDb())
        {
            await ctx.PriceObservations.AddAsync(PriceObservation.Record(
                _household, _productId, null, 3m, 1m, _unitId, 3m,
                PriceSource.Deal, "Flyer", _sourceRef, DateTimeOffset.UtcNow, _userId,
                validFrom: new(2026, 7, 2), validTo: new(2026, 7, 6)));
            await ctx.SaveChangesAsync();
        }

        await using var ctx2 = NewPricingDb();
        var repo = new PriceObservationRepository(ctx2);
        var cheapest = await repo.CheapestActiveDealForProductAsync(_productId, today);

        Assert.NotNull(cheapest);
        Assert.Equal(3m, cheapest.UnitPrice);
        Assert.Null(cheapest.SupersededById);
    }

    // ── ActiveDealForPurchase (plantry-j9q4: intake-time deal-hit detection) ────────────────────

    [Fact(DisplayName = "ActiveDealForPurchase returns the cheapest in-window deal at the purchase's store")]
    public async Task ActiveDealForPurchase_Returns_Cheapest_In_Window_At_That_Store()
    {
        var today = new DateOnly(2026, 7, 4);
        var targetStore = Guid.CreateVersion7();
        var otherStore = Guid.CreateVersion7();

        await using (var ctx = NewPricingDb())
        {
            // Target store: two in-window deals, cheaper must win.
            await ctx.PriceObservations.AddAsync(PriceObservation.Record(
                _household, _productId, null, 2m, 1m, _unitId, 2m,
                PriceSource.Deal, "Flyer", _sourceRef, DateTimeOffset.UtcNow, _userId,
                validFrom: new(2026, 7, 1), validTo: new(2026, 7, 7), storeId: targetStore));
            await ctx.PriceObservations.AddAsync(PriceObservation.Record(
                _household, _productId, null, 3m, 1m, _unitId, 3m,
                PriceSource.Deal, "Flyer", _sourceRef, DateTimeOffset.UtcNow, _userId,
                validFrom: new(2026, 7, 1), validTo: new(2026, 7, 7), storeId: targetStore));
            // A different store's deal is cheaper still, but must never be returned — the purchase
            // could only have hit a deal actually offered at the store it was bought from.
            await ctx.PriceObservations.AddAsync(PriceObservation.Record(
                _household, _productId, null, 1m, 1m, _unitId, 1m,
                PriceSource.Deal, "Flyer", _sourceRef, DateTimeOffset.UtcNow, _userId,
                validFrom: new(2026, 7, 1), validTo: new(2026, 7, 7), storeId: otherStore));
            // Expired deal at the target store — must be excluded even though it would be cheapest.
            await ctx.PriceObservations.AddAsync(PriceObservation.Record(
                _household, _productId, null, 0.50m, 1m, _unitId, 0.50m,
                PriceSource.Deal, "Flyer", _sourceRef, DateTimeOffset.UtcNow, _userId,
                validFrom: new(2026, 6, 1), validTo: new(2026, 6, 7), storeId: targetStore));
            await ctx.SaveChangesAsync();
        }

        await using var ctx2 = NewPricingDb();
        var repo = new PriceObservationRepository(ctx2);
        // purchaseUnitPrice low enough that both target-store deals qualify — proves
        // cheapest-wins-among-qualifying, not merely cheapest-overall.
        var match = await repo.ActiveDealForPurchaseAsync(_productId, targetStore, today, purchaseUnitPrice: 1m, tolerance: 0.01m);

        Assert.NotNull(match);
        Assert.Equal(2m, match.UnitPrice);
    }

    [Fact(DisplayName = "ActiveDealForPurchase returns the cheapest QUALIFYING deal — a purchase at the dearer of two active deals still matches")]
    public async Task ActiveDealForPurchase_Returns_Cheapest_Qualifying_Deal_Not_Cheapest_Overall()
    {
        var today = new DateOnly(2026, 7, 4);
        var storeId = Guid.CreateVersion7();

        await using (var ctx = NewPricingDb())
        {
            // Two pack sizes of the same product on sale at the same store/window (routine). The
            // purchase below is made at the dearer deal's price — the cheaper deal must not disqualify it.
            await ctx.PriceObservations.AddAsync(PriceObservation.Record(
                _household, _productId, null, 1m, 1m, _unitId, 1m,
                PriceSource.Deal, "Flyer", _sourceRef, DateTimeOffset.UtcNow, _userId,
                validFrom: new(2026, 7, 1), validTo: new(2026, 7, 7), storeId: storeId));
            await ctx.PriceObservations.AddAsync(PriceObservation.Record(
                _household, _productId, null, 2m, 1m, _unitId, 2m,
                PriceSource.Deal, "Flyer", _sourceRef, DateTimeOffset.UtcNow, _userId,
                validFrom: new(2026, 7, 1), validTo: new(2026, 7, 7), storeId: storeId));
            await ctx.SaveChangesAsync();
        }

        await using var ctx2 = NewPricingDb();
        var repo = new PriceObservationRepository(ctx2);
        var match = await repo.ActiveDealForPurchaseAsync(_productId, storeId, today, purchaseUnitPrice: 2m, tolerance: 0.01m);

        Assert.NotNull(match);
        Assert.Equal(2m, match.UnitPrice);
    }

    [Fact(DisplayName = "ActiveDealForPurchase excludes NULL unit_price deals — an unpriceable row can never qualify a purchase")]
    public async Task ActiveDealForPurchase_Ignores_Deals_With_Null_UnitPrice()
    {
        var today = new DateOnly(2026, 7, 4);
        var storeId = Guid.CreateVersion7();

        await using (var ctx = NewPricingDb())
        {
            // Pack-size-less deal (DM-17 soft-fail): unitId = Guid.Empty, UnitPrice = null.
            await ctx.PriceObservations.AddAsync(PriceObservation.Record(
                _household, _productId, null, 1m, 1m, Guid.Empty, unitPrice: null,
                PriceSource.Deal, "Flyer", _sourceRef, DateTimeOffset.UtcNow, _userId,
                validFrom: new(2026, 7, 1), validTo: new(2026, 7, 7), storeId: storeId));
            // Real, costable deal active the same window/store.
            await ctx.PriceObservations.AddAsync(PriceObservation.Record(
                _household, _productId, null, 2m, 1m, _unitId, 2m,
                PriceSource.Deal, "Flyer", _sourceRef, DateTimeOffset.UtcNow, _userId,
                validFrom: new(2026, 7, 1), validTo: new(2026, 7, 7), storeId: storeId));
            await ctx.SaveChangesAsync();
        }

        await using var ctx2 = NewPricingDb();
        var repo = new PriceObservationRepository(ctx2);
        var match = await repo.ActiveDealForPurchaseAsync(_productId, storeId, today, purchaseUnitPrice: 2m, tolerance: 0.01m);

        Assert.NotNull(match);
        Assert.Equal(2m, match.UnitPrice);
    }

    [Fact(DisplayName = "ActiveDealForPurchase excludes a superseded deal observation (ADR-023 A7) — the live one wins")]
    public async Task ActiveDealForPurchase_Excludes_Superseded_Rows()
    {
        var today = new DateOnly(2026, 7, 4);
        var storeId = Guid.CreateVersion7();

        // Cheapest, but superseded — must be excluded even though it would otherwise win.
        var cheapButSuperseded = PriceObservation.Record(
            _household, _productId, null, 1m, 1m, _unitId, 1m,
            PriceSource.Deal, "Flyer", _sourceRef, DateTimeOffset.UtcNow, _userId,
            validFrom: new(2026, 7, 1), validTo: new(2026, 7, 7), storeId: storeId);
        await SeedAmendmentPairAsync(cheapButSuperseded, correctedQuantity: 1m, unitPrice: 5m);

        // Dearer, live, same store — must win once the cheaper row is excluded.
        await using (var ctx = NewPricingDb())
        {
            await ctx.PriceObservations.AddAsync(PriceObservation.Record(
                _household, _productId, null, 3m, 1m, _unitId, 3m,
                PriceSource.Deal, "Flyer", _sourceRef, DateTimeOffset.UtcNow, _userId,
                validFrom: new(2026, 7, 2), validTo: new(2026, 7, 6), storeId: storeId));
            await ctx.SaveChangesAsync();
        }

        await using var ctx2 = NewPricingDb();
        var repo = new PriceObservationRepository(ctx2);
        // purchaseUnitPrice low enough that both deals would qualify price-wise — proves the
        // superseded row is excluded by ADR-023 A7 filtering, not by the qualification predicate.
        var match = await repo.ActiveDealForPurchaseAsync(_productId, storeId, today, purchaseUnitPrice: 1m, tolerance: 0.01m);

        Assert.NotNull(match);
        Assert.Equal(3m, match.UnitPrice);
        Assert.Null(match.SupersededById);
    }

    [Fact(DisplayName = "A purchase round-trips matched_deal_id through EF")]
    public async Task Purchase_RoundTrips_MatchedDealId()
    {
        var dealId = Guid.CreateVersion7();
        var storeId = Guid.CreateVersion7();

        await using (var ctx = NewPricingDb())
        {
            var obs = PriceObservation.Record(
                _household, _productId, null, 2m, 1m, _unitId, 2m,
                PriceSource.Purchase, "Superstore", _sourceRef, DateTimeOffset.UtcNow, _userId,
                storeId: storeId, matchedDealId: dealId);
            await ctx.PriceObservations.AddAsync(obs);
            await ctx.SaveChangesAsync();
        }

        await using var ctx2 = NewPricingDb();
        var loaded = await ctx2.PriceObservations.SingleAsync(p => p.ProductId == _productId);

        Assert.Equal(dealId, loaded.MatchedDealId);
    }

    [Fact(DisplayName = "ListPurchasesAwaitingStore never sees a superseded observation (ADR-023 A7)")]
    public async Task ListPurchasesAwaitingStore_Excludes_Superseded_Rows()
    {
        var original = PriceObservation.Record(
            _household, _productId, null, 3.98m, 1m, _unitId, 3.98m,
            PriceSource.Purchase, "Superstore", _sourceRef, DateTimeOffset.UtcNow, _userId);
        await SeedAmendmentPairAsync(original, correctedQuantity: 3m, unitPrice: 1.33m);

        await using var ctx2 = NewPricingDb();
        var repo = new PriceObservationRepository(ctx2);
        var awaiting = await repo.ListPurchasesAwaitingStoreAsync();

        // Only the live amendment (store_id still null, merchant carried over) is eligible; the
        // superseded original must never surface, even though it also matches store_id IS NULL.
        var row = Assert.Single(awaiting);
        Assert.Equal(3m, row.Quantity);
        Assert.Null(row.SupersededById);
    }

    /// <summary>
    /// Seeds a live purchase/deal row and its amendment in two saves, mirroring how
    /// <c>RecordAmendedObservationCommand</c> actually persists the pair: the original round-trips first
    /// (an INSERT), then the amendment is added and the original superseded in a second save (an INSERT +
    /// an UPDATE). Doing both as fresh INSERTs in one <c>SaveChangesAsync</c> call — as a naive test seed
    /// would — creates a circular FK dependency (each row's forward-pointing self-FK references the other,
    /// neither yet persisted) that EF's insert-ordering cannot resolve.
    /// </summary>
    private async Task<(PriceObservationId OriginalId, PriceObservationId AmendmentId)> SeedAmendmentPairAsync(
        PriceObservation original, decimal correctedQuantity, decimal? unitPrice)
    {
        await using (var ctx = NewPricingDb())
        {
            await ctx.PriceObservations.AddAsync(original);
            await ctx.SaveChangesAsync();
        }

        PriceObservationId amendmentId;
        await using (var ctx = NewPricingDb())
        {
            var tracked = await ctx.PriceObservations.SingleAsync(p => p.Id == original.Id);
            var amendment = PriceObservation.RecordAmendment(tracked, correctedQuantity, unitPrice, _userId);
            tracked.Supersede(amendment.Id);
            await ctx.PriceObservations.AddAsync(amendment);
            await ctx.SaveChangesAsync();
            amendmentId = amendment.Id;
        }

        return (original.Id, amendmentId);
    }

    [Fact(DisplayName = "RLS: household B cannot read household A's price observations")]
    public async Task RLS_Household_B_Cannot_Read_Household_A_Observations()
    {
        var householdA = HouseholdId.New();
        var householdB = HouseholdId.New();

        await using (var ctxA = NewPricingDbFor(householdA))
        {
            await ctxA.PriceObservations.AddAsync(PriceObservation.Record(
                householdA, _productId, null, 2m, 1m, _unitId, null,
                PriceSource.Purchase, null, _sourceRef, DateTimeOffset.UtcNow, _userId));
            await ctxA.SaveChangesAsync();
        }

        await using var ctxB = NewPricingDbFor(householdB);
        var count = await ctxB.PriceObservations.CountAsync();
        Assert.Equal(0, count);
    }

    // ── plantry-hbol: LatestForProductsAsync / CheapestActiveDealsForProductsAsync batch parity ──────

    [Fact(DisplayName = "LatestForProductsAsync returns the same row per product as LatestForProductAsync, for many products in one call")]
    public async Task LatestForProductsAsync_Matches_Single_Product_Method_For_Each_Product()
    {
        var productA = _productId;
        var productB = Guid.CreateVersion7();

        await using (var ctx = NewPricingDb())
        {
            // productA: older + newer purchase — newer must win.
            await ctx.PriceObservations.AddAsync(PriceObservation.Record(
                _household, productA, null, 4m, 1m, _unitId, 4m,
                PriceSource.Purchase, null, _sourceRef, DateTimeOffset.UtcNow.AddDays(-2), _userId));
            await ctx.PriceObservations.AddAsync(PriceObservation.Record(
                _household, productA, null, 5m, 1m, _unitId, 5m,
                PriceSource.Purchase, null, _sourceRef, DateTimeOffset.UtcNow.AddDays(-1), _userId));
            // productB: single purchase, plus a newer deal row that must never win a "latest" read.
            await ctx.PriceObservations.AddAsync(PriceObservation.Record(
                _household, productB, null, 2m, 1m, _unitId, 2m,
                PriceSource.Purchase, null, _sourceRef, DateTimeOffset.UtcNow.AddDays(-3), _userId));
            await ctx.PriceObservations.AddAsync(PriceObservation.Record(
                _household, productB, null, 1m, 1m, _unitId, 1m,
                PriceSource.Deal, "Flyer", _sourceRef, DateTimeOffset.UtcNow, _userId,
                validFrom: new(2026, 7, 1), validTo: new(2026, 7, 7)));
            await ctx.SaveChangesAsync();
        }

        await using var ctx2 = NewPricingDb();
        var repo = new PriceObservationRepository(ctx2);

        var batch = await repo.LatestForProductsAsync([productA, productB]);
        var singleA = await repo.LatestForProductAsync(productA);
        var singleB = await repo.LatestForProductAsync(productB);

        Assert.Equal(2, batch.Count);
        Assert.Equal(singleA!.Id, batch[productA].Id);
        Assert.Equal(5m, batch[productA].Price);
        Assert.Equal(singleB!.Id, batch[productB].Id);
        Assert.Equal(PriceSource.Purchase, batch[productB].Source);
    }

    [Fact(DisplayName = "LatestForProductsAsync excludes superseded rows, matching LatestForProductAsync (ADR-023 A7)")]
    public async Task LatestForProductsAsync_Excludes_Superseded_Rows()
    {
        var original = PriceObservation.Record(
            _household, _productId, null, 3.98m, 1m, _unitId, 3.98m,
            PriceSource.Purchase, "Superstore", _sourceRef, DateTimeOffset.UtcNow.AddDays(-1), _userId);
        await SeedAmendmentPairAsync(original, correctedQuantity: 3m, unitPrice: 1.33m);

        await using var ctx2 = NewPricingDb();
        var repo = new PriceObservationRepository(ctx2);
        var batch = await repo.LatestForProductsAsync([_productId]);

        Assert.Equal(3m, batch[_productId].Quantity);
        Assert.Null(batch[_productId].SupersededById);
    }

    [Fact(DisplayName = "LatestForProductsAsync: empty input short-circuits to an empty result with no query")]
    public async Task LatestForProductsAsync_Empty_Input_Returns_Empty()
    {
        await using var ctx2 = NewPricingDb();
        var repo = new PriceObservationRepository(ctx2);
        var batch = await repo.LatestForProductsAsync([]);
        Assert.Empty(batch);
    }

    [Fact(DisplayName = "LatestForProductsAsync omits products with no purchase/manual observation, and dedups repeated ids")]
    public async Task LatestForProductsAsync_Omits_Unknown_Products_And_Dedups_Ids()
    {
        var known = _productId;
        var unknown = Guid.CreateVersion7();

        await using (var ctx = NewPricingDb())
        {
            await ctx.PriceObservations.AddAsync(PriceObservation.Record(
                _household, known, null, 4m, 1m, _unitId, 4m,
                PriceSource.Purchase, null, _sourceRef, DateTimeOffset.UtcNow, _userId));
            await ctx.SaveChangesAsync();
        }

        await using var ctx2 = NewPricingDb();
        var repo = new PriceObservationRepository(ctx2);
        var batch = await repo.LatestForProductsAsync([known, known, unknown]);

        var row = Assert.Single(batch);
        Assert.Equal(known, row.Key);
    }

    [Fact(DisplayName = "CheapestActiveDealsForProductsAsync returns the same row per product as CheapestActiveDealForProductAsync, for many products in one call")]
    public async Task CheapestActiveDealsForProductsAsync_Matches_Single_Product_Method_For_Each_Product()
    {
        var productA = _productId;
        var productB = Guid.CreateVersion7();
        var today = new DateOnly(2026, 7, 4);

        await using (var ctx = NewPricingDb())
        {
            // productA: two active deals, cheaper must win.
            await ctx.PriceObservations.AddAsync(PriceObservation.Record(
                _household, productA, null, 2m, 1m, _unitId, 2m,
                PriceSource.Deal, "Flyer", _sourceRef, DateTimeOffset.UtcNow, _userId,
                validFrom: new(2026, 7, 1), validTo: new(2026, 7, 7)));
            await ctx.PriceObservations.AddAsync(PriceObservation.Record(
                _household, productA, null, 3m, 1m, _unitId, 3m,
                PriceSource.Deal, "Flyer", _sourceRef, DateTimeOffset.UtcNow, _userId,
                validFrom: new(2026, 7, 2), validTo: new(2026, 7, 6)));
            // productB: one active deal, one expired (cheaper) deal that must be excluded.
            await ctx.PriceObservations.AddAsync(PriceObservation.Record(
                _household, productB, null, 5m, 1m, _unitId, 5m,
                PriceSource.Deal, "Flyer", _sourceRef, DateTimeOffset.UtcNow, _userId,
                validFrom: new(2026, 7, 1), validTo: new(2026, 7, 7)));
            await ctx.PriceObservations.AddAsync(PriceObservation.Record(
                _household, productB, null, 1m, 1m, _unitId, 1m,
                PriceSource.Deal, "Flyer", _sourceRef, DateTimeOffset.UtcNow, _userId,
                validFrom: new(2026, 6, 1), validTo: new(2026, 6, 7)));
            await ctx.SaveChangesAsync();
        }

        await using var ctx2 = NewPricingDb();
        var repo = new PriceObservationRepository(ctx2);

        var batch = await repo.CheapestActiveDealsForProductsAsync([productA, productB], today);
        var singleA = await repo.CheapestActiveDealForProductAsync(productA, today);
        var singleB = await repo.CheapestActiveDealForProductAsync(productB, today);

        Assert.Equal(2, batch.Count);
        Assert.Equal(singleA!.Id, batch[productA].Id);
        Assert.Equal(2m, batch[productA].UnitPrice);
        Assert.Equal(singleB!.Id, batch[productB].Id);
        Assert.Equal(5m, batch[productB].UnitPrice);
    }

    [Fact(DisplayName = "CheapestActiveDealsForProductsAsync excludes superseded rows, matching CheapestActiveDealForProductAsync (ADR-023 A7)")]
    public async Task CheapestActiveDealsForProductsAsync_Excludes_Superseded_Rows()
    {
        var today = new DateOnly(2026, 7, 4);

        var cheapButSuperseded = PriceObservation.Record(
            _household, _productId, null, 1m, 1m, _unitId, 1m,
            PriceSource.Deal, "Flyer", _sourceRef, DateTimeOffset.UtcNow, _userId,
            validFrom: new(2026, 7, 1), validTo: new(2026, 7, 7));
        await SeedAmendmentPairAsync(cheapButSuperseded, correctedQuantity: 1m, unitPrice: 5m);

        await using (var ctx = NewPricingDb())
        {
            await ctx.PriceObservations.AddAsync(PriceObservation.Record(
                _household, _productId, null, 3m, 1m, _unitId, 3m,
                PriceSource.Deal, "Flyer", _sourceRef, DateTimeOffset.UtcNow, _userId,
                validFrom: new(2026, 7, 2), validTo: new(2026, 7, 6)));
            await ctx.SaveChangesAsync();
        }

        await using var ctx2 = NewPricingDb();
        var repo = new PriceObservationRepository(ctx2);
        var batch = await repo.CheapestActiveDealsForProductsAsync([_productId], today);

        Assert.Equal(3m, batch[_productId].UnitPrice);
        Assert.Null(batch[_productId].SupersededById);
    }

    [Fact(DisplayName = "CheapestActiveDealsForProductsAsync: empty input short-circuits to an empty result with no query")]
    public async Task CheapestActiveDealsForProductsAsync_Empty_Input_Returns_Empty()
    {
        await using var ctx2 = NewPricingDb();
        var repo = new PriceObservationRepository(ctx2);
        var batch = await repo.CheapestActiveDealsForProductsAsync([], new DateOnly(2026, 7, 4));
        Assert.Empty(batch);
    }

    [Fact(DisplayName = "CheapestActiveDealsForProductsAsync: a pack-size-less deal never shadows a cheaper costable deal (nulls-last, matching Postgres ASC on the single-product path)")]
    public async Task CheapestActiveDealsForProductsAsync_Nulls_Last_Matches_Single_Product_Ordering()
    {
        var today = new DateOnly(2026, 7, 4);

        await using (var ctx = NewPricingDb())
        {
            // Pack-size-less deal (DM-17 soft-fail): unitId = Guid.Empty, UnitPrice = null.
            await ctx.PriceObservations.AddAsync(PriceObservation.Record(
                _household, _productId, null, 1m, 1m, Guid.Empty, unitPrice: null,
                PriceSource.Deal, "Flyer", _sourceRef, DateTimeOffset.UtcNow, _userId,
                validFrom: new(2026, 7, 1), validTo: new(2026, 7, 7)));
            // Real, costable deal active the same day.
            await ctx.PriceObservations.AddAsync(PriceObservation.Record(
                _household, _productId, null, 2m, 1m, _unitId, 2m,
                PriceSource.Deal, "Flyer", _sourceRef, DateTimeOffset.UtcNow, _userId,
                validFrom: new(2026, 7, 1), validTo: new(2026, 7, 7)));
            await ctx.SaveChangesAsync();
        }

        await using var ctx2 = NewPricingDb();
        var repo = new PriceObservationRepository(ctx2);

        var single = await repo.CheapestActiveDealForProductAsync(_productId, today);
        var batch = await repo.CheapestActiveDealsForProductsAsync([_productId], today);

        Assert.NotNull(single);
        Assert.Equal(2m, single.UnitPrice);
        Assert.Equal(single.Id, batch[_productId].Id);
        Assert.Equal(2m, batch[_productId].UnitPrice);
    }

    // ── plantry-hbol: EffectiveCostablePricesAsync (PricingQueries) batch parity ────────────────────

    [Fact(DisplayName = "EffectiveCostablePricesAsync: a unitless active deal falls through to the latest purchase, for many products in one call")]
    public async Task EffectiveCostablePricesAsync_Unitless_Deal_Falls_Through_To_Purchase()
    {
        var productA = _productId;
        var productB = Guid.CreateVersion7();
        var today = new DateOnly(2026, 7, 4);

        await using (var ctx = NewPricingDb())
        {
            // productA: unitless active deal + an older purchase — must resolve to the purchase.
            await ctx.PriceObservations.AddAsync(PriceObservation.Record(
                _household, productA, null, 2m, 1m, Guid.Empty, unitPrice: null,
                PriceSource.Deal, "Flyer", _sourceRef, DateTimeOffset.UtcNow, _userId,
                validFrom: new(2026, 7, 1), validTo: new(2026, 7, 7)));
            await ctx.PriceObservations.AddAsync(PriceObservation.Record(
                _household, productA, null, 3m, 1m, _unitId, 3m,
                PriceSource.Purchase, "Superstore", _sourceRef, DateTimeOffset.UtcNow.AddDays(-1), _userId));
            // productB: a fully-specified active deal — must win over its purchase.
            await ctx.PriceObservations.AddAsync(PriceObservation.Record(
                _household, productB, null, 5m, 1m, _unitId, 5m,
                PriceSource.Purchase, "Superstore", _sourceRef, DateTimeOffset.UtcNow.AddDays(-1), _userId));
            await ctx.PriceObservations.AddAsync(PriceObservation.Record(
                _household, productB, null, 1.5m, 1m, _unitId, 1.5m,
                PriceSource.Deal, "Flyer", _sourceRef, DateTimeOffset.UtcNow, _userId,
                validFrom: new(2026, 7, 1), validTo: new(2026, 7, 7)));
            await ctx.SaveChangesAsync();
        }

        await using var ctx2 = NewPricingDb();
        var repo = new PriceObservationRepository(ctx2);
        var queries = new PricingQueries(repo);

        var batch = await queries.EffectiveCostablePricesAsync([productA, productB], today);

        Assert.Equal(2, batch.Count);
        Assert.Equal(PriceSource.Purchase, batch[productA].Source);
        Assert.Equal(3m, batch[productA].UnitPrice);
        Assert.Equal(PriceSource.Deal, batch[productB].Source);
        Assert.Equal(1.5m, batch[productB].UnitPrice);
    }

    [Fact(DisplayName = "ProductIdsWithQualifyingDeal (batch, plantry-bb7p) matches the per-product ActiveDealForPurchase results for a multi-product/multi-deal seed")]
    public async Task ProductIdsWithQualifyingDeal_Matches_PerProduct_ActiveDealForPurchase()
    {
        var today = new DateOnly(2026, 7, 4);
        var storeId = Guid.CreateVersion7();
        var otherStore = Guid.CreateVersion7();
        var productA = Guid.CreateVersion7(); // qualifying deal at the store
        var productB = Guid.CreateVersion7(); // active deal, but dearer purchase → does not qualify
        var productC = Guid.CreateVersion7(); // deals exist, but only at another store / expired / unpriceable

        await using (var ctx = NewPricingDb())
        {
            // A: two in-window deals at the store; the 2.00 one qualifies A's 2.00 purchase.
            await ctx.PriceObservations.AddAsync(PriceObservation.Record(
                _household, productA, null, 2m, 1m, _unitId, 2m,
                PriceSource.Deal, "Flyer", _sourceRef, DateTimeOffset.UtcNow, _userId,
                validFrom: new(2026, 7, 1), validTo: new(2026, 7, 7), storeId: storeId));
            await ctx.PriceObservations.AddAsync(PriceObservation.Record(
                _household, productA, null, 1m, 1m, _unitId, 1m,
                PriceSource.Deal, "Flyer", _sourceRef, DateTimeOffset.UtcNow, _userId,
                validFrom: new(2026, 7, 1), validTo: new(2026, 7, 7), storeId: storeId));
            // B: active in-window deal at the store, but B's purchase price (3.00) exceeds
            // 2.00 * (1 + 0.01) → must not qualify.
            await ctx.PriceObservations.AddAsync(PriceObservation.Record(
                _household, productB, null, 2m, 1m, _unitId, 2m,
                PriceSource.Deal, "Flyer", _sourceRef, DateTimeOffset.UtcNow, _userId,
                validFrom: new(2026, 7, 1), validTo: new(2026, 7, 7), storeId: storeId));
            // C: a cheap deal at ANOTHER store (store-scoping), an expired one at the store
            // (window filter), and an unpriceable one at the store (NULL unit_price filter) —
            // none may qualify C.
            await ctx.PriceObservations.AddAsync(PriceObservation.Record(
                _household, productC, null, 0.5m, 1m, _unitId, 0.5m,
                PriceSource.Deal, "Flyer", _sourceRef, DateTimeOffset.UtcNow, _userId,
                validFrom: new(2026, 7, 1), validTo: new(2026, 7, 7), storeId: otherStore));
            await ctx.PriceObservations.AddAsync(PriceObservation.Record(
                _household, productC, null, 0.5m, 1m, _unitId, 0.5m,
                PriceSource.Deal, "Flyer", _sourceRef, DateTimeOffset.UtcNow, _userId,
                validFrom: new(2026, 6, 1), validTo: new(2026, 6, 7), storeId: storeId));
            await ctx.PriceObservations.AddAsync(PriceObservation.Record(
                _household, productC, null, 0.5m, 1m, Guid.Empty, unitPrice: null,
                PriceSource.Deal, "Flyer", _sourceRef, DateTimeOffset.UtcNow, _userId,
                validFrom: new(2026, 7, 1), validTo: new(2026, 7, 7), storeId: storeId));
            await ctx.SaveChangesAsync();
        }

        var unitPriceByProductId = new Dictionary<Guid, decimal>
        {
            [productA] = 2m,
            [productB] = 3m,
            [productC] = 1m,
        };

        await using var ctx2 = NewPricingDb();
        var repo = new PriceObservationRepository(ctx2);

        var batch = await repo.ProductIdsWithQualifyingDealAsync(
            unitPriceByProductId, storeId, today, tolerance: 0.01m);

        // The batch override must return exactly the product set the per-product read qualifies.
        var perProduct = new HashSet<Guid>();
        foreach (var (productId, unitPrice) in unitPriceByProductId)
        {
            if (await repo.ActiveDealForPurchaseAsync(productId, storeId, today, unitPrice, tolerance: 0.01m) is not null)
                perProduct.Add(productId);
        }

        Assert.True(perProduct.SetEquals(batch),
            $"batch {{{string.Join(", ", batch)}}} diverged from per-product {{{string.Join(", ", perProduct)}}}");
        Assert.Single(batch, productA);
    }

    // ── plantry-gtgl: HistoryForProductsAsync batch parity (Deals-review purchase context) ──────────

    [Fact(DisplayName = "HistoryForProductsAsync returns the same rows per product as HistoryForProductAsync, for many products in one call — deal rows never contaminate it")]
    public async Task HistoryForProductsAsync_Matches_Single_Product_Method_For_Each_Product()
    {
        var productA = _productId;
        var productB = Guid.CreateVersion7();

        await using (var ctx = NewPricingDb())
        {
            // productA: two purchases, oldest-first expected, plus a Deal row that must be absent.
            await ctx.PriceObservations.AddAsync(PriceObservation.Record(
                _household, productA, null, 4m, 1m, _unitId, 4m,
                PriceSource.Purchase, null, _sourceRef, DateTimeOffset.UtcNow.AddDays(-2), _userId));
            await ctx.PriceObservations.AddAsync(PriceObservation.Record(
                _household, productA, null, 5m, 1m, _unitId, 5m,
                PriceSource.Purchase, null, _sourceRef, DateTimeOffset.UtcNow.AddDays(-1), _userId));
            await ctx.PriceObservations.AddAsync(PriceObservation.Record(
                _household, productA, null, 1m, 1m, _unitId, 1m,
                PriceSource.Deal, "Flyer", _sourceRef, DateTimeOffset.UtcNow, _userId,
                validFrom: new(2026, 7, 1), validTo: new(2026, 7, 7)));
            // productB: two purchases of its own.
            await ctx.PriceObservations.AddAsync(PriceObservation.Record(
                _household, productB, null, 2m, 1m, _unitId, 2m,
                PriceSource.Purchase, null, _sourceRef, DateTimeOffset.UtcNow.AddDays(-3), _userId));
            await ctx.PriceObservations.AddAsync(PriceObservation.Record(
                _household, productB, null, 3m, 1m, _unitId, 3m,
                PriceSource.Purchase, null, _sourceRef, DateTimeOffset.UtcNow.AddDays(-1), _userId));
            await ctx.SaveChangesAsync();
        }

        await using var ctx2 = NewPricingDb();
        var repo = new PriceObservationRepository(ctx2);

        var batch = await repo.HistoryForProductsAsync([productA, productB]);
        var singleA = await repo.HistoryForProductAsync(productA);
        var singleB = await repo.HistoryForProductAsync(productB);

        Assert.Equal(2, batch.Count);
        // Id-sequence equality proves both membership AND the oldest-first per-product ordering match.
        Assert.Equal(singleA.Select(o => o.Id), batch[productA].Select(o => o.Id));
        Assert.Equal(singleB.Select(o => o.Id), batch[productB].Select(o => o.Id));
        Assert.Equal(2, batch[productA].Count); // the Deal row is absent
        Assert.All(batch[productA], o => Assert.NotEqual(PriceSource.Deal, o.Source));
    }

    [Fact(DisplayName = "HistoryForProductsAsync excludes superseded rows, matching HistoryForProductAsync (ADR-023 A7)")]
    public async Task HistoryForProductsAsync_Excludes_Superseded_Rows()
    {
        var original = PriceObservation.Record(
            _household, _productId, null, 3.98m, 1m, _unitId, 3.98m,
            PriceSource.Purchase, "Superstore", _sourceRef, DateTimeOffset.UtcNow.AddDays(-1), _userId);
        await SeedAmendmentPairAsync(original, correctedQuantity: 3m, unitPrice: 1.33m);

        await using var ctx2 = NewPricingDb();
        var repo = new PriceObservationRepository(ctx2);
        var batch = await repo.HistoryForProductsAsync([_productId]);

        var row = Assert.Single(batch[_productId]); // only the live amendment, never the superseded original
        Assert.Equal(3m, row.Quantity);
        Assert.Null(row.SupersededById);
    }

    [Fact(DisplayName = "HistoryForProductsAsync: empty input short-circuits to an empty result with no query")]
    public async Task HistoryForProductsAsync_Empty_Input_Returns_Empty()
    {
        await using var ctx2 = NewPricingDb();
        var repo = new PriceObservationRepository(ctx2);
        var batch = await repo.HistoryForProductsAsync([]);
        Assert.Empty(batch);
    }

    [Fact(DisplayName = "HistoryForProductsAsync omits products with no purchase/manual observation, and dedups repeated ids")]
    public async Task HistoryForProductsAsync_Omits_Unknown_Products_And_Dedups_Ids()
    {
        var known = _productId;
        var unknown = Guid.CreateVersion7();

        await using (var ctx = NewPricingDb())
        {
            await ctx.PriceObservations.AddAsync(PriceObservation.Record(
                _household, known, null, 4m, 1m, _unitId, 4m,
                PriceSource.Purchase, null, _sourceRef, DateTimeOffset.UtcNow, _userId));
            await ctx.SaveChangesAsync();
        }

        await using var ctx2 = NewPricingDb();
        var repo = new PriceObservationRepository(ctx2);
        var batch = await repo.HistoryForProductsAsync([known, known, unknown]);

        var entry = Assert.Single(batch);
        Assert.Equal(known, entry.Key);
        Assert.Single(entry.Value); // the repeated id did not double the rows
    }

    // ── plantry-oh27.6: ListLiveBySourceRefAsync — the fan-out backbone ConfirmDeal's resumable skip
    // and Correct-path supersede-all read against. ─────────────────────────────────────────────────

    [Fact(DisplayName = "ListLiveBySourceRefAsync returns every live Deal-source row sharing a SourceRef, across different products, excluding a different SourceRef and a different Source")]
    public async Task ListLiveBySourceRefAsync_Returns_Every_Live_Row_For_The_SourceRef()
    {
        var variantA = _productId;
        var variantB = Guid.CreateVersion7();
        var variantC = Guid.CreateVersion7();
        var otherDealId = Guid.CreateVersion7();

        await using (var ctx = NewPricingDb())
        {
            // Three fanned-out Deal rows sharing _sourceRef, across three different products.
            await ctx.PriceObservations.AddAsync(PriceObservation.Record(
                _household, variantA, null, 4m, 1m, _unitId, 4m,
                PriceSource.Deal, "Flyer", _sourceRef, DateTimeOffset.UtcNow, _userId,
                validFrom: new(2026, 7, 1), validTo: new(2026, 7, 7)));
            await ctx.PriceObservations.AddAsync(PriceObservation.Record(
                _household, variantB, null, 6m, 1m, _unitId, 6m,
                PriceSource.Deal, "Flyer", _sourceRef, DateTimeOffset.UtcNow, _userId,
                validFrom: new(2026, 7, 1), validTo: new(2026, 7, 7)));
            await ctx.PriceObservations.AddAsync(PriceObservation.Record(
                _household, variantC, null, 5m, 1m, _unitId, 5m,
                PriceSource.Deal, "Flyer", _sourceRef, DateTimeOffset.UtcNow, _userId,
                validFrom: new(2026, 7, 1), validTo: new(2026, 7, 7)));
            // Decoy: a different deal's Deal-source row — a different SourceRef, must not be returned.
            await ctx.PriceObservations.AddAsync(PriceObservation.Record(
                _household, variantA, null, 9m, 1m, _unitId, 9m,
                PriceSource.Deal, "Flyer", otherDealId, DateTimeOffset.UtcNow, _userId,
                validFrom: new(2026, 7, 1), validTo: new(2026, 7, 7)));
            // Decoy: a Purchase row carrying the SAME SourceRef value — a different Source, must not be
            // returned (SourceRef is reused across sources incidentally; the method filters Source too).
            await ctx.PriceObservations.AddAsync(PriceObservation.Record(
                _household, variantA, null, 3m, 1m, _unitId, 3m,
                PriceSource.Purchase, "Superstore", _sourceRef, DateTimeOffset.UtcNow, _userId));
            await ctx.SaveChangesAsync();
        }

        await using var ctx2 = NewPricingDb();
        var repo = new PriceObservationRepository(ctx2);
        var rows = await repo.ListLiveBySourceRefAsync(PriceSource.Deal, _sourceRef);

        Assert.Equal(3, rows.Count);
        Assert.Equal(
            new[] { variantA, variantB, variantC }.OrderBy(id => id),
            rows.Select(r => r.ProductId).OrderBy(id => id));
        Assert.All(rows, r => Assert.Equal(_sourceRef, r.SourceRef));
        Assert.All(rows, r => Assert.Equal(PriceSource.Deal, r.Source));
        Assert.All(rows, r => Assert.Null(r.SupersededById));
    }

    [Fact(DisplayName = "ListLiveBySourceRefAsync excludes a superseded row (ADR-023 A7) and a mutation on a returned entity persists on SaveChangesAsync (tracked entities)")]
    public async Task ListLiveBySourceRefAsync_Excludes_Superseded_Rows_And_Persists_Mutations()
    {
        var variantA = _productId;
        var variantB = Guid.CreateVersion7();
        var variantC = Guid.CreateVersion7();

        await using (var ctx = NewPricingDb())
        {
            await ctx.PriceObservations.AddAsync(PriceObservation.Record(
                _household, variantA, null, 4m, 1m, _unitId, 4m,
                PriceSource.Deal, "Flyer", _sourceRef, DateTimeOffset.UtcNow, _userId,
                validFrom: new(2026, 7, 1), validTo: new(2026, 7, 7)));
            await ctx.PriceObservations.AddAsync(PriceObservation.Record(
                _household, variantB, null, 6m, 1m, _unitId, 6m,
                PriceSource.Deal, "Flyer", _sourceRef, DateTimeOffset.UtcNow, _userId,
                validFrom: new(2026, 7, 1), validTo: new(2026, 7, 7)));
            await ctx.PriceObservations.AddAsync(PriceObservation.Record(
                _household, variantC, null, 5m, 1m, _unitId, 5m,
                PriceSource.Deal, "Flyer", _sourceRef, DateTimeOffset.UtcNow, _userId,
                validFrom: new(2026, 7, 1), validTo: new(2026, 7, 7)));
            await ctx.SaveChangesAsync();
        }

        PriceObservationId supersededId;
        PriceObservationId replacementId;
        await using (var ctx = NewPricingDb())
        {
            var repo = new PriceObservationRepository(ctx);
            var rows = await repo.ListLiveBySourceRefAsync(PriceSource.Deal, _sourceRef);
            Assert.Equal(3, rows.Count); // sanity: all three still live before the mutation

            // Mirrors ConfirmDeal.RecordDealObservationsAsync's Correct path: a fresh replacement row for
            // the SAME product/sourceRef is written first (the fk on superseded_by_id requires a real
            // target — a fabricated id is rejected by Postgres, correctly), THEN the row returned by this
            // exact read is superseded and saved through the SAME tracked entity — pins the "tracked
            // entities so a caller's Supersede mutation persists" contract in
            // IPriceObservationRepository's doc comment.
            var toSupersede = rows[0];
            supersededId = toSupersede.Id;
            var replacement = PriceObservation.Record(
                _household, toSupersede.ProductId, null, 4.50m, 1m, _unitId, 4.50m,
                PriceSource.Deal, "Flyer", _sourceRef, DateTimeOffset.UtcNow, _userId,
                validFrom: new(2026, 7, 1), validTo: new(2026, 7, 7));
            await ctx.PriceObservations.AddAsync(replacement);
            toSupersede.Supersede(replacement.Id);
            await ctx.SaveChangesAsync();
            replacementId = replacement.Id;
        }

        await using var ctx2 = NewPricingDb();
        var repo2 = new PriceObservationRepository(ctx2);
        var remaining = await repo2.ListLiveBySourceRefAsync(PriceSource.Deal, _sourceRef);

        // The replacement row (same product, same SourceRef) is now live in its place, so the count is
        // still 3 — the superseded original's own row id, specifically, is what must be gone.
        Assert.Equal(3, remaining.Count);
        Assert.DoesNotContain(remaining, r => r.Id == supersededId);
        Assert.Contains(remaining, r => r.Id == replacementId);

        var reloaded = await ctx2.PriceObservations.SingleAsync(p => p.Id == supersededId);
        Assert.Equal(replacementId, reloaded.SupersededById); // the mutation genuinely persisted
    }

    private DbContextOptions<PlantryDbContext> PricingOptions() =>
        new DbContextOptionsBuilder<PlantryDbContext>().UseNpgsql(db.ConnectionString).Options;

    private PlantryDbContext NewPricingDb()
    {
        var ctx = new PlantryDbContext(PricingOptions());
        ctx.SetHouseholdId(_household.Value);
        return ctx;
    }

    private PlantryDbContext NewPricingDbFor(HouseholdId household)
    {
        var ctx = new PlantryDbContext(PricingOptions());
        ctx.SetHouseholdId(household.Value);
        return ctx;
    }
}
