using Microsoft.Playwright;
using Plantry.Tests.E2E.Infrastructure;
using Xunit;
using static Microsoft.Playwright.Assertions;

namespace Plantry.Tests.E2E;

[Trait("Category", "E2E")]
[Collection(nameof(AppHostCollection))]
public sealed class SpaSlice6JourneyTests(AppHostFixture appHost)
{
    [Fact]
    public async Task Receipt_review_reuses_a_staged_product_and_manual_amendment_links_back_to_history()
    {
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new() { Headless = true });
        await using var context = await browser.NewContextAsync(new() { IgnoreHTTPSErrors = true });
        var page = await context.NewPageAsync();
        var errors = new List<string>();
        page.PageError += (_, error) => errors.Add(error);
        var suffix = Guid.NewGuid().ToString("N")[..8];
        await page.GotoAsync($"{appHost.BaseUrl}/app/register");
        await page.GetByLabel("Household name").FillAsync($"Intake {suffix}");
        await page.GetByLabel("Your name").FillAsync("Taylor");
        await page.GetByLabel("Email").FillAsync($"intake-{suffix}@test.local");
        await page.GetByLabel("Password (at least 8 characters)").FillAsync("testpass1");
        await Button("Create household").ClickAsync();
        await page.WaitForURLAsync("**/app/today");

        await page.GotoAsync($"{appHost.BaseUrl}/app/intake/upload");
        await Button("Use sample receipt").ClickAsync();
        await page.WaitForURLAsync("**/app/intake/review/*");
        await Button("Edit receipt").ClickAsync();
        await page.GetByLabel("Purchase date").FillAsync("2026-06-18");
        await Button("Save header").ClickAsync();
        await page.GetByRole(AriaRole.Radio, new() { Name = "New product" }).ClickAsync();
        await page.GetByLabel("Product name").FillAsync("Granola bars");
        await SelectAsync("Default unit", "ea —");
        await SelectAsync("Default location", "Fridge");
        await Button("Confirm").ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Granola bars New in this review" }).ClickAsync();
        // The staged product's default must not silently assign the second lot's location.
        await Expect(page.GetByRole(AriaRole.Combobox, new() { Name = "Location", Exact = true })).ToHaveValueAsync("");
        await Expect(Button("Confirm")).ToBeDisabledAsync();
        await SelectAsync("Location", "Fridge");
        await Button("Confirm").ClickAsync();
        await Button("Add to pantry").ClickAsync();
        await page.WaitForURLAsync("**/app/intake/done/*");
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Receipt added" })).ToBeVisibleAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "View intake" }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Link, new() { Name = "Granola bars" })).ToHaveCountAsync(2);

        await page.GotoAsync($"{appHost.BaseUrl}/app/intake/manual");
        await page.GetByLabel("Store", new() { Exact = true }).FillAsync("Corner Bakery");
        await Button("+ Add line").ClickAsync();
        await Button("Granola bars").ClickAsync();
        await page.GetByLabel("Quantity", new() { Exact = true }).FillAsync("2");
        await page.GetByLabel("Price", new() { Exact = true }).FillAsync("5.99");
        await Button("Save line").ClickAsync();
        await Button("Log purchase").ClickAsync();
        await page.WaitForURLAsync("**/app/intake/session/*");
        var manualUrl = page.Url;
        await page.GetByRole(AriaRole.Link, new() { Name = "Granola bars" }).ClickAsync();
        await page.WaitForURLAsync("**/app/pantry/products/*");
        var row = page.GetByRole(AriaRole.Row).Filter(new() { Has = page.Locator("a[href*='" + new Uri(manualUrl).AbsolutePath + "']") });
        await row.GetByRole(AriaRole.Button, new() { Name = "Amend" }).ClickAsync();
        await page.GetByLabel("Corrected quantity").FillAsync("3");
        await Button("Save fix").ClickAsync();
        await Expect(page.GetByRole(AriaRole.Dialog)).ToHaveCountAsync(0);
        await row.GetByRole(AriaRole.Link).First.ClickAsync();
        await page.WaitForURLAsync(manualUrl + "#line-*");
        var anchored = page.Locator("tr" + new Uri(page.Url).Fragment);
        await Expect(anchored).ToContainTextAsync("3 ea");
        await Expect(anchored.Locator("del")).ToHaveTextAsync("2 ea");
        await page.GetByRole(AriaRole.Link, new() { Name = "Intake history" }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Link, new() { Name = "Corner Bakery" })).ToBeVisibleAsync();
        Assert.Empty(errors);

        ILocator Button(string name) => page.GetByRole(AriaRole.Button, new() { Name = name, Exact = true });

        async Task SelectAsync(string label, string option)
        {
            var select = page.GetByRole(AriaRole.Combobox, new() { Name = label, Exact = true });
            await Expect(select).ToBeVisibleAsync();
            Assert.Contains(option, await select.InnerTextAsync());
            var value = await select.Locator("option", new() { HasTextString = option }).First.GetAttributeAsync("value");
            await select.SelectOptionAsync(value!);
        }
    }
}
