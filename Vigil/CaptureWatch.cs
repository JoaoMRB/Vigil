using System.Runtime.InteropServices;
using Microsoft.Win32;
using NAudio.CoreAudioApi;

namespace Vigil;

/// <summary>Whether an app has the microphone or the camera open right now.</summary>
/// <param name="MicMuted">The microphone is muted in Windows. An app's own mute (Discord, Teams) is not seen.</param>
public sealed record CaptureState(bool Mic, bool MicMuted, bool Camera)
{
    public static readonly CaptureState None = new(false, false, false);

    public bool Any => Mic || Camera;
}

/// <summary>
/// Watches whether an app uses the microphone or the camera, as Windows' own privacy indicator does: Windows keeps,
/// per app, when it last started and stopped using each one (CapabilityAccessManager\ConsentStore), and an app that
/// started and has not stopped uses it now. Read every two seconds while the warning is on. Only yes or no is kept:
/// which app it was is not, and nothing of it goes to the log.
/// </summary>
public sealed class CaptureWatch : IDisposable
{
    private const int PollMs = 2000;
    private const string Store = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore";

    private readonly object _gate = new();
    private System.Threading.Timer? _timer;
    private MMDeviceEnumerator? _audio;
    private volatile CaptureState _latest = CaptureState.None;
    private bool _mic, _camera;

    public CaptureState Latest => _latest;

    /// <summary>Nothing shows the warning (as for the sensors): the looks stop, and the state is cleared.</summary>
    public bool Paused
    {
        get => _paused;
        set
        {
            _paused = value;
            if (value) _latest = CaptureState.None;
        }
    }

    private volatile bool _paused;

    /// <summary>Which of the two to watch. Neither: the timer stops and the state is cleared.</summary>
    public void Configure(bool mic, bool camera)
    {
        lock (_gate)
        {
            _mic = mic;
            _camera = camera;
            if ((mic || camera) && _timer is null)
            {
                _timer = new System.Threading.Timer(_ => Poll(), null, 0, PollMs);
            }
            else if (!mic && !camera && _timer is not null)
            {
                _timer.Dispose();
                _timer = null;
                _audio?.Dispose();
                _audio = null;
            }
            if (!mic || !camera) _latest = _latest with { Mic = _latest.Mic && mic, Camera = _latest.Camera && camera };
        }
    }

    public void Dispose() => Configure(false, false);

    /// <summary>
    /// One look, under the lock: a few milliseconds, and it keeps a look in progress from using the audio device
    /// while <see cref="Configure"/> lets it go.
    /// </summary>
    private void Poll()
    {
        lock (_gate)
        {
            if (_timer is null || _paused) return; // stopped while this tick waited, or nothing shows it
            bool mic = _mic && InUse("microphone");
            bool camera = _camera && InUse("webcam");
            _latest = new CaptureState(mic, mic && MicMuted(), camera);
        }
    }

    /// <summary>Whether any app, from the Store or not, has started using the device and not stopped.</summary>
    public static bool InUse(string capability)
    {
        try
        {
            using RegistryKey? root = Registry.CurrentUser.OpenSubKey($@"{Store}\{capability}");
            if (root is null) return false;
            if (AnyInUse(root)) return true;
            using RegistryKey? desktop = root.OpenSubKey("NonPackaged");
            return desktop is not null && AnyInUse(desktop);
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }

    private static bool AnyInUse(RegistryKey parent)
    {
        foreach (string name in parent.GetSubKeyNames())
        {
            if (name == "NonPackaged") continue;
            using RegistryKey? app = parent.OpenSubKey(name);
            if (app?.GetValue("LastUsedTimeStart") is long start && start != 0 &&
                app.GetValue("LastUsedTimeStop") is long stop && stop == 0)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>The default microphone for calls is muted in Windows. No microphone: not muted.</summary>
    private bool MicMuted()
    {
        try
        {
            _audio ??= new MMDeviceEnumerator();
            using MMDevice device = _audio.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
            return device.AudioEndpointVolume.Mute;
        }
        catch (Exception e) when (e is COMException or InvalidOperationException or NotSupportedException)
        {
            return false;
        }
    }
}

/// <summary>The warning on the screen while the microphone or the camera is in use.</summary>
public sealed class CaptureSettings
{
    public static readonly string[] Corners = ["top-left", "top-right", "bottom-left", "bottom-right"];

    public bool Mic { get; set; } = true;
    public bool Camera { get; set; } = true;
    /// <summary>Where on the screen the warning sits, over whatever view is on.</summary>
    public string Corner { get; set; } = "top-right";

    /// <summary>A copy with every value known: the display thread may be reading this one.</summary>
    public CaptureSettings Cleaned() => new()
    {
        Mic = Mic,
        Camera = Camera,
        Corner = Corners.Contains(Corner) ? Corner : "top-right"
    };
}
