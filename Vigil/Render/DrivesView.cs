using System.Globalization;
using SkiaSharp;

namespace Vigil.Render;

/// <summary>How the Drives view lays its drives out, by how many there are and how the screen stands.</summary>
/// <param name="Mode">"big" (one drive), "rows" (one under another), "grid" (two by two) or "list" (a line each).</param>
/// <param name="PerPage">How many fit at once; more take turns, a page every few seconds.</param>
public readonly record struct DrivesLayout(string Mode, int PerPage)
{
    /// <summary>Seconds each page stays when the drives do not all fit.</summary>
    public const int PageSeconds = 5;

    public static DrivesLayout For(int count, bool portrait) => portrait
        ? count switch { <= 1 => new("big", 1), <= 4 => new("rows", 4), _ => new("list", 8) }
        : count switch { <= 1 => new("big", 1), 2 => new("rows", 2), <= 4 => new("grid", 4), _ => new("list", 7) };

    /// <summary>The drives on the page shown now: the ones not good come first (DriveCard.Build), so they are always on the first.</summary>
    public static IReadOnlyList<T> Page<T>(IReadOnlyList<T> all, DrivesLayout layout, DateTime now)
    {
        int pages = (all.Count + layout.PerPage - 1) / layout.PerPage;
        if (pages <= 1) return all;
        long slot = (long)(now - DateTime.UnixEpoch).TotalSeconds / PageSeconds;
        return all.Skip((int)(slot % pages) * layout.PerPage).Take(layout.PerPage).ToList();
    }
}

public sealed partial class ScreenRenderer
{
    /// <summary>
    /// Every drive: its name and letters, how full its volumes are, its life (an SSD's own figure, a hard disk's
    /// estimated health) and its state, the alert colour when it is not good. Laid out for how many there are
    /// (<see cref="DrivesLayout"/>); with more than fit, pages take turns. In the system design's colours, as the
    /// System view: the title, the bars and a good state in the design's accent, never the theme's own.
    /// </summary>
    private void DrawDrives(DateTime now, IReadOnlyList<DriveCard> drives, RenderOptions options)
    {
        Theme theme = options.Theme;
        using var paint = new SKPaint { IsAntialias = true };
        using var headerFont = new SKFont(Typeface("inter-latin-600-normal.ttf"), 15);
        DrivesLayout layout = DrivesLayout.For(drives.Count, Portrait);
        IReadOnlyList<DriveCard> page = DrivesLayout.Page(drives, layout, now);
        int pages = (drives.Count + layout.PerPage - 1) / layout.PerPage;

        paint.Color = options.System.Accent;
        string title = options.Text.DrivesTitle.ToUpper(options.Culture);
        if (pages > 1)
        {
            int at = (int)((long)(now - DateTime.UnixEpoch).TotalSeconds / DrivesLayout.PageSeconds % pages);
            title += string.Create(CultureInfo.InvariantCulture, $"  {at + 1}/{pages}");
        }
        DrawCentredText(title, W / 2f, 58, headerFont, paint, 3);

        float left = Portrait ? 40 : 44, right = W - left, top = 76, bottom = H - (Portrait ? 40 : 34);
        switch (layout.Mode)
        {
            case "big":
                DrawDriveBig(page[0], new SKRect(left, top, right, bottom), options);
                break;
            case "rows":
            {
                float gap = 10, height = (bottom - top - gap * (layout.PerPage - 1)) / layout.PerPage;
                // Fewer drives than rows: centred, at the height they would have.
                float y = top + (layout.PerPage - page.Count) * (height + gap) / 2;
                foreach (DriveCard drive in page)
                {
                    DrawDriveCell(drive, new SKRect(left, y, right, y + height), options);
                    y += height + gap;
                }
                break;
            }
            case "grid":
            {
                float gap = 10, width = (right - left - gap) / 2, height = (bottom - top - gap) / 2;
                for (int i = 0; i < page.Count; i++)
                {
                    float x = left + i % 2 * (width + gap), y = top + i / 2 * (height + gap);
                    // Three drives: the third one is centred under the first two.
                    if (page.Count == 3 && i == 2) x = left + (right - left - width) / 2;
                    DrawDriveCell(page[i], new SKRect(x, y, x + width, y + height), options);
                }
                break;
            }
            default:
            {
                float pitch = (bottom - top) / layout.PerPage;
                for (int i = 0; i < page.Count; i++) DrawDriveLine(page[i], left, right, top + i * pitch, pitch, i > 0, options);
                break;
            }
        }
    }

