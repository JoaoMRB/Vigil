using System.Globalization;
using System.Text.Json;

namespace Vigil.Render;

/// <summary>
/// The texts the screen draws, in the user's Windows language. They come from the translation files
/// (i18n/*.json, embedded at build time).
/// </summary>
public sealed class ScreenText
{
    private static readonly string[] Languages = ["en", "pt", "es", "fr", "de", "it"];

    private readonly JsonElement _root;

    private ScreenText(JsonElement root, string language)
    {
        _root = root;
        Language = language;
    }

    /// <summary>Two-letter code of the language in use ("pt", "en"...).</summary>
    public string Language { get; }

    public static ScreenText ForCurrentCulture()
    {
        string language = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        if (!Languages.Contains(language)) language = "en";
        using Stream stream = typeof(ScreenText).Assembly.GetManifestResourceStream($"i18n.{language}.json")
            ?? throw new InvalidOperationException($"Missing translation file for '{language}'.");
        using JsonDocument document = JsonDocument.Parse(stream);
        return new ScreenText(document.RootElement.Clone(), language);
    }

    public string WorldClocks => Get("SCREEN.LABELS.WORLD_CLOCKS");

    /// <summary>Over the summary after a game: "GAME OVER".</summary>
    public string GameSummaryTitle => Get("SCREEN.SUMMARY.TITLE");

    /// <summary>"Minutes", short, after a game's length.</summary>
    public string Minutes => Get("SCREEN.LABELS.MINUTES");

    /// <summary>The label under one of the summary's numbers, by its id ("cpu-temp-max" → "CPU MAX").</summary>
    public string GameSummaryLabel(string item) => Get($"SCREEN.SUMMARY.{item.ToUpperInvariant().Replace('-', '_')}");

    /// <summary>Over what keeps the PC busy: "BUSY".</summary>
    public string BusyTitle => Get("SCREEN.BUSY.TITLE");

    /// <summary>How long the PC has been busy: "for 25 min", from a time already written ("25 min").</summary>
    public string BusySince(string time) => Get("SCREEN.BUSY.SINCE").Replace("{time}", time);

    /// <summary>An app keeping the PC busy: Windows' own work in plain words ("Windows antivirus"), any other by its own name.</summary>
    public string BusyAppName(BusyApp app) =>
        WindowsWork.Kind(app.Id) is { } kind ? Get($"SCREEN.BUSY.APP.{kind.ToUpperInvariant()}") : app.Name;

    /// <summary>Over the Drives view: "DRIVES".</summary>
    public string DrivesTitle => Get("SCREEN.DRIVES.TITLE");

    /// <summary>A drive the health reading has not named yet: "Disk 2".</summary>
    public string DriveName(int disk) => Get("SCREEN.DRIVES.DISK").Replace("{n}", disk.ToString(CultureInfo.InvariantCulture));

    /// <summary>"free", after an amount of space.</summary>
    public string DriveFree => Get("SCREEN.DRIVES.FREE");

    /// <summary>"LIFE" (an SSD's own figure) or "HEALTH" (a hard disk's, estimated).</summary>
    public string DriveLife(bool estimated) => Get(estimated ? "SCREEN.DRIVES.HEALTH" : "SCREEN.DRIVES.LIFE");

    /// <summary>A hard disk spun down, not woken to be read: "RESTING".</summary>
    public string DriveResting => Get("SCREEN.DRIVES.RESTING");

    /// <summary>The state in a word: "OK", "CAUTION", "BAD".</summary>
    public string DriveState(Vigil.DriveState state) => Get(state switch
    {
        Vigil.DriveState.Good => "SCREEN.DRIVES.GOOD",
        Vigil.DriveState.Caution => "SCREEN.DRIVES.CAUTION",
        Vigil.DriveState.Bad => "SCREEN.DRIVES.BAD",
        _ => "SCREEN.DRIVES.UNKNOWN"
    });

    /// <summary>"Clear sky", "Rain"... for a <see cref="WeatherNow.Condition"/>.</summary>
    public string WeatherCondition(string condition) => Get(condition switch
    {
        "clear-night" => "SCREEN.WEATHER.CLEAR_NIGHT",
        "cloudy" => "SCREEN.WEATHER.CLOUDY",
        "rainy" => "SCREEN.WEATHER.RAINY",
        "snowy" => "SCREEN.WEATHER.SNOWY",
        "stormy" => "SCREEN.WEATHER.STORMY",
        _ => "SCREEN.WEATHER.SUNNY"
    });

    /// <summary>The translation at a dotted path, or the path itself when it is missing (easy to spot).</summary>
    private string Get(string path)
    {
        JsonElement node = _root;
        foreach (string key in path.Split('.'))
        {
            if (node.ValueKind != JsonValueKind.Object || !node.TryGetProperty(key, out node)) return path;
        }
        return node.ValueKind == JsonValueKind.String ? node.GetString()! : path;
    }
}

public sealed record Quote(string Text, string Author);

/// <summary>The quote of the day.</summary>
public static class Quotes
{
    private static readonly Quote[] All =
    [
        new("We suffer more often in imagination than in reality.", "Seneca"),
        new("You have power over your mind - not outside events. Realize this, and you will find strength.", "Marcus Aurelius"),
        new("Simplicity is the ultimate sophistication.", "Leonardo da Vinci"),
        new("Focus is a muscle. The more you protect it, the sharper it becomes.", "Anonymous"),
        new("Do not wait; the time will never be 'just right'.", "Napoleon Hill"),
        new("Deep work is the superpower of the 21st century.", "Cal Newport"),
        new("Waste no more time arguing what a good person should be. Be one.", "Marcus Aurelius"),
        new("It is not that we have a short time to live, but that we waste a lot of it.", "Seneca")
    ];

    public static Quote ForDay(DateTime day) => All[day.DayOfYear % All.Length];
}
