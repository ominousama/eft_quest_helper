using System.Globalization;
using System.IO;
using System.Windows.Threading;
using TarkovQuestTracker.Core.Services;
using TarkovQuestTracker.Interop;

namespace TarkovQuestTracker;

/// <summary>
/// Watches the game's screenshot folder: a screenshot taken in raid has the player's position in its file name
/// (<see cref="ScreenshotPosition"/>). Only the name is read, never the picture. Positions arrive on the UI thread.
/// With <see cref="CleanupMinutes"/> set (off by default), the raid screenshots seen while the app runs go to the
/// Recycle Bin that long after they came in. Pictures without a position (menus, hideout, desktop) and the ones from
/// before the app was watching are never touched. Antivirus programs read many deletes in Documents as ransomware, so
/// it goes slowly: a few files a minute, never a burst when the app closes (what is left is kept in
/// <see cref="PendingFile"/> for the next start), and a single refusal stops it for the session.
/// </summary>
public sealed class ScreenshotWatcher : IDisposable
{
    /// <summary>
    /// The game's folder in Documents. Windows' Documents may have moved to OneDrive (or back) after the game made its
    /// folder, so the other usual places count when it is not there.
    /// </summary>
    public static string DefaultFolder
    {
        get
        {
            var folders = new[]
                {
                    Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Documents"),
                    Environment.GetEnvironmentVariable("OneDrive") is { Length: > 0 } drive ? Path.Combine(drive, "Documents") : "",
                }
                .Where(d => d.Length > 0).Select(d => Path.Combine(d, "Escape from Tarkov", "Screenshots")).ToList();
            return folders.FirstOrDefault(Directory.Exists) ?? folders[0];
        }
    }

    static readonly string[] PictureTypes = [".png", ".jpg", ".jpeg", ".bmp"];
    /// <summary>How often the folder is looked for while it is missing (the game makes it with its first screenshot).</summary>
    static readonly TimeSpan FolderCheck = TimeSpan.FromSeconds(3);

    readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    FileSystemWatcher? _watcher;
    string _folder = DefaultFolder;
    bool _isDefault = true;
    readonly DispatcherTimer _folderTimer;
    /// <summary>Last time the folder was seen missing; null while it is watched.</summary>
    DateTime? _missingAt;
    bool _enabled;
    int _cleanupMinutes;
    /// <summary>Files per cleanup round (one round a minute): slow on purpose, see the class summary.</summary>
    const int PerRound = 3;
    /// <summary>Rounds a file may stay busy (open in a viewer) before it is left alone.</summary>
    const int MaxTries = 5;
    /// <summary>Raid screenshots seen by this app and still to clean up: when they came in, rounds tried.</summary>
    readonly Dictionary<string, (DateTime Seen, int Tries)> _pending = new(StringComparer.OrdinalIgnoreCase);
    readonly DispatcherTimer _cleanupTimer;
    string? _pendingFile;
    /// <summary>Windows or an antivirus refused: no more tries until the app starts again.</summary>
    bool _blocked;

    public ScreenshotWatcher()
    {
        _cleanupTimer = new DispatcherTimer(TimeSpan.FromMinutes(1), DispatcherPriority.Background, (_, _) => Cleanup(), _dispatcher);
        _cleanupTimer.Stop();
        _folderTimer = new DispatcherTimer(FolderCheck, DispatcherPriority.Background, (_, _) => CheckFolder(), _dispatcher);
        _folderTimer.Stop();
        _dispatcher.ShutdownStarted += (_, _) => SavePending();
    }

    public event Action<ScreenshotPosition>? Captured;

    /// <summary>A picture without a position came into the folder (menu, hideout, another program's).</summary>
    public event Action? WithoutPosition;

    /// <summary>The folder appeared or went away.</summary>
    public event Action? FolderChanged;

    /// <summary>Moving a screenshot to the Recycle Bin was refused (Controlled folder access, an antivirus); cleanup stops.</summary>
    public event Action? CleanupBlocked;

