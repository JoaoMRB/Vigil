using System.Globalization;
using SkiaSharp;

namespace Vigil.Render;

/// <summary>
/// The summary after a game: what it is, how long the game lasted in big numbers, then up to four readings the user
/// picked (the highest temperatures, the average loads...), and when it ran. In the system design's colours, as its
/// readings are: the title and the unit in the design's accent, the numbers in solid text, never the clock's
/// gradient. A temperature that reached its limit, and any time spent in alert, take the design's alert colour.
/// </summary>
public sealed partial class ScreenRenderer
{
    private void DrawGameSummary(GameSummary game, RenderOptions o)
    {
        Theme theme = o.Theme;
        IReadOnlyList<string> items = o.SummaryItems ?? GameSummaryItems.Defaults;
        using var paint = new SKPaint { IsAntialias = true };
        using var titleFont = new SKFont(Typeface("inter-latin-600-normal.ttf"), 15);
        using var timesFont = new SKFont(Typeface("inter-latin-500-normal.ttf"), 13);
        float cx = W / 2f;

        // Without readings to show, the length sits lower, in the middle.
        float shift = items.Count == 0 ? (Portrait ? 70 : 40) : 0;
        paint.Color = o.System.Accent;
        DrawCentredText(o.Text.GameSummaryTitle.ToUpper(o.Culture), cx, (Portrait ? 76 : 60) + shift, titleFont, paint, 3);

        (string length, string unit) = LengthParts(game.Length, o.Text);
        float lengthBaseline = (Portrait ? 166 : 132) + shift;
        DrawTimeWithSuffix(theme, o.Font, length, unit, cx, lengthBaseline, Portrait ? 250 : 320, Portrait ? 80 : 72, 20,
            digits: [StrongText(theme)], suffixColor: o.System.Accent);

        paint.Color = theme.Muted.WithAlpha(64);
        _canvas.DrawRect(cx - 30, lengthBaseline + 26, 60, 1, paint);

        if (items.Count > 0)
        {
            // Landscape: one row. Upright: two to a row, an odd last one in the middle.
            int perRow = Portrait ? 2 : items.Count;
            float left = Portrait ? 40 : 44, right = W - left;
            float firstRow = Portrait ? 268 : 224, rowPitch = 86;
            for (int i = 0; i < items.Count; i++)
            {
                int row = i / perRow, column = i % perRow;
                int inRow = Math.Min(perRow, items.Count - row * perRow);
                float cellWidth = (right - left) / perRow;
                float rowLeft = left + (right - left - cellWidth * inRow) / 2;
                float x = rowLeft + cellWidth * (column + 0.5f);
                DrawSummaryItem(items[i], game, o, x, firstRow + row * rowPitch, cellWidth - 12);
            }
        }

        // When it ran, quietly at the bottom.
        string format = o.Use24h ? "HH:mm" : "h:mm tt";
        string times = $"{game.Start.ToString(format, CultureInfo.InvariantCulture)} – {game.End.ToString(format, CultureInfo.InvariantCulture)}";
        paint.Color = theme.Muted;
        _canvas.DrawText(times, cx, Portrait ? H - 44 : H - 38, SKTextAlign.Center, timesFont, paint);
    }

    /// <summary>One reading: its value in the clock font, its label under it, centred on <paramref name="cx"/>.</summary>
    private void DrawSummaryItem(string item, GameSummary game, RenderOptions o, float cx, float baseline, float maxWidth)
    {
        Theme theme = o.Theme;
        (string value, bool hot) = SummaryValue(item, game);
        using var paint = new SKPaint { IsAntialias = true };
        using var valueFont = new SKFont(Typeface(o.Font.File), 34);
        while (valueFont.Size > 12 && ClockTextWidth(o.Font, valueFont, value) > maxWidth) valueFont.Size -= 2;
        float width = ClockTextWidth(o.Font, valueFont, value);
        FillClockText(o.Font, [hot ? o.System.Alert : StrongText(theme)], value, cx - width / 2, baseline, valueFont, paint);

        using var labelFont = new SKFont(Typeface("inter-latin-500-normal.ttf"), 11);
        paint.Color = hot ? o.System.Alert : theme.Muted;
        string label = Ellipsize(o.Text.GameSummaryLabel(item).ToUpper(o.Culture), labelFont, maxWidth);
        DrawCentredText(label, cx, baseline + 22, labelFont, paint, 1.5f);
    }

    private static (string Value, bool Hot) SummaryValue(string item, GameSummary g) => item switch
    {
        "cpu-temp-max" => (TempText(g.CpuTempMax, g.CpuTempApprox), g.CpuHot),
        "cpu-temp-avg" => (TempText(g.CpuTempAvg, g.CpuTempApprox), false),
        "cpu-load-avg" => (PercentText(g.CpuLoadAvg), false),
        "gpu-temp-max" => (TempText(g.GpuTempMax), g.GpuHot),
        "gpu-temp-avg" => (TempText(g.GpuTempAvg), false),
        "gpu-load-avg" => (PercentText(g.GpuLoadAvg), false),
        "power-max" => (WattText(g.PowerMax), false),
        "ram-max" => (g.RamMaxGb is { } ram ? Inv($"{ram:0.0} GB") : "–", false),
        "vram-max" => (g.VramMaxGb is { } vram ? Inv($"{vram:0.0} GB") : "–", false),
        "alert-time" => (AlertTimeText(g.AlertTime), g.AlertTime > TimeSpan.Zero),
        _ => ("–", false)
    };

    /// <summary>"2:13" with "h" after it from an hour on, "47" with "min" under that.</summary>
    private static (string Value, string Unit) LengthParts(TimeSpan length, ScreenText text)
    {
        int minutes = Math.Max(0, (int)length.TotalMinutes);
        return minutes >= 60
            ? (Inv($"{minutes / 60}:{minutes % 60:00}"), "h")
            : (Inv($"{minutes}"), text.Minutes);
    }

    /// <summary>Seconds under a minute, whole minutes after.</summary>
    private static string AlertTimeText(TimeSpan time) =>
        time.TotalSeconds < 60 ? Inv($"{(int)time.TotalSeconds} s") : Inv($"{(int)time.TotalMinutes} min");
}
