using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Plantry.Identity.Domain;
using Plantry.Pantry.Domain;
using Plantry.SharedKernel;
using Plantry.SharedKernel.Domain;
using Plantry.Tests.Web.Infrastructure;
using Plantry.Web.Api;
using Plantry.Web.Catalog;
using Plantry.Web.Pages.Catalog.Products;
using Xunit;

namespace Plantry.Tests.Web.Api;

public sealed class Slice2ApiTests : IClassFixture<ApiAnonymousFactory>
{
    private readonly ApiAnonymousFactory _anonFactory;

    public Slice2ApiTests(ApiAnonymousFactory anonFactory) => _anonFactory = anonFactory;

    [Theory]
    [InlineData("/api/v1/tidy-up")]
    [InlineData("/api/v1/catalog/search")]
    [InlineData("/api/v1/catalog/units")]
    [InlineData("/api/v1/catalog/categories")]
    [InlineData("/api/v1/catalog/locations")]
    [InlineData("/api/v1/catalog/products/meta")]
    [InlineData("/api/v1/settings/members")]
    [InlineData("/api/v1/settings/currency")]
    [InlineData("/api/v1/settings/tags")]
    [InlineData("/api/v1/settings/meal-slots")]
    [InlineData("/api/v1/settings/preferences")]
    [InlineData("/api/v1/settings/meal-planning")]
    [InlineData("/api/v1/settings/pantry")]
    [InlineData("/api/v1/settings/expiry")]
    [InlineData("/api/v1/settings/ai")]
    [InlineData("/api/v1/settings/stores/subscriptions")]
    public async Task Unauthenticated_slice2_endpoints_return_401_not_redirect(string path)
    {
        using var client = _anonFactory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
        });

        var resp = await client.GetAsync(path);

        Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode);
        Assert.Null(resp.Headers.Location);
    }

    [Fact]
    public async Task Mutating_slice2_endpoint_without_csrf_returns_400_invalid_csrf_token()
    {
        await using var factory = new Slice2AuthenticatedFactory();
        using var client = CreateAuthedClient(factory);

        var resp = await client.PostAsJsonAsync(
            "/api/v1/catalog/locations",
            new CreateLocationRequest("Pantry", "Ambient"));

        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        Assert.Equal("invalid_csrf_token", doc.RootElement.GetProperty("errorCode").GetString());
    }

    [Fact]
    public async Task Units_crud_enforces_count_factor_and_duplicate_codes()
    {
        await using var factory = new Slice2AuthenticatedFactory();
        using var client = CreateAuthedClient(factory);
        var csrf = await FetchCsrfAsync(client);

        // Create Count unit with factor 5 -> coerced to 1
        var createResp = await SendJsonAsync(
            client, HttpMethod.Post, "/api/v1/catalog/units", csrf,
            new CreateUnitRequest("box", "Box", "Count", 5m));
        Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);
        var created = await createResp.Content.ReadFromJsonAsync<CatalogUnitDto>();
        Assert.NotNull(created);
        Assert.Equal("box", created.Code);
        Assert.Equal(1m, created.FactorToBase);

        // Duplicate code -> 409 Conflict
        var dupResp = await SendJsonAsync(
            client, HttpMethod.Post, "/api/v1/catalog/units", csrf,
            new CreateUnitRequest("box", "Another Box", "Count", 1m));
        Assert.Equal(HttpStatusCode.Conflict, dupResp.StatusCode);

        // PATCH displayStyle + unitSystem
        var patchResp = await SendJsonAsync(
            client, HttpMethod.Patch, $"/api/v1/catalog/units/{created.Id}", csrf,
            new UpdateUnitRequest("Fraction", "UsCustomary"));
        Assert.Equal(HttpStatusCode.OK, patchResp.StatusCode);
        var patched = await patchResp.Content.ReadFromJsonAsync<CatalogUnitDto>();
        Assert.NotNull(patched);
        Assert.Equal("Fraction", patched.DisplayStyle);
        Assert.Equal("UsCustomary", patched.UnitSystem);
    }

    [Fact]
    public async Task Categories_reorder_guard_and_archive_remove_from_active_list()
    {
        await using var factory = new Slice2AuthenticatedFactory();
        using var client = CreateAuthedClient(factory);
        var csrf = await FetchCsrfAsync(client);

        var c1 = await (await SendJsonAsync(
            client, HttpMethod.Post, "/api/v1/catalog/categories", csrf,
            new CreateCategoryRequest("Produce", 7))).Content.ReadFromJsonAsync<CatalogCategoryDto>();
        var c2 = await (await SendJsonAsync(
            client, HttpMethod.Post, "/api/v1/catalog/categories", csrf,
            new CreateCategoryRequest("Dairy", 14))).Content.ReadFromJsonAsync<CatalogCategoryDto>();
        Assert.NotNull(c1);
        Assert.NotNull(c2);

        // Reorder while sorted -> 409
        var blockedReorder = await SendJsonAsync(
            client, HttpMethod.Put, "/api/v1/catalog/categories/order", csrf,
            new ReorderCategoriesRequest([c2.Id, c1.Id], Sort: "name"));
        Assert.Equal(HttpStatusCode.Conflict, blockedReorder.StatusCode);
        using (var doc = JsonDocument.Parse(await blockedReorder.Content.ReadAsStringAsync()))
        {
            Assert.Equal("reorder_disabled_when_sorted", doc.RootElement.GetProperty("errorCode").GetString());
        }

        // Manual reorder succeeds
        var okReorder = await SendJsonAsync(
            client, HttpMethod.Put, "/api/v1/catalog/categories/order", csrf,
            new ReorderCategoriesRequest([c2.Id, c1.Id]));
        Assert.Equal(HttpStatusCode.OK, okReorder.StatusCode);
        var reordered = await okReorder.Content.ReadFromJsonAsync<CatalogCategoriesResponse>();
        Assert.NotNull(reordered);
        Assert.Equal([c2.Id, c1.Id], reordered.Categories.Select(c => c.Id).ToArray());

        // Archive removes from active GET
        var delResp = await SendNoBodyAsync(client, HttpMethod.Delete, $"/api/v1/catalog/categories/{c1.Id}", csrf);
        Assert.Equal(HttpStatusCode.NoContent, delResp.StatusCode);

        var list = await client.GetFromJsonAsync<CatalogCategoriesResponse>("/api/v1/catalog/categories");
        Assert.NotNull(list);
        Assert.Single(list.Categories);
        Assert.Equal(c2.Id, list.Categories[0].Id);
    }

    [Fact]
    public async Task Settings_currency_expiry_and_ai_roundtrip_and_validate()
    {
        await using var factory = new Slice2AuthenticatedFactory();
        using var client = CreateAuthedClient(factory);
        var csrf = await FetchCsrfAsync(client);

        // Currency rejects uncurated code
        var badCurrency = await SendJsonAsync(
            client, HttpMethod.Put, "/api/v1/settings/currency", csrf,
            new UpdateCurrencyRequest("JPY"));
        Assert.Equal(HttpStatusCode.BadRequest, badCurrency.StatusCode);

        var goodCurrency = await SendJsonAsync(
            client, HttpMethod.Put, "/api/v1/settings/currency", csrf,
            new UpdateCurrencyRequest("CAD"));
        Assert.Equal(HttpStatusCode.OK, goodCurrency.StatusCode);
        var currencyBody = await goodCurrency.Content.ReadFromJsonAsync<SettingsCurrencyResponse>();
        Assert.Equal("CAD", currencyBody?.Currency);

        // Expiry rejects out-of-range
        var badExpiry = await SendJsonAsync(
            client, HttpMethod.Put, "/api/v1/settings/expiry", csrf,
            new UpdateExpiryDefaultsRequest(-1, 5));
        Assert.Equal(HttpStatusCode.BadRequest, badExpiry.StatusCode);

        var goodExpiry = await SendJsonAsync(
            client, HttpMethod.Put, "/api/v1/settings/expiry", csrf,
            new UpdateExpiryDefaultsRequest(120, 5));
        Assert.Equal(HttpStatusCode.OK, goodExpiry.StatusCode);
        var expiryBody = await goodExpiry.Content.ReadFromJsonAsync<SettingsExpiryResponse>();
        Assert.Equal(120, expiryBody?.AfterFreezing);
        Assert.Equal(5, expiryBody?.AfterThawing);

        // AI toggle
        var aiResp = await SendJsonAsync(
            client, HttpMethod.Put, "/api/v1/settings/ai", csrf,
            new UpdateAiSettingsRequest(false));
        Assert.Equal(HttpStatusCode.OK, aiResp.StatusCode);
        var aiBody = await aiResp.Content.ReadFromJsonAsync<SettingsAiResponse>();
        Assert.False(aiBody?.Enabled);
    }

    [Fact]
    public void ProductExpiryModeMapper_preserves_root_and_variant_tristate_rules()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero));
        var hid = HouseholdId.New();
        var unitId = UnitId.New();
        var root = Product.Create(hid, "Milk", unitId, clock);

        // Root cannot inherit
        var rootInherit = ProductExpiryModeMapper.ResolvePostedPolicy(root, ProductExpiryMode.Inherit, null, thawing: false);
        Assert.False(rootInherit.IsValid);

        // SetDays requires days
        var missingDays = ProductExpiryModeMapper.ResolvePostedPolicy(root, ProductExpiryMode.SetDays, null, thawing: false);
        Assert.False(missingDays.IsValid);

        // Root Default -> (null, null), Never -> (true, null), SetDays -> (false, 45)
        var rootDefault = ProductExpiryModeMapper.ResolvePostedPolicy(root, ProductExpiryMode.Default, null, thawing: false);
        Assert.True(rootDefault.IsValid);
        Assert.Null(rootDefault.Never);
        Assert.Null(rootDefault.Days);

        var rootNever = ProductExpiryModeMapper.ResolvePostedPolicy(root, ProductExpiryMode.Never, null, thawing: false);
        Assert.True(rootNever.IsValid);
        Assert.True(rootNever.Never);
        Assert.Null(rootNever.Days);

        var rootDays = ProductExpiryModeMapper.ResolvePostedPolicy(root, ProductExpiryMode.SetDays, 45, thawing: false);
        Assert.True(rootDays.IsValid);
        Assert.False(rootDays.Never);
        Assert.Equal(45, rootDays.Days);

        // Variant Default breaks inheritance (Never = false, Days = null); Inherit sets Never = null
        var variant = Product.Create(hid, "Whole Milk", unitId, clock);
        variant.MakeVariantOf(root.Id, clock);
        var variantDefault = ProductExpiryModeMapper.ResolvePostedPolicy(variant, ProductExpiryMode.Default, null, thawing: false);
        Assert.True(variantDefault.IsValid);
        Assert.False(variantDefault.Never);
        Assert.Null(variantDefault.Days);

        var variantInherit = ProductExpiryModeMapper.ResolvePostedPolicy(variant, ProductExpiryMode.Inherit, null, thawing: false);
        Assert.True(variantInherit.IsValid);
        Assert.Null(variantInherit.Never);
    }

    private static HttpClient CreateAuthedClient(Slice2AuthenticatedFactory factory)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.HouseholdHeader, factory.HouseholdId.Value.ToString());
        return client;
    }

    private static async Task<string> FetchCsrfAsync(HttpClient client)
    {
        var html = await client.GetStringAsync("/Catalog/Categories");
        var match = System.Text.RegularExpressions.Regex.Match(
            html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");
        Assert.True(match.Success, "Could not find antiforgery token on /Catalog/Categories");
        return match.Groups[1].Value;
    }

    private static async Task<HttpResponseMessage> SendJsonAsync<T>(
        HttpClient client, HttpMethod method, string url, string csrf, T body)
    {
        using var req = new HttpRequestMessage(method, url) { Content = JsonContent.Create(body) };
        req.Headers.Add(AntiforgeryApiEndpointFilter.SpaHeaderName, csrf);
        return await client.SendAsync(req);
    }

    private static async Task<HttpResponseMessage> SendNoBodyAsync(
        HttpClient client, HttpMethod method, string url, string csrf)
    {
        using var req = new HttpRequestMessage(method, url);
        req.Headers.Add(AntiforgeryApiEndpointFilter.SpaHeaderName, csrf);
        return await client.SendAsync(req);
    }
}

