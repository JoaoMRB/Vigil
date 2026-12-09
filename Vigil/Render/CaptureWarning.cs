using SkiaSharp;

namespace Vigil.Render;

/// <summary>
/// The warning while an app has the microphone or the camera open: a small pill per device in a corner, over
/// whatever view is on, in the design's alert colour. A microphone muted in Windows gets a quiet pill with its icon
/// struck through instead, since nobody hears it.
/// </summary>
public sealed partial class ScreenRenderer
{
    private const float PillHeight = 26;
    private const float PillGap = 6;
    /// <summary>How far in from the screen's edge: just inside the theme's big card.</summary>
    private const float PillMargin = 30;

    private void DrawCaptureWarning(CaptureState capture, RenderOptions o)
    {
        var pills = new List<(string Label, bool Camera, bool Quiet)>();
        if (capture.Mic) pills.Add(("MIC", false, capture.MicMuted));
        if (capture.Camera) pills.Add(("CAM", true, false));

        using var font = new SKFont(Typeface("inter-latin-600-normal.ttf"), 12);
        const float iconWidth = 14, padding = 10, iconGap = 6;
        float[] widths = pills.Select(p => padding + iconWidth + iconGap + font.MeasureText(p.Label) + 1.5f * p.Label.Length + padding).ToArray();
        float total = widths.Sum() + PillGap * (pills.Count - 1);

        bool right = o.CaptureCorner.EndsWith("right", StringComparison.Ordinal);
        bool bottom = o.CaptureCorner.StartsWith("bottom", StringComparison.Ordinal);
        float x = right ? W - PillMargin - total : PillMargin;
        float y = bottom ? H - PillMargin - PillHeight : PillMargin;

        using var paint = new SKPaint { IsAntialias = true };
        for (int i = 0; i < pills.Count; i++)
        {
            (string label, bool camera, bool quiet) = pills[i];
            var rect = new SKRect(x, y, x + widths[i], y + PillHeight);
            SKColor ink = quiet ? o.Theme.Muted : Readable(o.System.Alert);
            paint.Style = SKPaintStyle.Fill;
            if (quiet)
            {
                // Solid underneath, so it reads over a design's own cards too; then a quiet tint and a hairline.
                SKColor[] stops = o.Theme.BackgroundStops;
                paint.Color = stops[stops.Length / 2];
                _canvas.DrawRoundRect(rect, PillHeight / 2, PillHeight / 2, paint);
                paint.Color = o.Theme.Muted.WithAlpha(40);
                _canvas.DrawRoundRect(rect, PillHeight / 2, PillHeight / 2, paint);
                paint.Style = SKPaintStyle.Stroke;
                paint.StrokeWidth = 1;
                paint.Color = o.Theme.Muted.WithAlpha(110);
                _canvas.DrawRoundRect(rect, PillHeight / 2, PillHeight / 2, paint);
            }
            else
            {
                paint.Color = o.System.Alert;
                _canvas.DrawRoundRect(rect, PillHeight / 2, PillHeight / 2, paint);
            }

            float iconX = x + padding, mid = y + PillHeight / 2;
            if (camera) DrawCameraIcon(iconX, mid, ink);
            else DrawMicIcon(iconX, mid, ink, struck: quiet);

            paint.Style = SKPaintStyle.Fill;
            paint.Color = ink;
            DrawSpacedText(label, iconX + iconWidth + iconGap, mid + 4.5f, font, paint, 1.5f);
            x += widths[i] + PillGap;
        }
    }

    /// <summary>White or near-black, whichever reads better on <paramref name="background"/>.</summary>
    private static SKColor Readable(SKColor background)
    {
        double luminance = 0.2126 * background.Red + 0.7152 * background.Green + 0.0722 * background.Blue;
        return luminance > 150 ? new SKColor(0x14, 0x14, 0x14) : SKColors.White;
    }

    /// <summary>A microphone 14 px wide, centred on <paramref name="mid"/>: the capsule, its cradle and the stand.</summary>
    private void DrawMicIcon(float x, float mid, SKColor color, bool struck)
    {
        using var paint = new SKPaint
        {
            IsAntialias = true, Color = color, Style = SKPaintStyle.Stroke, StrokeWidth = 1.6f, StrokeCap = SKStrokeCap.Round
        };
        float cx = x + 7;
        _canvas.DrawRoundRect(new SKRect(cx - 2.6f, mid - 7, cx + 2.6f, mid + 2), 2.6f, 2.6f, paint);
        _canvas.DrawArc(new SKRect(cx - 5, mid - 4.5f, cx + 5, mid + 4.5f), 0, 180, false, paint);
        _canvas.DrawLine(cx, mid + 4.5f, cx, mid + 7, paint);
        if (struck) _canvas.DrawLine(cx - 6, mid - 7, cx + 6, mid + 7, paint);
    }

    /// <summary>A video camera 14 px wide: the body and the lens on its side.</summary>
    private void DrawCameraIcon(float x, float mid, SKColor color)
    {
        using var paint = new SKPaint { IsAntialias = true, Color = color, Style = SKPaintStyle.Stroke, StrokeWidth = 1.6f, StrokeJoin = SKStrokeJoin.Round };
        _canvas.DrawRoundRect(new SKRect(x, mid - 4.5f, x + 9, mid + 4.5f), 2, 2, paint);
        using var builder = new SKPathBuilder();
        builder.MoveTo(x + 9, mid - 1.5f);
        builder.LineTo(x + 14, mid - 4);
        builder.LineTo(x + 14, mid + 4);
        builder.LineTo(x + 9, mid + 1.5f);
        builder.Close();
        using SKPath lens = builder.Detach();
        _canvas.DrawPath(lens, paint);
    }
}
