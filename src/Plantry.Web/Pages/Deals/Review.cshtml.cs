using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Plantry.Market.Application;
using Plantry.SharedKernel;
using Plantry.Web.Deals;
using Plantry.Web.Pages.Shared;

namespace Plantry.Web.Pages.Deals;

[Authorize]
public sealed class ReviewModel(DealReviewService reviewService) : PageModel
{
    public string DisplayCurrency { get; private set; } = "USD";
    public IReadOnlyList<DealReviewView> Deals { get; private set; } = [];
    public FlyerRail Rail { get; private set; } = new([]);
    public FlyerBlock? ActiveFlyer { get; private set; }
    public string? ActiveFlyerKey { get; private set; }
    public int ReviewedCount { get; private set; }
    public int TotalCount { get; private set; }
    public int OverallPercent => TotalCount == 0 ? 0 : (int)Math.Round(ReviewedCount * 100.0 / TotalCount);
    public bool IsSingleCorrection { get; private set; }
    public bool ShowHandoff { get; private set; }

    public IReadOnlyList<DealReviewView> Step1Deals { get; private set; } = [];
    public IReadOnlyList<DealReviewView> Step2Deals { get; private set; } = [];
    public IReadOnlyList<DealReviewView> Step3Deals { get; private set; } = [];
    public ReviewStep ActiveStep { get; private set; } = ReviewStep.Confirm;
    public IReadOnlySet<Guid> UncheckedIds { get; private set; } = new HashSet<Guid>();

    public int StepCount(ReviewStep step) => step switch
    {
        ReviewStep.Confirm => Step1Deals.Count,
        ReviewStep.Judgement => Step2Deals.Count,
        ReviewStep.Everything => Step3Deals.Count,
        _ => 0,
    };

    public ReviewStep? FirstNonEmptyStep()
    {
        foreach (var s in new[] { ReviewStep.Confirm, ReviewStep.Judgement, ReviewStep.Everything })
            if (StepCount(s) > 0)
                return s;
        return null;
    }

    public ReviewStep? NextWorkStep()
    {
        foreach (var s in new[] { ReviewStep.Confirm, ReviewStep.Judgement, ReviewStep.Everything })
            if (s != ActiveStep && StepCount(s) > 0)
                return s;
        return null;
    }