internal sealed class Slice2AuthenticatedFactory : WebApplicationFactory<Program>
{
    public HouseholdId HouseholdId { get; }

    private readonly InMemoryUnits _units = new();
    private readonly InMemoryCategories _categories = new();
    private readonly InMemoryLocations _locations = new();
    private readonly InMemoryHouseholds _households;

    public Slice2AuthenticatedFactory()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero));
        var household = Household.Create("Test Household", clock);
        HouseholdId = household.Id;
        _households = new InMemoryHouseholds(household);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureAppConfiguration((_, config) =>
        {
            config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:plantrydb"] =
                    "Host=127.0.0.1;Port=9;Database=plantrydb;Username=app_user;Password=x;Timeout=1;CommandTimeout=1",
                ["DataProtection:KeyPath"] = Path.GetTempPath(),
            });
        });

        builder.ConfigureTestServices(services =>
        {
            services.AddAuthentication(opts =>
                {
                    opts.DefaultScheme = TestAuthHandler.SchemeName;
                    opts.DefaultAuthenticateScheme = TestAuthHandler.SchemeName;
                    opts.DefaultChallengeScheme = TestAuthHandler.SchemeName;
                })
                .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.SchemeName, _ => { });

            services.RemoveAll<IUnitRepository>();
            services.AddSingleton<IUnitRepository>(_units);

            services.RemoveAll<ICategoryRepository>();
            services.AddSingleton<ICategoryRepository>(_categories);

            services.RemoveAll<ILocationRepository>();
            services.AddSingleton<ILocationRepository>(_locations);

            services.RemoveAll<IHouseholdRepository>();
            services.AddSingleton<IHouseholdRepository>(_households);
        });
    }

    private sealed class InMemoryUnits : IUnitRepository
    {
        private readonly List<Unit> _items = [];
        public Task<Unit?> FindAsync(UnitId id, CancellationToken ct = default) => Task.FromResult(_items.FirstOrDefault(u => u.Id == id));
        public Task<Unit?> FindByCodeAsync(string code, CancellationToken ct = default) =>
            Task.FromResult(_items.FirstOrDefault(u => string.Equals(u.Code, code, StringComparison.OrdinalIgnoreCase)));
        public Task<List<Unit>> ListAsync(CancellationToken ct = default) => Task.FromResult(_items.ToList());
        public Task AddAsync(Unit unit, CancellationToken ct = default) { _items.Add(unit); return Task.CompletedTask; }
        public Task SaveChangesAsync(CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class InMemoryCategories : ICategoryRepository
    {
        private readonly List<Category> _items = [];
        public Task<Category?> FindAsync(CategoryId id, CancellationToken ct = default) => Task.FromResult(_items.FirstOrDefault(c => c.Id == id));
        public Task<Category?> FindByNameAsync(string name, CancellationToken ct = default) =>
            Task.FromResult(_items.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)));
        public Task<List<Category>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult(_items.OrderBy(c => c.SortOrder).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList());
        public Task<List<Category>> ListActiveAsync(CancellationToken ct = default) =>
            Task.FromResult(_items.Where(c => !c.IsArchived).OrderBy(c => c.SortOrder).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList());
        public Task AddAsync(Category category, CancellationToken ct = default) { _items.Add(category); return Task.CompletedTask; }
        public Task SaveChangesAsync(CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class InMemoryLocations : ILocationRepository
    {
        private readonly List<Location> _items = [];
        public Task<Location?> FindAsync(LocationId id, CancellationToken ct = default) => Task.FromResult(_items.FirstOrDefault(l => l.Id == id));
        public Task<Location?> FindByNameAsync(string name, CancellationToken ct = default) =>
            Task.FromResult(_items.FirstOrDefault(l => string.Equals(l.Name, name, StringComparison.OrdinalIgnoreCase)));
        public Task<List<Location>> ListAsync(CancellationToken ct = default) => Task.FromResult(_items.ToList());
        public Task<List<Location>> ListActiveAsync(CancellationToken ct = default) =>
            Task.FromResult(_items.Where(l => !l.IsArchived).ToList());
        public Task AddAsync(Location location, CancellationToken ct = default) { _items.Add(location); return Task.CompletedTask; }
        public Task SaveChangesAsync(CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class InMemoryHouseholds(Household household) : IHouseholdRepository
    {
        private readonly Dictionary<HouseholdId, Household> _map = new() { [household.Id] = household };
        public Task<Household?> FindAsync(HouseholdId id, CancellationToken ct = default) =>
            Task.FromResult(_map.GetValueOrDefault(id));
        public Task<IReadOnlyList<HouseholdId>> ListAllIdsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<HouseholdId>>(_map.Keys.ToList());
        public Task AddAsync(Household h, CancellationToken ct = default) { _map[h.Id] = h; return Task.CompletedTask; }
        public Task SaveChangesAsync(CancellationToken ct = default) => Task.CompletedTask;
    }
}
