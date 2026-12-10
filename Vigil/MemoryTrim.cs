using System.Diagnostics;
using System.Runtime;
using System.Runtime.InteropServices;

namespace Vigil;

/// <summary>
/// Gives back the memory the settings window used, once it has closed: what it left is garbage, but .NET and the native
/// heaps keep it reserved until something else needs it, and Task Manager counts it.
/// </summary>
internal static class MemoryTrim
{
    private static int _pending;

    /// <summary>In a few seconds, once the window's browser and bitmaps have been let go: once, however often it is asked.</summary>
    public static void Soon()
    {
        if (Interlocked.Exchange(ref _pending, 1) == 1) return;
        _ = Task.Delay(TimeSpan.FromSeconds(3)).ContinueWith(_ =>
        {
            Volatile.Write(ref _pending, 0);
            Now();
        }, TaskScheduler.Default);
    }

    public static void Now()
    {
        try
        {
            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            // The pages no longer used go back to Windows; the ones still used come back on their own when touched.
            using Process self = Process.GetCurrentProcess();
            SetProcessWorkingSetSize(self.Handle, -1, -1);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Log.Warn("memory trim", e);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessWorkingSetSize(IntPtr process, nint minimum, nint maximum);
}
