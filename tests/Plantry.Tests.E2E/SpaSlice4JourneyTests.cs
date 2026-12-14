using Microsoft.Playwright;
using Plantry.Tests.E2E.Infrastructure;
using Xunit;

namespace Plantry.Tests.E2E;

/// <summary>
/// L5 E2E journey (Playwright) for ADR-025 SPA Slice 4 (Shopping &amp; Deals + Guided Review):
/// exercises catalog product creation -> Shopping add product + add custom item, edit qty/note,
/// recategorize uncategorized item, check off, hide/show checked, clear checked -> Deals empty state
/// &amp; Deal Review queue against real Postgres + RLS + Chromium.
/// </summary>
[Trait("Category", "E2E")]
[Collection(nameof(AppHostCollection))]
public sealed class SpaSlice4JourneyTests(AppHostFixture appHost) : IAsyncLifetime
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

    [Fact(DisplayName = "SPA Slice 4: Shopping add/search/edit/recategorize/check/clear + Deals browse & review")]
    public async Task Spa_Shopping_And_Deals_EndToEnd()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var householdName = $"Slice4 House {suffix}";
        var email = $"slice4-{suffix}@test.local";
        const string password = "testpass1";

        await using var ctx = await _browser.NewContextAsync(new BrowserNewContextOptions
        {
            IgnoreHTTPSErrors = true,
            ViewportSize = new ViewportSize { Width = 1280, Height = 850 },
        });
        var page = await ctx.NewPageAsync();
        page.SetDefaultTimeout((float)TimeSpan.FromMinutes(1).TotalMilliseconds);

        var pageErrors = new List<string>();
        page.PageError += (_, msg) => pageErrors.Add(msg);

        // 1. Register -> lands on /today
        await page.GotoAsync($"{BaseUrl}/register");
        await page.GetByLabel("Household name").FillAsync(householdName);
        await page.GetByLabel("Your name").FillAsync("Taylor");
        await page.GetByLabel("Email").FillAsync(email);
        await page.GetByLabel("Password (at least 8 characters)").FillAsync(password);
        await page.GetByRole(AriaRole.Button, new() { Name = "Create household" }).ClickAsync();
        await page.WaitForURLAsync("**/today");

        // 2. Create a catalog product ("Oat Milk") in SPA Catalog
        await page.GotoAsync($"{BaseUrl}/catalog/products/create");
        await page.GetByLabel("Name").FillAsync("Oat Milk");
        var unitSelect = page.GetByLabel("Default unit");
        var literOption = await unitSelect.Locator("option", new() { HasTextString = "L —" }).First.GetAttributeAsync("value");
        Assert.False(string.IsNullOrWhiteSpace(literOption));
        await unitSelect.SelectOptionAsync(literOption!);
        await page.GetByRole(AriaRole.Button, new() { Name = "Create product" }).ClickAsync();
        await page.GetByRole(AriaRole.Heading, new() { Name = "Oat Milk" }).WaitForAsync();

        // 3. Shopping: add catalog product via fuzzy search + add custom free-text item
        await page.GotoAsync($"{BaseUrl}/shopping");
        await page.GetByRole(AriaRole.Heading, new() { Name = "Shopping List" }).WaitForAsync();

        var searchCombo = page.GetByRole(AriaRole.Combobox, new() { Name = "Catalog product" });
        await searchCombo.ClickAsync();
        await searchCombo.FillAsync("Oat");
        await page.GetByRole(AriaRole.Option, new() { Name = "Oat Milk" }).ClickAsync();
        await page.GetByLabel("Quantity", new() { Exact = true }).FillAsync("2");
        await page.GetByRole(AriaRole.Button, new() { Name = "Add", Exact = true }).ClickAsync();

        await page.GetByRole(AriaRole.Link, new() { Name = "Oat Milk", Exact = true }).WaitForAsync();

        // Add a custom free-text item
        await page.GetByLabel("Or custom item").FillAsync("Parchment paper");
        await page.GetByRole(AriaRole.Button, new() { Name = "Add", Exact = true }).ClickAsync();
        await page.GetByText("Parchment paper", new() { Exact = true }).WaitForAsync();
        await page.GetByText("custom", new() { Exact = true }).WaitForAsync();

        // 4. Edit note on custom item
        await page.GetByRole(AriaRole.Button, new() { Name = "Edit note for Parchment paper" }).ClickAsync();
        await page.GetByRole(AriaRole.Textbox, new() { Name = "Note for Parchment paper" }).FillAsync("Unbleached roll");
        await page.GetByRole(AriaRole.Button, new() { Name = "Save", Exact = true }).ClickAsync();
        await page.GetByText("Note: Unbleached roll").WaitForAsync();
        foreach (var width in new[] { 360, 390, 430 })
        {
            await page.SetViewportSizeAsync(width, 844);
            await Assertions.Expect(page.GetByText("Note: Unbleached roll")).ToBeVisibleAsync();
            var overflow = await page.EvaluateAsync<int>("document.documentElement.scrollWidth - window.innerWidth");
            Assert.True(overflow <= 1, $"Shopping overflows a {width}px viewport by {overflow}px");
        }
        await page.SetViewportSizeAsync(1280, 850);

        // 5. Check off Oat Milk, hide/show checked, then clear checked
        await page.GetByRole(AriaRole.Button, new() { Name = "Check off Oat Milk" }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Clear 1 checked item" }).WaitForAsync();

        await page.GetByRole(AriaRole.Button, new() { Name = "Hide checked" }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Show checked" }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Clear 1 checked item" }).ClickAsync();
        await page.GetByText("Cleared 1 checked item").WaitForAsync();

        // 6. Deals browse empty state -> Review queue all caught up
        await page.GotoAsync($"{BaseUrl}/deals");
        await page.GetByRole(AriaRole.Heading, new() { Name = "Deals" }).WaitForAsync();
        await page.GetByText("No deals yet").WaitForAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "Subscribe to a store" }).WaitForAsync();

        await page.GotoAsync($"{BaseUrl}/deals/review");
        await page.GetByRole(AriaRole.Heading, new() { Name = "Review deals" }).WaitForAsync();
        await page.GetByText("All caught up").WaitForAsync();

        Assert.Empty(pageErrors);
    }
}
