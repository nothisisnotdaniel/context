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
/// The OS watch can go live seconds after it started (macOS FSEvents under load, job 570) and drops the writes made
/// before that, so after its first scan the watcher writes the empty live probe <see cref="DesktopRequest.ProbeFileName"/>
/// (job 978) and writes it again every <see cref="ProbeInterval"/> until an event names it: that event marks the watch
/// <see cref="Live"/>, deletes the probe and scans the folder once more, so a request written in the gap is handled.
/// When no probe event comes, the tick after <see cref="ProbeTries"/> writes scans once more anyway and stops probing.
/// A request is handled at most once: every scan takes it under one lock through
/// <see cref="DesktopRequest.TryTake(string, out int?, out bool)"/>, which deletes it.
/// </summary>
internal sealed class OpenRequestWatcher : IDisposable
{
    private readonly object gate = new();
    private readonly string root;
    private IFolderWatch? watcher;
    private bool disposed;
    private int processed;
    private TimeSpan? lastShow;
    private Timer? probeTimer;
    private bool probing;
    private bool live;
    private int probeTries;
    private int probesWritten;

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
    /// How many probes are written at most (job 978) before the watcher scans once more without a probe event.
    /// </summary>
    internal const int ProbeTries = 15;

    /// <summary>
    /// How often the live probe is written again while no event named it (job 978); the tests set
    /// <see cref="Timeout.InfiniteTimeSpan"/> and call <see cref="ProbeTick"/> themselves.
    /// </summary>
    internal TimeSpan ProbeInterval { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>True once an event named the live probe (job 978): the OS watch is running.</summary>
    internal bool Live
    {
        get
        {
            lock (gate)
            {
                return live;
            }
        }
    }

    /// <summary>How many live probes were written so far, the first one included (job 978, for the tests).</summary>
    internal int ProbesWritten => Volatile.Read(ref probesWritten);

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
    /// Creates <c>.desktop</c> when missing (<see cref="PrivateFile.CreateFolder"/>), starts watching it, handles a
    /// request that is already there and then starts the live probe (job 978). Never throws: a folder that can't be
    /// made or watched is left alone, and a watch that was made but could not start is disposed.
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

            IFolderWatch? made = null;
            try
            {
                PrivateFile.CreateFolder(folder);
                made = Watches(new FolderWatchSpec(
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
                made?.Dispose();
                return;
            }
        }

        Drain();
        BeginProbe();
    }

    /// <summary>
    /// The probe timer's callback (job 978): while the watch is not live, writes the probe again; the tick after
    /// <see cref="ProbeTries"/> writes scans the folder once more, deletes the probe and stops the timer. After that,
    /// or after <see cref="Dispose"/>, it does nothing.
    /// </summary>
    internal void ProbeTick()
    {
        lock (gate)
        {
            if (disposed || !probing)
            {
                return;
            }

            if (probeTries < ProbeTries)
            {
                WriteProbe();
                return;
            }

            StopProbe();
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
            StopProbe();
        }

        old?.Dispose();
    }

    private void OnEvent(object sender, FileSystemEventArgs e)
    {
        if (string.Equals(e.Name, DesktopRequest.RequestFileName, StringComparison.Ordinal))
        {
            Drain();
        }
        else if (string.Equals(e.Name, DesktopRequest.ProbeFileName, StringComparison.Ordinal))
        {
            OnProbe();
        }
    }

    // The first event that names the probe: the watch is live, so a request written before now that had no event of
    // its own is still in the folder. Scan once more; later probe events do nothing.
    private void OnProbe()
    {
        lock (gate)
        {
            if (disposed || live)
            {
                return;
            }

            live = true;
            StopProbe();
        }

        Drain();
    }

    // After the first scan: write the probe and start the timer that writes it again until the watch is live.
    private void BeginProbe()
    {
        lock (gate)
        {
            if (disposed || watcher is null || live || probing)
            {
                return;
            }

            probing = true;
            WriteProbe();
            probeTimer = new Timer(_ => ProbeTick(), null, ProbeInterval, ProbeInterval);
        }
    }

    // Under the gate. A probe that can't be written (the name is taken by a folder, no access) is ignored: the bounded
    // tries still end in a scan.
    private void WriteProbe()
    {
        probeTries++;
        try
        {
            DesktopRequest.WriteProbe(root);
            Interlocked.Increment(ref probesWritten);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Not written; the next tick tries again.
        }
    }

    // Under the gate: stop the timer and remove the probe this watcher wrote.
    private void StopProbe()
    {
        probing = false;
        probeTimer?.Dispose();
        probeTimer = null;
        if (probeTries > 0)
        {
            DesktopRequest.DeleteProbe(root);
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
