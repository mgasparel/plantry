using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Plantry.Intake.Application;
using Plantry.Intake.Domain;
using Plantry.Tests.Web.Infrastructure;
using Plantry.Web.Intake;

namespace Plantry.Tests.Web.Api;

public sealed class Slice6ApiTests
{
    private const string Root = "/api/v1/intake";

    [Fact]
    public async Task Review_is_authenticated_tenant_scoped_and_csrf_protected()
    {
        using var factory = new ReviewFragmentFactory();
        var url = $"{Root}/sessions/{factory.SessionAId}";
        using var client = factory.CreateClient(new() { AllowAutoRedirect = false });
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(url + "/review")).StatusCode);
        Authenticate(client, ReviewSessionFixture.HouseholdBId);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(url + "/review")).StatusCode);
        using var owner = factory.CreateClient();
        Authenticate(owner, ReviewSessionFixture.HouseholdAId);
        await AssertProblem(await owner.PostAsync(url + "/discard", null), HttpStatusCode.BadRequest, "invalid_csrf_token");
        Assert.Equal(ImportStatus.Ready, factory.SessionA.Status);
    }

    [Fact]
    public async Task Pending_commit_and_bad_header_return_problem_details_then_line_edits_refresh_review()
    {
        using var factory = new ReviewFragmentFactory();
        using var client = factory.CreateClient();
        Authenticate(client, ReviewSessionFixture.HouseholdAId);
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", TestAuthHandler.CsrfToken(factory.Services, client));
        var url = $"{Root}/sessions/{factory.SessionAId}";

        Guid? Token() => factory.SessionA.ReviewToken;
        await AssertProblem(await client.PostAsync(url + "/commit", null),
            HttpStatusCode.Conflict, "stale_review");
        await AssertProblem(await client.PostAsync(url + "/commit?reviewToken=" + Token(), null),
            HttpStatusCode.UnprocessableEntity, "unresolved_line");
        await AssertProblem(await client.PatchAsJsonAsync(url + "/header", new { purchaseDate = "not a date" }),
            HttpStatusCode.BadRequest, "invalid_purchase_date");

        var first = factory.SessionA.Lines.Single(l => l.LineNo == 1);
        var second = factory.SessionA.Lines.Single(l => l.LineNo == 2);
        await AssertProblem(await client.PostAsJsonAsync(url + "/lines/confirm-bulk",
            new { reviewToken = Token(), lineIds = new[] { first.Id.Value, second.Id.Value } }),
            HttpStatusCode.UnprocessableEntity, "line_not_confirmable");
        Assert.Equal(LineStatus.Pending, first.Status);

        var confirmed = await client.PostAsJsonAsync(url + "/lines/confirm-bulk", new { reviewToken = Token(), lineIds = new[] { first.Id.Value } });
        confirmed.EnsureSuccessStatusCode();
        Assert.Equal(LineStatus.Confirmed, first.Status);
        var item = $"{url}/lines/{second.Id.Value}";
        var edit = new
        {
            productId = ReviewSessionFixture.EggsProductId,
            unitId = ReviewSessionFixture.EachUnitId,
            locationId = ReviewSessionFixture.FridgeLocationId,
            quantity = 3,
            price = 4.75m,
            reviewToken = Token(),
        };
        (await client.PutAsJsonAsync(item, edit)).EnsureSuccessStatusCode();
        Assert.Equal(LineStatus.Confirmed, second.Status);
        Assert.Equal(3m, second.Quantity);
        var withFormat = new { edit.productId, edit.unitId, edit.locationId, edit.quantity, edit.price, reviewToken = Token(), format = new { unitsPerCase = 12 } };
        (await client.PutAsJsonAsync(item, withFormat)).EnsureSuccessStatusCode();
        var saved = await client.GetFromJsonAsync<JsonElement>(url + "/review");
        Assert.Equal(12, saved.GetProperty("lines")[1].GetProperty("approvedPerCase").GetInt32());
        var token = saved.GetProperty("reviewToken").GetGuid();
        (await client.PutAsJsonAsync(item, new
        {
            edit.productId, edit.unitId, edit.locationId, edit.quantity, edit.price, reviewToken = token
        })).EnsureSuccessStatusCode();
        await AssertProblem(await client.PostAsync(item + "/dismiss?reviewToken=" + token, null),
            HttpStatusCode.Conflict, "stale_review");
        Assert.Equal(LineStatus.Confirmed, second.Status);
        Assert.Equal(12, second.ApprovedPerCase);
        var cleared = new { edit.productId, edit.unitId, edit.locationId, edit.quantity, edit.price, reviewToken = Token(), format = new { unitsPerCase = (int?)null } };
        (await client.PutAsJsonAsync(item, cleared)).EnsureSuccessStatusCode();
        var refreshed = await client.GetFromJsonAsync<JsonElement>(url + "/review");
        Assert.Equal(JsonValueKind.Null, refreshed.GetProperty("lines")[1].GetProperty("approvedPerCase").ValueKind);
        (await client.PostAsync(item + "/reopen?reviewToken=" + Token(), null)).EnsureSuccessStatusCode();
        Assert.Equal(LineStatus.Pending, second.Status);
        (await client.PostAsync(item + "/dismiss?reviewToken=" + Token(), null)).EnsureSuccessStatusCode();
        Assert.Equal(LineStatus.Dismissed, second.Status);
        (await client.PostAsync(item + "/restore?reviewToken=" + Token(), null)).EnsureSuccessStatusCode();
        Assert.Equal(LineStatus.Pending, second.Status);
        var review = await client.GetFromJsonAsync<JsonElement>(url + "/review");
        Assert.False(review.TryGetProperty("commitUrl", out _));
        Assert.Equal("Confirmed", review.GetProperty("lines")[0].GetProperty("line").GetProperty("status").GetString());
    }

    [Fact]
    public async Task Case_preview_and_save_use_the_same_reviewed_unit_without_a_saved_pack()
    {
        using var factory = new ReviewFragmentFactory();
        var line = factory.SessionA.AddLine(9, "CASES", SuggestedConfidence.High, null, cases: 2);
        var milk = ReviewSessionFixture.MilkProductId;
        var each = ReviewSessionFixture.EachUnitId;
        var location = ReviewSessionFixture.FridgeLocationId;
        Assert.True(line.Confirm(milk, null, 24m, each, location, null, 12m, format: new(12)).IsSuccess);
        using var client = factory.CreateClient();
        Authenticate(client, ReviewSessionFixture.HouseholdAId);
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", TestAuthHandler.CsrfToken(factory.Services, client));
        var session = $"{Root}/sessions/{factory.SessionAId}";
        var review = await client.GetFromJsonAsync<JsonElement>(session + "/review");
        var token = review.GetProperty("reviewToken").GetGuid();
        var item = $"{session}/lines/{line.Id.Value}";
        var query = $"{item}/count-preview?reviewToken={token}&unitsPerCase=12&productId=";
        var preview = (await client.GetFromJsonAsync<CountPreview>(query + milk))!;
        Assert.Null(preview.Pack);
        Assert.Equal(each, preview.UnitId);
        Assert.Equal(24m, preview.Quantity);

        var edit = new { reviewToken = token, productId = milk, unitId = each, quantity = 24m,
            locationId = location, price = 12m, breakdown = line.Breakdown };
        await AssertProblem(await client.PutAsJsonAsync(item, edit with { unitId = ReviewSessionFixture.LitreUnitId }),
            HttpStatusCode.UnprocessableEntity, "invalid_format");
        (await client.PutAsJsonAsync(item, edit)).EnsureSuccessStatusCode();
        Assert.Equal(each, line.UnitId);
    }

    [Fact]
    public async Task Volume_cases_without_pack_history_preview_only_an_explicit_size_in_the_stocking_unit()
    {
        using var factory = new ReviewFragmentFactory();
        var line = factory.SessionA.AddLine(9, "MILK 2 CASES", SuggestedConfidence.High, null,
            suggestedProductId: ReviewSessionFixture.MilkProductId, suggestedUnitLabel: "L",
            cases: 2, printedPerCase: 8);
        var reference = ReviewSessionFixture.ReferenceData();
        var garage = new ReviewLocationOption(Guid.NewGuid(), "Garage");
        using var configured = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddScoped<IReviewReferenceDataProvider>(_ => new FakeReviewReferenceDataProvider(
                reference with { Locations = [.. reference.Locations, garage] }))));
        using var client = configured.CreateClient();
        Authenticate(client, ReviewSessionFixture.HouseholdAId);
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", TestAuthHandler.CsrfToken(configured.Services, client));
        var session = $"{Root}/sessions/{factory.SessionAId}";
        (await client.PatchAsJsonAsync(session + "/header", new
        {
            merchantText = "Fresh Mart", selectedStoreId = ReviewSessionFixture.FreshMartStoreId,
            reviewToken = factory.SessionA.ReviewToken,
        })).EnsureSuccessStatusCode();
        Assert.Equal(ItemSource.Unfamiliar, line.Match!.Source);
        Assert.Null(line.Match.Pack);
        var item = $"{session}/lines/{line.Id.Value}";
        var url = item + "/count-preview" +
            $"?productId={ReviewSessionFixture.MilkProductId}&reviewToken={factory.SessionA.ReviewToken}";

        async Task<CountPreview> Preview(string query) =>
            (await client.GetFromJsonAsync<CountPreview>(url + query))!;

        var explicitSize = await Preview("&unitsPerCase=12");
        Assert.Equal(24m, explicitSize.Quantity);
        Assert.Equal(ReviewSessionFixture.LitreUnitId, explicitSize.UnitId);
        Assert.Null(explicitSize.Pack);
        Assert.Null((await Preview("")).Quantity);
        Assert.Null((await Preview("&clearFormat=true")).Quantity);
        Assert.Null((await Preview("&unitsPerCase=12&clearFormat=true")).Quantity);
        Assert.Equal(LineStatus.Pending, line.Status);
        Assert.Null(line.ApprovedPerCase);

        var portions = new PurchasePortion[]
        {
            new(12m, explicitSize.UnitId, ReviewSessionFixture.FridgeLocationId, new DateOnly(2026, 8, 21)),
            new(12m, explicitSize.UnitId, garage.Id, new DateOnly(2026, 8, 24)),
        };
        var edit = new
        {
            reviewToken = factory.SessionA.ReviewToken, productId = ReviewSessionFixture.MilkProductId,
            unitId = explicitSize.UnitId, locationId = portions[0].LocationId, quantity = explicitSize.Quantity,
            format = new { unitsPerCase = 12 }, breakdown = new PurchaseBreakdown(2, 1, 12m, portions),
        };
        var each = ReviewSessionFixture.EachUnitId;
        await AssertProblem(await client.PutAsJsonAsync(item, edit with
        {
            unitId = each, breakdown = new PurchaseBreakdown(2, 1, 12m, portions.Select(p => p with { UnitId = each }).ToArray()),
        }), HttpStatusCode.UnprocessableEntity, "invalid_format");
        Assert.Equal(LineStatus.Pending, line.Status);
        Assert.Equal(edit.reviewToken, factory.SessionA.ReviewToken);
        (await client.PutAsJsonAsync(item, edit)).EnsureSuccessStatusCode();
        Assert.Equal(LineStatus.Confirmed, line.Status);
        Assert.Equal(12, line.ApprovedPerCase);
        Assert.Equal(portions, line.Breakdown!.Portions);
    }

    [Fact]
    public async Task Receipt_save_validates_actual_destinations_instead_of_the_unused_shared_location()
    {
        using var factory = new ReviewFragmentFactory();
        using var client = factory.CreateClient();
        Authenticate(client, ReviewSessionFixture.HouseholdAId);
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", TestAuthHandler.CsrfToken(factory.Services, client));
        var line = factory.SessionA.Lines.Single(l => l.LineNo == 2);
        var url = $"{Root}/sessions/{factory.SessionAId}/lines/{line.Id.Value}";
        var archived = Guid.NewGuid();
        var unitId = ReviewSessionFixture.EachUnitId;
        var first = new PurchasePortion(1m, unitId, ReviewSessionFixture.FridgeLocationId, new DateOnly(2026, 8, 22));
        var second = first with { Quantity = 2m, ExpiryDate = new DateOnly(2026, 8, 24) };
        var edit = new
        {
            reviewToken = factory.SessionA.ReviewToken, productId = ReviewSessionFixture.EggsProductId,
            unitId, locationId = archived, quantity = 3,
            breakdown = new PurchaseBreakdown(Portions: [first, second]),
        };
        await AssertProblem(await client.PutAsJsonAsync(url, edit with
        {
            breakdown = new PurchaseBreakdown(Portions: [first, second with { LocationId = archived }])
        }), HttpStatusCode.UnprocessableEntity, "invalid_line_options");
        (await client.PutAsJsonAsync(url, edit)).EnsureSuccessStatusCode();
        Assert.Equal(new[] { first, second }, line.Breakdown!.Portions);
    }

    [Fact]
    public async Task Prepared_review_rejects_omitted_and_superseded_tokens_after_store_change()
    {
        using var factory = new ReviewFragmentFactory();
        using var client = factory.CreateClient();
        Authenticate(client, ReviewSessionFixture.HouseholdAId);
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", TestAuthHandler.CsrfToken(factory.Services, client));
        var url = $"{Root}/sessions/{factory.SessionAId}";
        var pending = factory.SessionA.Lines.Single(l => l.LineNo == 2);
        var line = $"{url}/lines/{pending.Id.Value}";
        var before = factory.SessionA.ReviewToken;
        (await client.PatchAsJsonAsync(url + "/header", new
        {
            merchantText = "Fresh Mart", selectedStoreId = ReviewSessionFixture.FreshMartStoreId, reviewToken = before
        })).EnsureSuccessStatusCode();
        var current = factory.SessionA.ReviewToken;
        Assert.NotEqual(before, current);
        Assert.NotNull(pending.Match);
        foreach (var token in new[] { null, before })
        {
            var query = token is null ? "" : "?reviewToken=" + token;
            await AssertProblem(await client.PutAsJsonAsync(line, new
            {
                productId = ReviewSessionFixture.EggsProductId, unitId = ReviewSessionFixture.EachUnitId,
                locationId = ReviewSessionFixture.FridgeLocationId, quantity = 3, reviewToken = token
            }), HttpStatusCode.Conflict, "stale_review");
            await AssertProblem(await client.PatchAsJsonAsync(url + "/header", new { merchantText = "Other", reviewToken = token }),
                HttpStatusCode.Conflict, "stale_review");
            await AssertProblem(await client.PostAsJsonAsync(url + "/lines/confirm-bulk",
                new { lineIds = new[] { pending.Id.Value }, reviewToken = token }), HttpStatusCode.Conflict, "stale_review");
            foreach (var action in new[] { "dismiss", "restore", "reopen" })
                await AssertProblem(await client.PostAsync(line + "/" + action + query, null),
                    HttpStatusCode.Conflict, "stale_review");
            foreach (var action in new[] { "discard", "commit" })
                await AssertProblem(await client.PostAsync(url + "/" + action + query, null),
                    HttpStatusCode.Conflict, "stale_review");
        }
        Assert.Equal(current, factory.SessionA.ReviewToken);
        Assert.Equal(ImportStatus.Ready, factory.SessionA.Status);
        Assert.Equal(LineStatus.Pending, pending.Status);
        Assert.Null(pending.Quantity);
        Assert.Equal("Fresh Mart", factory.SessionA.MerchantText);
    }

    [Fact]
    public async Task Amended_purchase_shows_original_and_corrected_quantity_only_to_its_household()
    {
        using var factory = new IntakeHistorySessionFragmentFactory();
        var line = Assert.Single(factory.CommittedManual.Lines);
        Assert.True(line.MarkAmended(3m, DateTimeOffset.UnixEpoch).IsSuccess);
        using var client = factory.CreateClient();
        Authenticate(client, IntakeHistoryFixture.HouseholdAId);
        var url = $"{Root}/sessions/{factory.CommittedManual.Id.Value}";
        var detail = await client.GetFromJsonAsync<JsonElement>(url);
        var row = detail.GetProperty("lines")[0];
        Assert.Equal(line.Quantity, row.GetProperty("quantity").GetDecimal());
        Assert.Equal(3m, row.GetProperty("amendedQuantity").GetDecimal());
        Assert.Equal("3 g", row.GetProperty("amendedQuantityDisplay").GetString());
        using var other = factory.CreateClient();
        Authenticate(other, IntakeHistoryFixture.HouseholdBId);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync(url)).StatusCode);
        var flagUrl = $"{url}/lines/{line.Id.Value}/flag-association";
        other.DefaultRequestHeaders.Add("X-CSRF-TOKEN", TestAuthHandler.CsrfToken(factory.Services, other));
        Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsync(flagUrl, null)).StatusCode);
        Assert.False(line.AssociationFlagged);
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", TestAuthHandler.CsrfToken(factory.Services, client));
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync(flagUrl, null)).StatusCode);
        var flagged = await client.GetFromJsonAsync<JsonElement>(url);
        Assert.True(flagged.GetProperty("lines")[0].GetProperty("associationFlagged").GetBoolean());
        Assert.Equal(3m, flagged.GetProperty("lines")[0].GetProperty("amendedQuantity").GetDecimal());
    }

    [Fact]
    public async Task Forged_image_is_rejected_and_second_request_gets_retry_after()
    {
        using var factory = UploadFragmentFactory.WithBurstLimit(1);
        using var configured = factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services => services.AddScoped<IReceiptParser, FakeReceiptParser>()));
        using var client = configured.CreateClient();
        Authenticate(client, ReviewSessionFixture.HouseholdAId);
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", TestAuthHandler.CsrfToken(configured.Services, client));
        using var content = new MultipartFormDataContent();
        var file = new ByteArrayContent("invalid"u8.ToArray());
        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        content.Add(file, "receipt", "test.png");
        await AssertProblem(await client.PostAsync(Root + "/receipts", content),
            HttpStatusCode.BadRequest, "invalid_image_signature");
        var limited = await client.PostAsync(Root + "/receipts", content);
        await AssertProblem(limited, HttpStatusCode.TooManyRequests, "rate_limited");
        Assert.NotNull(limited.Headers.RetryAfter);
    }

    private static void Authenticate(HttpClient client, Guid householdId) =>
        client.DefaultRequestHeaders.Add(TestAuthHandler.HouseholdHeader, householdId.ToString());

    private static async Task AssertProblem(HttpResponseMessage response, HttpStatusCode status, string errorCode)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(errorCode, problem.GetProperty("errorCode").GetString());
    }
}
