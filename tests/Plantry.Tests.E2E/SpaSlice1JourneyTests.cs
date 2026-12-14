using Microsoft.Playwright;
using Plantry.Tests.E2E.Infrastructure;
using Xunit;

namespace Plantry.Tests.E2E;

/// <summary>
/// L5 E2E journey (Playwright) for ADR-025 SPA Slice 1:
///   • Unauthenticated /today redirects to /login.
///   • Public /privacy and /access-denied render cleanly.
///   • Registering a household at /register signs in, lands on /today with the hearth shell,
///     and mobile Quick-Add "Count stock" navigates to /pantry/take-stock.
///   • Sign out → invalid password shows RFC 9457 alert → valid sign in returns to /today.
/// </summary>
[Trait("Category", "E2E")]
[Collection(nameof(AppHostCollection))]
public sealed class SpaSlice1JourneyTests(AppHostFixture appHost) : IAsyncLifetime
{
    private IPlaywright _playwright = null!;
    private IBrowser _browser = null!;

    private string BaseUrl => appHost.BaseUrl;

    public async Task InitializeAsync()
    {
        _playwright = await Playwright.CreateAsync();
        _browser = await _playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true });
    }

    public async Task DisposeAsync()
    {
        await _browser.DisposeAsync();
        _playwright.Dispose();
    }

    [Fact(DisplayName = "SPA Slice 1: auth guard, register, hearth shell, mobile Quick-Add Count stock, sign out, and sign in")]
    public async Task Spa_Auth_And_Shell_EndToEnd()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var householdName = $"SPA Household {suffix}";
        var email = $"spa-{suffix}@test.local";
        const string password = "testpass1";

        await using var ctx = await _browser.NewContextAsync(new BrowserNewContextOptions
        {
            IgnoreHTTPSErrors = true,
            ViewportSize = new ViewportSize { Width = 1280, Height = 800 },
        });
        var page = await ctx.NewPageAsync();
        page.SetDefaultTimeout((float)TimeSpan.FromMinutes(1).TotalMilliseconds);

        var pageErrors = new List<string>();
        page.PageError += (_, msg) => pageErrors.Add(msg);

        // 1. Unauthenticated /today redirects to /login
        await page.GotoAsync($"{BaseUrl}/");
        await page.WaitForURLAsync("**/login");
        Assert.Equal("hearth", await page.Locator("html").GetAttributeAsync("data-theme"));

        // 2. Public /privacy and /access-denied render cleanly
        await page.GotoAsync($"{BaseUrl}/privacy");
        await page.GetByRole(AriaRole.Heading, new() { Name = "Privacy" }).WaitForAsync();
        await page.GotoAsync($"{BaseUrl}/access-denied");
        await page.GetByRole(AriaRole.Heading, new() { Name = "Access denied" }).WaitForAsync();

        // 3. Register a new household via /register
        await page.GotoAsync($"{BaseUrl}/register");
        await page.GetByLabel("Household name").FillAsync(householdName);
        await page.GetByLabel("Your name").FillAsync("Casey");
        await page.GetByLabel("Email").FillAsync(email);
        await page.GetByLabel("Password (at least 8 characters)").FillAsync(password);
        await page.GetByRole(AriaRole.Button, new() { Name = "Create household" }).ClickAsync();

        await page.WaitForURLAsync("**/today");
        await page.GetByText(householdName).WaitForAsync();

        // 4. Mobile viewport: Quick-Add "Count stock" routes to /pantry/take-stock
        await page.SetViewportSizeAsync(390, 844);
        await page.GetByRole(AriaRole.Button, new() { Name = "Add" }).ClickAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "Count stock" }).ClickAsync();
        await page.WaitForURLAsync("**/pantry/take-stock");

        // 5. Desktop Sign Out -> invalid login error -> valid login
        await page.SetViewportSizeAsync(1280, 800);
        await page.GetByRole(AriaRole.Button, new() { Name = "Sign Out" }).ClickAsync();
        await page.WaitForURLAsync("**/login");

        await page.GotoAsync($"{BaseUrl}/app/settings?section=profile#account");
        await page.WaitForURLAsync("**/login");
        await page.GetByLabel("Email").FillAsync(email);
        await page.GetByLabel("Password").FillAsync("wrongpass1");
        await page.GetByRole(AriaRole.Button, new() { Name = "Sign in" }).ClickAsync();
        var alert = page.GetByRole(AriaRole.Alert);
        await alert.WaitForAsync();
        Assert.Contains("Invalid email or password", await alert.InnerTextAsync());

        await page.GetByLabel("Password").FillAsync(password);
        await page.GetByRole(AriaRole.Button, new() { Name = "Sign in" }).ClickAsync();
        await page.WaitForURLAsync("**/settings?section=profile#account");
        await page.GetByText(householdName).WaitForAsync();
        Assert.Equal(0, await page.Locator("a[href*='import' i]").CountAsync());

        Assert.Empty(pageErrors);
    }
}
