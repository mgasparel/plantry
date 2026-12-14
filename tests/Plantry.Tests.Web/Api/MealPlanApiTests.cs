using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Plantry.Tests.Web.Infrastructure;
using Plantry.Tests.Web.MealPlanning;
using Plantry.Web.Api;

namespace Plantry.Tests.Web.Api;

public sealed class MealPlanApiTests
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };

    private const string Week = "/api/v1/meal-plan/weeks/2026-06-15";

    private static async Task<HttpClient> ClientAsync(SessionKeyedStoreFactory factory, Guid household)
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Add(TestAuthHandler.HouseholdHeader, household.ToString());
        var html = await client.GetStringAsync("/MealPlan?week=2026-06-15");
        var token = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");
        Assert.True(token.Success);
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", token.Groups[1].Value);
        return client;
    }

    [Fact]
    public async Task Anonymous_and_tokenless_writes_are_blocked()
    {
        await using var factory = new SessionKeyedStoreFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(Week)).StatusCode);
        client.DefaultRequestHeaders.Add(TestAuthHandler.HouseholdHeader, SessionKeyedStoreFixture.HouseholdId.ToString());
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync(Week + "/shop", null)).StatusCode);
    }

    [Fact]
    public async Task Ghost_edit_is_session_scoped_and_only_success_removes_the_draft()
    {
        await using var factory = new SessionKeyedStoreFactory();
        using var client = await ClientAsync(factory, SessionKeyedStoreFixture.HouseholdId);
        using var otherSession = await ClientAsync(factory, SessionKeyedStoreFixture.HouseholdId);
        var generate = await client.PostAsJsonAsync(Week + "/proposals/generate", new { scope = "week" });
        var draft = (await generate.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<PlannerWeek>(Options))!;
        var cell = draft.Cells.First(c => c.Proposal is not null);
        var date = cell.Date.ToString("yyyy-MM-dd");
        var slotId = cell.SlotId;
        Assert.Equal(0, (await otherSession.GetFromJsonAsync<PlannerWeek>(Week, Options))!.PendingCount);
        Assert.Contains("gh-tag", await client.GetStringAsync("/MealPlan?week=2026-06-15"));
        var editor = await client.GetFromJsonAsync<JsonElement>($"{Week}/editor?date={date}&slotId={slotId}");
        Assert.Equal("recipe", editor.GetProperty("dishes")[0].GetProperty("kind").GetString());
        var invalid = await client.PostAsJsonAsync(Week + "/meals", new { date, slotId, mode = "note", note = " " });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);
        Assert.Equal(draft.PendingCount, (await client.GetFromJsonAsync<PlannerWeek>(Week, Options))!.PendingCount);
        var dishes = new[] { new { kind = "recipe", itemId = SessionKeyedStoreFixture.RecipeId, servings = 2 } };
        var saved = await client.PostAsJsonAsync(Week + "/meals", new { date, slotId, dishes });
        var json = await saved.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(json.TryGetProperty("cellHtml", out _));
        Assert.True(json.GetProperty("canShop").GetBoolean());
        Assert.Equal(draft.PendingCount - 1, json.GetProperty("pendingCount").GetInt32());
        var persisted = (await client.GetFromJsonAsync<PlannerWeek>(Week, Options))!;
        var edited = persisted.Cells.Single(c => c.Date == cell.Date && c.SlotId == slotId);
        Assert.Null(edited.Proposal);
        var meal = Assert.Single(edited.Meals);
        Assert.Equal(2, Assert.Single(meal.Dishes!).Servings);
        client.DefaultRequestHeaders.Add("RequestVerificationToken", client.DefaultRequestHeaders.GetValues("X-CSRF-TOKEN").Single());
        var clear = await client.PostAsJsonAsync("/MealPlan?handler=ClearJson", new { date, slotId, meal.MealId });
        var result = await clear.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<JsonElement>();
        var nav = result.GetProperty("barNavHtml").GetString();
        Assert.Contains("plan-shop-btn", nav);
        Assert.Contains("loading || done || true", nav);
        Assert.False((await client.GetFromJsonAsync<PlannerWeek>(Week, Options))!.CanShop);
    }

    [Fact]
    public async Task Stack_move_edit_clear_and_foreign_household_isolation()
    {
        await using var factory = new SessionKeyedStoreFactory();
        using var client = await ClientAsync(factory, SessionKeyedStoreFixture.HouseholdId);
        using var other = await ClientAsync(factory, Guid.NewGuid());
        var first = (await client.GetFromJsonAsync<PlannerWeek>(Week, Options))!;
        var slotId = first.Slots.First().Id;
        var date = first.WeekStart;
        object Note(DateOnly day, string note) => new { date = day, slotId, mode = "note", note };
        var assigned = await client.PostAsJsonAsync(Week + "/meals", Note(date, "Picnic"));
        var mealId = Assert.Single((await assigned.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<PlannerWeek>(Options))!
            .Cells.SelectMany(c => c.Meals)).MealId;
        var url = Week + "/meals/" + mealId;
        Assert.Equal(HttpStatusCode.NotFound, (await other.DeleteAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PutAsJsonAsync(url, Note(date, "Changed"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"{Week}/editor?date={date:yyyy-MM-dd}&slotId={slotId}&mealId={mealId}")).StatusCode);
        Assert.Empty((await other.GetFromJsonAsync<PlannerWeek>(Week, Options))!.Cells.SelectMany(c => c.Meals));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.PostAsJsonAsync(Week + "/meals", Note(date.AddDays(7), "Wrong week"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync(Week + "/meals", new
        {
            date,
            slotId,
            dishes = new[] { new { kind = "recipe", itemId = Guid.NewGuid(), servings = 1 } }
        })).StatusCode);
        (await client.PutAsJsonAsync(url, Note(date, "Changed"))).EnsureSuccessStatusCode();
        (await client.PostAsJsonAsync(Week + "/meals", Note(date.AddDays(1), "Lunch"))).EnsureSuccessStatusCode();
        (await client.PostAsJsonAsync(url + "/move", new { date = date.AddDays(1), slotId })).EnsureSuccessStatusCode();
        var moved = (await client.GetFromJsonAsync<PlannerWeek>(Week, Options))!;
        Assert.False(moved.CanShop);
        var stack = moved.Cells.Single(c => c.Date == date.AddDays(1) && c.SlotId == slotId);
        Assert.Equal(["Lunch", "Changed"], stack.Meals.Select(m => m.Note));
        (await client.DeleteAsync(url)).EnsureSuccessStatusCode();
        Assert.Equal("Lunch", Assert.Single((await client.GetFromJsonAsync<PlannerWeek>(Week, Options))!.Cells.SelectMany(c => c.Meals)).Note);
    }

    [Fact]
    public async Task Planner_rejects_invalid_scopes_weights_attendees_and_malformed_product_dishes()
    {
        await using var factory = new SessionKeyedStoreFactory();
        using var client = await ClientAsync(factory, SessionKeyedStoreFixture.HouseholdId);
        var week = (await client.GetFromJsonAsync<PlannerWeek>(Week, Options))!;
        var date = week.WeekStart;
        var slotId = week.Slots.First().Id;
        var invalid = HttpStatusCode.UnprocessableEntity;
        Assert.Equal(invalid, (await client.GetAsync("/api/v1/meal-plan/weeks/not-a-date")).StatusCode);
        Assert.Equal(invalid, (await client.PostAsJsonAsync(Week + "/proposals/generate", new { scope = "cell", date })).StatusCode);
        Assert.Equal(invalid, (await client.PutAsJsonAsync(Week + "/settings", new { waste = 1, variety = 2, cost = 3 })).StatusCode);
        Assert.Equal(invalid, (await client.PostAsJsonAsync(Week + "/meals", new
        {
            date,
            slotId,
            mode = "note",
            note = "Lunch",
            attendeesOverridden = true,
            att = new[] { Guid.NewGuid() }
        })).StatusCode);
        var request = new { date, slotId, dishes = new[] { new { kind = "product", itemId = Guid.NewGuid(), quantity = 1 } } };
        Assert.Equal(invalid, (await client.PostAsJsonAsync(Week + "/meals", request)).StatusCode);
        Assert.Equal(invalid, (await client.PostAsJsonAsync(Week + "/rollup-preview", request)).StatusCode);
        Assert.Empty((await client.GetFromJsonAsync<PlannerWeek>(Week, Options))!.Cells.SelectMany(c => c.Meals));
    }
}
