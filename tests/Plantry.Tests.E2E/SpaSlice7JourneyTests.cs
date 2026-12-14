using Microsoft.Playwright;
using Plantry.Tests.E2E.Infrastructure;
using Xunit;
using static Microsoft.Playwright.Assertions;

namespace Plantry.Tests.E2E;

[Trait("Category", "E2E")]
[Collection(nameof(AppHostCollection))]
public sealed class SpaSlice7JourneyTests(AppHostFixture appHost)
{
    [Fact]
    public async Task Author_edit_rate_and_shop_then_cook_a_nested_recipe_with_leftovers()
    {
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new() { Headless = true });
        await using var context = await browser.NewContextAsync(new() { IgnoreHTTPSErrors = true });
        var page = await context.NewPageAsync();
        var errors = new List<string>();
        page.PageError += (_, error) => errors.Add(error);
        var suffix = Guid.NewGuid().ToString("N")[..8];
        await page.GotoAsync($"{appHost.BaseUrl}/register");
        await page.GetByLabel("Household name").FillAsync($"Recipes {suffix}");
        await page.GetByLabel("Your name").FillAsync("Taylor");
        await page.GetByLabel("Email").FillAsync($"recipe-{suffix}@test.local");
        await page.GetByLabel("Password (at least 8 characters)").FillAsync("testpass1");
        await Button("Create household").ClickAsync();
        await page.WaitForURLAsync("**/today");


        await page.GotoAsync($"{appHost.BaseUrl}/recipes");
        await Link("New recipe").ClickAsync();
        await page.GetByLabel("Recipe name").FillAsync("Tomato sauce");
        await page.GetByLabel("Servings", new() { Exact = true }).FillAsync("2");
        await Button("Create product").ClickAsync();
        await page.GetByLabel("Product name").FillAsync("Tomato");
        await SelectAsync("Stock unit", "ea");
        await Button("Save recipe").ClickAsync();
        await Expect(Link("Edit recipe")).ToBeVisibleAsync();
        var sauce = page.Url;
        await Link("Edit recipe").ClickAsync();
        await page.GetByLabel("Source", new() { Exact = true }).FillAsync("Family cookbook");
        await Button("Save recipe").ClickAsync();
        await Expect(page.GetByText("Family cookbook")).ToBeVisibleAsync();
        await Button("Rate 4 stars").ClickAsync();
        await Expect(Button("Clear rating")).ToBeVisibleAsync();
        await Button("Add all").ClickAsync();
        await Expect(Button("Added").First).ToBeDisabledAsync();

        await page.GotoAsync($"{appHost.BaseUrl}/recipes/new");
        await page.GetByLabel("Recipe name").FillAsync("Soup");
        await Button("Include recipe").ClickAsync();
        await page.GetByLabel("Search recipes").FillAsync("Tomato");
        await Button("Tomato sauce · 2 servings").ClickAsync();
        await Button("Save recipe").ClickAsync();
        await Expect(Link("Cook")).ToBeVisibleAsync();
        var soup = page.Url;
        await page.Locator("summary", new() { HasTextString = "Tomato sauce" }).ClickAsync();
        await Expect(Link("View Tomato sauce")).ToBeVisibleAsync();
        var pantry = page.GetByRole(AriaRole.Region, new() { Name = "Pantry match" });
        foreach (var width in new[] { 320, 390 })
        {
            await page.SetViewportSizeAsync(width, 844);
            await Expect(pantry.GetByRole(AriaRole.Progressbar)).ToHaveAttributeAsync("max", "1");
            await page.EvaluateAsync("window.scrollTo(0, 0)");
            await Expect(Link("Cook")).ToBeInViewportAsync();
            Assert.Equal(width, await page.EvaluateAsync<int>("document.documentElement.scrollWidth"));
        }
        await Button("Increase servings").ClickAsync();
        await Expect(pantry.GetByRole(AriaRole.Progressbar)).ToBeVisibleAsync();
        await Expect(Link("View Tomato sauce")).ToBeVisibleAsync();
        await Button("Decrease servings").ClickAsync();
        await page.SetViewportSizeAsync(1280, 900);
        await Link("Cook").ClickAsync();
        var totals = page.GetByRole(AriaRole.Status, new() { Name = "Recipe totals" });
        await Button("Skip all").ClickAsync();
        await Expect(totals.GetByText("0", new() { Exact = true })).ToBeVisibleAsync();
        await Expect(Button("Skip")).ToBeDisabledAsync();
        await Button("Undo").ClickAsync();
        await Expect(totals.GetByText("1", new() { Exact = true })).ToBeVisibleAsync();
        await Button("Skip").ClickAsync();
        await Expect(totals).ToContainTextAsync("skipped");
        await page.GetByLabel("Storing leftovers of Soup").FillAsync("1");
        await Button("3 days").ClickAsync();
        await Expect(page.GetByLabel("Use by (optional)")).Not.ToHaveValueAsync("");
        foreach (var width in new[] { 320, 390, 1280 })
        {
            await page.SetViewportSizeAsync(width, 844);
            await Button("Confirm cook").ScrollIntoViewIfNeededAsync();
            await Expect(Button("Confirm cook")).ToBeInViewportAsync();
            Assert.Equal(width, await page.EvaluateAsync<int>("document.documentElement.scrollWidth"));
        }
        await Button("Confirm cook").ClickAsync();
        await page.WaitForURLAsync(soup);
        await page.GotoAsync($"{appHost.BaseUrl}/pantry");
        await Expect(page.GetByText("Soup", new() { Exact = false }).First).ToBeVisibleAsync();

