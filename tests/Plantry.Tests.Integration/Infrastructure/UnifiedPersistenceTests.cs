using Plantry.Core;
using Plantry.Identity.Application;
using Plantry.Identity.Infrastructure;
using Plantry.Identity.Services;
using Plantry.Pantry.Application;
using Plantry.Pantry.Services;
using Plantry.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using CookLineDriver = Plantry.Recipes.Application.CookLineDriver;
using Plantry.Recipes.Infrastructure;
using Plantry.Identity.Domain;
using Plantry.Infrastructure;
using Plantry.Pantry.Domain;
using Plantry.Pantry.Infrastructure;
using Plantry.SharedKernel;
using Plantry.SharedKernel.Domain;
using Plantry.SharedKernel.Tenancy;
using Xunit;

namespace Plantry.Tests.Integration.Infrastructure;

[Collection(nameof(PostgresCollection))]
public sealed class UnifiedPersistenceTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly Household _first = Household.Create("First", SystemClock.Instance);
    private readonly Household _second = Household.Create("Second", SystemClock.Instance);

    private PlantryDbContext Owner() =>
        new(new DbContextOptionsBuilder<PlantryDbContext>().UseNpgsql(fixture.ConnectionString).Options);

    public async Task InitializeAsync()
    {
        await fixture.ResetAsync();
        await using var db = Owner();
        db.Households.AddRange(_first, _second);
        await db.SaveChangesAsync();
        var seeder = new CatalogReferenceDataSeeder(db);
        await seeder.SeedAsync(_first.Id);
        await seeder.SeedAsync(_second.Id);
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Core_caches_are_scoped_to_the_current_household()
    {
        await using (var owner = Owner())
        {
            owner.Attach(_second);
            _second.SetDisplayCurrency("CAD");
            _second.SetDefaultDueDaysAfterFreezing(45);
            _second.SetDefaultDueDaysAfterThawing(5);
            await owner.SaveChangesAsync();
        }

        var services = new ServiceCollection().AddLogging().AddCoreServices();
        services.AddScoped<ITenantContext, TenantContext>();
        services.AddDbContext<PlantryDbContext>((sp, options) => options.UseNpgsql(fixture.AppUserConnectionString)
            .AddInterceptors(new HouseholdRlsConnectionInterceptor(sp.GetRequiredService<ITenantContext>())));
        services.AddScoped<IHouseholdRepository, HouseholdRepository>();
        services.AddScoped<IDisplayCurrency, DisplayCurrencyService>();
        services.AddScoped<IHouseholdExpiryDefaults, HouseholdExpiryDefaultsService>();
        services.AddScoped<IUnitRepository, UnitRepository>();
        await using var provider = services.BuildServiceProvider(validateScopes: true);

        foreach (var household in new[] { _first, _second })
        {
            await using var scope = provider.CreateAsyncScope();
            var sp = scope.ServiceProvider;
            ((TenantContext)sp.GetRequiredService<ITenantContext>()).Set(household.Id.Value);
            sp.GetRequiredService<PlantryDbContext>().SetHouseholdId(household.Id.Value);
            var currency = sp.GetRequiredService<DisplayCurrencyAccessor>();
            var defaults = sp.GetRequiredService<IHouseholdExpiryDefaultsReader>();
            Assert.Same(defaults, sp.GetRequiredService<HouseholdExpiryDefaultsAccessor>());
            Assert.Equal(household.DisplayCurrency, await currency.GetAsync());
            Assert.Equal((household.DefaultDueDaysAfterFreezing, household.DefaultDueDaysAfterThawing),
                await defaults.GetDefaultsAsync());

            var codes = await sp.GetRequiredService<UnitCodesAccessor>().GetCodesAsync();
            await using var verify = Owner();
            verify.SetHouseholdId(household.Id.Value);
            var expected = await verify.Units.ToDictionaryAsync(u => u.Id.Value, u => u.Code);
            Assert.NotEmpty(expected);
            Assert.Equal(expected, codes);
        }
    }

    [Fact]
    public async Task Cross_schema_join_uses_one_statement_and_filters_even_for_the_database_owner()
    {
        var counter = new QueryCountingInterceptor();
        await using var db = new PlantryDbContext(new DbContextOptionsBuilder<PlantryDbContext>()
            .UseNpgsql(fixture.ConnectionString).AddInterceptors(counter).Options);
        var query = from unit in db.Units.AsNoTracking()
                    join household in db.Households on unit.HouseholdId equals household.Id
                    select new { household.Name, unit.Code };

        Assert.Empty(await query.ToListAsync());
        db.SetHouseholdId(_first.Id.Value);
        counter.Reset();
        var rows = await query.ToListAsync();
        var sql = Assert.Single(counter.Commands);
        Assert.Contains("JOIN", sql);
        Assert.Contains("identity.households", sql);
        Assert.Contains("catalog.units", sql);
        Assert.All(rows, row => Assert.Equal("First", row.Name));
        Assert.Contains(rows, row => row.Code == "ea");
        Assert.DoesNotContain(rows, row => row.Code is "pk" or "doz");
    }

    [Fact]
    public async Task Pooled_app_user_drops_previous_tenant_even_without_EF_filters()
    {
        var tenant = new TenantContext();
        var connection = new NpgsqlConnectionStringBuilder(fixture.AppUserConnectionString)
        {
            MaxPoolSize = 1,
            ApplicationName = nameof(UnifiedPersistenceTests)
        };
        var options = new DbContextOptionsBuilder<PlantryDbContext>().UseNpgsql(connection.ConnectionString)
            .AddInterceptors(new HouseholdRlsConnectionInterceptor(tenant)).Options;
        int? backend = null;
        foreach (var id in new HouseholdId?[] { _first.Id, null, _second.Id })
        {
            if (id is { } household) tenant.Set(household.Value);
            else tenant.Clear();

            await using var db = new PlantryDbContext(options);
            await db.Database.OpenConnectionAsync();
            var process = ((NpgsqlConnection)db.Database.GetDbConnection()).ProcessID;
            backend ??= process;
            Assert.Equal(backend.Value, process);
            var visible = await db.Units.IgnoreQueryFilters().Select(u => u.HouseholdId).Distinct().ToListAsync();
            if (id.HasValue) Assert.Equal(id.Value, Assert.Single(visible));
            else Assert.Empty(visible);
        }
    }

    [Fact]
    public async Task Cook_inventory_save_does_not_flush_the_callers_pending_changes()
    {
        var tenant = new TenantContext();
        tenant.Set(_first.Id.Value);
        var services = new ServiceCollection();
        services.AddSingleton<ITenantContext>(tenant);
        services.AddDbContext<PlantryDbContext>(options => options.UseNpgsql(fixture.AppUserConnectionString)
            .AddInterceptors(new HouseholdRlsConnectionInterceptor(tenant)));
        services.AddCookStockWrites();
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var caller = scope.ServiceProvider.GetRequiredService<PlantryDbContext>();
        caller.SetHouseholdId(_first.Id.Value);
        var pending = LowStockRule.Create(_first.Id, Guid.NewGuid(), 6m, SystemClock.Instance);
        caller.LowStockRules.Add(pending);

        var stock = scope.ServiceProvider.GetRequiredKeyedService<IProductStockRepository>(typeof(CookLineDriver));
        var product = Guid.NewGuid();
        Assert.True(await stock.TryAddAndSaveAsync(ProductStock.Start(_first.Id, product, SystemClock.Instance)));
        Assert.NotNull(await stock.FindAsync(_first.Id, product));

        await using var verify = Owner();
        Assert.True(await verify.ProductStocks.IgnoreQueryFilters().AnyAsync(s => s.ProductId == product));
        Assert.False(await verify.LowStockRules.IgnoreQueryFilters().AnyAsync());
        Assert.Equal(EntityState.Added, caller.Entry(pending).State);
    }

    [Fact]
    public async Task Duplicate_rule_rollback_preserves_unrelated_tracked_writes_for_explicit_retry()
    {
        var product = Guid.NewGuid();
        await using (var seed = Owner())
        {
            seed.LowStockRules.Add(LowStockRule.Create(_first.Id, product, 5m, SystemClock.Instance));
            await seed.SaveChangesAsync();
        }

        await using var db = Owner();
        var other = Household.Create("Retry", SystemClock.Instance);
        db.Households.Add(other);
        await using var tx = await db.Database.BeginTransactionAsync();
        var repository = new LowStockRuleRepository(db);
        Assert.False(await repository.TryAddAndSaveAsync(
            LowStockRule.Create(_first.Id, product, 7m, SystemClock.Instance)));
        Assert.Equal(EntityState.Added, db.Entry(other).State);
        Assert.False(await db.Households.IgnoreQueryFilters().AnyAsync(h => h.Id == other.Id));
        await db.SaveChangesAsync();
        await tx.CommitAsync();

        await using var verify = Owner();
        Assert.True(await verify.Households.IgnoreQueryFilters().AnyAsync(h => h.Id == other.Id));
        Assert.Equal(5m, (await verify.LowStockRules.IgnoreQueryFilters().SingleAsync()).Threshold);
    }
}