    /// <summary>The folder in use; empty = <see cref="DefaultFolder"/>.</summary>
    public string Folder
    {
        get => _folder;
        set
        {
            _isDefault = string.IsNullOrWhiteSpace(value) || value.Trim() == DefaultFolder;
            value = _isDefault ? DefaultFolder : value.Trim();
            if (value == _folder) return;
            _folder = value;
            Restart();
        }
    }

    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (value == _enabled) return;
            _enabled = value;
            Restart();
        }
    }

    /// <summary>Recycles the raid screenshots this app saw this many minutes after they came in; 0 = keep them all.</summary>
    public int CleanupMinutes
    {
        get => _cleanupMinutes;
        set
        {
            _cleanupMinutes = Math.Max(0, value);
            if (_cleanupMinutes == 0)
            {
                // turned off: nothing is touched, not even what an earlier session left to do
                _pending.Clear();
                SavePending();
            }
            _cleanupTimer.IsEnabled = _cleanupMinutes > 0 && !_blocked;
        }
    }

    /// <summary>Where the screenshots still to clean up are kept between runs (path and the time each came in).</summary>
    public string? PendingFile
    {
        get => _pendingFile;
        set
        {
            if (value == _pendingFile) return;
            _pendingFile = value;
            LoadPending();
        }
    }

    void LoadPending()
    {
        if (_pendingFile == null || !File.Exists(_pendingFile)) return;
        try
        {
            foreach (var line in File.ReadAllLines(_pendingFile))
            {
                var parts = line.Split('\t', 2);
                if (parts.Length == 2 && long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
                    && ScreenshotPosition.TryParse(parts[1], out _))
                    _pending.TryAdd(parts[1], (new DateTime(ticks, DateTimeKind.Utc), 0));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // an unreadable list only means those files stay
        }
    }

    void SavePending()
    {
        if (_pendingFile == null) return;
        try
        {
            if (_pending.Count == 0)
            {
                File.Delete(_pendingFile);
                return;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(_pendingFile)!);
            File.WriteAllLines(_pendingFile, _pending.Select(p => $"{p.Value.Seen.Ticks.ToString(CultureInfo.InvariantCulture)}\t{p.Key}"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    public bool FolderExists => Directory.Exists(_folder);

    /// <summary>The newest screenshot with a position in the folder, if any (the last spot before the app started).</summary>
    public ScreenshotPosition? Latest()
    {
        try
        {
            if (!FolderExists) return null;
            return new DirectoryInfo(_folder).EnumerateFiles()
                .OrderByDescending(f => f.CreationTimeUtc)
                .Take(50)
                .Select(f => ScreenshotPosition.TryParse(f.Name, out var p) ? p : null)
                .FirstOrDefault(p => p != null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Starts watching again; a folder that is not there yet is watched as soon as it is made.</summary>
    public void Restart()
    {
        _watcher?.Dispose();
        _watcher = null;
        _folderTimer.IsEnabled = _enabled;
        if (!_enabled) return;
        if (_isDefault && !FolderExists) _folder = DefaultFolder;
        if (!FolderExists)
        {
            _missingAt = DateTime.UtcNow;
            return;
        }
        _missingAt = null;
        try
        {
            _watcher = new FileSystemWatcher(_folder) { NotifyFilter = NotifyFilters.FileName };
            _watcher.Created += OnFile;
            _watcher.Renamed += OnFile;
            // the watch broke (folder deleted, a OneDrive or network drive hiccup): CheckFolder starts a new one
            _watcher.Error += (broken, _) => _dispatcher.BeginInvoke(() =>
            {
                if (!ReferenceEquals(broken, _watcher)) return;
                _watcher?.Dispose();
                _watcher = null;
            });
            _watcher.EnableRaisingEvents = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            _watcher = null;
        }
    }

    /// <summary>Folder made since (the game's first screenshot), deleted, or the watch lost: watches what there is now.</summary>
    void CheckFolder()
    {
        if (_watcher != null ? FolderExists : _missingAt != null && !FolderExists && !(_isDefault && Directory.Exists(DefaultFolder)))
        {
            if (_missingAt != null) _missingAt = DateTime.UtcNow;
            return;
        }
        var missing = _missingAt;
        Restart();
        FolderChanged?.Invoke();
        if (_watcher == null || missing is not { } since) return;
        // the screenshot that made the folder came before the watch
        try
        {
            foreach (var file in new DirectoryInfo(_folder).EnumerateFiles().Where(f => f.CreationTimeUtc >= since)
                                                           .OrderBy(f => f.CreationTimeUtc).ToList())
                OnFile(file.FullName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    void OnFile(object sender, FileSystemEventArgs e) => OnFile(e.FullPath);

    void OnFile(string path)
    {
        if (!ScreenshotPosition.TryParse(path, out var position))
        {
            if (PictureTypes.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
                _dispatcher.BeginInvoke(() => WithoutPosition?.Invoke());
            return;
        }
        _dispatcher.BeginInvoke(() =>
        {
            if (_cleanupMinutes > 0 && !_blocked) _pending.TryAdd(path, (DateTime.UtcNow, 0));
            Captured?.Invoke(position);
        });
    }

    /// <summary>A few of the screenshots older than <see cref="CleanupMinutes"/> to the Recycle Bin, oldest first.</summary>
    void Cleanup()
    {
        if (_cleanupMinutes <= 0 || _blocked || _pending.Count == 0) return;
        var cutoff = DateTime.UtcNow.AddMinutes(-_cleanupMinutes);
        var due = _pending.Where(p => p.Value.Seen <= cutoff).OrderBy(p => p.Value.Seen).Take(PerRound).ToList();
        foreach (var (path, (seen, tries)) in due)
        {
            switch (RecycleBin.Send(path))
            {
                case RecycleResult.Done:
                    _pending.Remove(path);
                    break;
                case RecycleResult.Busy:
                    if (tries + 1 >= MaxTries) _pending.Remove(path);  // left alone: someone keeps it open
                    else _pending[path] = (seen, tries + 1);
                    break;
                case RecycleResult.Blocked:
                    // asked once, refused: no more tries this session (an antivirus would see them as an attack)
                    _blocked = true;
                    _cleanupTimer.Stop();
                    SavePending();
                    CleanupBlocked?.Invoke();
                    return;
            }
        }
        if (due.Count > 0) SavePending();
    }

    public void Dispose()
    {
        _cleanupTimer.Stop();
        _folderTimer.Stop();
        _watcher?.Dispose();
        _watcher = null;
    }
}
