using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Plantry.Web.Dev;
using Xunit;

namespace Plantry.Tests.Web.Dev;

/// <summary>
/// Covers the dev-only /Dev/Endpoints reference page (plantry-bgg7):
///   1. The <see cref="DevEndpointRegistry"/> is the single source of truth and orders by path.
///   2. <c>MapDevPost</c> records into the registry — so a new endpoint appears with no page edit.
///   3. The development registry returns all operations with destructive actions flagged.
///   4. Outside Development the page 404s via DevPagesGateMiddleware, like all /Dev paths.
/// </summary>
public sealed class DevEndpointsPageTests
{
    // ── Registry ────────────────────────────────────────────────────────────────────

    [Fact]
    public void Registry_Orders_Endpoints_By_Path_Case_Insensitively()
    {
        var registry = new DevEndpointRegistry();
        registry.Add(new DevEndpoint("POST", "/Dev/Reset", "wipe", Destructive: true));
        registry.Add(new DevEndpoint("POST", "/Dev/Seed", "seed", Destructive: false));
        registry.Add(new DevEndpoint("POST", "/Dev/Deals/PullNow", "pull", Destructive: false));

        var paths = registry.Endpoints.Select(e => e.Path).ToArray();

        Assert.Equal(new[] { "/Dev/Deals/PullNow", "/Dev/Reset", "/Dev/Seed" }, paths);
    }

    // ── MapDevPost contract (acceptance #5: added via the helper → appears, no page edit) ──

    [Fact]
    public void MapDevPost_Records_The_Endpoint_Into_The_Registry()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddSingleton<DevEndpointRegistry>();
        var app = builder.Build();

        app.MapDevPost("/Dev/NewThing", () => Results.Ok(), "does a brand new thing", destructive: true);

        var registry = app.Services.GetRequiredService<DevEndpointRegistry>();
        var entry = Assert.Single(registry.Endpoints);
        Assert.Equal("POST", entry.Method);
        Assert.Equal("/Dev/NewThing", entry.Path);
        Assert.Equal("does a brand new thing", entry.Description);
        Assert.True(entry.Destructive);
    }

    // ── Operation list (Development) ───────────────────────────────────────────────────

    private static readonly (string Path, string DescriptionFragment, bool Destructive)[] ExpectedEndpoints =
    [
        ("/Dev/Seed", "seed fake demo data", false),
        ("/Dev/Reset", "Wipe ALL data", true),
        ("/Dev/Deals/PullNow", "flyer-ingestion sweep", false),
        ("/Dev/Pricing/BackfillPurchaseStores", "purchase-store-id backfill", false),
        ("/Dev/Recipes/BackfillConversions", "AI-suggested conversions", false),
    ];

    [Fact]
    public async Task Development_registry_reports_every_endpoint_and_destructive_flag()
    {
        await using var factory = new DevEnvironmentFactory();
        using var client = factory.CreateClient();
        var endpoints = await client.GetFromJsonAsync<DevEndpoint[]>("/Dev/Registry");
        foreach (var expected in ExpectedEndpoints)
        {
            var entry = Assert.Single(endpoints!, e => e.Path == expected.Path);
            Assert.Equal("POST", entry.Method);
            Assert.Contains(expected.DescriptionFragment, entry.Description);
            Assert.Equal(expected.Destructive, entry.Destructive);
        }
    }

    [Fact]
    public async Task Outside_Development_The_Page_Is_404()
    {
        await using var factory = new TestingEnvironmentFactory();
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        var response = await client.GetAsync("/Dev/Endpoints");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}

/// <summary>Boots in the non-Development "Testing" env — DevPagesGateMiddleware must 404 all /Dev paths.</summary>
file sealed class TestingEnvironmentFactory : WebApplicationFactory<Program>
{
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
    }
}
