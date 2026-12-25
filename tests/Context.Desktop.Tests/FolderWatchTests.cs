namespace Context.Tests;

// 978 AC-3: the real IFolderWatch disposes its FileSystemWatcher when starting it throws. No test waits for an event.
public sealed class FolderWatchTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "context-watch-" + Guid.NewGuid().ToString("N"));

    public FolderWatchTests()
    {
        Directory.CreateDirectory(folder);
    }

    public void Dispose()
    {
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private FolderWatchSpec Spec => new FolderWatchSpec(folder, includeSubdirectories: false, NotifyFilters.FileName);

    // AC-3: the start step throws: Start rethrows it, and the FileSystemWatcher it was given is disposed once.
    [Fact]
    public void Start_Throws_DisposesTheWatcher()
    {
        FileSystemWatcher? given = null;
        int disposed = 0;
        FolderWatch watch = new FolderWatch(Spec, w =>
        {
            given = w;
            w.Disposed += (_, _) => Interlocked.Increment(ref disposed);
            throw new IOException("the start failed");
        });

        IOException thrown = Assert.Throws<IOException>(watch.Start);

        Assert.Equal("the start failed", thrown.Message);
        Assert.NotNull(given);
        Assert.Equal(folder, given.Path);
        Assert.Equal(1, Volatile.Read(ref disposed));
    }

    // AC-3: a start step that works disposes nothing.
    [Fact]
    public void Start_Works_DisposesNothing()
    {
        int disposed = 0;
        bool started = false;
        using FolderWatch watch = new FolderWatch(Spec, w =>
        {
            w.Disposed += (_, _) => Interlocked.Increment(ref disposed);
            started = true;
        });

        watch.Start();

        Assert.True(started);
        Assert.Equal(0, Volatile.Read(ref disposed));
    }

    // AC-3: the default step of Real starts the watcher on a temp folder, and it disposes without throwing.
    [Fact]
    public void Real_StartsAndDisposes()
    {
        IFolderWatch watch = FolderWatch.Real(Spec);

        watch.Start();
        watch.Dispose();
    }
}
