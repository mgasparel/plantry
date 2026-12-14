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
using Plantry.SharedKernel;
using Plantry.Web.Api;
using Plantry.Web.Housekeeping;
using Plantry.Tests.Web.Infrastructure;
using Xunit;

namespace Plantry.Tests.Web.Api;

public sealed class AuthAndShellApiTests : IClassFixture<ApiAnonymousFactory>
{
    private readonly ApiAnonymousFactory _anonFactory;

    public AuthAndShellApiTests(ApiAnonymousFactory anonFactory) => _anonFactory = anonFactory;

    [Fact]
    public async Task Unauthenticated_shell_endpoint_returns_401_not_login_redirect()
    {
        using var client = _anonFactory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
        });

        var resp = await client.GetAsync("/api/v1/shell/nav-status");

        Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode);
        Assert.Null(resp.Headers.Location);
    }

    [Fact]
    public async Task Session_returns_anonymous_payload_and_sets_xsrf_cookie()
    {
        using var client = _anonFactory.CreateClient();

        var resp = await client.GetAsync("/api/v1/auth/session");

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        var payload = await resp.Content.ReadFromJsonAsync<SessionResponse>();
        Assert.NotNull(payload);
        Assert.False(payload.Authenticated);
        Assert.False(string.IsNullOrWhiteSpace(payload.CsrfToken));
        Assert.True(resp.Headers.TryGetValues("Set-Cookie", out var cookies));
        Assert.Contains(cookies, c => c.StartsWith($"{AuthEndpoints.XsrfCookieName}=", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Mutating_api_request_without_csrf_token_returns_400_problem_details()
    {
        using var client = _anonFactory.CreateClient();

        var resp = await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest("a@b.com", "password123"));

        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        Assert.Equal("invalid_csrf_token", doc.RootElement.GetProperty("errorCode").GetString());
    }

    [Fact]
    public async Task Mutating_api_request_with_x_csrf_token_passes_antiforgery_and_validates_payload()
    {
        using var client = _anonFactory.CreateClient();

        var session = await client.GetFromJsonAsync<SessionResponse>("/api/v1/auth/session");
        Assert.NotNull(session);

        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login")
        {
            Content = JsonContent.Create(new LoginRequest("not-an-email", "")),
        };
        req.Headers.Add(AntiforgeryApiEndpointFilter.SpaHeaderName, session.CsrfToken);

        var resp = await client.SendAsync(req);

        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        Assert.Equal("validation_failed", doc.RootElement.GetProperty("errorCode").GetString());
        Assert.True(doc.RootElement.GetProperty("errors").TryGetProperty("email", out _));
        Assert.True(doc.RootElement.GetProperty("errors").TryGetProperty("password", out _));
    }

    [Fact]
    public async Task Authenticated_shell_nav_status_returns_cached_tidy_up_count()
    {
        await using var factory = new ApiAuthenticatedShellFactory(tidyUpCount: 5);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.HouseholdHeader, Guid.NewGuid().ToString());

        var resp = await client.GetAsync("/api/v1/shell/nav-status");

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        var payload = await resp.Content.ReadFromJsonAsync<ShellNavStatusResponse>();
        Assert.NotNull(payload);
        Assert.Equal(5, payload.TidyUpCount);
    }

    [Fact]
    public async Task Authenticated_invite_validation_returns_409_already_authenticated()
    {
        await using var factory = new ApiAuthenticatedShellFactory(tidyUpCount: 0);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.HouseholdHeader, Guid.NewGuid().ToString());

        var resp = await client.GetAsync("/api/v1/auth/invites/some-token");

        Assert.Equal(HttpStatusCode.Conflict, resp.StatusCode);
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        Assert.Equal("already_authenticated", doc.RootElement.GetProperty("errorCode").GetString());
    }

    [Theory]
    [InlineData("/Account/AccessDenied", "/access-denied")]
    [InlineData("/Account/Join?token=a%2Bb", "/join?token=a%2Bb")]
    [InlineData("/app", "/")]
    [InlineData("/app/settings/meal-slots?a=1", "/settings/meal-slots?a=1")]
    [InlineData("/MealPlan?week=2026-06-15", "/meal-plan?week=2026-06-15")]
    public async Task Bookmarks_redirect_locally(string path, string expected)
    {
        using var client = _anonFactory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var response = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(expected, response.Headers.Location?.OriginalString);
    }

    [Theory]
    [InlineData("/api/v1/missing")]
    [InlineData("/spa/missing.js")]
    [InlineData("/Import")]
    [InlineData("/Import/Products")]
    [InlineData("/app/assets/missing.js")]
    [InlineData("/Import/Grocy")]
    [InlineData("/app/import")]
    [InlineData("/app//example.org")]
    [InlineData("/dev/endpoints")]
    [InlineData("/Dev/Registry")]
    public async Task Unknown_and_retired_paths_do_not_serve_the_application(string path)
    {
        using var client = _anonFactory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var response = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.NotEqual("text/html", response.Content.Headers.ContentType?.MediaType);
    }
}

public sealed class ApiAnonymousFactory : WebApplicationFactory<Program>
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

internal sealed class ApiAuthenticatedShellFactory(int tidyUpCount) : WebApplicationFactory<Program>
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
        builder.ConfigureTestServices(services =>
        {
            services.AddAuthentication(opts =>
                {
                    opts.DefaultScheme = TestAuthHandler.SchemeName;
                    opts.DefaultAuthenticateScheme = TestAuthHandler.SchemeName;
                    opts.DefaultChallengeScheme = TestAuthHandler.SchemeName;
                })
                .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.SchemeName, _ => { });

            services.RemoveAll<ITidyUpBadgeCache>();
            services.AddSingleton<ITidyUpBadgeCache>(new FixedTidyUpBadgeCache(tidyUpCount));
        });
    }

    private sealed class FixedTidyUpBadgeCache(int count) : ITidyUpBadgeCache
    {
        public Task<TidyUpBadgeSnapshot?> TryGetAsync(HouseholdId householdId, CancellationToken ct = default) =>
            Task.FromResult<TidyUpBadgeSnapshot?>(new TidyUpBadgeSnapshot(count, IsFresh: true));

        public Task SetAsync(HouseholdId householdId, int openCount, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task InvalidateAsync(HouseholdId householdId, CancellationToken ct = default) =>
            Task.CompletedTask;
    }
}
