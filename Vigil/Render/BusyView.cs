using SkiaSharp;

namespace Vigil.Render;

/// <summary>
/// What keeps the PC busy in the background: up to three apps, the busiest first, each with its share of the whole
/// CPU as a figure and a bar; then the whole CPU (and its temperature, when the sensors read it) and how long it has
/// lasted. In the system design's colours, as the summary after a game: the title and the bars in the design's accent,
/// names and figures in solid text, never the clock's gradient; a temperature past its limit in the alert colour.
/// </summary>
public sealed partial class ScreenRenderer
{
    private void DrawBusy(DateTime now, BusyNow busy, SystemSnapshot system, RenderOptions o)
    {
        Theme theme = o.Theme;
        using var paint = new SKPaint { IsAntialias = true };
        using var titleFont = new SKFont(Typeface("inter-latin-600-normal.ttf"), 15);
        using var nameFont = new SKFont(Typeface("inter-latin-600-normal.ttf"), Portrait ? 17 : 18);
        using var shareFont = new SKFont(Typeface("inter-latin-500-normal.ttf"), Portrait ? 17 : 18);
        using var smallFont = new SKFont(Typeface("inter-latin-500-normal.ttf"), 14);
        float cx = W / 2f;

        paint.Color = o.System.Accent;
        DrawCentredText(o.Text.BusyTitle.ToUpper(o.Culture), cx, Portrait ? 76 : 58, titleFont, paint, 3);

        // The apps, one under another, centred in the room there is: a name and its figure, the bar under them.
        float left = Portrait ? 40 : 44, right = W - left;
        float top = Portrait ? 110 : 82, bottom = Portrait ? H - 120 : H - 74;
        float pitch = Portrait ? 78 : 56, barGap = 12, barHeight = 6;
        int count = Math.Min(busy.Apps.Count, BusyWatch.MaxApps);
        float block = count == 0 ? 0 : (count - 1) * pitch + nameFont.Size * 0.75f + barGap + barHeight;
        float y = top + Math.Max(0, (bottom - top - block) / 2) + nameFont.Size * 0.75f;
        for (int i = 0; i < count; i++)
        {
            BusyApp app = busy.Apps[i];
            string share = ShareText(app.Share);
            float shareWidth = shareFont.MeasureText(share);
            paint.Color = StrongText(theme);
            _canvas.DrawText(share, right, y, SKTextAlign.Right, shareFont, paint);
            _canvas.DrawText(Ellipsize(o.Text.BusyAppName(app), nameFont, right - left - shareWidth - 14), left, y, SKTextAlign.Left, nameFont, paint);
            DrawDriveBar(left, y + barGap, right - left, barHeight, app.Share, o.System.Accent, theme);
            y += pitch;
        }

        // The whole CPU and its temperature, then how long it has lasted: on one line, or two upright.
        float baseline = Portrait ? H - 70 : H - 38;
        paint.Color = theme.Muted.WithAlpha(64);
        _canvas.DrawRect(cx - 30, baseline - (Portrait ? 34 : 30), 60, 1, paint);

        string since = o.Text.BusySince(DurationText(now - busy.Start));
        bool hot = system.Hot(AlertFlags.CpuTemp);
        (string Text, SKColor Color)[] cpu = system.CpuTemp is { } temp
            ? [("CPU  ", theme.Muted), (ShareText(busy.Total), StrongText(theme)), ("  ·  ", theme.Muted),
                (TempText(temp, system.CpuTempApprox), hot ? o.System.Alert : StrongText(theme))]
            : [("CPU  ", theme.Muted), (ShareText(busy.Total), StrongText(theme))];
        float cpuWidth = cpu.Sum(part => smallFont.MeasureText(part.Text));
        float x = Portrait ? cx - cpuWidth / 2 : left;
        foreach ((string text, SKColor color) in cpu)
        {
            paint.Color = color;
            _canvas.DrawText(text, x, baseline, SKTextAlign.Left, smallFont, paint);
            x += smallFont.MeasureText(text);
        }
        paint.Color = theme.Muted;
        if (Portrait) _canvas.DrawText(since, cx, baseline + 24, SKTextAlign.Center, smallFont, paint);
        else _canvas.DrawText(Ellipsize(since, smallFont, right - x - 16), right, baseline, SKTextAlign.Right, smallFont, paint);
    }

    /// <summary>"41%"; under one, "<1%" rather than a bare 0.</summary>
    private static string ShareText(float share)
    {
        float percent = share * 100;
        return percent is > 0 and < 0.5f ? "<1%" : Inv($"{MathF.Round(percent)}%");
    }

    /// <summary>"25 min", "1 h 05 min"; at least a minute, as it has lasted a while once on the screen.</summary>
    private static string DurationText(TimeSpan length)
    {
        int minutes = Math.Max(1, (int)length.TotalMinutes);
        return minutes < 60 ? Inv($"{minutes} min") : Inv($"{minutes / 60} h {minutes % 60:00} min");
    }
}
