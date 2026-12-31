namespace Context.Tests;

// 1136 AC-14, 1138 AC-8: the watch on Verdict's intake, context-status and context-decisions folders. The events come
// from FakeFolderWatches.
public sealed class VerdictWatcherTests : IDisposable
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);

    private readonly DesktopFixture data = new();
    private readonly FakeFolderWatches watches = new();
    private readonly SemaphoreSlim refreshed = new(0);

    public void Dispose()
    {
        data.Dispose();
        refreshed.Dispose();
    }

    // All three folders are watched, not what is below them; a finished file refreshes, whichever folder it is in.
    [Fact]
    public async Task Json_Refreshes()
    {
        VerdictFiles.Make(data.VerdictFolder!);
        using VerdictWatcher watcher = Create();
        watcher.Start();
        Assert.Equal(["intake", "context-status", "context-decisions"], watches.Made.Select(w => Path.GetFileName(w.Spec.Path)));
        Assert.All(watches.Made, w => Assert.True(w.Started && !w.Spec.IncludeSubdirectories));

        foreach (FakeFolderWatch watch in watches.Made)
        {
            watch.RaiseCreated("a.json");
            Assert.True(await refreshed.WaitAsync(Wait));
            watch.RaiseDeleted("a.json");
            Assert.True(await refreshed.WaitAsync(Wait));
        }
    }

    // A .tmp alone never refreshes: the one refresh after it is the .json's.
    [Fact]
    public async Task Temp_DoesNotRefresh()
    {
        VerdictFiles.Make(data.VerdictFolder!);
        using VerdictWatcher watcher = Create();
        watcher.Start();
        FakeFolderWatch intake = watches.Made[0];

        intake.RaiseCreated("a.tmp");
        Assert.False(watcher.Pending);
        intake.RaiseChanged("a.json");

        Assert.True(await refreshed.WaitAsync(Wait));
        Assert.Equal(0, refreshed.CurrentCount);
    }

    // Folders that appear later are watched from the next look on, which refreshes once; one that went is dropped.
    [Fact]
    public async Task Look_WatchesNewFolders_DropsGoneOnes()
    {
        using VerdictWatcher watcher = Create();
        watcher.Start();
        Assert.Empty(watches.Made);
        watcher.Look();
        Assert.False(watcher.Pending);
        Assert.False(Directory.Exists(data.VerdictFolder));

        VerdictFiles.Make(data.VerdictFolder!);
        watcher.Look();
        Assert.True(await refreshed.WaitAsync(Wait));
        Assert.Equal(3, watches.Made.Length);
        watcher.Look();
        Assert.Equal(3, watches.Made.Length);

        Directory.Delete(data.VerdictFolder!, recursive: true);
        watcher.Look();
        Assert.All(watches.Made, w => Assert.True(w.Disposed));
        VerdictFiles.Make(data.VerdictFolder!);
        watcher.Look();
        Assert.True(await refreshed.WaitAsync(Wait));
        Assert.Equal(6, watches.Made.Length);
    }

    // A broken watch refreshes and is replaced on the next look; after Dispose nothing happens any more.
    [Fact]
    public async Task Error_Replaced_Dispose_Ends()
    {
        VerdictFiles.Make(data.VerdictFolder!);
        VerdictWatcher watcher = Create();
        watcher.Start();
        FakeFolderWatch intake = watches.Made[0];

        intake.RaiseError();

        Assert.True(await refreshed.WaitAsync(Wait));
        Assert.True(intake.Disposed);
        watcher.Look();
        Assert.Equal(4, watches.Made.Length);
        Assert.True(await refreshed.WaitAsync(Wait));

        watcher.Dispose();
        watches.Last.RaiseCreated("a.json");
        watcher.Look();
        Assert.False(watcher.Pending);
        Assert.All(watches.Made, w => Assert.True(w.Disposed));
        Assert.Equal(4, watches.Made.Length);
    }

    private VerdictWatcher Create() => new(data.VerdictFolder!, data.CreateState())
    {
        Watches = watches.Create,
        Refreshes = () =>
        {
            refreshed.Release();
            return Task.CompletedTask;
        },
    };
}