        // Moving an inclusion into the filling must persist its new heading and shared ordinal.
        await page.GotoAsync(soup + "/edit");
        await page.GetByLabel("Section", new() { Exact = true }).FillAsync("Sauce");
        await Button("Create product").ClickAsync();
        await page.GetByLabel("Product name").FillAsync("Carrot");
        await SelectAsync("Stock unit", "ea");
        var sections = page.GetByLabel("Section", new() { Exact = true });
        await sections.First.FillAsync("Filling");
        var ingredient = page.GetByRole(AriaRole.Region, new() { Name = "Recipe row 1" });
        var inclusion = page.GetByRole(AriaRole.Region, new() { Name = "Recipe row 2" });
        await inclusion.Locator("[draggable=true]").DragToAsync(ingredient.Locator("[draggable=true]"));
        await Expect(ingredient.GetByLabel("Included servings")).ToBeVisibleAsync();
        await Expect(sections.First).ToHaveValueAsync("Filling");
        await Button("Save recipe").ClickAsync();
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Filling" })).ToBeVisibleAsync();
        await Link("Edit recipe").ClickAsync();
        await page.ReloadAsync();
        await Expect(ingredient.GetByLabel("Included servings")).ToBeVisibleAsync();
        await Expect(sections.First).ToHaveValueAsync("Filling");
        await Expect(sections.Last).ToHaveValueAsync("Filling");

        // Tidy Up links use persisted ordinals shared by nested and direct ingredients.
        await page.GotoAsync(soup.Replace("/recipes/", "/Recipes/") + "/Edit#ingredient-1");
        var linked = page.Locator("#ingredient-1");
        await Expect(linked).ToHaveAttributeAsync("data-highlighted", "true");
        await Expect(linked).ToHaveAttributeAsync("aria-label", "Recipe row 2");
        await Expect(linked).ToBeInViewportAsync();

        // Hit the empty card edge and the far end of a table row, away from the title.
        await page.GotoAsync($"{appHost.BaseUrl}/recipes?scope=all");
        var card = page.GetByRole(AriaRole.Article).Filter(new() { Has = Link("Tomato sauce") });
        var tagFilters = page.GetByRole(AriaRole.Group, new() { Name = "Recipe tags" });
        var tagPicker = page.GetByLabel("Filter by tag");
        await Expect(tagFilters).ToBeVisibleAsync();
        await Expect(tagPicker).ToBeHiddenAsync();
        await page.SetViewportSizeAsync(390, 844);
        await Expect(tagFilters).ToBeHiddenAsync();
        await Expect(tagPicker).ToBeVisibleAsync();
        await page.SetViewportSizeAsync(1280, 900);
        await card.Locator("summary").ClickAsync();
        await Expect(card.GetByText("You · 4")).ToBeVisibleAsync();
        await card.ClickAsync(new() { Position = new() { X = 6, Y = 6 } });
        await Expect(page).ToHaveURLAsync(sauce);
        await page.GoBackAsync();
        await page.GetByRole(AriaRole.Radio, new() { Name = "Grid" }).ClickAsync();
        var table = page.GetByRole(AriaRole.Table, new() { Name = "Recipes" });
        await page.RunAndWaitForResponseAsync(
            () => table.GetByRole(AriaRole.Button, new() { Name = "Name" }).PressAsync("Enter"),
            response => response.Url.Contains("/api/v1/recipes?") && response.Url.Contains("sort=name"));
        await Expect(table.GetByRole(AriaRole.Rowheader).First).ToContainTextAsync("Soup");
        var row = table.GetByRole(AriaRole.Row).Filter(new() { Has = Link("Tomato sauce") });
        await row.Locator("summary").ClickAsync();
        await Expect(row.GetByText("You · 4")).ToBeVisibleAsync();
        foreach (var width in new[] { 320, 390 })
        {
            await page.SetViewportSizeAsync(width, 844);
            await row.ScrollIntoViewIfNeededAsync();
            Assert.True(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth"));
            await Expect(row.GetByRole(AriaRole.Rowheader)).ToBeInViewportAsync(new() { Ratio = 1 });
            var fields = row.GetByRole(AriaRole.Cell);
            var labels = new[] { "Pantry match", "Cost per serving", "Cook time", "Rating", "Serves" };
            for (var i = 0; i < labels.Length; i++)
            {
                await Expect(fields.Nth(i)).ToBeInViewportAsync(new() { Ratio = 1 });
                await Expect(fields.Nth(i).GetByText(labels[i], new() { Exact = true })).ToBeVisibleAsync();
            }
        }
        await page.SetViewportSizeAsync(1280, 900);
        var serves = row.GetByRole(AriaRole.Cell).Last;
        await serves.ScrollIntoViewIfNeededAsync();
        var box = await serves.BoundingBoxAsync();
        Assert.NotNull(box);
        await page.Mouse.ClickAsync(box.X + box.Width / 2, box.Y + box.Height / 2);
        await Expect(page).ToHaveURLAsync(sauce);
        await page.GoBackAsync();
        await Expect(table).ToBeVisibleAsync();
        await Expect(page.GetByLabel("Sort recipes")).ToHaveValueAsync("name");
        await Link("Tomato sauce").PressAsync("Enter");
        await Expect(page).ToHaveURLAsync(sauce);
        await Expect(Button("Rate 4 stars")).ToHaveAttributeAsync("aria-pressed", "true");
        await Button("Archive recipe").ClickAsync();
        await Button("Archive").ClickAsync();
        await Expect(page.GetByRole(AriaRole.Alert)).ToContainTextAsync("Soup");
        Assert.Empty(errors);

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
