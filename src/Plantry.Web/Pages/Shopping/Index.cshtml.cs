using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Plantry.Pantry.Domain;
using Plantry.Planning.Application;
using Plantry.Web.Pages.Shared;
using Plantry.Web.Shopping;

namespace Plantry.Web.Pages.Shopping;

[Authorize]
public sealed class IndexModel(
    ShoppingService shopping,
    ShoppingListQueryService queryService,
    IShoppingCatalogReader catalog,
    DisplayCurrencyAccessor displayCurrency) : PageModel
{
    public ShoppingListView? ShoppingList { get; private set; }
    public string DisplayCurrency { get; private set; } = "USD";
    public IReadOnlyList<SelectListItem> ProductOptions { get; private set; } = [];
    public IReadOnlyList<SelectListItem> UnitOptions { get; private set; } = [];
    public IReadOnlyList<ShoppingCategoryOption> CategoryOptions { get; private set; } = [];
    public IReadOnlyList<SelectListItem> InlineUnitOptions { get; private set; } = [];
    public IReadOnlyList<PantrySuggestion> Suggestions { get; private set; } = [];
    public bool SuggestionsOob { get; private set; }

    [BindProperty]
    public AddItemInputModel Input { get; set; } = new();

    public sealed class AddItemInputModel
    {
        public Guid? ProductId { get; set; }

        [MaxLength(200)]
        public string? FreeText { get; set; }

        [Range(0.000001, double.MaxValue, ErrorMessage = "Quantity must be greater than zero.")]
        public decimal? Quantity { get; set; }

        public Guid? UnitId { get; set; }
    }

    public async Task OnGetAsync()
    {
        await RefreshListAsync();
        await LoadAddOptionsAsync();
        Suggestions = await LoadSuggestionsAsync(ShoppingList);
    }

    private async Task RefreshListAsync()
    {
        ShoppingList = await queryService.GetListAsync();
        DisplayCurrency = await displayCurrency.GetAsync();
    }

    public async Task<ContentResult> OnGetFilterProductsAsync(string? q)
    {
        var matches = await shopping.SearchProductsAsync(q, limit: 20);
        var enc = HtmlEncoder.Default;
        var html = new StringBuilder();
        foreach (var match in matches)
        {
            string? stockBadge = null;
            if (match.HasStockRecord && match.OnHand is { } onHand)
            {
                if (onHand > 0)
                {
                    var lowClass = match.IsLow ? " low" : "";
                    stockBadge = $"""<span class="ostock{lowClass}">{enc.Encode(onHand.ToString("0.###"))} {enc.Encode(match.UnitCode ?? "")} in pantry</span>""";
                }
                else
                {
                    stockBadge = """<span class="ostock out">out</span>""";
                }
            }

            var parentHint = match.IsParent
                ? """<span class="rk">any variant</span>"""
                : null;

            html.Append(ProductSearchOptionRenderer.RenderSelectOption(
                match.ProductId.ToString(), match.Name, match.RankLabel, parentHint + stockBadge));
        }

        return Content(html.ToString(), "text/html");
    }

    public async Task<IActionResult> OnPostAddItemAsync()
    {
        var hasProduct = Input.ProductId.HasValue;
        var result = await shopping.AddItemAsync(
            Input.ProductId,
            Input.FreeText,
            Input.Quantity,
            Input.UnitId,
            note: null);

        if (result.IsFailure)
        {
            ModelState.AddModelError(string.Empty, result.Error.Description);
            return await RenderAddResultAsync(updateSuggestions: false);
        }

        ModelState.Clear();
        Input = new AddItemInputModel();
        return await RenderAddResultAsync(updateSuggestions: hasProduct);
    }

    private async Task<IActionResult> RenderAddResultAsync(bool updateSuggestions)
    {
        await RefreshListAsync();
        await LoadAddOptionsAsync();
        if (updateSuggestions)
        {
            Suggestions = await LoadSuggestionsAsync(ShoppingList);
            SuggestionsOob = true;
        }
        return Partial("_AddPostResult", this);
    }

    public async Task<IActionResult> OnPostCheckOffAsync(Guid listId, Guid itemId)
    {
        var result = await shopping.CheckOffAsync(listId, itemId, CurrentUserId);
        if (result.IsFailure && result.Error != Plantry.SharedKernel.Error.NotFound)
            return Forbid();

        await RefreshListAsync();
        await LoadAddOptionsAsync();
        return Partial("_ShoppingListWithSummary", this);
    }

    public async Task<IActionResult> OnPostUncheckItemAsync(Guid listId, Guid itemId)
    {
        var result = await shopping.UncheckItemAsync(listId, itemId);
        if (result.IsFailure && result.Error != Plantry.SharedKernel.Error.NotFound)
            return Forbid();

        await RefreshListAsync();
        await LoadAddOptionsAsync();
        return Partial("_ShoppingListWithSummary", this);
    }

    public async Task<IActionResult> OnPostDeleteItemAsync(Guid listId, Guid itemId)
    {
        var result = await shopping.DeleteItemAsync(listId, itemId);
        if (result.IsFailure && result.Error != Plantry.SharedKernel.Error.NotFound)
            return Forbid();

        await RefreshListAsync();
        await LoadAddOptionsAsync();
        Suggestions = await LoadSuggestionsAsync(ShoppingList);
        SuggestionsOob = true;
        return Partial("_DeleteItemResult", this);
    }

    public async Task<IActionResult> OnPostEditQuantityAsync(Guid listId, Guid itemId, decimal? quantity, Guid? unitId)
    {
        var result = await shopping.EditQuantityAsync(listId, itemId, quantity, unitId);
        if (result.IsFailure && result.Error != Plantry.SharedKernel.Error.NotFound)
            return Forbid();

        await RefreshListAsync();
        await LoadAddOptionsAsync();
        return Partial("_ShoppingListWithSummary", this);
    }

    public async Task<IActionResult> OnPostSetNoteAsync(Guid listId, Guid itemId, string? note)
    {
        var result = await shopping.SetNoteAsync(listId, itemId, note);
        if (result.IsFailure && result.Error != Plantry.SharedKernel.Error.NotFound)
            return Forbid();

        await RefreshListAsync();
        await LoadAddOptionsAsync();
        return Partial("_ShoppingListWithSummary", this);
    }

    public async Task<IActionResult> OnPostRecategorizeAsync(Guid listId, Guid itemId, Guid? categoryId)
    {
        var result = await shopping.SetCategoryAsync(listId, itemId, categoryId);
        if (result.IsFailure && result.Error != Plantry.SharedKernel.Error.NotFound)
            return Forbid();

        await RefreshListAsync();
        await LoadAddOptionsAsync();
        return Partial("_ShoppingListWithSummary", this);
    }

    public async Task<IActionResult> OnPostClearCheckedAsync()
    {
        await shopping.ClearCheckedAsync();
        await RefreshListAsync();
        await LoadAddOptionsAsync();
        Suggestions = await LoadSuggestionsAsync(ShoppingList);
        SuggestionsOob = true;
        return Partial("_ClearCheckedResult", this);
    }

    private async Task LoadAddOptionsAsync()
    {
        var candidates = await catalog.ListProductsAsync();
        ProductOptions = candidates
            .Select(p => new SelectListItem(p.Name, p.ProductId.ToString()))
            .ToList();

        var unitOptions = await catalog.ListUnitsAsync();
        UnitOptions = UnitSelectListBuilder.Build(
                unitOptions,
                u => u.UnitId.ToString(),
                u => $"{u.Code} — {u.Name}",
                u => DimensionExtensions.Parse(u.Dimension),
                u => u.Code)
            .Prepend(new SelectListItem("no unit", ""))
            .ToList();

        InlineUnitOptions = UnitSelectListBuilder.Build(
            unitOptions,
            u => u.UnitId.ToString(),
            u => u.Code,
            u => DimensionExtensions.Parse(u.Dimension),
            u => u.Code);

        CategoryOptions = await catalog.ListCategoriesAsync();
    }

    public Task<IReadOnlyList<PantrySuggestion>> LoadSuggestionsAsync(
        ShoppingListView? list,
        CancellationToken ct = default) =>
        shopping.LoadSuggestionsAsync(list, ct);

    private Guid CurrentUserId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
}

public sealed record ShoppingListPartialModel(
    ShoppingListView? List,
    IReadOnlyList<SelectListItem> ProductOptions,
    IReadOnlyList<SelectListItem> UnitOptions,
    IReadOnlyList<ShoppingCategoryOption> CategoryOptions,
    IReadOnlyList<SelectListItem> InlineUnitOptions,
    bool Oob);

public sealed record PantrySuggestionsPartialModel(
    IReadOnlyList<PantrySuggestion> Suggestions,
    bool Oob);

public sealed record ShoppingSummaryPartialModel(
    ShoppingListView? List,
    bool Oob,
    string DisplayCurrency = "USD");

public sealed record ShoppingItemPartialModel(
    ShoppingListItemView Item,
    IReadOnlyList<ShoppingCategoryOption> CategoryOptions,
    IReadOnlyList<SelectListItem> UnitOptions);
