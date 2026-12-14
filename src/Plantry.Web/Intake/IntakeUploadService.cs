using Plantry.Identity.Services;
using System.Threading.RateLimiting;
using Plantry.Intake.Application;
using Plantry.Intake.Domain;
using Plantry.Pantry.Application;
using Plantry.SharedKernel;
using Plantry.SharedKernel.Domain;
using Plantry.SharedKernel.Tenancy;

namespace Plantry.Web.Intake;

public sealed record IntakeUploadResult(Guid SessionId, string Status, string? ParseError);

public sealed record IntakeOverview(
    bool AiAvailable, string DisplayCurrency, IReadOnlyList<RecentIntakeRow> RecentIntakes,
    decimal GroceriesTotal, int ReceiptsScanned, int ItemsInPantry, int ExpiringSoonCount,
    TimeSpan? AverageReviewTime);

public sealed class IntakeUploadService(
    IImportSessionRepository sessions,
    IReceiptParser parser,
    ICatalogHintProvider hints,
    IClock clock,
    ITenantContext tenant,
    InventoryQueryService inventoryQueries,
    ReceiptUploadRateLimiter uploadRateLimiter,
    IReceiptImagePreprocessor imagePreprocessor,
    DisplayCurrencyAccessor displayCurrency,
    ILogger<IntakeUploadService> logger,
    ILogger<ParseSessionCommand> parseLogger)
{
    public bool AiAvailable => parser is not DisabledReceiptParser;

    /// <summary>Accepted image content types — keeps obviously-wrong uploads off the AI pipeline.</summary>
    private static readonly HashSet<string> AllowedContentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "image/jpeg", "image/png", "image/webp", "image/heic", "image/heif",
    };

    /// <summary>Upper bound on receipt image size (10 MB) — a cheap guard before we buffer bytes.</summary>
    public const long MaxImageBytes = 10 * 1024 * 1024;

    public async Task<IntakeOverview> GetOverviewAsync(CancellationToken ct)
    {
        if (tenant.HouseholdId is not { } hid)
            return new IntakeOverview(AiAvailable, "USD", [], 0, 0, 0, 0, null);

        var householdId = HouseholdId.From(hid);
        var currency = await displayCurrency.GetAsync(ct);
        var recent = await new GetRecentSessionsQuery(sessions).ExecuteAsync(householdId, take: 8, ct);
        var monthly = await new GetMonthlyIntakeStatsQuery(sessions, clock).ExecuteAsync(householdId, ct);
        return new IntakeOverview(AiAvailable, currency, recent, monthly.GroceriesTotal, monthly.ReceiptsScanned,
            await inventoryQueries.CountInStockAsync(ct), await inventoryQueries.CountExpiringSoonAsync(ct),
            monthly.AverageReviewTime);
    }

    public static string FormatReviewTime(TimeSpan? average)
    {
        if (average is not { } t)
            return "—";

        var totalSeconds = (int)Math.Round(t.TotalSeconds, MidpointRounding.AwayFromZero);
        if (totalSeconds < 60)
            return $"{totalSeconds}s";

        return $"{totalSeconds / 60}m {totalSeconds % 60}s";
    }

    public const string RateLimitMessage =
        "You've uploaded a lot of receipts in a short time. Please wait a moment and try again.";

    public int? RetryAfterSeconds(Guid userId)
    {
        var key = tenant.HouseholdId?.ToString() ?? userId.ToString();
        using var lease = uploadRateLimiter.AttemptAcquire(key);
        if (lease.IsAcquired)
            return null;

        var seconds = lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter)
            ? (int)Math.Ceiling(retryAfter.TotalSeconds)
            : 60;
        logger.LogWarning("Receipt upload rate-limited for {PartitionKey}, retry after {RetryAfterSeconds}s.",
            key, seconds);
        return seconds;
    }

    public async Task<Result<IntakeUploadResult>> UploadAsync(IFormFile? file, Guid userId, CancellationToken ct)
    {
        if (file is null || file.Length == 0)
            return Error.Custom("empty_image", "Choose a receipt photo to upload.");
        if (file.Length > MaxImageBytes)
            return Error.Custom("file_too_large", "That image is too large — keep it under 10 MB.");
        if (!AllowedContentTypes.Contains(file.ContentType))
            return Error.Custom("unsupported_content_type", "Upload a photo (JPEG, PNG, WebP, or HEIC).");

        using var stream = new MemoryStream();
        await file.CopyToAsync(stream, ct);
        var bytes = stream.ToArray();
        if (!ReceiptImageSignature.IsAllowedImage(bytes))
        {
            logger.LogWarning("Rejected unsupported receipt image for household {HouseholdId}.", tenant.HouseholdId);
            return Error.Custom("invalid_image_signature",
                "That file doesn't look like a supported image. Upload a JPEG, PNG, WebP, or HEIC photo.");
        }

        var processed = imagePreprocessor.Process(bytes, file.ContentType);
        if (processed.IsFailure)
        {
            logger.LogWarning("Receipt preprocessing failed for household {HouseholdId}: {ErrorCode}.",
                tenant.HouseholdId, processed.Error.Code);
            return Error.Custom("undecodable_image", processed.Error.Description);
        }

        return await ParseAsync(parser, processed.Value.Bytes, processed.Value.ContentType, userId, ct);
    }

    public Task<Result<IntakeUploadResult>> SampleAsync(Guid userId, CancellationToken ct) =>
        // Never submit placeholder bytes to a live AI provider.
        ParseAsync(parser is FakeReceiptParser or DisabledReceiptParser ? parser : new SampleReceiptParser(),
            [0xFF, 0xD8, 0xFF, 0xE0], "image/jpeg", userId, ct);

    private async Task<Result<IntakeUploadResult>> ParseAsync(
        IReceiptParser receiptParser, byte[] bytes, string contentType, Guid userId, CancellationToken ct)
    {
        var result = await new ParseSessionCommand(bytes, contentType, userId,
            sessions, receiptParser, hints, clock, tenant, parseLogger).ExecuteAsync(ct);
        if (result.IsFailure)
            return result.Error;

        var session = await sessions.FindAsync(result.Value, ct);
        return new IntakeUploadResult(result.Value.Value, (session?.Status ?? ImportStatus.Failed).ToString(),
            session?.ParseError);
    }
}
