using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Vigil;

/// <summary>One volume with a letter: which physical drive it is on, and how full it is.</summary>
/// <param name="Disk">Windows' number for the drive it is on (PhysicalDrive0, 1...); null when Windows does not say.</param>
public sealed record DriveVolume(char Letter, string Label, int? Disk, long TotalBytes, long FreeBytes);

/// <summary>
/// The volumes and the drives under them, asked of Windows without touching the drives themselves: the free space is
/// what the file system keeps in memory, the drive a volume is on comes from the storage driver, and whether a hard
/// disk is resting comes from its power state. None of it spins a resting disk up.
/// </summary>
public static class DriveSpace
{
    /// <summary>Every fixed or removable volume with a letter that is ready, with its drive.</summary>
    public static IReadOnlyList<DriveVolume> ReadVolumes()
    {
        var volumes = new List<DriveVolume>();
        foreach (DriveInfo drive in DriveInfo.GetDrives())
        {
            try
            {
                if (drive.DriveType is not (DriveType.Fixed or DriveType.Removable) || !drive.IsReady) continue;
                char letter = char.ToUpperInvariant(drive.Name[0]);
                volumes.Add(new DriveVolume(letter, drive.VolumeLabel, DiskOf(letter), drive.TotalSize, drive.AvailableFreeSpace));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // A volume that went away, or is locked (BitLocker): left out.
            }
        }
        return volumes;
    }

    /// <summary>Which physical drive a volume is on, from the storage driver (no access to the volume's data).</summary>
    public static int? DiskOf(char letter)
    {
        using SafeFileHandle handle = Open($@"\\.\{letter}:");
        if (handle.IsInvalid) return null;
        return DeviceIoControl(handle, IoctlStorageGetDeviceNumber, IntPtr.Zero, 0, out StorageDeviceNumber number,
            Marshal.SizeOf<StorageDeviceNumber>(), out _, IntPtr.Zero) ? (int)number.DeviceNumber : null;
    }

    /// <summary>
    /// Whether a drive is resting (a hard disk spun down), from Windows' own power state for it: asking does not wake
    /// it. Null when Windows cannot tell.
    /// </summary>
    public static bool? IsAsleep(int disk)
    {
        using SafeFileHandle handle = Open($@"\\.\PhysicalDrive{disk}");
        if (handle.IsInvalid) return null;
        return GetDevicePowerState(handle, out bool on) ? !on : null;
    }

    // No access rights asked for: enough to talk to the driver, without reading or writing the device.
    private static SafeFileHandle Open(string path) =>
        CreateFile(path, 0, FileShare.ReadWrite, IntPtr.Zero, FileMode.Open, 0, IntPtr.Zero);

    private const uint IoctlStorageGetDeviceNumber = 0x2D1080;

    [StructLayout(LayoutKind.Sequential)]
    private struct StorageDeviceNumber
    {
        public uint DeviceType;
        public uint DeviceNumber;
        public uint PartitionNumber;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, FileShare share, IntPtr security, FileMode mode, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, IntPtr input, int inputSize,
        out StorageDeviceNumber output, int outputSize, out int returned, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetDevicePowerState(SafeFileHandle device, out bool on);
}

/// <summary>One drive as the Drives view shows it: its health, and the space on its volumes.</summary>
/// <param name="Letters">Its volumes' letters, "C: D:"; empty for a drive without one.</param>
/// <param name="UsedBytes">Used on its volumes, together; null without a volume.</param>
/// <param name="TotalBytes">The size of its volumes, together; null without a volume.</param>
public sealed record DriveCard(
    string Name, string Kind, string Letters, long? UsedBytes, long? TotalBytes, DriveState State, int? Life, bool LifeEstimated,
    int? Temp, bool Asleep)
{
    public float? UsedFraction => UsedBytes is { } used && TotalBytes is > 0 ? (float)used / TotalBytes.Value : null;

    /// <summary>
    /// The drives with their volumes: each drive the health reading knows, and any other drive a volume is on. The
    /// ones not good come first, so a failing drive is never on a later page; then by Windows' order.
    /// </summary>
    public static IReadOnlyList<DriveCard> Build(IReadOnlyList<DriveHealthInfo> health, IReadOnlyList<DriveVolume> volumes, Func<int, string> unnamed)
    {
        var cards = new List<(int Order, DriveCard Card)>();
        var seen = new HashSet<int>();
        foreach (DriveHealthInfo drive in health)
        {
            if (drive.Disk is { } disk && !seen.Add(disk)) continue;
            cards.Add((drive.Disk ?? int.MaxValue, Card(drive.Name, drive.Kind, volumes.Where(v => v.Disk == drive.Disk && drive.Disk is not null).ToList(), drive)));
        }
        foreach (IGrouping<int, DriveVolume> group in volumes.Where(v => v.Disk is not null && !seen.Contains(v.Disk.Value)).GroupBy(v => v.Disk!.Value))
            cards.Add((group.Key, Card(unnamed(group.Key), "unknown", group.ToList(), null)));
        return cards
            .OrderByDescending(c => c.Card.State is DriveState.Caution or DriveState.Bad ? (int)c.Card.State : 0)
            .ThenBy(c => c.Order)
            .Select(c => c.Card)
            .ToList();

        static DriveCard Card(string name, string kind, List<DriveVolume> on, DriveHealthInfo? drive) => new(
            name, kind, string.Join(" ", on.OrderBy(v => v.Letter).Select(v => $"{v.Letter}:")),
            on.Count > 0 ? on.Sum(v => v.TotalBytes - v.FreeBytes) : null, on.Count > 0 ? on.Sum(v => v.TotalBytes) : null,
            drive?.State ?? DriveState.Unknown, drive?.Life, drive?.LifeEstimated ?? false, drive?.Temp, drive?.Asleep ?? false);
    }
}

public static class DriveSamples
{
    /// <summary>Made-up drives for pictures and checks: the first few a typical PC's, then more of the same kind.</summary>
    public static IReadOnlyList<DriveCard> Make(int count)
    {
        DriveCard[] typical =
        [
            new("Samsung SSD 990 PRO 2TB", "nvme", "C:", 812_000_000_000, 1_999_000_000_000, DriveState.Good, 96, false, 41, false),
            new("Seagate IronWolf 4TB", "hdd", "E:", 3_228_000_000_000, 4_000_000_000_000, DriveState.Caution, 46, true, 33, false),
            new("Crucial P5 Plus 1TB", "nvme", "D:", 252_000_000_000, 1_000_000_000_000, DriveState.Good, 82, false, 36, false),
            new("WD Blue 2TB", "hdd", "F:", 144_000_000_000, 2_000_000_000_000, DriveState.Good, 100, true, null, true)
        ];
        return Enumerable.Range(0, count)
            .Select(i => i < typical.Length ? typical[i]
                : typical[i % typical.Length] with { Name = $"Drive {i + 1}", Letters = $"{(char)('G' + i - typical.Length)}:", State = DriveState.Good })
            .OrderByDescending(d => d.State is DriveState.Caution or DriveState.Bad)
            .ToList();
    }
}
