using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Plantry.SharedKernel;
using Plantry.Web.Intake;

namespace Plantry.Web.Pages.Intake;

[Authorize]
public sealed class ReviewModel(IntakeReviewService review, ILogger<ReviewModel> logger) : PageModel
{
    [BindProperty(SupportsGet = true)]
    public Guid Id { get; set; }

    public string IslandHydrationJson { get; private set; } = "null";

    public async Task<IActionResult> OnGetAsync(CancellationToken ct)
    {
        var result = await review.GetAsync(Id, BuildHandlerUrls(), ct);
        if (result.IsFailure)
            return result.Error.Code switch
            {
                "Unauthorized" => Forbid(),
                "NotFound" => NotFound(),
                _ => RedirectToPage("/Pantry/Index"),
            };

        IslandHydrationJson = JsonSerializer.Serialize(result.Value, IntakeHydrationJson.Options);
        return Page();
    }

    // Preserve the original island JSON contract until Razor retirement.
    private async Task<IActionResult> EditAsync<TEdit, TResponse>(
        Func<Guid, TEdit, CancellationToken, Task<Result<TResponse>>> action, CancellationToken ct)
        where TEdit : class, new()
    {
        TEdit? edit;
        try
        {
            edit = await JsonSerializer.DeserializeAsync<TEdit>(Request.Body, JsonSerializerOptions.Web, ct);
        }
        catch (JsonException ex)
        {
            logger.LogWarning(ex, "Could not read {EditType} for intake session {SessionId}.", typeof(TEdit).Name, Id);
            return JsonError("Invalid request body.");
        }

        var result = await action(Id, edit ?? new TEdit(), ct);
        if (result.IsFailure)
            return JsonError(result.Error.Description);

        var body = JsonSerializer.SerializeToNode(result.Value, IntakeHydrationJson.Options)!.AsObject();
        body["error"] = null;
        return new JsonResult(body);
    }

    public Task<IActionResult> OnPostSaveLineAsync(CancellationToken ct) =>
        EditAsync<IntakeLineEdit, SavedIntakeLine>(review.SaveLineAsync, ct);

    public Task<IActionResult> OnPostConfirmLinesAsync(CancellationToken ct) =>
        EditAsync<IntakeBulkEdit, BulkConfirmation>(review.ConfirmAsync, ct);

    public Task<IActionResult> OnPostCorrectHeaderAsync(CancellationToken ct) =>
        EditAsync<IntakeHeaderEdit, SavedIntakeHeader>(review.CorrectHeaderAsync, ct);

    public async Task<IActionResult> OnPostDismissLineAsync([FromQuery] Guid lineId, CancellationToken ct) =>
        LineResult(await review.DismissAsync(Id, lineId, ct), "Dismissed");

    public async Task<IActionResult> OnPostRestoreLineAsync([FromQuery] Guid lineId, CancellationToken ct) =>
        LineResult(await review.RestoreAsync(Id, lineId, ct), "Pending");

    public async Task<IActionResult> OnPostReopenLineAsync([FromQuery] Guid lineId, CancellationToken ct) =>
        LineResult(await review.ReopenAsync(Id, lineId, ct), "Pending");

    private IActionResult LineResult(Result result, string status) =>
        result.IsFailure ? JsonError(result.Error.Description) : new JsonResult(new { status, error = (string?)null });

    public async Task<IActionResult> OnPostCommitAsync(CancellationToken ct) =>
        RedirectResult(await review.CommitAsync(Id, ct), Url.Page("/Intake/Done", new { Id }));

    public async Task<IActionResult> OnPostDiscardAsync(CancellationToken ct) =>
        RedirectResult(await review.DiscardAsync(Id, ct), Url.Page("/Intake/Upload"));

    private IActionResult RedirectResult(Result result, string? redirectUrl) =>
        result.IsFailure ? JsonError(result.Error.Description) : new JsonResult(new { redirectUrl, error = (string?)null });

    private ReviewHandlerUrls BuildHandlerUrls() => new(
        Commit: Url.Page("./Review", "Commit", new { Id })!,
        Discard: Url.Page("./Review", "Discard", new { Id })!,
        SaveLine: Url.Page("./Review", "SaveLine", new { Id })!,
        DismissLine: Url.Page("./Review", "DismissLine", new { Id })!,
        RestoreLine: Url.Page("./Review", "RestoreLine", new { Id })!,
        Reopen: Url.Page("./Review", "ReopenLine", new { Id })!,
        ConfirmLines: Url.Page("./Review", "ConfirmLines", new { Id })!,
        CorrectHeader: Url.Page("./Review", "CorrectHeader", new { Id })!);

    private IActionResult JsonError(string message) =>
        new JsonResult(new { error = message }) { StatusCode = 200 };

}
