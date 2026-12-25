namespace Context;

/// <summary>
/// Watches <c>&lt;root&gt;/.desktop</c> for the open request of <c>context item &lt;n&gt; --open</c> (job 280,
/// <see cref="DesktopRequest"/>) with one non-recursive <see cref="FileSystemWatcher"/>, and handles a request that is
/// already there at <see cref="Start"/>. Each request is read through <see cref="BoundedFile"/> (at most
/// <see cref="DesktopRequest.MaxBytes"/> bytes), deleted, and raises <see cref="ItemRequested"/> only when it is exactly
/// <c>item &lt;n&gt;</c> with a valid number (<see cref="DesktopRequest.ParseItem"/>), or <see cref="ShowRequested"/>
/// only when it is exactly <c>show</c> (<see cref="DesktopRequest.IsShow"/>, job 315). Anything else is deleted and
/// ignored; the content never becomes a path. Requests are handled one at a time. A show request that comes less than
/// <see cref="ShowQuietTime"/> after the last handled show is still read, deleted and counted, but raises nothing
/// (job 973), so another program can't keep bringing the window forward; item requests are never throttled.
/// </summary>
internal sealed class OpenRequestWatcher : IDisposable
{
    private readonly object gate = new();
    private readonly string root;
    private IFolderWatch? watcher;
    private bool disposed;
    private int processed;
    private TimeSpan? lastShow;

    public OpenRequestWatcher(string root)
    {
        this.root = root;
    }

    /// <summary>Raised with the work item number of each valid request, on a pool thread.</summary>
    public event Action<int>? ItemRequested;

    /// <summary>
    /// Raised for a show request of a second desktop copy (job 315), on a pool thread; not for one that comes less than
    /// <see cref="ShowQuietTime"/> after the last show it was raised for (job 973).
    /// </summary>
    public event Action? ShowRequested;

    /// <summary>How many request files were read, deleted and handed on so far, valid or not (tests wait on it).</summary>
    public int Processed => Volatile.Read(ref processed);

    /// <summary>
    /// Where the events come from (job 570): <see cref="FolderWatch.Real"/> in the app, a fake in the tests.
    /// </summary>
    internal Func<FolderWatchSpec, IFolderWatch> Watches { get; init; } = FolderWatch.Real;

    /// <summary>
    /// The quiet time after a handled show request (job 973): a show request less than this after it is dropped.
    /// </summary>
    internal static readonly TimeSpan ShowQuietTime = TimeSpan.FromSeconds(1);

    /// <summary>
    /// The monotonic clock the quiet time is measured on (job 973): <see cref="Environment.TickCount64"/> in the app,
    /// so a change to the wall clock neither opens nor closes it; a fake in the tests.
    /// </summary>
    internal Func<TimeSpan> Clock { get; init; } = () => TimeSpan.FromMilliseconds(Environment.TickCount64);

    /// <summary>
    /// Creates <c>.desktop</c> when missing (<see cref="PrivateFile.CreateFolder"/>), starts watching it and handles a
    /// request that is already there. Never throws: a folder that can't be made or watched is left alone.
    /// </summary>
    public void Start()
    {
        string folder = DesktopRequest.Folder(root);
        lock (gate)
        {
            if (disposed || watcher is not null)
            {
                return;
            }

            try
            {
                PrivateFile.CreateFolder(folder);
                IFolderWatch made = Watches(new FolderWatchSpec(
                    folder,
                    includeSubdirectories: false,
                    NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size));
                made.Created += OnEvent;
                made.Changed += OnEvent;
                made.Renamed += OnEvent;
                made.Error += (_, _) => Drain();
                made.Start();
                watcher = made;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                or PlatformNotSupportedException)
            {
                return;
            }
        }

        Drain();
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
    }

    private void OnEvent(object sender, FileSystemEventArgs e)
    {
        if (string.Equals(e.Name, DesktopRequest.RequestFileName, StringComparison.Ordinal))
        {
            Drain();
        }
    }

    // Reads, deletes and parses the request when there is one; raises ItemRequested or ShowRequested (unless inside the
    // quiet time) outside the lock.
    private void Drain()
    {
        int? item;
        bool show;
        lock (gate)
        {
            if (disposed)
            {
                return;
            }

            if (!DesktopRequest.TryTake(root, out item, out show))
            {
                return;
            }

            if (show)
            {
                // A dropped show leaves lastShow alone, so the quiet time runs from the last handled show.
                TimeSpan now = Clock();
                if (lastShow is { } last && now - last < ShowQuietTime)
                {
                    show = false;
                }
                else
                {
                    lastShow = now;
                }
            }
        }

        try
        {
            if (item is { } requested)
            {
                ItemRequested?.Invoke(requested);
            }
            else if (show)
            {
                ShowRequested?.Invoke();
            }
        }
        finally
        {
            // Counted after the handler ran, so a test that sees the count also sees what the handler did.
            Interlocked.Increment(ref processed);
        }
    }
}
