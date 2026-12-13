using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Plantry.Intake.Application;
using Plantry.Intake.Domain;
using Plantry.Pantry.Application;
using Plantry.Web.Intake;
using Plantry.SharedKernel;
using Plantry.SharedKernel.Domain;
using Plantry.SharedKernel.Tenancy;

namespace Plantry.Web.Pages.Intake;

/// <summary>
/// SPEC §2a receipt upload (the hero AI intake entry point). The user picks a photo/file; the form
/// posts the raw bytes to <see cref="ParseSessionCommand"/>, which persists the image as the 1:1
/// <c>ImportReceipt</c> and runs the synchronous, untrusted AI parse. The command soft-fails to
/// <c>Failed</c> rather than throwing, so this page never trusts the parse — it only stages the
/// session and routes the user to the review form (Ready) or surfaces a retry affordance (Failed).
/// </summary>
[Authorize]
// Pre-buffer abuse guards: reject an oversized upload at the request level, BEFORE ASP.NET buffers the
// body, in addition to the post-bind IntakeUploadService.MaxImageBytes check below (defense-in-depth + a friendly message for
// sub-limit files). RequestSizeLimit caps the whole request body; RequestFormLimits caps the multipart part.
[RequestSizeLimit(IntakeUploadService.MaxImageBytes)]
[RequestFormLimits(MultipartBodyLengthLimit = IntakeUploadService.MaxImageBytes)]
[method: ActivatorUtilitiesConstructor]
public sealed class UploadModel(IntakeUploadService upload, IClock clock) : PageModel
{
    public UploadModel(
        IImportSessionRepository sessions,
        IReceiptParser parser,
        ICatalogHintProvider hints,
        IClock clock,
        ITenantContext tenant,
        InventoryQueryService inventoryQueries,
        ReceiptUploadRateLimiter uploadRateLimiter,
        IReceiptImagePreprocessor imagePreprocessor,
        DisplayCurrencyAccessor displayCurrency,
        ILogger<UploadModel> logger,
        ILogger<ParseSessionCommand> parseLogger)
        : this(new IntakeUploadService(sessions, parser, hints, clock, tenant, inventoryQueries,
            uploadRateLimiter, imagePreprocessor, displayCurrency, logger, parseLogger), clock) { }

    public IClock Clock => clock;
    public bool AiAvailable => upload.AiAvailable;
    public IntakeOverview Overview { get; private set; } = new(false, "USD", [], 0, 0, 0, 0, null);
    public string DisplayCurrency => Overview.DisplayCurrency;
    public IReadOnlyList<RecentIntakeRow> RecentIntakes => Overview.RecentIntakes;
    public decimal GroceriesTotal => Overview.GroceriesTotal;
    public int ReceiptsScanned => Overview.ReceiptsScanned;
    public int ItemsInPantry => Overview.ItemsInPantry;
    public int ExpiringSoonCount => Overview.ExpiringSoonCount;
    public TimeSpan? AverageReviewTime => Overview.AverageReviewTime;

    [BindProperty]
    [Required(ErrorMessage = "Choose a receipt photo to upload.")]
    public IFormFile? Receipt { get; set; }

    public async Task OnGetAsync(CancellationToken ct) =>
        Overview = await upload.GetOverviewAsync(ct);

    /// <summary>Re-upload affordance from the failure fragment: swaps a fresh, empty form back in.</summary>
    public IActionResult OnGetRetry()
    {
        Receipt = null;
        return Partial("_UploadForm", this);
    }

    public async Task<IActionResult> OnPostSampleAsync(CancellationToken ct) =>
        CheckRateLimit() ?? ParseResult(await upload.SampleAsync(CurrentUserId, ct));

    private IActionResult? CheckRateLimit()
    {
        if (upload.RetryAfterSeconds(CurrentUserId) is { } seconds)
        {
            Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
            ModelState.AddModelError(string.Empty, IntakeUploadService.RateLimitMessage);
            return UploadFormResult(StatusCodes.Status429TooManyRequests);
        }

        return null;
    }

    public async Task<IActionResult> OnPostParseAsync(CancellationToken ct)
    {
        if (CheckRateLimit() is { } rejection)
            return rejection;

        if (!ModelState.IsValid)
            return UploadFormResult(StatusCodes.Status400BadRequest);
        return ParseResult(await upload.UploadAsync(Receipt, CurrentUserId, ct));
    }

    private IActionResult ParseResult(Result<IntakeUploadResult> result)
    {
        if (result.IsFailure)
        {
            ModelState.AddModelError(nameof(Receipt), result.Error.Description);
            return UploadFormResult(StatusCodes.Status400BadRequest);
        }

        if (result.Value.Status == nameof(ImportStatus.Failed))
            return Partial("_UploadFailed", new UploadFailedModel(ImportSessionId.From(result.Value.SessionId),
                result.Value.ParseError ?? "We couldn't read that receipt. Try a clearer photo."));

        Response.Headers["HX-Redirect"] = Url.Page("/Intake/Review", new { id = result.Value.SessionId })!;
        return new EmptyResult();
    }

    private Guid CurrentUserId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    /// <summary>
    /// Formats a month's grocery total as currency for the "This month" card via the single culture-free
    /// <see cref="MoneyDisplay"/> formatter (plantry-2x6e.2): always two decimals, the household display
    /// currency's symbol, deterministic regardless of server locale (e.g. <c>$482.19</c>, <c>€0.00</c>).
    /// </summary>
    public static string FormatMoney(decimal amount, string currency) =>
        MoneyDisplay.Format(amount, currency);

    /// <summary>
    /// Humanizes the month's average review time for the card footer: <c>"2m 40s"</c> a minute or over,
    /// <c>"48s"</c> under a minute, and an em-dash (<c>"—"</c>) when null (no committed sessions this month).
    /// Rounded to whole seconds.
    /// </summary>
    public static string FormatReviewTime(TimeSpan? average) =>
        IntakeUploadService.FormatReviewTime(average);

    /// <summary>
    /// Re-renders the upload form fragment with the given HTTP status. Validation and abuse rejections
    /// carry a structured 400/429 (rather than a bland 200) while still returning the fragment htmx swaps
    /// into <c>#upload-region</c>, keeping the page-model validation UX coherent with the status code.
    /// </summary>
    private PartialViewResult UploadFormResult(int statusCode)
    {
        var result = Partial("_UploadForm", this);
        result.StatusCode = statusCode;
        return result;
    }
}

/// <summary>View model for the parse-failure fragment: the staged session id (so the user has a record
/// of the attempt) plus the soft-fail message to surface, with a re-upload affordance.</summary>
public sealed record UploadFailedModel(ImportSessionId SessionId, string Message);