    /// <summary>One drive on the whole screen: its use in big figures.</summary>
    private void DrawDriveBig(DriveCard drive, SKRect area, RenderOptions options)
    {
        // Upright, the screen is taller than all of it: centred.
        if (Portrait) area = new SKRect(area.Left, area.Top + (area.Height - 220) / 2, area.Right, area.Bottom);
        Theme theme = options.Theme;
        using var paint = new SKPaint { IsAntialias = true };
        using var nameFont = new SKFont(Typeface("inter-latin-600-normal.ttf"), 22);
        using var smallFont = new SKFont(Typeface("inter-latin-500-normal.ttf"), 14);
        using var bigFont = new SKFont(Typeface("inter-latin-300-normal.ttf"), 64);
        using var unitFont = new SKFont(Typeface("inter-latin-500-normal.ttf"), 24);
        SKColor stateColor = DriveColor(drive.State, options);

        float stateWidth = DrawDriveState(drive, area.Right, area.Top + 22, 14, options);
        paint.Color = StrongText(theme);
        _canvas.DrawText(Ellipsize(drive.Name, nameFont, area.Width - stateWidth - 16), area.Left, area.Top + 22, SKTextAlign.Left, nameFont, paint);
        paint.Color = theme.Muted;
        _canvas.DrawText(drive.Letters, area.Left, area.Top + 46, SKTextAlign.Left, smallFont, paint);

        float baseline = area.Top + 122;
        if (drive.UsedFraction is { } used)
        {
            string number = MathF.Round(used * 100).ToString(CultureInfo.InvariantCulture);
            paint.Color = StrongText(theme);
            _canvas.DrawText(number, area.Left - 3, baseline, SKTextAlign.Left, bigFont, paint);
            _canvas.DrawText("%", area.Left + bigFont.MeasureText(number), baseline, SKTextAlign.Left, unitFont, paint);
            paint.Color = theme.Muted;
            _canvas.DrawText(FreeText(drive, options), area.Right, baseline, SKTextAlign.Right, smallFont, paint);
            DrawDriveBar(area.Left, baseline + 18, area.Width, 6, used, options.System.Accent, theme);
        }

        // The life (or health) as a figure, its bar in the state's colour; or that the disk rests.
        float lifeTop = baseline + 62;
        paint.Color = theme.Muted;
        _canvas.DrawText(LifeText(drive, options), area.Left, lifeTop, SKTextAlign.Left, smallFont, paint);
        if (drive.Temp is { } temp)
            _canvas.DrawText(string.Create(CultureInfo.InvariantCulture, $"{temp}°"), area.Right, lifeTop, SKTextAlign.Right, smallFont, paint);
        if (drive.Life is { } life) DrawDriveBar(area.Left, lifeTop + 12, area.Width, 4, life / 100f, stateColor, theme);
    }

