using System.Text.Json;

namespace Vigil;

/// <summary>
/// Small JSON files Vigil keeps besides its settings (the last game, the temperature history), in the same folder:
/// %AppData%\Vigil, or next to the file given with --settings-file, so the checks never touch the real ones. Read and
/// written with the user's own rights (AsUser), and written the safe way: a crash halfway leaves the old file whole.
/// </summary>
public static class DataFiles
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = false };

    public static string Folder => Path.GetDirectoryName(Settings.FilePath)!;

    public static string PathOf(string name) => Path.Combine(Folder, name);

    /// <summary>The file read back, or null when it is missing or cannot be read (then it is as if it were new).</summary>
    public static T? Read<T>(string name) where T : class
    {
        try
        {
            string? json = AsUser.Run(() => File.Exists(PathOf(name)) ? File.ReadAllText(PathOf(name)) : null);
            return json is null ? null : JsonSerializer.Deserialize<T>(json, Options);
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            Log.Warn($"data: {name}", e);
            return null;
        }
    }

    public static void Write<T>(string name, T value)
    {
        try
        {
            WriteSafely(PathOf(name), JsonSerializer.SerializeToUtf8Bytes(value, Options));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"data: {name}", e);
        }
    }

    public static void Delete(string name)
    {
        try
        {
            AsUser.Run(() => File.Delete(PathOf(name)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"data: {name}", e);
        }
    }

    /// <summary>How big the file is on the disk, in bytes; 0 when there is none.</summary>
    public static long Size(string name)
    {
        try
        {
            return AsUser.Run(() => File.Exists(PathOf(name)) ? new FileInfo(PathOf(name)).Length : 0);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    /// <summary>
    /// Writes to a file next to <paramref name="path"/>, makes sure it is on the disk, and only then puts it in its
    /// place. A crash or a power cut halfway through leaves the old file whole, never a cut-off one.
    /// </summary>
    public static void WriteSafely(string path, byte[] bytes)
    {
        AsUser.Run(() =>
        {
            string temp = path + ".tmp";
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                file.Write(bytes);
                file.Flush(flushToDisk: true);
            }
            // On the same drive, Windows swaps the two in one step.
            File.Move(temp, path, overwrite: true);
        });
    }
}
