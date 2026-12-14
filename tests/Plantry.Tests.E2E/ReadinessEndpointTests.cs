using System.Net;
using Plantry.Tests.E2E.Infrastructure;
using Xunit;

namespace Plantry.Tests.E2E;

/// <summary>
/// L5 E2E smoke: asserts the /ready DB readiness probe returns 200 "Healthy" against the full
/// Aspire stack (live Postgres + web app). This is the behavioural proof required by the
/// acceptance criterion: "A readiness endpoint reports healthy when [the DB] is up."
///
/// The complementary unhealthy-state assertion lives in Plantry.Tests.Web
/// (ReadinessEndpointTests) where we can simulate a DB outage without Aspire.
/// </summary>
[Trait("Category", "E2E")]
[Collection(nameof(AppHostCollection))]
public sealed class ReadinessEndpointTests(AppHostFixture appHost)
{
    [Theory]
    [InlineData("/")]
    [InlineData("/recipes/00000000-0000-0000-0000-000000000001/edit")]
    [InlineData("/pantry/take-stock/no-location")]
    [InlineData("/meal-plan?week=2026-06-15")]
    [InlineData("/settings/preferences")]
    public async Task Direct_screen_requests_load_the_same_built_application(string route)
    {
        using var http = new HttpClient { BaseAddress = new Uri(appHost.BaseUrl) };
        var response = await http.GetAsync(route);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains("id=\"root\"", html);
        Assert.Contains("src=\"/spa/assets/", html);
        Assert.Contains("href=\"/spa/assets/", html);
        Assert.DoesNotContain("htmx", html);
    }

    [Fact(DisplayName = "/ready returns 200 Healthy when DB is up")]
    public async Task Ready_Returns_200_Healthy_When_DB_Is_Up()
    {
        using var http = new HttpClient { BaseAddress = new Uri(appHost.BaseUrl) };

        var response = await http.GetAsync("/ready");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var body = await response.Content.ReadAsStringAsync();
        Assert.Equal("Healthy", body.Trim());
    }
}
