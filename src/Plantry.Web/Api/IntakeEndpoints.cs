using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;
using Plantry.Intake.Application;
using Plantry.Intake.Domain;
using Plantry.SharedKernel;
using Plantry.Web.Intake;

namespace Plantry.Web.Api;

internal static class IntakeEndpoints
{
    public static void MapIntakeEndpoints(this RouteGroupBuilder v1)
    {
        var intake = v1.MapGroup("/intake").WithTags("Intake").RequireAuthorization();
        intake.MapGet("/overview", OverviewAsync).Produces<IntakeOverviewResponse>();
        intake.MapPost("/receipts", UploadAsync).Accepts<IFormFile>("multipart/form-data")
            .Produces<IntakeUploadResult>(201).ProducesProblem(400).ProducesProblem(413).ProducesProblem(429);
        intake.MapPost("/receipts/sample", SampleAsync)
            .Produces<IntakeUploadResult>(201).ProducesProblem(422).ProducesProblem(429);
        intake.MapGet("/manual/options", (IntakeManualService manual, CancellationToken ct) =>
            manual.GetOptionsAsync(ct));
        intake.MapPost("/manual", ManualAsync).Produces<LoggedPurchase>(201)
            .ProducesProblem(400).ProducesProblem(422);
        intake.MapGet("/history", HistoryAsync).Produces<IntakeHistoryResponse>().ProducesProblem(400);

        var session = intake.MapGroup("/sessions/{id:guid}");
        session.MapGet("", DetailAsync).Produces<IntakeSessionView>().ProducesProblem(404).ProducesProblem(409);
        session.MapGet("/summary", SummaryAsync).Produces<IntakeSummary>().ProducesProblem(404);
        session.MapGet("/review", ReviewAsync).Produces<IntakeReviewResponse>().ProducesProblem(404).ProducesProblem(409);
        session.MapGet("/lines/{lineId:guid}/count-preview",
            async (Guid id, Guid lineId, Guid productId, IntakeReviewService review, CancellationToken ct,
                int? unitsPerCase, Guid? reviewToken, bool? clearFormat) =>
                ToResponse(await review.PreviewCountAsync(id, lineId, productId, ct, unitsPerCase, reviewToken,
                    clearFormat == true)))
            .Produces<CountPreview>().ProducesProblem(404).ProducesProblem(409);
        session.MapPost("/lines/{lineId:guid}/flag-association",
            async (Guid id, Guid lineId, IntakeSessionService service, CancellationToken ct) =>
            {
                var result = await service.FlagAssociationAsync(id, lineId, ct);
                return result.IsSuccess ? TypedResults.NoContent() : Problem(result.Error);
            }).Produces(204).ProducesProblem(404).ProducesProblem(409);
        session.MapPatch("/header", async (Guid id, IntakeHeaderEdit edit, IntakeReviewService review, CancellationToken ct) =>
            ToResponse(await review.CorrectHeaderAsync(id, edit, ct))).Produces<SavedIntakeHeader>().ProducesProblem(400).ProducesProblem(409);
        session.MapPut("/lines/{lineId:guid}", SaveLineAsync).Produces<SavedIntakeLine>()
            .ProducesProblem(400).ProducesProblem(404).ProducesProblem(409).ProducesProblem(422);
        session.MapPost("/lines/confirm-bulk", async (Guid id, IntakeBulkEdit edit, IntakeReviewService review, CancellationToken ct) =>
            ToResponse(await review.ConfirmAsync(id, edit, ct))).Produces<BulkConfirmation>().ProducesProblem(409).ProducesProblem(422);
        session.MapPost("/lines/{lineId:guid}/dismiss",
            async (Guid id, Guid lineId, IntakeReviewService review, CancellationToken ct, Guid? reviewToken) =>
                LineStatusResponse(await review.DismissAsync(id, lineId, ct, reviewToken), lineId, LineStatus.Dismissed))
            .Produces<IntakeLineStatus>().ProducesProblem(404).ProducesProblem(409);
        session.MapPost("/lines/{lineId:guid}/restore",
            async (Guid id, Guid lineId, IntakeReviewService review, CancellationToken ct, Guid? reviewToken) =>
                LineStatusResponse(await review.RestoreAsync(id, lineId, ct, reviewToken), lineId, LineStatus.Pending))
            .Produces<IntakeLineStatus>().ProducesProblem(404).ProducesProblem(409);
        session.MapPost("/lines/{lineId:guid}/reopen",
            async (Guid id, Guid lineId, IntakeReviewService review, CancellationToken ct, Guid? reviewToken) =>
                LineStatusResponse(await review.ReopenAsync(id, lineId, ct, reviewToken), lineId, LineStatus.Pending))
            .Produces<IntakeLineStatus>().ProducesProblem(404).ProducesProblem(409);
        session.MapPost("/commit", CommitAsync).Produces<IntakeSummary>().ProducesProblem(409).ProducesProblem(422);
        session.MapPost("/discard", DiscardAsync).Produces(204).ProducesProblem(409);
    }

