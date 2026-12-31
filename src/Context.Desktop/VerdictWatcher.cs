namespace Context;

/// <summary>
/// Watches Verdict's <c>intake</c>, <c>context-status</c> and (job 1138) <c>context-decisions</c> folders
/// (docs/verdict.md) and refreshes <see cref="DesktopState"/> when a file there changes, so an open page shows a
/// question's new status, or a decision that arrived, without a click.
/// Built like <see cref="DataWatcher"/>: events are debounced into one <see cref="DesktopState.Refresh"/>, and a timer
/// looks again for a folder that is missing (Verdict may be opened for the first time later) or whose watch broke. It
/// only watches: it never creates, reads or writes anything in Verdict's folders.
/// </summary>
internal sealed class VerdictWatcher : IDisposable
{
    private readonly object gate = new();
    private readonly string[] folders;
    private Dictionary<string, IFolderWatch> watches = [];
    private readonly Timer debounce;
    private readonly Timer ticker;
    private bool pending;
    private bool disposed;

    public VerdictWatcher(string verdict, DesktopState state)
    {
        folders =
        [
            Path.Combine(verdict, VerdictIntake.FolderName),
            Path.Combine(verdict, VerdictStatus.FolderName),
            Path.Combine(verdict, VerdictDecision.FolderName),
        ];
        Refreshes = () => state.Refresh();
        debounce = new Timer(_ => Fire(), null, Timeout.Infinite, Timeout.Infinite);
        ticker = new Timer(_ => Look(), null, Timeout.Infinite, Timeout.Infinite);
    }

    /// <summary>Where the events come from: <see cref="FolderWatch.Real"/> in the app, a fake in the tests.</summary>
    internal Func<FolderWatchSpec, IFolderWatch> Watches { get; init; } = FolderWatch.Real;

    /// <summary>The refresh each debounced event starts: <see cref="DesktopState.Refresh"/> in the app.</summary>
    internal Func<Task> Refreshes { get; init; }

    /// <summary>True while a refresh waits for the debounce to end.</summary>
    internal bool Pending
    {
        get
        {
            lock (gate)
            {
                return pending;
            }
        }
    }

    /// <summary>Starts watching the folders that exist, and the timer that looks for the others.</summary>
    public void Start()
    {
        _ = TryWatch();
        ticker.Change(DataWatcher.TickInterval, DataWatcher.TickInterval);
    }

    /// <summary>
    /// What the timer does: watches a folder that appeared since, and then refreshes once, as its files may be older
    /// than the watch.
    /// </summary>
    internal void Look()
    {
        if (TryWatch())
        {
            Schedule();
        }
    }

    public void Dispose()
    {
        List<IFolderWatch> old;
        lock (gate)
        {
            disposed = true;
            old = [.. watches.Values];
            watches = [];
        }

        old.ForEach(w => w.Dispose());
        debounce.Dispose();
        ticker.Dispose();
    }

    // Returns true when a new watch was started. A watch on a folder that is gone is dropped, so that a new folder at the
    // same place is watched again.
    private bool TryWatch()
    {
        bool started = false;
        lock (gate)
        {
            foreach (string folder in folders)
            {
                bool exists = Directory.Exists(folder);
                if (!exists && watches.Remove(folder, out IFolderWatch? gone))
                {
                    gone.Dispose();
                }

                if (disposed || !exists || watches.ContainsKey(folder))
                {
                    continue;
                }

                IFolderWatch? created = null;
                try
                {
                    created = Watches(new FolderWatchSpec(
                        folder,
                        includeSubdirectories: false,
                        NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime));
                    created.Changed += OnEvent;
                    created.Created += OnEvent;
                    created.Deleted += OnEvent;
                    created.Renamed += OnEvent;
                    created.Error += OnError;
                    created.Start();
                    watches[folder] = created;
                    started = true;
                }
                catch (Exception e) when (e is IOException || e is ArgumentException || e is UnauthorizedAccessException
                    || e is PlatformNotSupportedException)
                {
                    // Best effort: the timer tries again, and the state refreshes every few minutes anyway.
                    created?.Dispose();
                }
            }
        }

        return started;
    }

    // Both apps write a .tmp first; only the finished file (a rename to it too) matters.
    private void OnEvent(object sender, FileSystemEventArgs e)
    {
        if (e.FullPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            Schedule();
        }
    }

    // The watch's buffer overflowed or it broke: refresh once, and start a new one on the next tick.
    private void OnError(object sender, ErrorEventArgs e)
    {
        lock (gate)
        {
            foreach (string folder in watches.Where(w => ReferenceEquals(w.Value, sender)).Select(w => w.Key).ToList())
            {
                watches.Remove(folder);
            }
        }

        (sender as IDisposable)?.Dispose();
        Schedule();
    }

    private void Schedule()
    {
        lock (gate)
        {
            if (!disposed)
            {
                pending = true;
                debounce.Change(DataWatcher.Debounce, Timeout.InfiniteTimeSpan);
            }
        }
    }

    // An exception on this timer thread would end the app; the next event or tick refreshes again.
    private void Fire()
    {
        lock (gate)
        {
            pending = false;
            if (disposed)
            {
                return;
            }
        }

        try
        {
            _ = Refreshes();
        }
        catch (Exception)
        {
            // Nothing to do; see above.
        }
    }
}
