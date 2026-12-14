using System.Runtime.InteropServices;

namespace Vigil;

/// <summary>
/// Whether a game (or any app) fills the screen right now. Windows says so outright for exclusive full-screen
/// Direct3D; borderless games and full-screen videos only show as "busy", so the window in front is checked as
/// well: it has to cover its whole monitor, and be neither the desktop nor an app maximized with its title bar. Once seen,
/// the game stays one while its window is open, drawn (not cloaked) and fills its monitor, even when the other
/// monitor has the focus. The lock screen fills the monitor too: <see cref="Display.DisplayService"/> sees no game while locked.
/// </summary>
public static class GameDetector
{
    /// <summary>The game's window, once seen in front: it stays a game while it is open and fills its monitor.</summary>
    private static IntPtr _game;

    public static bool FullScreenAppRunning()
    {
        if (SHQueryUserNotificationState(out int state) == 0 && state == QUNS_RUNNING_D3D_FULL_SCREEN)
        {
            _game = GetForegroundWindow();
            return true;
        }
        if (ForegroundCoversMonitor())
        {
            _game = GetForegroundWindow();
            return true;
        }
        // With two monitors the game is not always in front: a click on the other one (a chat, a browser) does not end
        // it while its window is still open, not minimized, and filling its monitor.
        if (_game != IntPtr.Zero && IsWindow(_game) && IsWindowVisible(_game) && !IsIconic(_game) && CoversMonitor(_game)) return true;
        _game = IntPtr.Zero;
        return false;
    }

    /// <summary>For --game-check: the window in front, as the detector sees it.</summary>
    public static string DescribeForeground()
    {
        IntPtr window = GetForegroundWindow();
        if (window == IntPtr.Zero) return "no window in front";
        var className = new char[64];
        int length = GetClassName(window, className, className.Length);
        GetWindowThreadProcessId(window, out uint processId);
        string process;
        try { using var p = System.Diagnostics.Process.GetProcessById((int)processId); process = p.ProcessName; }
        catch (Exception) { process = processId.ToString(); }
        long style = GetWindowLongPtr(window, GWL_STYLE).ToInt64();
        GetWindowRect(window, out Rect rect);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        IntPtr monitor = MonitorFromWindow(window, MONITOR_DEFAULTTONULL);
        string screen = monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref info)
            ? $"{info.Monitor.Left},{info.Monitor.Top} {info.Monitor.Right - info.Monitor.Left}x{info.Monitor.Bottom - info.Monitor.Top}" : "?";
        SHQueryUserNotificationState(out int state);
        return $"{process} [{new string(className, 0, Math.Max(0, length))}] maximized {IsZoomed(window)}, title bar {(style & WS_CAPTION) == WS_CAPTION}, " +
               $"window {rect.Left},{rect.Top} {rect.Right - rect.Left}x{rect.Bottom - rect.Top}, monitor {screen}, notification state {state}";
    }

    private static bool ForegroundCoversMonitor()
    {
        IntPtr window = GetForegroundWindow();
        if (window == IntPtr.Zero || window == GetShellWindow() || IsIconic(window)) return false;

        var className = new char[64];
        int length = GetClassName(window, className, className.Length);
        string name = new(className, 0, Math.Max(0, length));
        // The desktop and the taskbar are drawn by Explorer windows that cover the screen too.
        if (name is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return false;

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
