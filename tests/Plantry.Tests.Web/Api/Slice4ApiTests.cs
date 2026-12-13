using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Plantry.Market.Application;
using Plantry.Market.Domain;
using Plantry.Pantry.Domain;
using Plantry.SharedKernel;
using Plantry.SharedKernel.Domain;
using Plantry.Web.Api;
using Plantry.Web.Deals;
using Xunit;

namespace Plantry.Tests.Web.Api;

public sealed class Slice4ApiTests : IClassFixture<ApiAnonymousFactory>
{
    private readonly ApiAnonymousFactory _anonFactory;

    public Slice4ApiTests(ApiAnonymousFactory anonFactory) => _anonFactory = anonFactory;

    [Theory]
    [InlineData("/api/v1/shopping")]
    [InlineData("/api/v1/shopping/products/search?q=milk")]
    [InlineData("/api/v1/deals")]
    [InlineData("/api/v1/deals/review")]
    [InlineData("/api/v1/deals/review/products/search?q=milk")]
    public async Task Unauthenticated_slice4_endpoints_return_401_not_redirect(string path)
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
    public async Task Mutating_shopping_endpoint_without_csrf_returns_400_invalid_csrf_token()
    {
        await using var factory = new Slice2AuthenticatedFactory();
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(Infrastructure.TestAuthHandler.HouseholdHeader, factory.HouseholdId.Value.ToString());

        var resp = await client.PostAsJsonAsync(
            "/api/v1/shopping/items",
            new AddShoppingItemRequest(null, "Parchment paper", 1m, null, null));

        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        Assert.Equal("invalid_csrf_token", doc.RootElement.GetProperty("errorCode").GetString());
    }

    [Fact]
    public async Task Mutating_deals_endpoint_without_csrf_returns_400_invalid_csrf_token()
    {
        await using var factory = new Slice2AuthenticatedFactory();
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(Infrastructure.TestAuthHandler.HouseholdHeader, factory.HouseholdId.Value.ToString());

        var resp = await client.PostAsJsonAsync(
            $"/api/v1/deals/{Guid.NewGuid()}/add-to-shopping",
            new AddDealToShoppingRequest(Guid.NewGuid()));

        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        Assert.Equal("invalid_csrf_token", doc.RootElement.GetProperty("errorCode").GetString());
    }

    [Fact]
    public void HydrateUnitDisplay_withholds_percent_delta_across_distinct_count_units()
    {
        var hid = HouseholdId.New();
        var pack = Unit.Create(hid, "pack", "Pack", Dimension.Count, 1m);
        var each = Unit.Create(hid, "ea", "Each", Dimension.Count, 1m);
        var kg = Unit.Create(hid, "kg", "Kilogram", Dimension.Mass, 1000m);
        var g = Unit.Create(hid, "g", "Gram", Dimension.Mass, 1m, isBase: true);

        var unitById = new Dictionary<Guid, Unit>
        {
            [pack.Id.Value] = pack,
            [each.Id.Value] = each,
            [kg.Id.Value] = kg,
            [g.Id.Value] = g,
        };

        var countMismatchDeal = new DealReviewView(
            DealId.New(), Guid.NewGuid(), "Metro", "EGGS 12 PACK", null, null, 3.99m, 1m,
            new DateOnly(2026, 7, 1), new DateOnly(2026, 7, 7),
            MatchConfidence.High, "Matched", Guid.NewGuid(), "Eggs", DealStatus.Pending, false,
            UnitId: pack.Id.Value,
            SuggestedProductUnitId: each.Id.Value,
            Purchase: new DealPurchaseContext(0.50m, 3.99m, 698m, null, new DateOnly(2026, 6, 20)));

        var hydratedCount = DealReviewService.HydrateUnitDisplay(countMismatchDeal, unitById);
        Assert.Equal("pack", hydratedCount.DealUnitCode);
        Assert.Equal("ea", hydratedCount.SuggestedProductUnitCode);
        Assert.NotNull(hydratedCount.Purchase);
        Assert.Null(hydratedCount.Purchase!.PercentDelta);
        Assert.Null(hydratedCount.Purchase!.DealUnitPrice);

        var massCompatibleDeal = countMismatchDeal with
        {
            UnitId = kg.Id.Value,
            SuggestedProductUnitId = g.Id.Value,
            Purchase = new DealPurchaseContext(0.01m, 0.008m, -20m, null, new DateOnly(2026, 6, 20)),
        };

        var hydratedMass = DealReviewService.HydrateUnitDisplay(massCompatibleDeal, unitById);
        Assert.Equal(-20m, hydratedMass.Purchase!.PercentDelta);
    }

    [Fact]
    public void Bulk_outcome_toasts_format_all_success_partial_and_all_failed()
    {
        Assert.Equal("Confirmed 1 match", DealReviewService.ConfirmOutcomeToast(1, 0));
        Assert.Equal("Confirmed 3 matches", DealReviewService.ConfirmOutcomeToast(3, 0));
        Assert.Equal("Confirmed 2, 1 failed", DealReviewService.ConfirmOutcomeToast(2, 1));
        Assert.Equal("Couldn't confirm — 2 failed. Try again.", DealReviewService.ConfirmOutcomeToast(0, 2));

        Assert.Equal("Dismissed 1 deal", DealReviewService.DismissOutcomeToast(1, 0));
        Assert.Equal("Dismissed 4 deals", DealReviewService.DismissOutcomeToast(4, 0));
        Assert.Equal("Dismissed 3, 2 failed", DealReviewService.DismissOutcomeToast(3, 2));
        Assert.Equal("Couldn't dismiss — 1 failed. Try again.", DealReviewService.DismissOutcomeToast(0, 1));
    }

    private sealed class FixedClock(DateTimeOffset utcNow) : IClock
    {
        public DateTimeOffset UtcNow => utcNow;
        public TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
        public DateTimeOffset ToLocal(DateTimeOffset utc) => utc;
    }
}
