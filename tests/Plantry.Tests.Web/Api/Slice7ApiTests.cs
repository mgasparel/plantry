using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Plantry.Recipes.Application;
using Plantry.Recipes.Domain;
using Plantry.SharedKernel;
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
        // Salt is untracked. Reducing portions makes the tomato line fully available.
        Assert.Equal(new RecipePantrySummary(1, 3, 0, 0), normal.Pantry);
        Assert.Equal(new RecipePantrySummary(2, 3, 0, 0), reduced.Pantry);
        Assert.Equal(1, normal.Overall.LowCount);
        Assert.Equal(0, reduced.Overall.LowCount);
        Assert.Contains(reduced.Groups.SelectMany(g => g.Items), row =>
            row.Ingredient is { Status: IngredientStatus.InStock, Quantity: 500m } ingredient &&
            ingredient.ProductId == RecipeDetailFixture.TomatoId);
        Assert.Contains(RecipeDetailFixture.GarlicId, reduced.Cost.MissingPriceProductIds);
    }

    [Fact]
    public void Pantry_summary_counts_substitutes_as_covered_and_separates_expired_stock()
    {
        var result = new ExpandedFulfillmentResult(new(true, 0, 0),
        [
            new(Guid.NewGuid(), null, IngredientStatus.InStockViaSubstitute, 0, 2m),
            new(Guid.NewGuid(), null, IngredientStatus.InStock, -1, 1m),
            new(Guid.NewGuid(), null, IngredientStatus.Untracked, null, null),
        ]);

        Assert.Equal(new RecipePantrySummary(2, 2, 1, 1), RecipePantrySummary.From(result));
    }

    [Fact]
    public async Task Rating_rejects_bad_input_and_supports_setting_and_clearing_the_signed_in_members_stars()
    {
        using var factory = new RecipeDetailFragmentFactory();
        using var client = Owner(factory);
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", TestAuthHandler.CsrfToken(factory.Services, client));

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
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", TestAuthHandler.CsrfToken(factory.Services, client));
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

    [Fact]
    public async Task Cook_variant_shows_one_kilogram_of_stock_as_one_thousand_grams_in_the_recipe_unit()
    {
        using var fixture = new CookInclusionFactory();
        var oat = CookInclusionFixture.OatMilkId;
        var kg = Guid.NewGuid();
        var products = new Dictionary<Guid, CatalogProduct>(CookInclusionFixture.Products());
        products[oat] = products[oat] with { DefaultUnitId = kg };
        var stock = new Dictionary<Guid, ProductStock>(CookInclusionFixture.Stock())
        {
            [oat] = new(oat, 1m, kg, null),
        };
        var codes = new Dictionary<Guid, string>(CookInclusionFixture.UnitCodes()) { [kg] = "kg" };
        using var factory = fixture.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<ICatalogProductReader>();
            services.AddSingleton<ICatalogProductReader>(new FakeCookCatalogReader(products, codes));
            services.RemoveAll<IInventoryStockReader>();
            services.AddSingleton<IInventoryStockReader>(new FakeCookStockReader(stock));
            services.RemoveAll<IUnitConverter>();
            services.AddSingleton<IUnitConverter>(new KilogramConverter(kg));
        }));
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.HouseholdHeader, CookInclusionFixture.HouseholdAId.ToString());

        var result = await client.GetFromJsonAsync<RecipeCookResponse>($"/api/v1/recipes/{fixture.RecipeId}/cook");
        Assert.NotNull(result);
        var variant = result.Cook.InclusionGroups.SelectMany(g => g.Lines)
            .SelectMany(l => l.VariantOptions).Single(v => v.VariantId == oat);
        Assert.True(variant.IsCompatible);
        Assert.Equal(1000m, variant.AvailableQuantity);
        Assert.Equal("g", variant.UnitCode);
    }

    private sealed class KilogramConverter(Guid kg) : IUnitConverter
    {
        private readonly FakeCookUnitConverter _fallback = new();

        public Task<Result<decimal>> ConvertAsync(
            Guid productId, decimal amount, Guid fromUnitId, Guid toUnitId, CancellationToken ct = default) =>
            fromUnitId == kg && toUnitId == CookInclusionFixture.GramUnitId
                ? Task.FromResult(Result<decimal>.Success(amount * 1000m))
                : _fallback.ConvertAsync(productId, amount, fromUnitId, toUnitId, ct);
    }

    private static HttpClient Owner(RecipeDetailFragmentFactory factory)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.HouseholdHeader, RecipeDetailFixture.HouseholdAId.ToString());
        return client;
    }
}