    /// <summary>One drive in a box: name and state, its use, a bar, its life.</summary>
    private void DrawDriveCell(DriveCard drive, SKRect box, RenderOptions options)
    {
        Theme theme = options.Theme;
        using var paint = new SKPaint { IsAntialias = true };
        bool hot = drive.State is DriveState.Caution or DriveState.Bad;
        // The box: faint, or in the alert colour when the drive is not good (as the Custom cards outline an alert).
        paint.Style = SKPaintStyle.Stroke;
        paint.StrokeWidth = 1.5f;
        paint.Color = hot ? options.System.Alert : theme.Muted.WithAlpha(70);
        _canvas.DrawRoundRect(box, 12, 12, paint);
        paint.Style = SKPaintStyle.Fill;

        bool small = box.Height < 90;
        float pad = 12, inner = box.Width - pad * 2;
        using var nameFont = new SKFont(Typeface("inter-latin-600-normal.ttf"), small ? 13 : 15);
        using var figureFont = new SKFont(Typeface("inter-latin-300-normal.ttf"), small ? 22 : 30);
        using var smallFont = new SKFont(Typeface("inter-latin-500-normal.ttf"), small ? 10.5f : 12);

        float x = box.Left + pad, y = box.Top + pad + nameFont.Size * 0.8f;
        float stateWidth = DrawDriveState(drive, box.Right - pad, y, small ? 10 : 11, options);
        paint.Color = StrongText(theme);
        _canvas.DrawText(Ellipsize(drive.Name, nameFont, inner - stateWidth - 8), x, y, SKTextAlign.Left, nameFont, paint);

        float figure = y + figureFont.Size + (small ? 4 : 8);
        if (drive.UsedFraction is { } used)
        {
            string number = string.Create(CultureInfo.InvariantCulture, $"{MathF.Round(used * 100)}%");
            paint.Color = StrongText(theme);
            _canvas.DrawText(number, x, figure, SKTextAlign.Left, figureFont, paint);
            paint.Color = theme.Muted;
            float after = x + figureFont.MeasureText(number) + 8;
            // The letters only when they fit whole: "D…" says nothing.
            if (smallFont.MeasureText(drive.Letters) <= box.Right - pad - after)
                _canvas.DrawText(drive.Letters, after, figure, SKTextAlign.Left, smallFont, paint);
            DrawDriveBar(x, figure + 8, inner, 4, used, options.System.Accent, theme);
        }

        // Under the bar: the life and the temperature on the left, the free space on the right.
        paint.Color = theme.Muted;
        string free = FreeText(drive, options);
        float freeWidth = free.Length > 0 ? smallFont.MeasureText(free) + 10 : 0;
        string life = LifeText(drive, options);
        // The temperature too, when it fits whole beside the life.
        if (drive.Temp is { } temp)
        {
            string both = life + string.Create(CultureInfo.InvariantCulture, $"{(life.Length > 0 ? "  ·  " : "")}{temp}°");
            if (smallFont.MeasureText(both) <= inner - freeWidth) life = both;
        }
        _canvas.DrawText(free, box.Right - pad, box.Bottom - pad + 2, SKTextAlign.Right, smallFont, paint);
        _canvas.DrawText(Ellipsize(life, smallFont, inner - freeWidth), x, box.Bottom - pad + 2, SKTextAlign.Left, smallFont, paint);
    }

    /// <summary>One drive in a line, for five drives or more: name, use with a small bar, life, state.</summary>
    private void DrawDriveLine(DriveCard drive, float left, float right, float top, float height, bool rule, RenderOptions options)
    {
        Theme theme = options.Theme;
        using var paint = new SKPaint { IsAntialias = true };
        using var nameFont = new SKFont(Typeface("inter-latin-600-normal.ttf"), 13);
        using var smallFont = new SKFont(Typeface("inter-latin-500-normal.ttf"), 12);
        if (rule)
        {
            paint.Color = theme.Muted.WithAlpha(51);
            _canvas.DrawRect(left, top, right - left, 1, paint);
        }
        if (Portrait)
        {
            DrawDriveTwoLines(drive, left, right, top, height, nameFont, smallFont, options);
            return;
        }
        float baseline = top + height / 2 + 5;
        float width = right - left;

        // From the right: the state, the life, the use with its bar; the name takes what is left.
        float stateWidth = DrawDriveState(drive, right, baseline, 10, options);
        float lifeRight = right - stateWidth - 12;
        string life = drive.Life is { } l ? string.Create(CultureInfo.InvariantCulture, $"{l}%") : "";
        SKColor stateColor = DriveColor(drive.State, options);
        paint.Color = drive.Life is null ? theme.Muted : stateColor;
        _canvas.DrawText(life, lifeRight, baseline, SKTextAlign.Right, smallFont, paint);

        float barRight = lifeRight - 40, barWidth = Portrait ? 44 : Math.Min(90, width * 0.2f);
        if (drive.UsedFraction is { } used)
        {
            DrawDriveBar(barRight - barWidth, baseline - 5, barWidth, 4, used, options.System.Accent, theme);
            paint.Color = theme.Muted;
            _canvas.DrawText(string.Create(CultureInfo.InvariantCulture, $"{MathF.Round(used * 100)}%"),
                barRight - barWidth - 6, baseline, SKTextAlign.Right, smallFont, paint);
        }
        float nameRight = barRight - barWidth - 46;
        string name = drive.Letters.Length > 0 && !Portrait ? $"{drive.Name}  {drive.Letters}" : drive.Name;
        paint.Color = StrongText(theme);
        _canvas.DrawText(Ellipsize(name, nameFont, nameRight - left), left, baseline, SKTextAlign.Left, nameFont, paint);
    }


