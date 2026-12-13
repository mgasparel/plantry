using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Plantry.Recipes.Domain;
using Plantry.Tests.Web.Infrastructure;
using Plantry.Web.Api;

namespace Plantry.Tests.Web.Api;

public sealed class Slice7ApiTests
{
    [Fact]
    public async Task Recipe_photo_and_detail_are_household_scoped_and_mutations_require_csrf()
    {
        using var factory = new RecipeDetailFragmentFactory();
        var url = $"/api/v1/recipes/{factory.RecipeId}";
        using var client = factory.CreateClient(new() { AllowAutoRedirect = false });
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(url)).StatusCode);
        client.DefaultRequestHeaders.Add(TestAuthHandler.HouseholdHeader, ReviewSessionFixture.HouseholdBId.ToString());
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(url + "/photo")).StatusCode);

        using var owner = Owner(factory);
        var photo = await owner.GetAsync(url + "/photo");
        Assert.Equal("image/jpeg", photo.Content.Headers.ContentType?.MediaType);
        Assert.Equal(factory.Recipe.Photo!.Content, await photo.Content.ReadAsByteArrayAsync());
        var blocked = await owner.PostAsync(url + "/archive", null);
        Assert.Equal(HttpStatusCode.BadRequest, blocked.StatusCode);
        Assert.Null(factory.Recipe.ArchivedAt);
    }

    [Fact]
    public async Task Details_recompute_availability_for_the_requested_servings_and_preserve_the_authored_rows()
    {
        using var factory = new RecipeDetailFragmentFactory();
        using var client = Owner(factory);
        var url = $"/api/v1/recipes/{factory.RecipeId}";
        var normal = await client.GetFromJsonAsync<RecipeDetailResponse>(url);
        var reduced = await client.GetFromJsonAsync<RecipeDetailResponse>(url + "?servings=1");
        Assert.NotNull(normal);
        Assert.NotNull(reduced);
        Assert.Equal("Tomato Pasta", normal.Name);
        Assert.Equal(4, normal.DefaultServings);
        Assert.Equal(1, normal.Overall.LowCount);
        Assert.Equal(0, reduced.Overall.LowCount);
        Assert.Contains(reduced.Groups.SelectMany(g => g.Items), row =>
            row.Ingredient is { Status: IngredientStatus.InStock, Quantity: 500m } ingredient &&
            ingredient.ProductId == RecipeDetailFixture.TomatoId);
        Assert.Contains(RecipeDetailFixture.GarlicId, reduced.Cost.MissingPriceProductIds);
    }

    [Fact]
    public async Task Rating_rejects_bad_input_and_supports_setting_and_clearing_the_signed_in_members_stars()
    {
        using var factory = new RecipeDetailFragmentFactory();
        using var client = Owner(factory);
        await AddCsrfAsync(client, factory);

        var url = $"/api/v1/recipes/{factory.RecipeId}/rating";
        var invalid = await client.PutAsJsonAsync(url, new { stars = 6 });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);
        Assert.Equal("application/problem+json", invalid.Content.Headers.ContentType?.MediaType);
        var problem = await invalid.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("invalid_recipe", problem.GetProperty("errorCode").GetString());

        (await client.PutAsJsonAsync(url, new { stars = 4 })).EnsureSuccessStatusCode();
        Assert.Equal(4, (await client.GetFromJsonAsync<RecipeDetailResponse>($"/api/v1/recipes/{factory.RecipeId}"))!.Rating.MyStars);
        (await client.DeleteAsync(url)).EnsureSuccessStatusCode();
        Assert.Equal(0, (await client.GetFromJsonAsync<RecipeDetailResponse>($"/api/v1/recipes/{factory.RecipeId}"))!.Rating.MyStars);
    }

    [Fact]
    public async Task Bad_photo_bad_shop_mode_and_negative_deduction_are_rejected_before_writing()
    {
        using var factory = new RecipeDetailFragmentFactory();
        using var client = Owner(factory);
        await AddCsrfAsync(client, factory);
        var url = $"/api/v1/recipes/{factory.RecipeId}";
        var originalPhoto = factory.Recipe.Photo!.Content.ToArray();

        var photo = await client.PutAsJsonAsync(url, new
        {
            input = new { name = "Edited", defaultServings = 2 },
            photo = Convert.ToBase64String("wrong format"u8)
        });
        var shop = await client.PostAsJsonAsync(url + "/shop", new { mode = "bad", servings = 2 });
        var cook = await client.PostAsJsonAsync(url + "/cook", new
        {
            servings = 2,
            quantityOverrides = new Dictionary<Guid, decimal> { [Guid.NewGuid()] = -1m }
        });
        foreach (var response in new[] { photo, shop, cook })
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
            var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("invalid_recipe", problem.GetProperty("errorCode").GetString());
        }

        Assert.Equal(originalPhoto, factory.Recipe.Photo!.Content);
        Assert.Equal("Tomato Pasta", (await client.GetFromJsonAsync<RecipeDetailResponse>(url))!.Name);
    }

    private static async Task AddCsrfAsync(HttpClient client, RecipeDetailFragmentFactory factory)
    {
        var page = await client.GetStringAsync($"/Recipes/{factory.RecipeId}");
        var match = Regex.Match(page, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");
        Assert.True(match.Success);
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", match.Groups[1].Value);
    }

    private static HttpClient Owner(RecipeDetailFragmentFactory factory)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.HouseholdHeader, RecipeDetailFixture.HouseholdAId.ToString());
        return client;
    }
}
