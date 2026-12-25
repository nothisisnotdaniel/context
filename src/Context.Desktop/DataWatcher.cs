namespace Context;

/// <summary>
/// Watches the data folder and refreshes <see cref="DesktopState"/> when a file the window shows changes: events
/// are debounced (<see cref="Debounce"/>) into one <see cref="DesktopState.Refresh"/>. A timer calls
/// <see cref="DesktopState.Tick"/> every <see cref="TickInterval"/>, so the date change and the Exchange feed are
/// picked up too. A missing data folder is never created: the watcher starts once the folder appears.
/// </summary>
internal sealed class DataWatcher : IDisposable
{
    /// <summary>How long the folder must be quiet before a refresh starts.</summary>
    public static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(300);

    /// <summary>How often <see cref="DesktopState.Tick"/> runs.</summary>
    public static readonly TimeSpan TickInterval = TimeSpan.FromSeconds(30);

    private readonly object gate = new();
    private readonly string root;
    private readonly DesktopState state;
    private readonly Timer debounce;
    private readonly Timer ticker;
    private IFolderWatch? watcher;
    private bool disposed;
    private bool scheduled;
    private bool firing;
    private Task? refresh;
    private int fired;

    public DataWatcher(string root, DesktopState state)
    {
        this.root = Path.GetFullPath(root);
        this.state = state;
        Refreshes = () => this.state.Refresh();
        debounce = new Timer(_ => Fire(), null, Timeout.Infinite, Timeout.Infinite);
        ticker = new Timer(_ => OnTick(), null, Timeout.Infinite, Timeout.Infinite);
    }

    /// <summary>
    /// Where the events come from (job 570): <see cref="FolderWatch.Real"/> in the app, a fake in the tests.
    /// </summary>
    internal Func<FolderWatchSpec, IFolderWatch> Watches { get; init; } = FolderWatch.Real;

    /// <summary>
    /// The refresh each debounced event starts (job 978): <see cref="DesktopState.Refresh"/> in the app; the tests
    /// replace it with one that throws or never completes.
    /// </summary>
    internal Func<Task> Refreshes { get; init; }

    /// <summary>The refresh task the watcher keeps for <see cref="Quiet"/>, or null (job 978, for the tests).</summary>
    internal Task? LastRefresh
    {
        get
        {
            lock (gate)
            {
                return refresh;
            }
        }
    }

    /// <summary>How many debounced refresh starts have finished, whether the refresh threw or not (job 978).</summary>
    internal int Fired => Volatile.Read(ref fired);

    /// <summary>
    /// True when no debounce is pending and the refresh the watcher started last (with its coalesced extra run) has
    /// finished; tests wait on it before they check that no further refresh came.
    /// </summary>
    internal bool Quiet
    {
        get
        {
            lock (gate)
            {
                return !scheduled && !firing && (refresh is null || refresh.IsCompleted);
            }
        }
    }

    /// <summary>Starts watching (if the folder exists) and the tick timer.</summary>
    public void Start()
    {
        _ = TryWatch();
        ticker.Change(TickInterval, TickInterval);
    }

    /// <summary>
    /// True for a path whose change the window shows: a top-level <c>*.md</c> note (any case),
    /// <c>todos.json</c>, <c>todos-archive.json</c>, <c>settings.json</c> (saved searches edited outside the app), <c>calendar-link.ics</c> or a top-level <c>calendar/*.ics</c>
    /// file, a custom theme <c>themes/&lt;name&gt;.json</c> (job 579), and a subpage: a <c>*.md</c> file at any depth
    /// below a folder. False for the index (<c>context.db*</c>),
    /// temp files, <c>calendar-link.txt</c>, a <c>.md</c> below a folder whose name starts with <c>.</c> or below the
    /// top-level <c>calendar/</c>, and anything outside <paramref name="root"/>. A successful <see cref="CalendarFeed.Fetch"/> rewrites
    /// <c>calendar-link.ics</c>, so it causes one extra refresh; that one is served from the fresh cache (no request).
    /// </summary>
    public static bool IsRelevant(string root, string path)
    {
        string full;
        string rootFull;
        try
        {
            full = Path.GetFullPath(path);
            rootFull = Path.GetFullPath(root);
        }
        catch (Exception e) when (e is ArgumentException || e is NotSupportedException || e is PathTooLongException)
        {
            return false;
        }

        string relative = Path.GetRelativePath(rootFull, full);
        if (relative == "." || Path.IsPathRooted(relative) || relative == ".."
            || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            || relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal))
        {
            return false;
        }

