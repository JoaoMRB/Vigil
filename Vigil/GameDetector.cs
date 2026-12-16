using System.Runtime.InteropServices;

namespace Vigil;

/// <summary>
/// Whether a game (or any app) fills the screen right now. Windows says so outright for exclusive full-screen
/// Direct3D; borderless games and full-screen videos only show as "busy", so the window in front is checked as
/// well: it has to cover its whole monitor, and be neither the desktop nor an app maximized with its title bar. Once seen,
/// the game stays one while its window is open, drawn (not cloaked) and fills its monitor, even when the other
/// monitor has the focus. The lock screen fills the monitor too: <see cref="Display.DisplayService"/> sees no game while locked.
/// Apps the user said are no game (a video player, say) are passed over, by their program's name.
/// </summary>
public static class GameDetector
{
    /// <summary>The game's window, once seen in front: it stays a game while it is open and fills its monitor.</summary>
    private static IntPtr _game;

    /// <summary>The app filling the screen as a game, or null. <paramref name="isGame"/> says, by <see cref="GameApp.Id"/>, which count.</summary>
    public static GameApp? FullScreenApp(Func<string, bool> isGame)
    {
        if (SHQueryUserNotificationState(out int state) == 0 && state == QUNS_RUNNING_D3D_FULL_SCREEN &&
            Counted(GetForegroundWindow(), isGame) is { } exclusive)
        {
            return exclusive;
        }
        if (ForegroundCoversMonitor() && Counted(GetForegroundWindow(), isGame) is { } borderless) return borderless;
        // With two monitors the game is not always in front: a click on the other one (a chat, a browser) does not end
        // it while its window is still open, not minimized, and filling its monitor. Nor does a video another app
        // plays full screen there, once that app is marked as no game.
        if (_game != IntPtr.Zero && IsWindow(_game) && IsWindowVisible(_game) && !IsIconic(_game) && CoversMonitor(_game) &&
            AppOf(_game) is { } kept && isGame(kept.Id))
        {
            return kept;
        }
        _game = IntPtr.Zero;
        return null;
    }

    /// <summary>The window's app when it counts as a game, remembered as the game's window; null when it does not.</summary>
    private static GameApp? Counted(IntPtr window, Func<string, bool> isGame)
    {
        if (window == IntPtr.Zero || AppOf(window) is not { } app || !isGame(app.Id)) return null;
        _game = window;
        return app;
    }

    /// <summary>Names already read from programs' files, by path: reading one opens the file.</summary>
    private static readonly Dictionary<string, string> Names = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The app a window belongs to: its program, by file name, and the name its file gives. A store app's window
    /// belongs to ApplicationFrameHost, which frames every store app: the app is the one drawing inside the frame.
    /// A program Windows will not open even for that goes by its process name. Null once the process is gone.
    /// </summary>
    public static GameApp? AppOf(IntPtr window)
    {
        if (ClassOf(window) == "ApplicationFrameWindow" &&
            FindWindowEx(window, IntPtr.Zero, "Windows.UI.Core.CoreWindow", null) is var inner && inner != IntPtr.Zero)
        {
            window = inner;
        }
        GetWindowThreadProcessId(window, out uint processId);
        if (processId == 0) return null;
        if (ImagePath(processId) is not { } path)
        {
            try
            {
                using var process = System.Diagnostics.Process.GetProcessById((int)processId);
                return new GameApp(process.ProcessName.ToLowerInvariant(), process.ProcessName);
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException)
            {
                return null;
            }
        }
        string id = Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
        lock (Names)
        {
            if (!Names.TryGetValue(path, out string? name))
            {
                if (Names.Count > 64) Names.Clear();
                Names[path] = name = DisplayName(path) ?? Path.GetFileNameWithoutExtension(path);
            }
            return new GameApp(id, name);
        }
    }