    public IReadOnlyList<SelectListItem> UnitOptions { get; private set; } = [];
    public IReadOnlyList<SelectListItem> CategoryOptions { get; private set; } = [];
    public IReadOnlyList<SelectListItem> LocationOptions { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(Guid? dealId, string? flyer, int? step, CancellationToken ct = default)
    {
        if (dealId is { } id)
        {
            var single = await reviewService.GetSingleDealAsync(id, ct);
            ApplySheetOptions(single.SheetOptions);
            DisplayCurrency = single.DisplayCurrency;
            if (single.Deal is not null)
            {
                IsSingleCorrection = true;
                Deals = [single.Deal];
                return Page();
            }
            return RedirectToPage("./Review");
        }

        await PopulateQueueAsync(flyer, step, autoAdvance: false, ct);
        return Request.Headers.ContainsKey("HX-Request")
            ? Partial("_ReviewQueue", this)
            : Page();
    }

    public async Task<IActionResult> OnGetSearchProductsAsync(string q, CancellationToken ct = default)
    {
        var hits = await reviewService.SearchProductsAsync(q, ct);
        var html = string.Join("", hits.Select(h =>
            ProductSearchOptionRenderer.RenderPickProductOption(
                h.ProductId.ToString(), h.Name, h.RankLabel ?? string.Empty,
                [new ProductOptionField("track", "true", "track", "'true'")])));
        return Content(html, "text/html");
    }

    public async Task<IActionResult> OnPostSetCheckAsync(
        [FromForm] Guid dealId, [FromForm] bool isChecked, CancellationToken ct = default)
    {
        var result = await reviewService.SetStep1CheckAsync(dealId, isChecked, ct);
        if (result.IsFailure && result.Error == Error.Unauthorized)
            return Forbid();
        return new NoContentResult();
    }

    public async Task<IActionResult> OnPostConfirmAsync(
        [FromQuery] Guid dealId, [FromQuery] string? flyer, [FromQuery] int? step, CancellationToken ct = default)
    {
        var result = await reviewService.ConfirmAsync(dealId, CurrentUserId, ct);
        if (result.IsFailure && result.Error == Error.Unauthorized)
            return Forbid();
        if (result.IsFailure && result.Error != Error.NotFound)
            SetToast("Couldn't confirm that deal — try again.");

        return await QueueFragmentAsync(flyer, step, ct);
    }

    public async Task<IActionResult> OnPostCorrectAsync([FromForm] CorrectDealForm form, CancellationToken ct = default)
    {
        var result = await reviewService.CorrectAsync(
            new CorrectDealInput(
                form.DealId,
                form.ProductId,
                form.NewProductName,
                form.NewProductUnitId,
                form.NewProductCategoryId,
                form.NewProductDefaultLocationId),
            CurrentUserId,
            ct);

        if (result.IsFailure && result.Error == Error.Unauthorized)
            return Forbid();
        if (result.IsFailure)
            SetToast("Couldn't save that correction — try again.");

        return await QueueFragmentAsync(form.Flyer, form.Step, ct);
    }

    public async Task<IActionResult> OnPostRejectAsync(
        [FromQuery] Guid dealId, [FromQuery] string? flyer, [FromQuery] int? step, CancellationToken ct = default)
    {
        var result = await reviewService.RejectAsync(dealId, CurrentUserId, rememberNegative: false, ct);
        if (result.IsFailure && result.Error == Error.Unauthorized)
            return Forbid();
        if (result.IsFailure)
            SetToast("Couldn't dismiss that deal — try again.");

        return await QueueFragmentAsync(flyer, step, ct);
    }

    public async Task<IActionResult> OnPostConfirmAllAsync(
        [FromQuery] string? flyer, [FromQuery] int? step,
        [FromForm(Name = "dealIds")] Guid[]? dealIds, [FromForm] bool checklistCommit = false,
        CancellationToken ct = default)
    {
        var result = await reviewService.ConfirmAllAsync(flyer, dealIds, checklistCommit, CurrentUserId, ct);
        if (result.IsFailure && result.Error == Error.Unauthorized)
            return Forbid();
        if (result.IsSuccess && result.Value.ToastMessage is { } toast)
            SetToast(toast);

        return await QueueFragmentAsync(flyer, step, ct);
    }

    public async Task<IActionResult> OnPostDismissAllAsync(
        [FromQuery] string? flyer, [FromQuery] int? step,
        [FromForm(Name = "dealIds")] Guid[]? dealIds, CancellationToken ct = default)
    {
        var result = await reviewService.DismissAllAsync(flyer, dealIds, CurrentUserId, ct);
        if (result.IsFailure && result.Error == Error.Unauthorized)
            return Forbid();
        if (result.IsSuccess && result.Value.ToastMessage is { } toast)
            SetToast(toast);

        return await QueueFragmentAsync(flyer, step, ct);
    }

    private void SetToast(string message) =>
        Response.Headers["HX-Trigger"] = System.Text.Json.JsonSerializer.Serialize(
            new Dictionary<string, object> { ["deals-bulk-done"] = new { message } });

    private async Task<IActionResult> QueueFragmentAsync(string? flyer, int? step, CancellationToken ct)
    {
        await PopulateQueueAsync(flyer, step, autoAdvance: true, ct);
        return Partial("_ReviewQueue", this);
    }

    private async Task PopulateQueueAsync(string? flyer, int? step, bool autoAdvance, CancellationToken ct)
    {
        var data = await reviewService.GetQueueAsync(flyer, step, autoAdvance, ct);
        ApplySheetOptions(data.SheetOptions);
        DisplayCurrency = data.DisplayCurrency;
        ApplyQueue(data.Queue);

        if (!ShowHandoff && ActiveFlyer is not null && Request.Headers.ContainsKey("HX-Request"))
            Response.Headers["HX-Push-Url"] = $"/Deals/Review?flyer={ActiveFlyerKey}&step={(int)ActiveStep}";
    }

    private void ApplyQueue(DealReviewQueueView view)
    {
        Deals = view.Deals;
        Rail = view.Rail;
        ActiveFlyer = view.ActiveFlyer;
        ActiveFlyerKey = view.ActiveFlyerKey;
        ReviewedCount = view.ReviewedCount;
        TotalCount = view.TotalCount;
        ShowHandoff = view.ShowHandoff;
        Step1Deals = view.Step1Deals;
        Step2Deals = view.Step2Deals;
        Step3Deals = view.Step3Deals;
        ActiveStep = view.ActiveStep;
        UncheckedIds = view.UncheckedIds;
    }

    private void ApplySheetOptions(DealReviewSheetOptions options)
    {
        UnitOptions = UnitSelectListBuilder.BuildFromUnits(
            options.Units,
            u => u.Id.Value.ToString(),
            u => u.Code);

        CategoryOptions = options.Categories
            .Select(c => new SelectListItem(c.Name, c.Id.Value.ToString()))
            .ToList();

        LocationOptions = options.Locations
            .Select(l => new SelectListItem(l.Name, l.Id.Value.ToString()))
            .ToList();
    }

    public string SearchUrl => Url.Page("./Review", "SearchProducts")!;

    private Guid CurrentUserId =>
        Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : Guid.Empty;

    public sealed class CorrectDealForm
    {
        public Guid DealId { get; init; }
        public Guid? ProductId { get; init; }
        public string? NewProductName { get; init; }
        public Guid? NewProductUnitId { get; init; }
        public Guid? NewProductCategoryId { get; init; }
        public Guid? NewProductDefaultLocationId { get; init; }
        public string? Flyer { get; init; }
        public int? Step { get; init; }
    }
}