        string[] parts = relative.Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.None);
        if (parts.Length == 1)
        {
            string name = parts[0];
            return HasExtension(name, ".md")
                || HasExtension(name, NoteStore.SensitiveExtension)
                || Same(name, TodoStore.FileName)
                || Same(name, TodoStore.ArchiveFileName)
                || Same(name, CalendarFeed.CacheFileName)
                || Same(name, SettingsStore.FileName);
        }

        if (Same(parts[0], CalendarStore.FolderName))
        {
            return parts.Length == 2 && HasExtension(parts[1], ".ics");
        }

        // Job 579: a custom theme file, themes/<name>.json (not a hidden temp file, nothing in a subfolder).
        if (Same(parts[0], ThemeStore.FolderName) && HasExtension(parts[^1], ".json"))
        {
            return parts.Length == 2 && !parts[1].StartsWith('.');
        }

        // A subpage at any depth, except below a hidden folder (temp files, tool folders).
        for (int i = 0; i < parts.Length - 1; i++)
        {
            if (parts[i].Length == 0 || parts[i].StartsWith('.'))
            {
                return false;
            }
        }

        return HasExtension(parts[^1], ".md");
    }

    public void Dispose()
    {
        IFolderWatch? old;
        lock (gate)
        {
            disposed = true;
            old = watcher;
            watcher = null;
        }

        old?.Dispose();
        debounce.Dispose();
        ticker.Dispose();
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static bool HasExtension(string name, string extension) =>
        name.Length > extension.Length && name.EndsWith(extension, StringComparison.OrdinalIgnoreCase);

    // Returns true when a new watcher was started.
    private bool TryWatch()
    {
        lock (gate)
        {
            if (disposed || watcher is not null || !Directory.Exists(root))
            {
                return false;
            }

            IFolderWatch? created = null;
            try
            {
                created = Watches(new FolderWatchSpec(
                    root,
                    includeSubdirectories: true,
                    NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite
                        | NotifyFilters.Size | NotifyFilters.CreationTime));
                created.Changed += OnEvent;
                created.Created += OnEvent;
                created.Deleted += OnEvent;
                created.Renamed += OnRenamed;
                created.Error += OnError;
                created.Start();
                watcher = created;
                return true;
            }
            catch (Exception e) when (e is IOException || e is ArgumentException || e is UnauthorizedAccessException
                || e is PlatformNotSupportedException)
            {
                // Watching is best effort: the tick timer still refreshes every few minutes. A watch that was made but
                // could not start is disposed, not kept (job 978).
                created?.Dispose();
                return false;
            }
        }
    }

    private void OnEvent(object sender, FileSystemEventArgs e)
    {
        if (IsRelevant(root, e.FullPath))
        {
            Schedule();
        }
    }

    private void OnRenamed(object sender, RenamedEventArgs e)
    {
        if (IsRelevant(root, e.FullPath) || IsRelevant(root, e.OldFullPath))
        {
            Schedule();
        }
    }

    // The watcher's buffer overflowed or it broke: refresh once, and start a new one on the next tick.
    private void OnError(object sender, ErrorEventArgs e)
    {
        IFolderWatch? old;
        lock (gate)
        {
            old = watcher;
            watcher = null;
        }

        old?.Dispose();
        Schedule();
    }

    private void Schedule()
    {
        lock (gate)
        {
            if (!disposed)
            {
                scheduled = true;
                debounce.Change(Debounce, Timeout.InfiniteTimeSpan);
            }
        }
    }

    private void Fire()
    {
        lock (gate)
        {
            scheduled = false;
            if (disposed)
            {
                return;
            }

            firing = true;
        }

        // Refresh runs outside the gate, as before job 570; only the task it returns is kept, for Quiet. A refresh that
        // throws keeps no task (job 978), so Quiet never waits on an older one, and it is caught: an exception on this
        // timer thread would end the app. The next relevant event or the tick refreshes again.
        Task? started = null;
        try
        {
            started = Refreshes();
        }
        catch (Exception)
        {
            started = null;
        }
        finally
        {
            lock (gate)
            {
                refresh = started;
                firing = false;
            }

            Interlocked.Increment(ref fired);
        }
    }

    // A watcher started late (the folder appeared, or the old one broke) may have missed changes: refresh once.
    private void OnTick()
    {
        if (TryWatch())
        {
            Schedule();
        }

        state.Tick();
    }
}
