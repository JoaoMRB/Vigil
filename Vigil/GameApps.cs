namespace Vigil;

/// <summary>
/// The apps seen filling the screen as games, the latest first, kept in game-apps.json: the window lists them, so an
/// app that is no game (a video player, a streaming app) can be switched off. The list keeps the latest
/// <see cref="Max"/>; an app marked as no game stays in it whatever its age, as it is never seen again.
/// </summary>
public sealed class GameApps
{
    public const int Max = 20;
    private const string FileName = "game-apps.json";

    private readonly bool _keepFiles;
    private readonly Func<string, bool> _isGame;
    private readonly object _lock = new();
    /// <summary>Replaced, never changed in place: the window reads it while the display thread adds to it.</summary>
    private volatile IReadOnlyList<SeenGameApp> _apps;

    /// <param name="keepFiles">Read and write game-apps.json (not in the checks).</param>
    /// <param name="isGame">Whether an app counts as a game, by <see cref="GameApp.Id"/>.</param>
    public GameApps(bool keepFiles, Func<string, bool> isGame)
    {
        _keepFiles = keepFiles;
        _isGame = isGame;
        List<SeenGameApp>? read = keepFiles ? DataFiles.Read<List<SeenGameApp>>(FileName) : null;
        _apps = Trim((read ?? []).Where(a => a is not null && !string.IsNullOrWhiteSpace(a.Id))
            .Select(a => a with { Id = Settings.CleanAppId(a.Id), Name = string.IsNullOrWhiteSpace(a.Name) ? a.Id : a.Name.Trim() })
            .OrderByDescending(a => a.LastSeen)
            .DistinctBy(a => a.Id));
    }

    /// <summary>The apps, the latest first.</summary>
    public IReadOnlyList<SeenGameApp> All => _apps;

    /// <summary>An app has just filled the screen as a game: it goes first.</summary>
    public void Seen(GameApp app, DateTime at)
    {
        IReadOnlyList<SeenGameApp> next;
        lock (_lock)
        {
            next = Trim(_apps.Where(a => a.Id != app.Id).Prepend(new SeenGameApp(app.Id, app.Name, at)));
            _apps = next;
        }
        if (_keepFiles) DataFiles.Write(FileName, next);
    }

    private List<SeenGameApp> Trim(IEnumerable<SeenGameApp> apps) =>
        apps.Where((a, index) => index < Max || !_isGame(a.Id)).ToList();
}

/// <summary>An app seen as a game: its program (<see cref="GameApp.Id"/>), its name, and when it last filled the screen.</summary>
public sealed record SeenGameApp(string Id, string Name, DateTime LastSeen);
