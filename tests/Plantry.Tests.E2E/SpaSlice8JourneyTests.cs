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
        await page.GotoAsync($"{appHost.BaseUrl}/register");
        await page.GetByLabel("Household name").FillAsync($"Planner {suffix}");
        await page.GetByLabel("Your name").FillAsync("Taylor");
        await page.GetByLabel("Email").FillAsync($"planner-{suffix}@test.local");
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
        await page.GetByRole(AriaRole.Checkbox, new() { Name = "Plated meal" }).CheckAsync();
        await Button("Save recipe").ClickAsync();
        await Expect(Link("Edit recipe")).ToBeVisibleAsync();

        await page.GotoAsync($"{appHost.BaseUrl}/meal-plan");
        var calendar = page.GetByRole(AriaRole.Region, new() { Name = "Weekly meals" });
        var batch = page.GetByRole(AriaRole.Group, new() { Name = "Pending suggestions" });
        await Expect(batch).ToHaveCountAsync(0);
        var rail = page.GetByRole(AriaRole.Complementary, new() { Name = "Plan insights" });
        await Expect(rail).ToBeVisibleAsync();
        await Expect(rail).ToHaveCSSAsync("transition-duration", "0.2s");
        var railNode = await rail.ElementHandleAsync();
        await Button("Hide insights").ClickAsync();
        await Expect(Button("Show insights")).ToBeFocusedAsync();
        Assert.True(await railNode!.EvaluateAsync<bool>("el => el.isConnected && el.inert"));
        await Button("Show insights").ClickAsync();
        await Expect(Button("Hide insights")).ToBeFocusedAsync();
        Assert.True(await railNode.EvaluateAsync<bool>("el => el.isConnected && !el.inert"));
        await Button("Auto-fill week").PressAsync("Enter");
        await Expect(batch).ToBeVisibleAsync();
        foreach (var (width, height) in new[] { (1280, 900), (390, 844) })
        {
            await page.SetViewportSizeAsync(width, height);
            await Expect(batch).ToBeInViewportAsync(new() { Ratio = 1 });
            await calendar.EvaluateAsync("el => { el.scrollTop = el.scrollHeight; el.scrollLeft = el.scrollWidth; }");
            var gridBox = await calendar.BoundingBoxAsync();
            var actions = await batch.BoundingBoxAsync();
            Assert.NotNull(gridBox);
            Assert.NotNull(actions);
            Assert.True(gridBox.Y + gridBox.Height <= actions.Y);
            // The first suggestions and their actions should fit alongside the review controls.
            await calendar.EvaluateAsync("el => { el.scrollTop = 0; el.scrollLeft = 0; }");
            await Expect(Button("Accept").First).ToBeInViewportAsync(new() { Ratio = 1 });
            foreach (var button in new[] { Button("Discard"), Button("Accept all") })
                Assert.True(await button.EvaluateAsync<bool>("""
                    el => {
                        const {x, y, width, height} = el.getBoundingClientRect();
                        return el.contains(document.elementFromPoint(x + width / 2, y + height - 1));
                    }
                    """));
        }
        var jump = page.GetByRole(AriaRole.Navigation, new() { Name = "Jump to day" });
        var dayButtons = jump.GetByRole(AriaRole.Button);
        foreach (var width in new[] { 320, 390, 430 })
        {
            await page.SetViewportSizeAsync(width, 844);
            if (width == 320) await page.GetByRole(AriaRole.Button, new() { Name = "Jump to day from" }).First.ClickAsync();
            await Expect(dayButtons).ToHaveCountAsync(7);
            await Expect(jump.Locator("[aria-current=date]")).ToHaveCountAsync(1);
            Assert.True(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth"));
            for (var i = 0; i < 7; i++)
            {
                var target = dayButtons.Nth(i);
                await Expect(target).ToBeInViewportAsync(new() { Ratio = 1 });
                if (i % 2 == 0) await target.PressAsync("Enter");
                else await target.ClickAsync();
                await Expect(target).ToHaveAttributeAsync("aria-description", "In view");
                await Expect(calendar.Locator("time").Nth(i)).ToBeInViewportAsync(new() { Ratio = 1 });
            }
            await calendar.EvaluateAsync("el => el.scrollLeft = 0");
            await Expect(dayButtons.First).ToHaveAttributeAsync("aria-description", "In view");
            await Expect(dayButtons.Last).Not.ToHaveAttributeAsync("aria-description", "In view");
        }
        await Button("Discard").PressAsync("Enter");
        await Expect(batch).ToHaveCountAsync(0);
        await page.SetViewportSizeAsync(1280, 900);
        await Expect(jump).ToHaveCountAsync(0);
        await Button("Previous week").ClickAsync();
        await page.WaitForURLAsync("**/meal-plan?week=*");
        var selectedWeek = page.Url;
        await Expect(Button("Shop for week")).ToBeDisabledAsync();
        await Expect(page.GetByText("Plan insights")).ToHaveCountAsync(0);
        await AddRecipeAsync();
        await page.ReloadAsync();
        await Expect(Link("Tomato sauce")).ToBeVisibleAsync();
        // A tall first meal must not push the other slots out of sync across the week.
        var breakfast = calendar.GetByRole(AriaRole.Region, new() { Name = "Breakfast", Exact = true });
        var lunch = calendar.GetByRole(AriaRole.Region, new() { Name = "Lunch", Exact = true });
        await Expect(breakfast.GetByRole(AriaRole.Region)).ToHaveCountAsync(7);
        await Expect(lunch.GetByRole(AriaRole.Region)).ToHaveCountAsync(7);
        foreach (var width in new[] { 1600, 390, 1280 })
        {
            await page.SetViewportSizeAsync(width, 900);
            if (width == 390) await page.GetByRole(AriaRole.Button, new() { Name = "Jump to day from" }).First.ClickAsync();
            await Expect(dayButtons).ToHaveCountAsync(width == 390 ? 7 : 0);
            Assert.True(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth"));
            Assert.Equal(width == 390, await calendar.EvaluateAsync<bool>("el => el.scrollWidth > el.clientWidth"));
            var dates = await calendar.Locator("time").AllAsync();
            Assert.Equal(7, dates.Count);
            var firstLunch = await lunch.GetByRole(AriaRole.Region).First.BoundingBoxAsync();
            Assert.NotNull(firstLunch);
            for (var i = 0; i < dates.Count; i++)
            {
                var stamp = await dates[i].BoundingBoxAsync();
                var cell = await lunch.GetByRole(AriaRole.Region).Nth(i).BoundingBoxAsync();
                Assert.NotNull(stamp);
                Assert.NotNull(cell);
                Assert.InRange(stamp.X + stamp.Width / 2, cell.X, cell.X + cell.Width);
                Assert.Equal(firstLunch.Y, cell.Y);
            }
            if (width == 390)
            {
                await Expect(jump.Locator("[aria-current=date]")).ToHaveCountAsync(0);
                await lunch.GetByRole(AriaRole.Region).Last.ScrollIntoViewIfNeededAsync();
                await Expect(lunch.GetByRole(AriaRole.Heading)).ToBeInViewportAsync();
                await Expect(dates.Last()).ToBeInViewportAsync();
            }
        }
        await Button("Next week").ClickAsync();
        await Expect(Link("Tomato sauce")).ToHaveCountAsync(0);
        await Expect(Button("Shop for week")).ToBeDisabledAsync();
        await Button("Previous week").ClickAsync();
        await page.WaitForURLAsync(selectedWeek);
        var selectedDate = new Uri(selectedWeek).Query.Split('=')[1];
        var shop = await page.RunAndWaitForResponseAsync(
            () => Button("Shop for week").ClickAsync(),
            response => response.Url.EndsWith("/shop") && response.Request.Method == "POST");
        Assert.True(shop.Ok);
        Assert.EndsWith($"/weeks/{selectedDate}/shop", shop.Url);
        await Expect(Link("View shopping list")).ToBeVisibleAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Open meal details" }).PressAsync("Enter");
        await Button("Remove meal").ClickAsync();
        await Expect(Link("Tomato sauce")).ToHaveCountAsync(0);
        await Expect(Button("Shop for week")).ToBeDisabledAsync();
        await Expect(Link("View shopping list")).ToHaveCountAsync(0);
        await page.ReloadAsync();
        await Expect(Button("Shop for week")).ToBeDisabledAsync();
        await AddRecipeAsync();
        await Button("Move").PressAsync("Enter");
        var dialog = page.GetByRole(AriaRole.Dialog);
        await dialog.GetByRole(AriaRole.Button).Last.PressAsync("Enter");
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
        await page.GetByRole(AriaRole.Button, new() { Name = "Tomato Pantry item" }).ClickAsync();
        var amount = page.GetByLabel("Quantity", new() { Exact = true });
        await amount.FillAsync("1.5");
        await Button("Save meal").ClickAsync();
        await Expect(dialog.GetByRole(AriaRole.Alert).First).ToContainTextAsync("whole numbers");
        await amount.FillAsync("2");
        await Button("Save meal").ClickAsync();
        await Expect(dialog).ToHaveCountAsync(0);
        await Expect(Button("Eat")).ToBeVisibleAsync();
        await Expect(Button("Shop for week")).ToBeEnabledAsync();
        await Button("Tune auto-fill").ClickAsync();
        await page.GetByLabel("Week budget").FillAsync("123");
        var save = await page.RunAndWaitForResponseAsync(
            () => page.GetByLabel("Week budget").BlurAsync(),
            response => response.Url.EndsWith("/settings") && response.Request.Method == "PUT");
        Assert.True(save.Ok);
        await page.Keyboard.PressAsync("Escape");
        await Expect(dialog).ToHaveCountAsync(0);
        await page.ReloadAsync();
        await Expect(page.GetByText("123.00", new() { Exact = false })).ToBeVisibleAsync();
        await Expect(Button("Eat")).ToBeVisibleAsync();

        // Measured products must round-trip at the exact planned_dishes.quantity scale.
        await page.GotoAsync($"{appHost.BaseUrl}/catalog/products/create");
        await page.GetByLabel("Name").FillAsync("Rolled Oats");
        await SelectAsync("Default unit", "kg");
        await Button("Create product").ClickAsync();
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Rolled Oats" })).ToBeVisibleAsync();
        await page.GotoAsync(selectedWeek);
        await Button("Add meal").First.ClickAsync();
        await page.GetByLabel("Search recipes and products").FillAsync("Rolled Oats");
        await page.GetByRole(AriaRole.Button, new() { Name = "Rolled Oats Pantry item" }).ClickAsync();
        foreach (var invalid in new[] { "0.0001", "1.1234", "1000000000" })
        {
            await amount.FillAsync(invalid);
            await Expect(Button("Save meal")).ToBeDisabledAsync();
        }
        await amount.FillAsync("1.123");
        await Button("Save meal").ClickAsync();
        await Expect(dialog).ToHaveCountAsync(0);
        await page.ReloadAsync();
        await Expect(page.GetByRole(AriaRole.Article).Filter(new() { HasText = "Rolled Oats" }))
            .ToContainTextAsync("1.123 kg");
        // Leave a small remainder so Eat asks for confirmation instead of immediately consuming.
        await page.GotoAsync($"{appHost.BaseUrl}/pantry");
        await Button("Add stock").ClickAsync();
        var product = dialog.GetByRole(AriaRole.Combobox, new() { Name = "Product" });
        await product.FillAsync("Rolled Oats");
        await dialog.GetByRole(AriaRole.Option, new() { Name = "Rolled Oats" }).ClickAsync();
        await dialog.GetByLabel("Quantity").FillAsync("1.2");
        await SelectAsync("Location", "Fridge");
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Add stock" }).ClickAsync();
        await Expect(dialog).ToHaveCountAsync(0);
        await page.GotoAsync(selectedWeek);
        var oats = page.GetByRole(AriaRole.Article).Filter(new() { HasText = "Rolled Oats" });
        foreach (var width in new[] { 1280, 390, 320 })
        {
            await page.SetViewportSizeAsync(width, 844);
            foreach (var action in new[] { "Eat", "Move" })
            {
                await oats.GetByRole(AriaRole.Button, new() { Name = action, Exact = true }).PressAsync("Enter");
                if (action == "Eat") await Expect(Button("Confirm")).ToBeEnabledAsync();
                await Expect(dialog).ToHaveCSSAsync("animation-duration", "0.18s");
                Assert.True(await dialog.EvaluateAsync<bool>("""
                    async el => {
                        await Promise.all(el.getAnimations().map(a => a.finished));
                        const box = el.getBoundingClientRect();
                        const radius = parseFloat(getComputedStyle(el).borderTopLeftRadius);
                        return el.scrollWidth <= el.clientWidth && Math.abs(box.bottom - innerHeight) < 1 &&
                            (innerWidth <= 767
                              ? box.width === innerWidth && box.height <= innerHeight * .9 + 1 && radius > 0
                              : box.width === 440 && box.height === innerHeight && box.right === innerWidth);
                    }
                    """));
                await page.Keyboard.PressAsync("Escape");
                await Expect(dialog).ToHaveCountAsync(0);
            }
        }
        await page.EmulateMediaAsync(new() { ReducedMotion = ReducedMotion.Reduce });
        await Button("Show insights").ClickAsync();
        await Expect(page.GetByRole(AriaRole.Complementary)).ToHaveCSSAsync("transition-duration", "0s");
        await Button("Hide insights").ClickAsync();
        await oats.GetByRole(AriaRole.Button, new() { Name = "Move", Exact = true }).PressAsync("Enter");
        await Expect(dialog).ToHaveCSSAsync("animation-name", "none");
        await page.Keyboard.PressAsync("Escape");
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
