using System.Collections.Concurrent;

namespace Context.Tests;

/// <summary>
/// The fake event source of the watcher tests (job 570): pass <see cref="Create"/> as a watcher's <c>Watches</c>. It
/// records every watch the watcher asks for, and the tests raise the events of the files they wrote at once, on the
/// test's thread, so no test waits on the OS (macOS fseventsd was seen handing events over 20 to 50 s late, or not
/// at all, under load).
/// </summary>
internal sealed class FakeFolderWatches
{
    private readonly ConcurrentQueue<FakeFolderWatch> made = new();

    /// <summary>
    /// 978: the exception every watch made from now on throws from <see cref="FakeFolderWatch.Start"/> (null: none). Set
    /// on the source, since a test holds no watch before the watcher asks for it.
    /// </summary>
    public Exception? ThrowOnStart { get; set; }

    /// <summary>Every watch made so far, oldest first.</summary>
    public FakeFolderWatch[] Made => made.ToArray();

    /// <summary>The newest watch; fails when none was made.</summary>
    public FakeFolderWatch Last
    {
        get
        {
            FakeFolderWatch[] all = Made;
            Assert.NotEmpty(all);
            return all[^1];
        }
    }

    /// <summary>The watcher's factory: like the real one, a folder that is missing throws.</summary>
    public IFolderWatch Create(FolderWatchSpec spec)
    {
        if (!Directory.Exists(spec.Path))
        {
            throw new ArgumentException("The directory name is invalid.", nameof(spec));
        }

        FakeFolderWatch watch = new FakeFolderWatch(spec) { ThrowOnStart = ThrowOnStart };
        made.Enqueue(watch);
        return watch;
    }
}

/// <summary>
/// One fake watch. Raises an event only once the watcher started it; an event raised after Dispose still reaches the
/// watcher, like one that was already on its way.
/// </summary>
internal sealed class FakeFolderWatch : IFolderWatch
{
    public FakeFolderWatch(FolderWatchSpec spec)
    {
        Spec = spec;
    }

    public event FileSystemEventHandler? Created;

    public event FileSystemEventHandler? Changed;

    public event FileSystemEventHandler? Deleted;

    public event RenamedEventHandler? Renamed;

    public event ErrorEventHandler? Error;

    public FolderWatchSpec Spec { get; }

    public bool Started { get; private set; }

    public bool Disposed { get; private set; }

    /// <summary>978: an exception <see cref="Start"/> throws instead of starting (null: it starts).</summary>
    public Exception? ThrowOnStart { get; set; }

    public void Start()
    {
        if (ThrowOnStart is not null)
        {
            throw ThrowOnStart;
        }

        Started = true;
    }

    public void Dispose() => Disposed = true;

    /// <summary>A Created event for <paramref name="name"/> in the watched folder.</summary>
    public void RaiseCreated(string name) =>
        Raise(() => Created?.Invoke(this, new FileSystemEventArgs(WatcherChangeTypes.Created, Spec.Path, name)));

    /// <summary>A Changed event for <paramref name="name"/> (a relative path) in the watched folder.</summary>
    public void RaiseChanged(string name) =>
        Raise(() => Changed?.Invoke(this, new FileSystemEventArgs(WatcherChangeTypes.Changed, Spec.Path, name)));

    /// <summary>A Deleted event for <paramref name="name"/> in the watched folder.</summary>
    public void RaiseDeleted(string name) =>
        Raise(() => Deleted?.Invoke(this, new FileSystemEventArgs(WatcherChangeTypes.Deleted, Spec.Path, name)));

    /// <summary>A Renamed event from <paramref name="oldName"/> to <paramref name="name"/>, both in the folder.</summary>
    public void RaiseRenamed(string name, string oldName) =>
        Raise(() => Renamed?.Invoke(
            this, new RenamedEventArgs(WatcherChangeTypes.Renamed, Spec.Path, name, oldName)));

    /// <summary>An Error event, as for a buffer overflow.</summary>
    public void RaiseError() =>
        Raise(() => Error?.Invoke(this, new ErrorEventArgs(new InternalBufferOverflowException())));

    private void Raise(Action raise)
    {
        Assert.True(Started, "the watcher never started this watch");
        raise();
    }
}
