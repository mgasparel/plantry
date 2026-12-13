using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Plantry.Recipes.Application;
using Plantry.Recipes.Domain;
using Plantry.Web.Recipes;

namespace Plantry.Web.Pages.Recipes;

[Authorize]
public sealed class DetailsModel(RecipeDetailService details, ArchiveRecipe archiveRecipe) : PageModel
{
    public string DisplayCurrency => details.DisplayCurrency;
    public RecipeDetailView Recipe => details.Recipe;
    public RecipeRatingView Rating => details.Rating;
    public DetailsFulfilmentCardModel FulfilmentCard => details.FulfilmentCard;
    public string? SaveError { get; private set; }

    [BindProperty(SupportsGet = true)]
    public Guid Id { get; set; }

    /// <summary>
    /// Set to <c>true</c> only by the editor's post-save redirect after a qualifying edit (plantry-qll2.3): a
    /// change to the ingredient ProductId set on a Diet-tagged recipe. Drives the deferred diet-tag nudge
    /// placeholder. A plain recipe view carries no such flag, so the LLM check runs only on the post-save
    /// landing — never on a browse (no corpus sweep).
    /// </summary>
    [BindProperty(SupportsGet = true, Name = "dietNudge")]
    public bool DietNudge { get; set; }

    /// <summary>
    /// Comma-joined ids of the including PARENT recipes the editor's cheap reverse-ripple guard flagged after saving
    /// THIS recipe as a sub (recipe-composition.md D10 / plantry-fqb0.7). Set only on the editor's post-save redirect
    /// (<c>?rippleParents=g1,g2</c>); a plain view carries none, so the per-parent LLM check runs only on the save
    /// landing — never on a browse. Parsed into <see cref="RippleParentIds"/>.
    /// </summary>
    [BindProperty(SupportsGet = true, Name = "rippleParents")]
    public string? RippleParents { get; set; }

    /// <summary>
    /// Parsed, de-duplicated parent ids from <see cref="RippleParents"/> (empty on a plain view). Each renders one
    /// deferred htmx ripple-nudge placeholder on this sub's landing (recipe-composition.md D10).
    /// </summary>
    public IReadOnlyList<Guid> RippleParentIds { get; private set; } = [];

    public bool ShowDietNudgeCheck => DietNudge;

    private async Task<bool> LoadDetailAsync(CancellationToken ct)
    {
        RippleParentIds = ParseRippleParents(RippleParents);
        return await details.LoadDetailAsync(Id, CurrentUserId(), null, ct);
    }

    public async Task<IActionResult> OnGetAsync(CancellationToken ct) =>
        await LoadDetailAsync(ct) ? Page() : NotFound();

    /// <summary>
    /// Archives the recipe with the N5 guard (recipe-composition.md D12). On success redirects to the browse
    /// list; when the archive is blocked because the recipe is still included by others, the page re-renders
    /// with the domain error surfaced as a validation banner (no 500). Returns 404 if the recipe is gone.
    /// </summary>
    public async Task<IActionResult> OnPostArchiveAsync(CancellationToken ct)
    {
        var result = await archiveRecipe.ExecuteAsync(RecipeId.From(Id), ct);
        if (result.IsSuccess)
            return RedirectToPage("/Recipes/Index");

        // Blocked (N5) or not found — re-render Details so the error shows in context.
        if (!await LoadDetailAsync(ct))
            return NotFound();
        SaveError = result.Error.Description;
        return Page();
    }

    public async Task<IActionResult> OnPostRateAsync(int stars, CancellationToken ct)
    {
        if (stars is < 0 or > 5) return BadRequest();
        var userId = CurrentUserId();
        if (userId == Guid.Empty) return Forbid();
        var result = await details.RateAsync(Id, userId, stars, ct);
        if (result.IsFailure) return result.Error == Plantry.SharedKernel.Error.NotFound ? NotFound() : BadRequest();
        return Partial("_RecipeRatingHouseholdSummary", result.Value with { Oob = true });
    }

    public async Task<IActionResult> OnGetPhotoAsync(CancellationToken ct)
    {
        var photo = await details.PhotoAsync(Id, ct);
        return photo is null ? NotFound() : File(photo.Content, photo.ContentType);
    }

    public async Task<IActionResult> OnGetFulfilmentAsync(int servings, CancellationToken ct)
    {
        var card = await details.CardAsync(Id, servings, null, ct);
        return card is null ? NotFound() : Partial("_DetailsFulfilmentCard", card);
    }

    public Task<IActionResult> OnPostAddMissingAsync(int servings, CancellationToken ct) =>
        ShopAsync(servings, false, ct);

    public Task<IActionResult> OnPostAddAllAsync(int servings, CancellationToken ct) =>
        ShopAsync(servings, true, ct);

    private async Task<IActionResult> ShopAsync(int servings, bool all, CancellationToken ct)
    {
        var result = await details.ShopAsync(Id, servings, all, ct);
        if (result.IsSuccess) return Partial("_DetailsFulfilmentCard", result.Value);
        if (result.Error == Plantry.SharedKernel.Error.NotFound) return NotFound();
        if (result.Error == Plantry.SharedKernel.Error.Unauthorized) return Forbid();
        return BadRequest();
    }

    private Guid CurrentUserId() =>
        Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : Guid.Empty;

    private static IReadOnlyList<Guid> ParseRippleParents(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return [];

        var ids = new List<Guid>();
        var seen = new HashSet<Guid>();
        foreach (var segment in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (Guid.TryParse(segment, out var id) && seen.Add(id))
                ids.Add(id);
        }
        return ids;
    }

}
