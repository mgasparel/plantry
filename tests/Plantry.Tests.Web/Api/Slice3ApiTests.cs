using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Plantry.Intake.Application;
using Plantry.Intake.Domain;
using Plantry.Pantry.Application;
using Plantry.Pantry.Domain;
using Plantry.Web.Api;
using Plantry.Web.Pantry;
using Plantry.Web.Today;
using Xunit;

namespace Plantry.Tests.Web.Api;

public sealed class Slice3ApiTests : IClassFixture<ApiAnonymousFactory>
{
    private readonly ApiAnonymousFactory _anonFactory;

    public Slice3ApiTests(ApiAnonymousFactory anonFactory) => _anonFactory = anonFactory;

    [Theory]
    [InlineData("/api/v1/today")]
    [InlineData("/api/v1/pantry/products")]
    [InlineData("/api/v1/pantry/add-stock-options")]
    [InlineData("/api/v1/pantry/products/00000000-0000-0000-0000-000000000001")]
    [InlineData("/api/v1/pantry/products/00000000-0000-0000-0000-000000000001/lots/00000000-0000-0000-0000-000000000002/move-preview")]
    [InlineData("/api/v1/pantry/products/00000000-0000-0000-0000-000000000001/lots/00000000-0000-0000-0000-000000000002/amend-preview")]
    public async Task Unauthenticated_slice3_endpoints_return_401_not_redirect(string path)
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
    public async Task Mutating_pantry_endpoint_without_csrf_returns_400_invalid_csrf_token()
    {
        await using var factory = new Slice2AuthenticatedFactory();
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(Infrastructure.TestAuthHandler.HouseholdHeader, factory.HouseholdId.Value.ToString());

        var resp = await client.PostAsJsonAsync(
            "/api/v1/pantry/stock",
            new AddPantryStockRequest(Guid.NewGuid(), 2m, Guid.NewGuid(), Guid.NewGuid(), null));

        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        Assert.Equal("invalid_csrf_token", doc.RootElement.GetProperty("errorCode").GetString());
    }

    [Fact]
    public void Today_banner_subtitle_drops_stale_email_copy()
    {
        var now = new DateTimeOffset(2026, 6, 15, 14, 0, 0, TimeSpan.Zero);
        var row = new PendingReviewRow(ImportSessionId.New(), "Costco", now.AddHours(-2), 4, null);

        var sub = TodayDashboardQuery.BuildBannerSub(row, now);

        Assert.DoesNotContain("email", sub, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("Receipt · 2 hours ago", sub);
    }

    [Fact]
    public void Pantry_sort_by_qty_keeps_unstocked_rows_last_in_both_directions()
    {
        var items = new[]
        {
            new PantryListItem(Guid.NewGuid(), "Unstocked B", null, null, false, 0m, "g", 0, null, ExpiryTone.None, IsStocked: false),
            new PantryListItem(Guid.NewGuid(), "Milk", "Dairy", "Fridge", false, 1m, "L", 1, null, ExpiryTone.Ok, IsStocked: true),
            new PantryListItem(Guid.NewGuid(), "Flour", "Baking", "Pantry", false, 5m, "kg", 1, null, ExpiryTone.Ok, IsStocked: true),
            new PantryListItem(Guid.NewGuid(), "Unstocked A", null, null, false, 0m, "g", 0, null, ExpiryTone.None, IsStocked: false),
        };

        var asc = PantryListQuery.ApplySort(items, "qty", descending: false).Select(i => i.Name).ToArray();
        var desc = PantryListQuery.ApplySort(items, "qty", descending: true).Select(i => i.Name).ToArray();

        Assert.Equal(["Milk", "Flour", "Unstocked A", "Unstocked B"], asc);
        Assert.Equal(["Flour", "Milk", "Unstocked A", "Unstocked B"], desc);
    }

    [Fact]
    public void Consume_notice_and_opened_toast_formatting_match_domain_contract()
    {
        var entryId = StockEntryId.New();
        var outcome = new ConsumeOutcome(
            Deductions: [],
            ShortfallAmount: 1m,
            RequestUnitId: Guid.NewGuid(),
            AutoOpened: [new MarkOpenedOutcome(entryId, new DateOnly(2026, 8, 5), DefaultApplied: true)]);

        var notice = PantryProductDetailService.BuildConsumeNotice(outcome);
        Assert.NotNull(notice);
        Assert.Contains("1 could not be satisfied", notice);
        Assert.Contains("Marked opened — now expires 5 Aug 2026.", notice);

        var openToast = PantryProductDetailService.FormatMarkOpenedToast(
            new MarkOpenedOutcome(entryId, new DateOnly(2026, 8, 5), DefaultApplied: true));
        Assert.Equal("Opened — now expires 5 Aug 2026", openToast);

        var unmarkToast = PantryProductDetailService.FormatUnmarkedToast(
            new UnmarkOpenedOutcome(entryId, new DateOnly(2026, 8, 5)));
        Assert.Equal("Unmarked — expiry stays 5 Aug 2026", unmarkToast);
    }
}
