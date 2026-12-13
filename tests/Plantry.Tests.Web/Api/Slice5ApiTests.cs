using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Plantry.Tests.Web.TakeStock;
using Plantry.Web.Api;
using Xunit;

namespace Plantry.Tests.Web.Api;

public sealed class Slice5ApiTests : IClassFixture<ApiAnonymousFactory>
{
    private readonly ApiAnonymousFactory _anonFactory;

    public Slice5ApiTests(ApiAnonymousFactory anonFactory) => _anonFactory = anonFactory;

    [Theory]
    [InlineData("/api/v1/take-stock/locations")]
    [InlineData("/api/v1/take-stock/locations/00000000-0000-0000-0000-000000000001")]
    [InlineData("/api/v1/take-stock/products/search?q=milk")]
    [InlineData("/api/v1/take-stock/locations/00000000-0000-0000-0000-000000000001/products/00000000-0000-0000-0000-000000000002/lots")]
    [InlineData("/api/v1/take-stock/no-location")]
    public async Task Unauthenticated_slice5_endpoints_return_401_not_redirect(string path)
    {
        using var client = _anonFactory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
        });

        var resp = await client.GetAsync(path);

        Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode);
        Assert.Null(resp.Headers.Location);
    }

    [Fact]
    public async Task Mutating_take_stock_endpoint_without_csrf_returns_400_invalid_csrf_token()
    {
        await using var factory = new Slice2AuthenticatedFactory();
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(Infrastructure.TestAuthHandler.HouseholdHeader, factory.HouseholdId.Value.ToString());

        var resp = await client.PostAsJsonAsync(
            $"/api/v1/take-stock/locations/{Guid.NewGuid()}/complete",
            new { });

        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        Assert.Equal("invalid_csrf_token", doc.RootElement.GetProperty("errorCode").GetString());
    }

    [Fact]
    public async Task Get_locations_and_walk_return_freshness_and_404_for_unknown_location()
    {
        using var factory = new TakeStockFragmentFactory();
        var client = factory.CreateAuthClient(TakeStockFixture.HouseholdAId);

        var locResp = await client.GetAsync("/api/v1/take-stock/locations");
        locResp.EnsureSuccessStatusCode();
        var locData = await locResp.Content.ReadFromJsonAsync<TakeStockLocationsResponse>();
        Assert.NotNull(locData);
        Assert.Contains(locData!.Locations, l => l.LocationId == TakeStockFixture.PantryLocId && l.CountedAgo == "Never counted");

        var walkResp = await client.GetAsync($"/api/v1/take-stock/locations/{TakeStockFixture.PantryLocId}");
        walkResp.EnsureSuccessStatusCode();
        var walkData = await walkResp.Content.ReadFromJsonAsync<TakeStockWalkResponse>();
        Assert.NotNull(walkData);
        Assert.Equal("Pantry", walkData!.LocationName);
        Assert.Contains(walkData.Rows, r => r.ProductId == TakeStockFixture.FlourId);

        var notFoundResp = await client.GetAsync($"/api/v1/take-stock/locations/{Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.NotFound, notFoundResp.StatusCode);
    }

    [Fact]
    public async Task Put_lots_attempts_deferred_gap_void_and_marks_counted_even_if_void_fails()
    {
        using var factory = new TakeStockVoidFailureFactory(TakeStockFixture.FlourId);
        var client = factory.CreateAuthClient(TakeStockFixture.HouseholdAId);
        var csrf = await FetchCsrfAsync(client);

        var req = new HttpRequestMessage(
            HttpMethod.Put,
            $"/api/v1/take-stock/locations/{TakeStockFixture.PantryLocId}/products/{TakeStockFixture.FlourId}/lots")
        {
            Content = JsonContent.Create(new SaveTakeStockLotsRequest(
            [
                new TakeStockLotAdjustmentDto(
                    EntryId: null,
                    Amount: 100m,
                    UnitId: TakeStockFixture.GramUnitId,
                    Reason: "Correction",
                    ExpiryDate: new DateOnly(2026, 9, 1),
                    SetExpiry: false),
            ])),
        };
        req.Headers.Add("X-CSRF-TOKEN", csrf);

        var resp = await client.SendAsync(req);
        resp.EnsureSuccessStatusCode();
        var body = await resp.Content.ReadFromJsonAsync<SaveTakeStockLotsResponse>();
        Assert.NotNull(body);
        Assert.Single(body!.Results);
        Assert.True(body.Results[0].IsSuccess);
        Assert.Equal(TakeStockFixture.FlourId, Assert.Single(factory.PoisonRepo.AttemptedProductIds));
        Assert.Equal("Counted today", body.CountedAgo);
    }

    [Fact]
    public async Task Post_items_forwards_catalog_default_location_distinct_from_walk_location()
    {
        using var factory = new TakeStockFragmentFactory();
        var client = factory.CreateAuthClient(TakeStockFixture.HouseholdAId);
        var csrf = await FetchCsrfAsync(client);

        var req = new HttpRequestMessage(
            HttpMethod.Post,
            $"/api/v1/take-stock/locations/{TakeStockFixture.PantryLocId}/items")
        {
            Content = JsonContent.Create(new AddTakeStockItemRequest(
                Name: "Sesame Oil",
                DefaultUnitId: TakeStockFixture.GramUnitId,
                CountedValue: 250m,
                CountedUnitId: TakeStockFixture.GramUnitId,
                NewGroupId: null,
                NewGroupName: null,
                CategoryId: null,
                DefaultLocationId: TakeStockFixture.FridgeLocId,
                ExpiryDate: null,
                ConversionFactor: null)),
        };
        req.Headers.Add("X-CSRF-TOKEN", csrf);

        var resp = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.Created, resp.StatusCode);
        var created = await resp.Content.ReadFromJsonAsync<AddTakeStockItemResponse>();
        Assert.NotNull(created);
        Assert.Equal("Sesame Oil", created!.ProductName);
        Assert.Equal(TakeStockFixture.GramUnitId, created.UnitId);
        Assert.Equal(250m, created.CountedValue);
        Assert.Equal(TakeStockFixture.FridgeLocId, factory.CatalogWriter.LastLocationId);
    }

    [Fact]
    public async Task Post_items_returns_conversion_problem_without_creating_an_orphan_product()
    {
        using var factory = new TakeStockConversionFactory();
        using var client = factory.CreateAuthClient(TakeStockFixture.HouseholdAId);
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", await FetchCsrfAsync(client));

        var response = await client.PostAsJsonAsync(
            $"/api/v1/take-stock/locations/{TakeStockFixture.PantryLocId}/items",
            new
            {
                name = "Rice",
                defaultUnitId = TakeStockFixture.GramUnitId,
                countedUnitId = factory.CupUnitId,
                countedValue = 2m,
            });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("needs_conversion", problem.GetProperty("errorCode").GetString());
        Assert.Equal(factory.CupUnitId, problem.GetProperty("fromUnitId").GetGuid());
        Assert.Equal(TakeStockFixture.GramUnitId, problem.GetProperty("toUnitId").GetGuid());
        Assert.Equal(0, factory.CatalogWriter.CreateCalls);
    }

    [Fact]
    public async Task Post_no_location_rejects_invalid_rows_before_writing_and_files_zero_count()
    {
        using var factory = new TakeStockNoLocationZeroCountFactory();
        using var client = factory.CreateAuthClient(TakeStockFixture.HouseholdAId);
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", await FetchCsrfAsync(client));
        var product = TakeStockFixture.FlourId;
        var pantry = TakeStockFixture.PantryLocId;
        var fridge = TakeStockFixture.FridgeLocId;

        var response = await client.PostAsJsonAsync("/api/v1/take-stock/no-location",
            new SaveTakeStockNoLocationRequest([
                new(product, pantry, 1m, Guid.Empty),
                new(product, pantry, -1m, TakeStockFixture.GramUnitId),
                new(product, pantry, 1m, TakeStockFixture.KgUnitId),
                new(product, Guid.Empty, 1m, TakeStockFixture.GramUnitId),
                new(Guid.NewGuid(), pantry, 0m, Guid.Empty),
                new(product, fridge, 0m, Guid.Empty),
            ]));

        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<SaveTakeStockNoLocationResponse>();
        Assert.NotNull(body);
        Assert.Equal(6, body.Results.Count);
        Assert.All(body.Results.Take(5), result =>
        {
            Assert.False(result.IsSuccess);
            Assert.False(string.IsNullOrWhiteSpace(result.Error));
        });
        Assert.True(body.Results[^1].IsSuccess);
        Assert.Equal(1, factory.CatalogWriter.SetLocationCalls);
        Assert.Equal(product, factory.CatalogWriter.LastSetProductId);
        Assert.Equal(fridge, factory.CatalogWriter.LastSetLocationId);
        Assert.Empty(factory.StockRepository.Items);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("9e50165c-0436-45d2-9b32-c15849e7e965", null)]
    [InlineData(null, "Oils")]
    public async Task Post_items_rejects_negative_opening_count_before_creating_product(string? groupId, string? groupName)
    {
        using var factory = new TakeStockFragmentFactory();
        using var client = factory.CreateAuthClient(TakeStockFixture.HouseholdAId);
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", await FetchCsrfAsync(client));

        var response = await client.PostAsJsonAsync(
            $"/api/v1/take-stock/locations/{TakeStockFixture.PantryLocId}/items",
            new
            {
                name = "Sesame Oil",
                defaultUnitId = TakeStockFixture.GramUnitId,
                countedValue = -1m,
                newGroupId = groupId,
                newGroupName = groupName,
            });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("validation_failed", problem.GetProperty("errorCode").GetString());
        Assert.True(problem.GetProperty("errors").TryGetProperty("countedValue", out _));
        Assert.Equal(0, factory.CatalogWriter.CreateCalls);
    }

    private static async Task<string> FetchCsrfAsync(HttpClient client)
    {
        var pageResp = await client.GetAsync($"/pantry/take-stock/{TakeStockFixture.PantryLocId}");
        pageResp.EnsureSuccessStatusCode();
        var html = await pageResp.Content.ReadAsStringAsync();
        var match = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");
        Assert.True(match.Success, "No antiforgery token found on Take Stock walk page.");
        return match.Groups[1].Value;
    }
}
