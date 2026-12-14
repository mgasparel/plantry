using Microsoft.Playwright;
using Plantry.Tests.E2E.Infrastructure;
using Xunit;

namespace Plantry.Tests.E2E;

/// <summary>
/// L5 E2E journey (Playwright) for ADR-025 SPA Slice 3 (Today &amp; Pantry + Product Detail):
/// exercises cold-start Today -> Pantry Everything/In-stock + Add Stock -> Today Expiring Soon
/// deep-link -> Pantry Product Detail (vitals, threshold, price, consume + auto-open, Move
/// freeze/split preview, discard, and history) against real Postgres + RLS + Chromium.
/// </summary>
[Trait("Category", "E2E")]
[Collection(nameof(AppHostCollection))]
public sealed class SpaSlice3JourneyTests(AppHostFixture appHost) : IAsyncLifetime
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

    [Fact(DisplayName = "SPA Slice 3: Today cold-start -> Pantry add stock -> Today deep-link -> Product Detail consume, move/freeze split, price, threshold & discard")]
    public async Task Spa_Today_And_Pantry_EndToEnd()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var householdName = $"Slice3 House {suffix}";
        var email = $"slice3-{suffix}@test.local";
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
        page.Dialog += (_, dialog) => _ = dialog.AcceptAsync();

        // 1. Register -> lands on /today cold-start hero
        await page.GotoAsync($"{BaseUrl}/register");
        await page.GetByLabel("Household name").FillAsync(householdName);
        await page.GetByLabel("Your name").FillAsync("Sam");
        await page.GetByLabel("Email").FillAsync(email);
        await page.GetByLabel("Password (at least 8 characters)").FillAsync(password);
        await page.GetByRole(AriaRole.Button, new() { Name = "Create household" }).ClickAsync();
        await page.WaitForURLAsync("**/today");
        await page.GetByRole(AriaRole.Heading, new() { Name = "Welcome to Plantry." }).WaitForAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "Stock your pantry" }).ClickAsync();
        await page.WaitForURLAsync("**/pantry/take-stock");
        await page.GoBackAsync();
        await page.WaitForURLAsync("**/today");

        // 2. Create a product ("Chicken Breast") via SPA Catalog
        await page.GotoAsync($"{BaseUrl}/catalog/products/create");
        await page.GetByLabel("Name").FillAsync("Chicken Breast");
        var unitSelect = page.GetByLabel("Default unit");
        var gramOptionValue = await unitSelect.Locator("option", new() { HasTextString = "g —" }).First.GetAttributeAsync("value");
        Assert.False(string.IsNullOrWhiteSpace(gramOptionValue));
        await unitSelect.SelectOptionAsync(gramOptionValue!);
        await page.GetByRole(AriaRole.Button, new() { Name = "Create product" }).ClickAsync();
        await page.GetByRole(AriaRole.Heading, new() { Name = "Chicken Breast" }).WaitForAsync();

        // 3. Pantry: switch to Everything scope -> see Chicken Breast ("Not stocked") -> Add stock expiring tomorrow
        var all = page.GetByRole(AriaRole.Radio, new() { Name = "Everything" });
        var inStock = page.GetByRole(AriaRole.Radio, new() { Name = "In stock", Exact = true });
        var chicken = page.GetByRole(AriaRole.Link, new() { Name = "Chicken Breast", Exact = true });
        await page.GotoAsync($"{BaseUrl}/Pantry/Index?Scope=Everything");
        await Assertions.Expect(all).ToHaveAttributeAsync("aria-checked", "true");
        await chicken.WaitForAsync();
        await inStock.ClickAsync();
        await page.GetByText("Nothing here yet").WaitForAsync();
        await Assertions.Expect(chicken).ToHaveCountAsync(0);
        await page.GoBackAsync();
        await chicken.WaitForAsync();
        await page.GotoAsync($"{BaseUrl}/Pantry?scope=unknown");
        await Assertions.Expect(inStock).ToHaveAttributeAsync("aria-checked", "true");
        await page.GetByText("Nothing here yet").WaitForAsync();
        await Assertions.Expect(chicken).ToHaveCountAsync(0);
        await all.ClickAsync();
        await page.WaitForURLAsync("**/Pantry?scope=everything");
        await page.ReloadAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "Chicken Breast", Exact = true }).WaitForAsync();
        await page.GetByText("Not stocked").First.WaitForAsync();

        await page.GetByRole(AriaRole.Button, new() { Name = "Add stock" }).ClickAsync();
        var addDialog = page.GetByRole(AriaRole.Dialog, new() { Name = "Add stock" });
        var productCombo = addDialog.GetByRole(AriaRole.Combobox, new() { Name = "Product" });
        await productCombo.ClickAsync();
        await productCombo.FillAsync("Chicken Breast");
        await addDialog.GetByRole(AriaRole.Option, new() { Name = "Chicken Breast" }).ClickAsync();
        await addDialog.GetByLabel("Quantity").FillAsync("1000");

        var addLocSelect = addDialog.GetByLabel("Location");
        var fridgeVal = await addLocSelect.Locator("option", new() { HasTextString = "Fridge" }).First.GetAttributeAsync("value");
        Assert.False(string.IsNullOrWhiteSpace(fridgeVal));
        await addLocSelect.SelectOptionAsync(fridgeVal!);

        var tomorrow = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(1)).ToString("yyyy-MM-dd");
        await addDialog.GetByLabel("Expiry date (optional)").FillAsync(tomorrow);
        await addDialog.GetByRole(AriaRole.Button, new() { Name = "Add stock" }).ClickAsync();

        await page.GetByRole(AriaRole.Radio, new() { Name = "In stock" }).ClickAsync();
        await page.GetByText("1000 g").WaitForAsync();

        // 4. Today: cold start is gone; Expiring Soon shows Chicken Breast and deep-links into SPA Pantry Detail
        await page.GotoAsync($"{BaseUrl}/today");
        await page.GetByText("Expiring soon").WaitForAsync();
        await Assertions.Expect(page.GetByText("Stock your pantry")).ToHaveCountAsync(0);
        await page.GetByRole(AriaRole.Link, new() { Name = "Chicken Breast" }).ClickAsync();
        await page.WaitForURLAsync("**/pantry/products/*");
        await page.GetByRole(AriaRole.Heading, new() { Name = "Chicken Breast" }).WaitForAsync();

        // 5. Set low-stock alert -> 400 g
        await page.GetByRole(AriaRole.Button, new() { Name = "Set alert ›" }).ClickAsync();
        await page.GetByLabel("Alert below (g)").FillAsync("400");
        await page.GetByRole(AriaRole.Button, new() { Name = "Save alert" }).ClickAsync();
        await page.GetByText("Below 400 g").WaitForAsync();

        // 6. Set manual price -> $12.99 for 1000 g
        await page.GetByRole(AriaRole.Button, new() { Name = "Set price ›" }).ClickAsync();
        var priceDialog = page.GetByRole(AriaRole.Dialog, new() { Name = "Set price estimate" });
        await priceDialog.GetByLabel("Price", new() { Exact = true }).FillAsync("12.99");
        await priceDialog.GetByLabel("For quantity", new() { Exact = true }).FillAsync("1000");
        await priceDialog.GetByRole(AriaRole.Button, new() { Name = "Save price" }).ClickAsync();
        await page.GetByText("$12.99 for 1000 g").WaitForAsync();

        // 7. Consume 200 g -> 800 g remaining + auto-opened
        await page.GetByRole(AriaRole.Button, new() { Name = "Consume" }).ClickAsync();
        var consumeDialog = page.GetByRole(AriaRole.Dialog, new() { Name = "Use or discard stock" });
        await consumeDialog.GetByLabel("Amount", new() { Exact = true }).FillAsync("200");
        await consumeDialog.GetByRole(AriaRole.Button, new() { Name = "Confirm" }).ClickAsync();
        await page.GetByText("800 g").First.WaitForAsync();
        await page.GetByText("Open", new() { Exact = true }).WaitForAsync();

        // 8. Move 300 g -> Freezer (split lot + live Freeze preview)
        await page.GetByRole(AriaRole.Button, new() { Name = "Move" }).First.ClickAsync();
        var moveDialog = page.GetByRole(AriaRole.Dialog, new() { Name = "Move stock" });
        await moveDialog.GetByText("Effect preview").WaitForAsync();
        await moveDialog.GetByLabel("Quantity (g)", new() { Exact = true }).FillAsync("300");
        await moveDialog.GetByRole(AriaRole.Button, new() { Name = "Freeze 300 g → Freezer" }).ClickAsync();

        await page.GetByText("2 lots", new() { Exact = true }).WaitForAsync();
        await page.GetByText("500 g").First.WaitForAsync();
        await page.GetByText("300 g").First.WaitForAsync();

        // 9. Discard one lot -> History records Discarded
        await page.GetByRole(AriaRole.Button, new() { Name = "Discard" }).Last.ClickAsync();
        await page.GetByText("1 lot", new() { Exact = true }).WaitForAsync();
        await page.GetByText("Discarded", new() { Exact = true }).First.WaitForAsync();

        Assert.Empty(pageErrors);
    }
}
