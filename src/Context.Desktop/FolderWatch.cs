namespace Context;

/// <summary>
/// What a watcher asks to watch (job 570): the folder, whether its subfolders too, and which changes.
/// </summary>
internal sealed class FolderWatchSpec
{
    public FolderWatchSpec(string path, bool includeSubdirectories, NotifyFilters filter)
    {
        Path = path;
        IncludeSubdirectories = includeSubdirectories;
        Filter = filter;
    }

    public string Path { get; }

    public bool IncludeSubdirectories { get; }

    public NotifyFilters Filter { get; }
}

/// <summary>
/// The file-system events of one watched folder (job 570). In the app it is <see cref="FolderWatch"/>, a
/// <see cref="FileSystemWatcher"/>; the watcher tests use a fake that raises the events they name at once, so they
/// never wait on the OS (macOS fseventsd can hand an event over many seconds late, or drop it, on a busy machine).
/// Every event is raised with the watch itself as the sender.
/// </summary>
internal interface IFolderWatch : IDisposable
{
    public event FileSystemEventHandler? Created;

    public event FileSystemEventHandler? Changed;

    public event FileSystemEventHandler? Deleted;

    public event RenamedEventHandler? Renamed;

    public event ErrorEventHandler? Error;

    /// <summary>Starts raising events; call it after subscribing.</summary>
    public void Start();
}

/// <summary>
/// The real <see cref="IFolderWatch"/>: one <see cref="FileSystemWatcher"/>, its events passed on as they come.
/// </summary>
internal sealed class FolderWatch : IFolderWatch
{
    private readonly FileSystemWatcher watcher;

    private FolderWatch(FolderWatchSpec spec)
    {
        watcher = new FileSystemWatcher(spec.Path)
        {
            IncludeSubdirectories = spec.IncludeSubdirectories,
            NotifyFilter = spec.Filter,
        };
        watcher.Created += (_, e) => Created?.Invoke(this, e);
        watcher.Changed += (_, e) => Changed?.Invoke(this, e);
        watcher.Deleted += (_, e) => Deleted?.Invoke(this, e);
        watcher.Renamed += (_, e) => Renamed?.Invoke(this, e);
        watcher.Error += (_, e) => Error?.Invoke(this, e);
    }

    public event FileSystemEventHandler? Created;

    public event FileSystemEventHandler? Changed;

    public event FileSystemEventHandler? Deleted;

    public event RenamedEventHandler? Renamed;

    public event ErrorEventHandler? Error;

    /// <summary>
    /// The default source of every watcher: a new <see cref="FileSystemWatcher"/> on the folder. Throws what its
    /// constructor throws (for example <see cref="ArgumentException"/> for a missing folder).
    /// </summary>
    public static IFolderWatch Real(FolderWatchSpec spec) => new FolderWatch(spec);

    public void Start() => watcher.EnableRaisingEvents = true;

    public void Dispose() => watcher.Dispose();
}
