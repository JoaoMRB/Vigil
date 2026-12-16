using System.Runtime.InteropServices;
using System.Text;
using Vigil.Display;

namespace Vigil;

/// <summary>
/// A report to paste into a bug report: versions, how the app runs, the display's state, the main settings and the
/// end of the log. Nothing personal: no city, no user name, no hardware names, no readings.
/// </summary>
public static class Diagnostics
{
    private const int LogLines = 40;

    public static string Build(Settings settings, DisplayService display)
    {
        string version = typeof(Diagnostics).Assembly.GetName().Version?.ToString(3) ?? "?";
        var text = new StringBuilder();
        text.AppendLine("Vigil diagnostics");
        text.AppendLine();
        text.AppendLine($"Vigil {version} · Windows {Environment.OSVersion.Version} · .NET {Environment.Version} · {RuntimeInformation.OSArchitecture}");
        text.AppendLine($"Installed for: {(Installation.ForAllUsers ? "all users" : "this user")}");
        text.AppendLine($"Running as: {(Elevation.IsElevated ? "administrator" : "standard user")}" +
            $" · CPU temperature mode: {(settings.RunAsAdmin ? "on" : "off")}" +
            $" · Start with Windows: {(SafeAutostart() is { } on ? (on ? "on" : "off") : "unknown")}");
        text.AppendLine($"Display: {display.Status}{(display.Detail.Length > 0 ? $" · {display.Detail}" : "")}");
        text.AppendLine($"Views: {string.Join(", ", settings.Views)} · {settings.ViewSeconds} s each");
        text.AppendLine($"Look: theme {settings.Theme} · font {settings.Font} · design {settings.SystemDesign}" +
            $" · brightness {settings.Brightness} · {(settings.Use24h ? "24" : "12")}-hour · {settings.Orientation}");
        if (settings.SystemDesign == "custom") text.AppendLine($"Custom cards: {string.Join(", ", settings.CustomTiles)}");
        SystemSnapshot sensors = display.Sensors.Latest;
        text.AppendLine("CPU temperature: " + (ReferenceEquals(sensors, SystemSnapshot.Empty) ? "sensors off"
            : sensors.CpuTempApprox ? "approximate (ACPI)"
            : sensors.CpuTemp is not null ? "from the CPU"
            : $"none ({sensors.CpuTempMissing})") +
            $" · PawnIO {(CpuTemperature.PawnIOInstalled() ? "installed" : "not installed")}" +
            $" · approximate {(settings.ApproxCpuTemp ? "on" : "off")}");
        text.AppendLine($"Check for updates: {(settings.CheckUpdates ? "on" : "off")}");
        text.AppendLine($"During games: {settings.GameView} · game now: {display.CurrentGame?.Id ?? "none"}" +
            $" · not games: {(settings.NotGames.Count == 0 ? "none" : string.Join(", ", settings.NotGames))}");
        text.AppendLine($"When busy: {(settings.Busy.On ? "on" : "off")}" +
            $" · now: {(display.Busy.Current is { } busy ? string.Join(", ", busy.Apps.Select(a => $"{a.Id} {a.Share:P0}")) : "calm")}" +
            $" · in the history: {display.Busy.History.Count}" +
            $" · left out: {(settings.Busy.Ignore.Count == 0 ? "none" : string.Join(", ", settings.Busy.Ignore))}");
        text.AppendLine(settings.NightDim
            ? $"Night: {settings.NightStart} to {settings.NightEnd} at {settings.NightBrightness} · now {(settings.IsNight(DateTime.Now) ? "night" : "day")}"
            : "Night: off");
        text.AppendLine($"When locked: {settings.LockScreen} · flow control {(settings.FlowControl ? "on" : "off")}" +
            $" · weather city {(settings.WeatherCity is null ? "not set" : "set")} · world clocks {settings.WorldClocks.Count}");
        text.AppendLine();

        IReadOnlyList<string> log = Log.Tail(LogLines);
        text.AppendLine(log.Count == 0 ? "Log: empty" : $"Last {log.Count} lines of the log:");
        foreach (string line in log) text.AppendLine(Log.Scrub(line));
        return text.ToString();
    }

    /// <summary>Reading the start-up entry runs schtasks; a failure there must not spoil the report.</summary>
    private static bool? SafeAutostart()
    {
        try
        {
            return Autostart.IsEnabled;
        }
        catch (Exception e) when (e is InvalidOperationException or UnauthorizedAccessException or IOException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }
}