    /// <summary>What a program calls itself ("Stremio" for stremio.exe), or null when its file says nothing.</summary>
    private static string? DisplayName(string path)
    {
        try
        {
            var info = System.Diagnostics.FileVersionInfo.GetVersionInfo(path);
            string? name = new[] { info.FileDescription, info.ProductName }.FirstOrDefault(n => !string.IsNullOrWhiteSpace(n))?.Trim();
            return name is { Length: > 0 and <= 80 } ? name : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The program a process runs, asked with the least rights there are: it works for a game run as administrator too.</summary>
    private static string? ImagePath(uint processId)
    {
        IntPtr process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, processId);
        if (process == IntPtr.Zero) return null;
        try
        {
            var buffer = new char[1024];
            int size = buffer.Length;
            return QueryFullProcessImageName(process, 0, buffer, ref size) ? new string(buffer, 0, size) : null;
        }
        finally
        {
            CloseHandle(process);
        }
    }

    private static string ClassOf(IntPtr window)
    {
        var className = new char[64];
        int length = GetClassName(window, className, className.Length);
        return new string(className, 0, Math.Max(0, length));
    }

    /// <summary>For --game-check: the window in front, as the detector sees it.</summary>
    public static string DescribeForeground()
    {
        IntPtr window = GetForegroundWindow();
        if (window == IntPtr.Zero) return "no window in front";
        string process = AppOf(window) is { } app ? $"{app.Id} \"{app.Name}\"" : "?";
        long style = GetWindowLongPtr(window, GWL_STYLE).ToInt64();
        GetWindowRect(window, out Rect rect);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        IntPtr monitor = MonitorFromWindow(window, MONITOR_DEFAULTTONULL);
        string screen = monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref info)
            ? $"{info.Monitor.Left},{info.Monitor.Top} {info.Monitor.Right - info.Monitor.Left}x{info.Monitor.Bottom - info.Monitor.Top}" : "?";
        SHQueryUserNotificationState(out int state);
        return $"{process} [{ClassOf(window)}] maximized {IsZoomed(window)}, title bar {(style & WS_CAPTION) == WS_CAPTION}, " +
               $"window {rect.Left},{rect.Top} {rect.Right - rect.Left}x{rect.Bottom - rect.Top}, monitor {screen}, notification state {state}";
    }

    private static bool ForegroundCoversMonitor()
    {
        IntPtr window = GetForegroundWindow();
        if (window == IntPtr.Zero || window == GetShellWindow() || IsIconic(window)) return false;

        // The desktop and the taskbar are drawn by Explorer windows that cover the screen too.
        if (ClassOf(window) is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return false;

        // A maximized window with a title bar is an app at work, not a game: on a monitor without a taskbar it covers
        // the whole monitor too. Borderless games and full-screen videos are neither maximized nor titled.
        if (IsZoomed(window) && (GetWindowLongPtr(window, GWL_STYLE).ToInt64() & WS_CAPTION) == WS_CAPTION) return false;

        GetWindowThreadProcessId(window, out uint processId);
        if (processId == Environment.ProcessId) return false;

        return CoversMonitor(window);
    }

    private static bool CoversMonitor(IntPtr window)
    {
        // A cloaked window is open and "visible" but not drawn: the lock screen once unlocked, a suspended store app.
        if (DwmGetWindowAttribute(window, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return false;
        if (!GetWindowRect(window, out Rect rect)) return false;
        IntPtr monitor = MonitorFromWindow(window, MONITOR_DEFAULTTONULL);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info)) return false;
        Rect screen = info.Monitor;
        return rect.Left <= screen.Left && rect.Top <= screen.Top && rect.Right >= screen.Right && rect.Bottom >= screen.Bottom;
    }

    private const int QUNS_RUNNING_D3D_FULL_SCREEN = 3;
    private const int GWL_STYLE = -16;
    private const long WS_CAPTION = 0x00C00000;
    private const uint MONITOR_DEFAULTTONULL = 0;
    private const int DWMWA_CLOAKED = 14;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint processId);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(IntPtr process, uint flags, [Out] char[] path, ref int size);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr childAfter, string? className, string? windowName);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public Rect Monitor;
        public Rect Work;
        public uint Flags;
    }

    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out int state);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern IntPtr GetShellWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsZoomed(IntPtr window);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindowLongPtr(IntPtr window, int index);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr window, [Out] char[] className, int maxCount);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr window, out Rect rect);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
}

/// <summary>
/// An app seen filling the screen as a game. <see cref="Id"/> is its program's file name in lower case, without
/// ".exe" ("stremio"): what the user's choices go by. <see cref="Name"/> is what the program calls itself.
/// </summary>
public sealed record GameApp(string Id, string Name);
