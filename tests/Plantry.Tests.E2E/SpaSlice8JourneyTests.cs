using Microsoft.Playwright;
using Plantry.Tests.E2E.Infrastructure;
using Xunit;
using static Microsoft.Playwright.Assertions;

namespace Plantry.Tests.E2E;

[Trait("Category", "E2E")]
[Collection(nameof(AppHostCollection))]
public sealed class SpaSlice8JourneyTests(AppHostFixture appHost)
{
    [Fact]
    public async Task Plan_shop_clear_move_and_cook_return_to_the_selected_week()
    {
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new() { Headless = true });
        await using var context = await browser.NewContextAsync(new() { IgnoreHTTPSErrors = true });
        var page = await context.NewPageAsync();
        var errors = new List<string>();
        page.PageError += (_, error) => errors.Add(error);
        var suffix = Guid.NewGuid().ToString("N")[..8];
        await page.GotoAsync($"{appHost.BaseUrl}/app/register");
        await page.GetByLabel("Household name").FillAsync($"Planner {suffix}");
        await page.GetByLabel("Your name").FillAsync("Taylor");
        await page.GetByLabel("Email").FillAsync($"planner-{suffix}@test.local");
        await page.GetByLabel("Password (at least 8 characters)").FillAsync("testpass1");
        await Button("Create household").ClickAsync();
        await page.WaitForURLAsync("**/app/today");

        await page.GotoAsync($"{appHost.BaseUrl}/app/recipes");
        await Link("New recipe").ClickAsync();
        await page.GetByLabel("Recipe name").FillAsync("Tomato sauce");
        await page.GetByLabel("Servings", new() { Exact = true }).FillAsync("2");
        await Button("Create product").ClickAsync();
        await page.GetByLabel("Product name").FillAsync("Tomato");
        await SelectAsync("Stock unit", "ea");
        await Button("Save recipe").ClickAsync();
        await Expect(Link("Edit recipe")).ToBeVisibleAsync();

        await page.GotoAsync($"{appHost.BaseUrl}/app/meal-plan");
        await Button("Previous week").ClickAsync();
        await page.WaitForURLAsync("**/app/meal-plan?week=*");
        var selectedWeek = page.Url;
        await Expect(Button("Shop for week")).ToBeDisabledAsync();
        await Expect(page.GetByText("Plan insights")).ToHaveCountAsync(0);
        await AddRecipeAsync();
        await page.ReloadAsync();
        await Expect(Link("Tomato sauce")).ToBeVisibleAsync();
        await Button("Shop for week").ClickAsync();
        await Expect(Link("View shopping list")).ToBeVisibleAsync();
        await Button("Clear").ClickAsync();
        await Expect(Link("Tomato sauce")).ToHaveCountAsync(0);
        await Expect(Button("Shop for week")).ToBeDisabledAsync();
        await Expect(Link("View shopping list")).ToHaveCountAsync(0);
        await page.ReloadAsync();
        await Expect(Button("Shop for week")).ToBeDisabledAsync();
        await AddRecipeAsync();
        await Button("Move").ClickAsync();
        var dialog = page.GetByRole(AriaRole.Dialog);
        await dialog.GetByRole(AriaRole.Button).Last.ClickAsync();
        await Expect(dialog).ToHaveCountAsync(0);
        await Expect(page.GetByRole(AriaRole.Region).Last.GetByText("Tomato sauce")).ToBeVisibleAsync();
        await Link("Cook").ClickAsync();
        await Button("Skip").ClickAsync();
        await Button("Confirm cook").ClickAsync();
        await page.WaitForURLAsync(selectedWeek);
        await Expect(page.GetByText("Cooked", new() { Exact = false }).First).ToBeVisibleAsync();
        await Expect(Button("Shop for week")).ToBeDisabledAsync();
        // A count unit rejects fractions. The failed submission must leave the editor open.
        await Button("Add another meal").ClickAsync();
        await page.GetByLabel("Search recipes and products").FillAsync("Tomato");
        await page.GetByRole(AriaRole.Button, new() { Name = "Tomato Product" }).ClickAsync();
        var amount = page.GetByLabel("Quantity", new() { Exact = true });
        await amount.FillAsync("1.5");
        await Button("Save meal").ClickAsync();
        await Expect(dialog.GetByRole(AriaRole.Alert).First).ToContainTextAsync("whole numbers");
        await amount.FillAsync("2");
        await Button("Save meal").ClickAsync();
        await Expect(dialog).ToHaveCountAsync(0);
        await Expect(Button("Eat")).ToBeVisibleAsync();
        await Expect(Button("Shop for week")).ToBeEnabledAsync();
        await Button("Tune").ClickAsync();
        await page.GetByLabel("Week budget").FillAsync("123");
        await Button("Save settings").ClickAsync();
        await Expect(dialog).ToHaveCountAsync(0);
        await page.ReloadAsync();
        await Expect(page.GetByText("123.00", new() { Exact = false })).ToBeVisibleAsync();
        await Expect(Button("Eat")).ToBeVisibleAsync();
        Assert.Empty(errors);

        async Task AddRecipeAsync()
        {
            await Button("Add meal").First.ClickAsync();
            await page.GetByLabel("Search recipes and products").FillAsync("Tomato");
            await page.GetByRole(AriaRole.Button, new() { Name = "Tomato sauce" }).ClickAsync();
            await page.GetByLabel("Servings", new() { Exact = true }).FillAsync("1");
            await Button("Save meal").ClickAsync();
            await Expect(Link("Tomato sauce")).ToBeVisibleAsync();
            await Expect(Button("Shop for week")).ToBeEnabledAsync();
        }

        ILocator Link(string name) => page.GetByRole(AriaRole.Link, new() { Name = name, Exact = true });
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
