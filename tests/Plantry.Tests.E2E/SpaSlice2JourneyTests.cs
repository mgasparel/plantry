using Microsoft.Playwright;
using Plantry.Tests.E2E.Infrastructure;
using Xunit;

namespace Plantry.Tests.E2E;

/// <summary>
/// L5 E2E journey (Playwright) for ADR-025 SPA Slice 2 (Tidy Up, Catalog &amp; Settings):
/// exercises real Postgres + RLS persistence across Tidy Up, Catalog (Units, Categories, Locations,
/// Product Create &amp; Detail incl. Expiry policy, SKU, Conversion), and Settings (Currency, Expiry, AI,
/// Tags → Dietary Preferences, Meal Slots, Meal Planning, Pantry, Members invites, Stores &amp; Deals).
/// </summary>
[Trait("Category", "E2E")]
[Collection(nameof(AppHostCollection))]
public sealed class SpaSlice2JourneyTests(AppHostFixture appHost) : IAsyncLifetime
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

    [Fact(DisplayName = "SPA Slice 2: Tidy Up, Catalog CRUD + Product Detail, and Settings end-to-end")]
    public async Task Spa_TidyUp_Catalog_And_Settings_EndToEnd()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var householdName = $"Slice2 House {suffix}";
        var email = $"slice2-{suffix}@test.local";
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

        // 1. Register a new household
        await page.GotoAsync($"{BaseUrl}/register");
        await page.GetByLabel("Household name").FillAsync(householdName);
        await page.GetByLabel("Your name").FillAsync("Jordan");
        await page.GetByLabel("Email").FillAsync(email);
        await page.GetByLabel("Password (at least 8 characters)").FillAsync(password);
        await page.GetByRole(AriaRole.Button, new() { Name = "Create household" }).ClickAsync();
        await page.WaitForURLAsync("**/today");

        // 2. Tidy Up renders clean "All tidy" state on fresh household
        await page.GotoAsync($"{BaseUrl}/tidy-up");
        await page.GetByRole(AriaRole.Heading, new() { Name = "All tidy" }).WaitForAsync();

        // 3. Catalog: Locations
        await page.GotoAsync($"{BaseUrl}/catalog/locations");
        await page.GetByLabel("Name").FillAsync("Garage Freezer");
        await page.GetByLabel("Type").SelectOptionAsync("Frozen");
        await page.GetByRole(AriaRole.Button, new() { Name = "Add location" }).ClickAsync();
        await page.GetByText("Garage Freezer").WaitForAsync();

        // 4. Catalog: Categories + sort guard
        await page.GotoAsync($"{BaseUrl}/catalog/categories");
        await page.GetByLabel("Name").FillAsync("Baking Supplies");
        await page.GetByLabel("Default expiry (days)").FillAsync("180");
        await page.GetByRole(AriaRole.Button, new() { Name = "Add category" }).ClickAsync();
        await page.GetByText("Baking Supplies").WaitForAsync();
        await page.GetByLabel("Sort").SelectOptionAsync("name");
        await page.GetByText("Drag reordering is disabled in sorted views").WaitForAsync();

        // 5. Catalog: Units (Count forces factor 1 + PATCH display style)
        await page.GotoAsync($"{BaseUrl}/catalog/units");
        await page.GetByLabel("Code").FillAsync("jar");
        await page.GetByLabel("Full name").FillAsync("Jar");
        await page.GetByLabel("Dimension").SelectOptionAsync("Count");
        await page.GetByRole(AriaRole.Button, new() { Name = "Add unit" }).ClickAsync();
        await page.GetByText("Jar", new() { Exact = true }).WaitForAsync();

        // 6. Catalog: Create Product -> Product Detail (expiry policy, SKU, conversion)
        await page.GotoAsync($"{BaseUrl}/catalog/products/create");
        await page.GetByLabel("Name").FillAsync("Rolled Oats");
        var unitSelect = page.GetByLabel("Default unit");
        var gramOptionValue = await unitSelect.Locator("option", new() { HasTextString = "g —" }).First.GetAttributeAsync("value");
        Assert.False(string.IsNullOrWhiteSpace(gramOptionValue));
        await unitSelect.SelectOptionAsync(gramOptionValue!);
        await page.GetByLabel("Category").SelectOptionAsync(new SelectOptionValue { Label = "Baking Supplies" });
        await page.GetByRole(AriaRole.Button, new() { Name = "Create product" }).ClickAsync();

        await page.WaitForURLAsync("**/catalog/products/*");
        await page.GetByRole(AriaRole.Heading, new() { Name = "Rolled Oats" }).WaitForAsync();

        // Set freezing policy to Never and save
        await page.GetByRole(AriaRole.Radiogroup, new() { Name = "Expiry after freezing" })
            .GetByRole(AriaRole.Radio, new() { Name = "Never" }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Save product" }).ClickAsync();
        await page.GetByText("Product updated.").WaitForAsync();

        // Add SKU
        await page.GetByLabel("SKU label").FillAsync("Bulk 2kg Bag");
        await page.GetByRole(AriaRole.Button, new() { Name = "Add SKU" }).ClickAsync();
        await page.GetByText("Bulk 2kg Bag").WaitForAsync();

        // Add Conversion (1 jar = 500 g)
        var convFromSelect = page.GetByLabel("1 from unit");
        var jarOptionValue = await convFromSelect.Locator("option", new() { HasTextString = "jar —" }).First.GetAttributeAsync("value");
        Assert.False(string.IsNullOrWhiteSpace(jarOptionValue));
        await convFromSelect.SelectOptionAsync(jarOptionValue!);
        await page.GetByLabel("Equals").FillAsync("500");
        await page.GetByLabel("To unit").SelectOptionAsync(gramOptionValue!);
        await page.GetByRole(AriaRole.Button, new() { Name = "Add conversion" }).ClickAsync();
        await page.GetByText("1 jar = 500 g").WaitForAsync();

        // 7. Settings: Currency, Expiry, AI, Pantry, Meal Planning
        await page.GotoAsync($"{BaseUrl}/settings/currency");
        await page.GetByLabel("Household currency").SelectOptionAsync("CAD");
        await page.GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();
        await page.GetByText("Setting saved", new() { Exact = true }).WaitForAsync();
        await page.ReloadAsync();
        Assert.Equal("CAD", await page.GetByLabel("Household currency").InputValueAsync());

        await page.GotoAsync($"{BaseUrl}/settings/expiry");
        await page.GetByLabel("Default due-days after freezing").FillAsync("120");
        await page.GetByLabel("Default due-days after thawing").FillAsync("5");
        await page.GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();
        await page.GetByText("Setting saved", new() { Exact = true }).WaitForAsync();

        await page.GotoAsync($"{BaseUrl}/settings/ai");
        await page.GetByRole(AriaRole.Radio, new() { Name = "Off" }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();
        await page.GetByText("Setting saved", new() { Exact = true }).WaitForAsync();

        await page.GotoAsync($"{BaseUrl}/settings/pantry");
        await page.GetByLabel("Show items as expiring soon within (days)").FillAsync("10");
        await page.GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();
        await page.GetByText("Setting saved", new() { Exact = true }).WaitForAsync();

        await page.GotoAsync($"{BaseUrl}/settings/meal-planning");
        await page.GetByLabel("Weekly budget (CAD)").FillAsync("150");
        await page.GetByRole(AriaRole.Button, new() { Name = "Save defaults" }).ClickAsync();
        await page.GetByText("Defaults saved", new() { Exact = true }).WaitForAsync();

        // 8. Settings: Tags -> Preferences
        await page.GotoAsync($"{BaseUrl}/settings/tags");
        await page.GetByLabel("Add tag").FillAsync("Mediterranean");
        await page.GetByLabel("Category", new() { Exact = true }).SelectOptionAsync("Cuisine");
        await page.GetByRole(AriaRole.Button, new() { Name = "Add tag" }).ClickAsync();
        await page.GetByLabel("Tag name for Mediterranean").WaitForAsync();

        await page.GotoAsync($"{BaseUrl}/settings/preferences");
        await page.GetByRole(AriaRole.Radiogroup, new() { Name = "Stance for Mediterranean" })
            .GetByRole(AriaRole.Radio, new() { Name = "Preferred" }).ClickAsync();
        await page.GetByText("1 of").WaitForAsync();
        await page.ReloadAsync();
        var stance = page.GetByRole(AriaRole.Radiogroup, new() { Name = "Stance for Mediterranean" });
        await Assertions.Expect(stance.GetByRole(AriaRole.Radio, new() { Name = "Preferred" })).ToHaveAttributeAsync("aria-checked", "true");
        await stance.GetByRole(AriaRole.Radio, new() { Name = "Restricted" }).ClickAsync();
        await Assertions.Expect(stance.GetByRole(AriaRole.Radio, new() { Name = "Restricted" })).ToHaveAttributeAsync("aria-checked", "true");
        await page.GetByRole(AriaRole.Button, new() { Name = "Reset to neutral" }).ClickAsync();
        await page.GetByText("0 of").WaitForAsync();

        // 9. Settings: Meal Slots
        await page.GotoAsync($"{BaseUrl}/settings/meal-slots");
        await page.GetByLabel("Add a meal slot").FillAsync("Afternoon Tea");
        await page.GetByRole(AriaRole.Button, new() { Name = "Create" }).ClickAsync();
        var slot = page.GetByLabel("Slot label for Afternoon Tea");
        await slot.FillAsync("Afternoon snack");
        await slot.BlurAsync();
        await page.GetByLabel("Slot label for Afternoon snack").WaitForAsync();
        await page.ReloadAsync();
        await Assertions.Expect(page.GetByLabel("Slot label for Afternoon snack")).ToHaveValueAsync("Afternoon snack");
        await page.GotoAsync($"{BaseUrl}/meal-plan");
        await page.GetByText("Afternoon snack", new() { Exact = true }).First.WaitForAsync();

        // 10. Settings: Members invite + revoke
        await page.GotoAsync($"{BaseUrl}/settings/members");
        await page.GetByLabel("Email address").FillAsync($"partner-{suffix}@test.local");
        await page.GetByRole(AriaRole.Button, new() { Name = "Invite member" }).ClickAsync();
        var joinLinkInput = page.GetByLabel($"Join link for partner-{suffix}@test.local");
        await joinLinkInput.WaitForAsync();
        Assert.Contains("/join?token=", await joinLinkInput.InputValueAsync());
        await page.GetByRole(AriaRole.Button, new() { Name = "Revoke" }).ClickAsync();
        await page.GetByText("No pending invites.").WaitForAsync();

        // 11. Settings: Stores & Deals (stub flyer source enabled in AppHostFixture)
        await page.GotoAsync($"{BaseUrl}/settings/stores");
        await page.GetByLabel("Postal code").FillAsync("K1A 0B1");
        await page.GetByRole(AriaRole.Button, new() { Name = "Search" }).ClickAsync();
        var subscribeBtn = page.GetByRole(AriaRole.Button, new() { Name = "Subscribe" }).First;
        await subscribeBtn.WaitForAsync();
        await subscribeBtn.ClickAsync();
        await page.GetByText("Not pulled yet").WaitForAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Pause" }).First.ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Resume" }).First.WaitForAsync();

        Assert.Empty(pageErrors);
    }
}
