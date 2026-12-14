using Plantry.Market.Application;

namespace Plantry.Web.Pantry;

public sealed record MoveDestinationOption(Guid Id, string Name, bool IsFrozen, bool IsCurrent);

public sealed record MoveSheetViewModel(
    Guid EntryId,
    string ProductName,
    decimal LotQuantity,
    string UnitCode,
    string SourceLocationName,
    bool SourceIsFrozen,
    string ExistingExpiryDisplay,
    string? TransitionFactDisplay,
    string? ThawedAtDisplay,
    MoveExpiryPreview FreezePreview,
    MoveExpiryPreview ThawPreview,
    IReadOnlyList<MoveDestinationOption> Destinations,
    Guid DefaultDestinationId,
    string ConfirmLabelFallback);

public enum MoveExpiryPreviewKind
{
    Days,
    Never,
    Unchanged,
}

public sealed record MoveExpiryPreview(
    MoveExpiryPreviewKind Kind,
    string? CandidateDisplay,
    string Note);

public sealed record AmendSheetViewModel(
    Guid EntryId,
    bool Blocked,
    string? BlockedMessage,
    string? MerchantText,
    string ReceiptDateDisplay,
    string ReceiptLineText,
    decimal? Price,
    decimal EnteredQuantity,
    decimal? PreviouslyFixedQuantity,
    decimal ConsumedTotal,
    string UnitCode,
    string CurrencySymbol);

public sealed record StatsPanelViewModel(
    IReadOnlyList<PriceHistoryPoint> PriceHistory,
    decimal? DisplayMedianUnitPrice,
    string? DisplayMedianUnitCode,
    string Currency,
    decimal? DaysOfSupply,
    decimal? WasteRate);

internal static class PriceSparkline
{
    public const int Width = 90;
    public const int Height = 22;

    private const decimal VerticalPad = 3m;

    public static string BuildPoints(IReadOnlyList<PriceHistoryPoint> points)
    {
        if (points.Count < 2)
            return "";

        var min = points.Min(p => p.UnitPrice);
        var max = points.Max(p => p.UnitPrice);
        var range = max - min;
        var stepX = (decimal)Width / (points.Count - 1);
        var plotHeight = Height - 2 * VerticalPad;

        var coords = new string[points.Count];
        for (var i = 0; i < points.Count; i++)
        {
            var x = i * stepX;
            // range == 0 (every price identical) draws a flat line through the vertical centre rather
            // than dividing by zero.
            var normalized = range == 0m ? 0.5m : (points[i].UnitPrice - min) / range;
            // SVG y grows downward — a higher price must plot HIGHER on screen (smaller y), so the
            // normalized fraction is subtracted from the bottom rather than added to the top.
            var y = Height - VerticalPad - normalized * plotHeight;
            coords[i] = $"{x.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)}," +
                        $"{y.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)}";
        }
        return string.Join(" ", coords);
    }
}
