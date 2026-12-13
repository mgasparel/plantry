using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Plantry.Pantry.Application;
using Plantry.SharedKernel;
using Plantry.Web.Pantry;

namespace Plantry.Web.Pages.Pantry.TakeStock;

[Authorize]
public sealed class NoLocationModel(TakeStockService takeStock) : PageModel
{
    public IReadOnlyList<TakeStockNoLocationRow> Rows { get; private set; } = [];
    public IReadOnlyList<SelectListItem> LocationOptions { get; private set; } = [];
    public string AlpineRowsJson { get; private set; } = "{}";

    public async Task OnGetAsync(CancellationToken ct = default) =>
        await LoadAsync(ct);

    public async Task<IActionResult> OnPostSaveAsync(CancellationToken ct = default)
    {
        using var bodyReader = new StreamReader(Request.Body);
        var bodyJson = await bodyReader.ReadToEndAsync(ct);
        SaveRequest? payload;
        try
        {
            payload = JsonSerializer.Deserialize<SaveRequest>(bodyJson, JsonOptions);
        }
        catch
        {
            return BadRequest(new { error = "Invalid request body." });
        }

        if (payload?.Items is null)
            return BadRequest(new { error = "No items supplied." });

        var result = await takeStock.SaveNoLocationAsync(
            payload.Items
                .Select(i => new TakeStockNoLocationSaveInput(i.ProductId, i.LocationId, i.CountedValue, i.CountedUnitId))
                .ToList(),
            CurrentUserId,
            ct);

        if (result.IsFailure && result.Error == Error.Unauthorized)
            return Unauthorized();

        var results = result.Value.Select(r => new
        {
            productId = r.ProductId,
            isSuccess = r.IsSuccess,
            error = r.Error,
        });

        return new JsonResult(new { results }, JsonOptions);
    }

    private async Task LoadAsync(CancellationToken ct)
    {
        var data = await takeStock.GetNoLocationAsync(ct);
        Rows = data.Rows;
        LocationOptions = data.Locations
            .Select(l => new SelectListItem(l.LocationName, l.LocationId.ToString()))
            .ToList();
        AlpineRowsJson = BuildAlpineRowsJson(Rows);
    }

    private static string BuildAlpineRowsJson(IReadOnlyList<TakeStockNoLocationRow> rows)
    {
        var dict = rows.ToDictionary(
            r => r.ProductId.ToString(),
            r => new AlpineRow(
                r.RecordedQuantity,
                r.RecordedQuantity,
                r.DisplayUnitCode,
                r.DisplayUnitId,
                LocationId: Guid.Empty,
                Dirty: false,
                Failed: false,
                FailMsg: null));

        return JsonSerializer.Serialize(dict, JsonOptions);
    }

    private Guid CurrentUserId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private sealed record AlpineRow(
        [property: JsonPropertyName("recorded")] decimal Recorded,
        [property: JsonPropertyName("counted")] decimal Counted,
        [property: JsonPropertyName("unitCode")] string UnitCode,
        [property: JsonPropertyName("unitId")] Guid UnitId,
        [property: JsonPropertyName("locationId")] Guid LocationId,
        [property: JsonPropertyName("dirty")] bool Dirty,
        [property: JsonPropertyName("failed")] bool Failed,
        [property: JsonPropertyName("failMsg")] string? FailMsg);

    internal sealed class SaveRequest
    {
        public List<SaveItem>? Items { get; set; }
    }

    internal sealed class SaveItem
    {
        public Guid ProductId { get; set; }
        public Guid LocationId { get; set; }
        public decimal CountedValue { get; set; }
        public Guid CountedUnitId { get; set; }
    }
}