    /// <summary>Upright, a line is too narrow for it all: the name and the state above, the use and the life below.</summary>
    private void DrawDriveTwoLines(DriveCard drive, float left, float right, float top, float height, SKFont nameFont, SKFont smallFont, RenderOptions options)
    {
        Theme theme = options.Theme;
        using var paint = new SKPaint { IsAntialias = true };
        float first = top + height / 2 - 3, second = top + height / 2 + 14;
        float stateWidth = DrawDriveState(drive, right, first, 10, options);
        string name = drive.Letters.Length > 0 ? $"{drive.Name}  {drive.Letters}" : drive.Name;
        paint.Color = StrongText(theme);
        _canvas.DrawText(Ellipsize(name, nameFont, right - left - stateWidth - 10), left, first, SKTextAlign.Left, nameFont, paint);

        string life = drive.Life is { } l ? string.Create(CultureInfo.InvariantCulture, $"{l}%") : "";
        paint.Color = drive.Life is null ? theme.Muted : DriveColor(drive.State, options);
        _canvas.DrawText(life, right, second, SKTextAlign.Right, smallFont, paint);
        if (drive.UsedFraction is { } used)
        {
            string percent = string.Create(CultureInfo.InvariantCulture, $"{MathF.Round(used * 100)}%");
            paint.Color = theme.Muted;
            _canvas.DrawText(percent, left, second, SKTextAlign.Left, smallFont, paint);
            float barLeft = left + 40;
            DrawDriveBar(barLeft, second - 5, right - 50 - barLeft, 4, used, options.System.Accent, theme);
        }
    }
    /// <summary>The state as a dot and a word, right-aligned at <paramref name="right"/>; returns how wide it is.</summary>
    private float DrawDriveState(DriveCard drive, float right, float baseline, float size, RenderOptions options)
    {
        using var paint = new SKPaint { IsAntialias = true, Color = DriveColor(drive.State, options) };
        using var font = new SKFont(Typeface("inter-latin-600-normal.ttf"), size);
        string word = drive.Asleep && drive.State == DriveState.Good ? options.Text.DriveResting : options.Text.DriveState(drive.State);
        if (drive.Asleep && drive.State == DriveState.Good) paint.Color = options.Theme.Muted;
        float width = font.MeasureText(word);
        _canvas.DrawText(word, right, baseline, SKTextAlign.Right, font, paint);
        float dot = size * 0.35f;
        _canvas.DrawCircle(right - width - dot - 5, baseline - size * 0.36f, dot, paint);
        return width + dot * 2 + 5;
    }

    private void DrawDriveBar(float x, float y, float width, float height, float fraction, SKColor color, Theme theme)
    {
        using var paint = new SKPaint { IsAntialias = true, Color = theme.Muted.WithAlpha(50) };
        _canvas.DrawRoundRect(new SKRect(x, y, x + width, y + height), height / 2, height / 2, paint);
        paint.Color = color;
        float filled = Math.Clamp(fraction, 0, 1) * width;
        if (filled >= 1) _canvas.DrawRoundRect(new SKRect(x, y, x + filled, y + height), height / 2, height / 2, paint);
    }

    /// <summary>Good in the design's main colour, caution and bad in its alert colour, unknown muted.</summary>
    private static SKColor DriveColor(DriveState state, RenderOptions options) => state switch
    {
        DriveState.Good => options.System.Accent,
        DriveState.Caution or DriveState.Bad => options.System.Alert,
        _ => options.Theme.Muted
    };

    /// <summary>"LIFE 82%" or "HEALTH 46%"; empty when unknown.</summary>
    private static string LifeText(DriveCard drive, RenderOptions options) =>
        drive.Life is { } life ? string.Create(CultureInfo.InvariantCulture, $"{options.Text.DriveLife(drive.LifeEstimated)} {life}%") : "";

    /// <summary>"181 GB free", "1.2 TB free".</summary>
    private static string FreeText(DriveCard drive, RenderOptions options)
    {
        if (drive.TotalBytes is not { } total || drive.UsedBytes is not { } used) return "";
        double gb = (total - used) / 1e9;
        string amount = gb >= 1000 ? (gb / 1000).ToString("0.0", options.Culture) + " TB" : gb.ToString("0", options.Culture) + " GB";
        return $"{amount} {options.Text.DriveFree}";
    }
}
