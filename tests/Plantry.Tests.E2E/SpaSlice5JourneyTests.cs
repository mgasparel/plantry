using System.Text.Json;
using Microsoft.Playwright;
using Plantry.Tests.E2E.Infrastructure;
using Xunit;

namespace Plantry.Tests.E2E;

/// <summary>
/// L5 E2E journey (Playwright) for ADR-025 SPA Slice 5 (Take Stock):
/// exercises Take Stock index -> No location filing -> Location walk -> inline create product with
/// explicit Default Location (Bug 2 fix) -> adjust &amp; save -> freshness "Counted today" -> lot-only
/// expiry edit updating freshness (Bug 1 fix) against real Postgres + RLS + Chromium.
/// </summary>
[Trait("Category", "E2E")]
[Collection(nameof(AppHostCollection))]
public sealed class SpaSlice5JourneyTests(AppHostFixture appHost) : IAsyncLifetime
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

    [Fact(DisplayName = "SPA Slice 5: Take Stock index -> No-location filing -> Walk inline create with defaultLocationId -> Lot-only save freshness")]
    public async Task Spa_TakeStock_EndToEnd()
    {
        await using var ctx = await _browser.NewContextAsync(new BrowserNewContextOptions
        {
            IgnoreHTTPSErrors = true,
            ViewportSize = new ViewportSize { Width = 1280, Height = 850 },
        });
        var page = await ctx.NewPageAsync();
        page.SetDefaultTimeout((float)TimeSpan.FromMinutes(1).TotalMilliseconds);

        var pageErrors = new List<string>();
        page.PageError += (_, msg) => pageErrors.Add(msg);

        // 1. Register -> lands on /app/today
        await RegisterHouseholdAsync(page);

        // 2. Create an unfiled tracked product ("Maple Syrup") without default location
        await page.GotoAsync($"{BaseUrl}/app/catalog/products/create");
        await page.GetByLabel("Name").FillAsync("Maple Syrup");
        var unitSelect = page.GetByLabel("Default unit");
        var mlOption = await unitSelect.Locator("option", new() { HasTextString = "mL —" }).First.GetAttributeAsync("value");
        Assert.False(string.IsNullOrWhiteSpace(mlOption));
        await unitSelect.SelectOptionAsync(mlOption!);
        await page.GetByRole(AriaRole.Button, new() { Name = "Create product" }).ClickAsync();
        await page.GetByRole(AriaRole.Heading, new() { Name = "Maple Syrup" }).WaitForAsync();

        // 3. Take Stock Index -> No location card appears -> file Maple Syrup into Fridge with 250 mL
        await page.GotoAsync($"{BaseUrl}/app/pantry/take-stock");
        await page.GetByRole(AriaRole.Heading, new() { Name = "Walk your kitchen" }).WaitForAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "No location" }).ClickAsync();
        await page.WaitForURLAsync("**/app/pantry/take-stock/no-location");
        await page.GetByText("Maple Syrup").WaitForAsync();

        var locSelect = page.GetByLabel("Location for Maple Syrup");
        var fridgeVal = await locSelect.Locator("option", new() { HasTextString = "Fridge" }).First.GetAttributeAsync("value");
        Assert.False(string.IsNullOrWhiteSpace(fridgeVal));
        await locSelect.SelectOptionAsync(fridgeVal!);
        await page.GetByLabel("Count for Maple Syrup", new() { Exact = true }).FillAsync("250");
        await page.GetByRole(AriaRole.Button, new() { Name = "File", Exact = true }).ClickAsync();
        await page.GetByText("Everything's filed").WaitForAsync();

        // 4. Walk Fridge -> see Maple Syrup (250 mL on record)
        await page.GetByRole(AriaRole.Link, new() { Name = "← Locations" }).ClickAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "Fridge" }).ClickAsync();
        await page.WaitForURLAsync("**/app/pantry/take-stock/walk/*");
        await page.GetByText("Maple Syrup").WaitForAsync();
        await page.GetByText("250 mL on record").WaitForAsync();

        // 5. Lot-only expiry adjustment on Maple Syrup -> Save -> Bug 1 fix updates freshness to "Counted today"
        await page.GetByRole(AriaRole.Button, new() { Name = "Maple Syrup 250 mL on record" }).ClickAsync();
        var adjuster = page.GetByRole(AriaRole.Dialog, new() { Name = "Maple Syrup" });
        await adjuster.GetByRole(AriaRole.Button, new() { Name = "Adjust individual lots & expiries" }).ClickAsync();
        var nextMonth = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(30)).ToString("yyyy-MM-dd");
        await adjuster.GetByLabel("Expiry date", new() { Exact = true }).FillAsync(nextMonth);
        await adjuster.GetByRole(AriaRole.Button, new() { Name = "Done", Exact = true }).ClickAsync();

        await page.GetByText("Lot edits ready").WaitForAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Save", Exact = true }).ClickAsync();
        await page.GetByText("Counted today").WaitForAsync();

        // 6. Inline create a new product with explicit Default Location = Pantry (Bug 2 fix)
        await page.GetByRole(AriaRole.Button, new() { Name = "+ Add item" }).ClickAsync();
        var addDialog = page.GetByRole(AriaRole.Dialog, new() { Name = "Add item to Fridge" });
        await addDialog.GetByRole(AriaRole.Radio, new() { Name = "Create new product" }).ClickAsync();
        await addDialog.GetByLabel("Product name").FillAsync("Soy Sauce");
        var defaultLocPicker = addDialog.GetByLabel("Default location (optional)");
        var pantryVal = await defaultLocPicker.Locator("option", new() { HasTextString = "Pantry" }).First.GetAttributeAsync("value");
        Assert.False(string.IsNullOrWhiteSpace(pantryVal));
        await defaultLocPicker.SelectOptionAsync(pantryVal!);
        await addDialog.GetByLabel("Opening count").FillAsync("1");
        var created = await page.RunAndWaitForResponseAsync(
            () => addDialog.GetByRole(AriaRole.Button, new() { Name = "Create & add" }).ClickAsync(),
            response => response.Url.EndsWith($"/take-stock/locations/{fridgeVal}/items", StringComparison.OrdinalIgnoreCase));
        await page.GetByText("Soy Sauce").WaitForAsync();

        using var item = JsonDocument.Parse(await created.TextAsync());
        var id = item.RootElement.GetProperty("productId").GetGuid();
        var product = await page.APIRequest.GetAsync($"{BaseUrl}/api/v1/catalog/products/{id}");
        Assert.True(product.Ok);
        using var detail = JsonDocument.Parse(await product.TextAsync());
        Assert.Equal(Guid.Parse(pantryVal!), detail.RootElement.GetProperty("defaultLocationId").GetGuid());

        await using var other = await _browser.NewContextAsync(new() { IgnoreHTTPSErrors = true });
        var otherPage = await other.NewPageAsync();
        await RegisterHouseholdAsync(otherPage);
        var foreignWalk = await otherPage.APIRequest.GetAsync($"{BaseUrl}/api/v1/take-stock/locations/{fridgeVal}");
        Assert.Equal(404, foreignWalk.Status);
        Assert.Empty(pageErrors);
    }

    private async Task RegisterHouseholdAsync(IPage page)
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        await page.GotoAsync($"{BaseUrl}/app/register");
        await page.GetByLabel("Household name").FillAsync($"Slice5 House {suffix}");
        await page.GetByLabel("Your name").FillAsync("Jordan");
        await page.GetByLabel("Email").FillAsync($"slice5-{suffix}@test.local");
        await page.GetByLabel("Password (at least 8 characters)").FillAsync("testpass1");
        await page.GetByRole(AriaRole.Button, new() { Name = "Create household" }).ClickAsync();
        await page.WaitForURLAsync("**/app/today");
    }
}