    private static async Task<IResult> OverviewAsync(IntakeUploadService upload, CancellationToken ct)
    {
        var data = await upload.GetOverviewAsync(ct);
        return TypedResults.Ok(new IntakeOverviewResponse(data.AiAvailable, MoneyDisplay.Symbol(data.DisplayCurrency),
            data.RecentIntakes.Select(row => new RecentIntake(row.Id.Value, row.Store, row.CreatedAt,
                row.Status.ToString(), row.Amount)).ToList(), data.GroceriesTotal, data.ReceiptsScanned,
            data.ItemsInPantry, data.ExpiringSoonCount, IntakeUploadService.FormatReviewTime(data.AverageReviewTime)));
    }

    private static IResult? CheckUpload(HttpContext http, IntakeUploadService upload, Guid userId)
    {
        if (!upload.AiAvailable)
            return ApiProblem.Create(422, "Receipt scanning unavailable", "Enter a purchase manually.", "parse_unavailable");
        if (upload.RetryAfterSeconds(userId) is not { } seconds)
            return null;

        http.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
        return ApiProblem.Create(429, "Too many uploads", IntakeUploadService.RateLimitMessage, "rate_limited");
    }

    private static async Task<IResult> UploadAsync(HttpContext http, IntakeUploadService upload,
        ILogger<IntakeUploadService> logger, CancellationToken ct)
    {
        if (!Guid.TryParse(http.User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            return Problem(Error.Unauthorized);
        if (CheckUpload(http, upload, userId) is { } rejected)
            return rejected;

        var request = http.Request;
        if (!request.HasFormContentType)
            return ApiProblem.Create(400, "Missing image", "Choose a receipt photo.", "empty_image");
        if (request.ContentLength > IntakeUploadService.MaxImageBytes)
            return TooLarge();

        var limit = http.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (limit is { IsReadOnly: false })
            limit.MaxRequestBodySize = IntakeUploadService.MaxImageBytes;

        IFormCollection form;
        try
        {
            form = await request.ReadFormAsync(new FormOptions
            {
                MultipartBodyLengthLimit = IntakeUploadService.MaxImageBytes,
            }, ct);
        }
        catch (BadHttpRequestException ex) when (ex.StatusCode == 413)
        {
            logger.LogWarning(ex, "Rejected oversized receipt upload for user {UserId}.", userId);
            return TooLarge();
        }
        catch (InvalidDataException ex)
        {
            logger.LogWarning(ex, "Rejected malformed multipart receipt upload for user {UserId}.", userId);
            return ApiProblem.Create(400, "Invalid upload", "Choose a valid receipt photo under 10 MB.", "invalid_upload");
        }

        return Parsed(await upload.UploadAsync(form.Files.GetFile("receipt"), userId, ct));
    }

    private static IResult TooLarge() =>
        ApiProblem.Create(413, "File too large", "Keep the receipt photo under 10 MB.", "file_too_large");

    private static async Task<IResult> SampleAsync(HttpContext http, IntakeUploadService upload, CancellationToken ct)
    {
        if (!Guid.TryParse(http.User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            return Problem(Error.Unauthorized);
        return CheckUpload(http, upload, userId) ?? Parsed(await upload.SampleAsync(userId, ct));
    }

    private static IResult Parsed(Result<IntakeUploadResult> parsed) =>
        parsed.IsFailure ? Problem(parsed.Error) : TypedResults.Created($"/api/v1/intake/sessions/{parsed.Value.SessionId}/review", parsed.Value);

    private static async Task<IResult> ManualAsync(
        ClaimsPrincipal user, ManualIntakeRequest input, IntakeManualService manual, CancellationToken ct)
    {
        if (!Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            return Problem(Error.Unauthorized);

        var reference = await manual.GetReferenceAsync(ct);
        foreach (var line in input.Lines ?? [])
        {
            if (line is null || !ValidOptions(reference, line.UnitId, line.LocationId, line.NewProductDefaultUnitId,
                    line.NewProductDefaultLocationId, line.NewProductCategoryId))
                return InvalidOptions();
        }

        var lines = (input.Lines ?? []).Select(l => new ManualPurchaseLineInput(l.ProductId, l.NewProductName,
            l.NewProductCategoryId, l.NewProductDefaultUnitId, l.NewProductDefaultLocationId,
            l.Quantity, l.UnitId, l.LocationId, l.Price, l.ExpiryDate)).ToList();
        var result = await manual.LogAsync(userId, input.MerchantText, input.SelectedStoreId, input.PurchaseDate, lines, ct);
        return result.IsFailure ? Problem(result.Error)
            : TypedResults.Created($"/api/v1/intake/sessions/{result.Value.Value}", new LoggedPurchase(result.Value.Value));
    }

    private static bool ValidOptions(ReviewReferenceData reference, Guid? unit, Guid? location,
        Guid? defaultUnit, Guid? defaultLocation, Guid? category, bool allowMissingLocation = false) =>
        reference.Units.Any(u => u.Id == unit)
        && (allowMissingLocation && location is null || reference.Locations.Any(l => l.Id == location))
        && (defaultUnit is null || reference.Units.Any(u => u.Id == defaultUnit))
        && (defaultLocation is null || reference.Locations.Any(l => l.Id == defaultLocation))
        && (category is null || reference.Categories.Any(c => c.Id == category));

    private static IResult InvalidOptions() => ApiProblem.Create(422, "Invalid line",
        "Choose a valid unit, location and product details from this household.", "invalid_line_options");

    private static async Task<IResult> SaveLineAsync(Guid id, Guid lineId, IntakeLineEdit edit,
        IntakeReviewService review, IReviewReferenceDataProvider provider, CancellationToken ct)
    {
        var reference = await provider.GetAsync(ct);
        if (!ValidOptions(reference, edit.UnitId, edit.LocationId, edit.NewProductDefaultUnitId,
                edit.NewProductDefaultLocationId, edit.NewProductCategoryId, allowMissingLocation: edit.Quantity is null))
            return InvalidOptions();
        if (!edit.CreateNew && !reference.Products.Any(p => p.Id == edit.ProductId
                && (edit.SkuId == null || p.Skus.Any(s => s.Id == edit.SkuId))))
            return InvalidOptions();

        edit.LineId = lineId;
        return ToResponse(await review.SaveLineAsync(id, edit, ct));
    }

    private static async Task<IResult> HistoryAsync(long? before, int? take, IntakeHistoryService history, CancellationToken ct)
    {
        if (before is < -62135596800000 or > 253402300799999)
            return ApiProblem.Create(400, "Invalid cursor", "Choose a valid history cursor.", "invalid_cursor");
        var page = await history.ListAsync(before is { } value ? DateTimeOffset.FromUnixTimeMilliseconds(value) : null,
            Math.Clamp(take ?? GetIntakeHistoryQuery.DefaultPageSize, 1, 50), ct);
        return TypedResults.Ok(new IntakeHistoryResponse(MoneyDisplay.Symbol(page.DisplayCurrency), page.NextCursor,
            page.Blocks.Select(b => new HistoryBlock(b.Label, b.Rows.Select(r => new IntakeHistoryItem(
                r.Id.Value, r.Store, r.Date, r.Status.ToString(), r.SourceType.ToString(), r.ItemCount, r.Total)).ToList())).ToList()));
    }

    private static async Task<IResult> DetailAsync(Guid id, IntakeSessionService service, CancellationToken ct)
    {
        var result = await service.LoadAsync(id, ct);
        return result.IsFailure ? Problem(result.Error, service.Status) : TypedResults.Ok(result.Value);
    }

    private static async Task<IResult> SummaryAsync(Guid id, IntakeHistoryService history, CancellationToken ct) =>
        ToResponse(await history.SummaryAsync(id, ct));

    private static async Task<IResult> CommitAsync(Guid id, IntakeReviewService review, IntakeHistoryService history, CancellationToken ct, Guid? reviewToken)
    {
        var result = await review.CommitAsync(id, ct, reviewToken);
        return result.IsFailure ? Problem(result.Error) : await SummaryAsync(id, history, ct);
    }

    private static async Task<IResult> DiscardAsync(Guid id, IntakeReviewService review, CancellationToken ct, Guid? reviewToken)
    {
        var result = await review.DiscardAsync(id, ct, reviewToken);
        return result.IsFailure ? Problem(result.Error) : TypedResults.NoContent();
    }

    private static IResult LineStatusResponse(Result result, Guid lineId, LineStatus status) =>
        result.IsFailure ? Problem(result.Error) : TypedResults.Ok(new IntakeLineStatus(lineId, status.ToString()));

    private static async Task<IResult> ReviewAsync(Guid id, IntakeReviewService service, CancellationToken ct)
    {
        var result = await service.GetAsync(id, ct);
        if (result.IsFailure)
            return Problem(result.Error, service.Status);
        var h = result.Value;
        return TypedResults.Ok(new IntakeReviewResponse(id,
            h.MerchantText,
            h.SessionDate,
            h.Today,
            h.Products,
            h.Units,
            h.Locations,
            h.Categories,
            h.Stores,
            h.Lines,
            h.ScanVia,
            h.ScannedLabel,
            h.StoreBranch,
            h.PurchaseDate,
            h.PurchaseTime,
            h.MerchantTextRaw,
            h.SelectedStoreId,
            h.PurchaseDateRaw,
            h.PurchaseTimeRaw,
            h.Subtotal,
            h.Tax,
            h.Total,
            h.TrailingAverageBasket,
            h.Payment,
            h.ReceiptNo,
            h.CurrencySymbol,
            h.StagedProducts,
            h.OriginalMerchantText,
            h.EffectiveStoreId,
            h.ReviewToken));
    }

    private static IResult ToResponse<T>(Result<T> result) =>
        result.IsFailure ? Problem(result.Error) : TypedResults.Ok(result.Value);

    private static IResult Problem(Error error, ImportStatus? sessionStatus = null)
    {
        var code = JsonNamingPolicy.SnakeCaseLower.ConvertName(error.Code.Split('.').Last());
        var status = code switch
        {
            "not_found" => 404,
            "unauthorized" => 403,
            "file_too_large" => 413,
            "stale_review" or "session_not_ready" or "session_not_committed" or "invalid_transition" or
                "line_already_committed" or "line_already_dismissed" or "line_not_dismissed" or "line_not_confirmed" => 409,
            "empty_image" or "unsupported_content_type" or "invalid_image_signature" or "undecodable_image"
                or "validation_failed" or "invalid_purchase_date" or "invalid_purchase_time" or "no_lines_to_confirm" => 400,
            _ => 422,
        };
        var detail = code == "commit_failed" ? "Could not complete the purchase. Check intake history before retrying." : error.Description;
        return TypedResults.Problem(statusCode: status, title: "Intake request failed", detail: detail,
            extensions: new Dictionary<string, object?> { ["errorCode"] = code, ["sessionStatus"] = sessionStatus?.ToString() });
    }
}

public sealed record ManualIntakeRequest(string? MerchantText, Guid? SelectedStoreId, DateOnly PurchaseDate,
    IReadOnlyList<ManualIntakeLine>? Lines);
public sealed record ManualIntakeLine(Guid? ProductId, string? NewProductName, Guid? NewProductCategoryId,
    Guid? NewProductDefaultUnitId, Guid? NewProductDefaultLocationId, decimal Quantity, Guid UnitId, Guid LocationId,
    decimal? Price, DateOnly? ExpiryDate);
public sealed record LoggedPurchase(Guid SessionId);
public sealed record IntakeLineStatus(Guid LineId, string Status);
public sealed record RecentIntake(Guid Id, string? Store, DateTimeOffset CreatedAt, string Status, decimal? Amount);
public sealed record IntakeOverviewResponse(bool AiAvailable, string CurrencySymbol, IReadOnlyList<RecentIntake> RecentIntakes,
    decimal GroceriesTotal, int ReceiptsScanned, int ItemsInPantry, int ExpiringSoonCount, string AverageReviewTimeDisplay);
public sealed record IntakeHistoryItem(Guid Id, string? Store, DateOnly Date, string Status, string SourceType,
    int? ItemCount, decimal? Total);
public sealed record HistoryBlock(string Label, IReadOnlyList<IntakeHistoryItem> Rows);
public sealed record IntakeHistoryResponse(string CurrencySymbol, long? NextCursor, IReadOnlyList<HistoryBlock> Blocks);
public sealed record IntakeReviewResponse(Guid SessionId,
    string MerchantText,
    string SessionDate,
    string Today,
    IReadOnlyList<ProductHydration> Products,
    IReadOnlyList<UnitHydration> Units,
    IReadOnlyList<LocationHydration> Locations,
    IReadOnlyList<CategoryHydration> Categories,
    IReadOnlyList<StoreHydration> Stores,
    IReadOnlyList<LineHydration> Lines,
    string ScanVia,
    string ScannedLabel,
    string? StoreBranch,
    string? PurchaseDate,
    string? PurchaseTime,
    string? MerchantTextRaw,
    string? SelectedStoreId,
    string? PurchaseDateRaw,
    string? PurchaseTimeRaw,
    decimal? Subtotal,
    decimal? Tax,
    decimal? Total,
    decimal? TrailingAverageBasket,
    string? Payment,
    string? ReceiptNo,
    string CurrencySymbol,
    IReadOnlyList<StagedProductHydration>? StagedProducts,
    string? OriginalMerchantText,
    Guid? EffectiveStoreId,
    Guid? ReviewToken = null);
