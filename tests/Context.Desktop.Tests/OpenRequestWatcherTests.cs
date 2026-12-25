using System.Collections.Concurrent;
using System.Text;

namespace Context.Tests;

// 280 AC-10: the desktop's watcher of <root>/.desktop/open-request. 570: its events come from a fake source; a test
// writes the request and then raises the event the OS would give for it.
public sealed class OpenRequestWatcherTests : IDisposable
{
    // Every wait for the watcher's handling is bounded by this timeout.
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private readonly string root = Path.Combine(Path.GetTempPath(), "context-watch-" + Guid.NewGuid().ToString("N"));
    private readonly ConcurrentQueue<int> requested = new ConcurrentQueue<int>();
    private readonly FakeFolderWatches watches = new FakeFolderWatches();
    private int shown;

    // 973: the fake monotonic clock of the show quiet time; it only moves when a test sets it.
    private long nowTicks;

    public OpenRequestWatcherTests()
    {
        Directory.CreateDirectory(root);
    }

    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private OpenRequestWatcher Start()
    {
        OpenRequestWatcher watcher = new OpenRequestWatcher(root)
        {
            Watches = watches.Create,
            Clock = ReadClock,
            ProbeInterval = Timeout.InfiniteTimeSpan,
        };
        watcher.ItemRequested += requested.Enqueue;
        watcher.ShowRequested += () => Interlocked.Increment(ref shown);
        watcher.Start();
        return watcher;
    }

    private TimeSpan ReadClock() => TimeSpan.FromTicks(Volatile.Read(ref nowTicks));

    private void SetClock(TimeSpan now) => Volatile.Write(ref nowTicks, now.Ticks);

    // 973: past the quiet time of the last show, so the next show is handled.
    private void PastQuietTime() => SetClock(ReadClock() + OpenRequestWatcher.ShowQuietTime + TimeSpan.FromMilliseconds(1));

    // The request files are written to a temp name and moved into place: the OS reports a rename.
    private void Arrived() =>
        watches.Last.RaiseRenamed(DesktopRequest.RequestFileName, "raw.tmp");

    private static void WaitProcessed(OpenRequestWatcher watcher, int count) =>
        Assert.True(SpinWait.SpinUntil(() => watcher.Processed >= count, Wait), $"Processed stayed at {watcher.Processed}.");

    private void WriteRaw(byte[] bytes)
    {
        Directory.CreateDirectory(DesktopRequest.Folder(root));
        string temp = Path.Combine(DesktopRequest.Folder(root), "raw." + Guid.NewGuid().ToString("N") + ".tmp");
        File.WriteAllBytes(temp, bytes);
        File.Move(temp, DesktopRequest.RequestPath(root), overwrite: true);
    }

    // AC-10: a request that is there at start is handled and deleted.
    [Fact]
    public void Start_ExistingRequest_Handled()
    {
        DesktopRequest.WriteItem(root, 1234);

        using OpenRequestWatcher watcher = Start();

        WaitProcessed(watcher, 1);
        Assert.Equal([1234], requested.ToArray());
        Assert.False(File.Exists(DesktopRequest.RequestPath(root)));
    }

    // AC-10: a request written after start is handled; then a second one.
    [Fact]
    public void LaterRequests_Handled()
    {
        using OpenRequestWatcher watcher = Start();
        Assert.True(Directory.Exists(DesktopRequest.Folder(root)));
        Assert.Equal(0, watcher.Processed);

        DesktopRequest.WriteItem(root, 42);
        Arrived();
        WaitProcessed(watcher, 1);
        Assert.True(SpinWait.SpinUntil(() => !File.Exists(DesktopRequest.RequestPath(root)), Wait), $"the request file was not deleted within {Wait}");
        DesktopRequest.WriteItem(root, 7);
        Arrived();
        WaitProcessed(watcher, 2);

        Assert.Equal([42, 7], requested.ToArray());
        Assert.False(File.Exists(DesktopRequest.RequestPath(root)));
    }

    // AC-10: any other content is deleted and ignored; the next valid one still works.
    [Theory]
    [InlineData("item #1234\n")]
    [InlineData("item 0123\n")]
    [InlineData("item 1234 5\n")]
    [InlineData("open ../../etc/passwd\n")]
    [InlineData("/etc/passwd")]
    [InlineData("")]
    public void InvalidContent_DeletedAndIgnored(string content)
    {
        using OpenRequestWatcher watcher = Start();

        WriteRaw(Encoding.UTF8.GetBytes(content));
        Arrived();
        WaitProcessed(watcher, 1);
        Assert.True(SpinWait.SpinUntil(() => !File.Exists(DesktopRequest.RequestPath(root)), Wait), $"the request file was not deleted within {Wait}");
        DesktopRequest.WriteItem(root, 5);
        Arrived();
        WaitProcessed(watcher, 2);

        Assert.Equal([5], requested.ToArray());
    }

    // AC-10: a request over 64 bytes is deleted and ignored, even when it starts like a valid one.
    [Fact]
    public void Oversize_DeletedAndIgnored()
    {
        WriteRaw(Encoding.ASCII.GetBytes("item 1234\n" + new string(' ', DesktopRequest.MaxBytes)));

        using OpenRequestWatcher watcher = Start();

        WaitProcessed(watcher, 1);
        Assert.Empty(requested);
        Assert.False(File.Exists(DesktopRequest.RequestPath(root)));
    }

    // AC-10: after Dispose nothing is handled, not even an event already on its way; Start makes no new watch.
    [Fact]
    public void Disposed_HandlesNothing()
    {
        OpenRequestWatcher watcher = Start();
        watcher.Dispose();
        Assert.True(watches.Last.Disposed);

        DesktopRequest.WriteItem(root, 9);
        Arrived();
        watcher.Start();

        Assert.Single(watches.Made);
        Assert.Equal(0, watcher.Processed);
        Assert.True(File.Exists(DesktopRequest.RequestPath(root)));
    }

    // 570: an event of another file in .desktop (the lock, a temp file) reads nothing.
    [Fact]
    public void OtherFile_NotHandled()
    {
        using OpenRequestWatcher watcher = Start();
        DesktopRequest.WriteItem(root, 8);

        watches.Last.RaiseCreated("raw.tmp");
        watches.Last.RaiseChanged(DesktopRequest.LockFileName);

        Assert.Equal(0, watcher.Processed);
        Assert.True(File.Exists(DesktopRequest.RequestPath(root)));
    }

    // 570: the Created and Changed events of the request are handled too, and an Error reads the folder again.
    [Fact]
    public void CreatedChangedAndError_Handled()
    {
        using OpenRequestWatcher watcher = Start();

        DesktopRequest.WriteItem(root, 1);
        watches.Last.RaiseCreated(DesktopRequest.RequestFileName);
        WaitProcessed(watcher, 1);
        DesktopRequest.WriteItem(root, 2);
        watches.Last.RaiseChanged(DesktopRequest.RequestFileName);
        WaitProcessed(watcher, 2);
        DesktopRequest.WriteItem(root, 3);
        watches.Last.RaiseError();
        WaitProcessed(watcher, 3);

        Assert.Equal([1, 2, 3], requested.ToArray());
    }

    // 570: the watcher asks for .desktop alone, with the same changes as before the fake source.
    [Fact]
    public void Start_WatchesTheRequestFolder()
    {
        using OpenRequestWatcher watcher = Start();

        FakeFolderWatch watch = Assert.Single(watches.Made);
        Assert.True(watch.Started);
        Assert.Equal(DesktopRequest.Folder(root), watch.Spec.Path);
        Assert.False(watch.Spec.IncludeSubdirectories);
        Assert.Equal(NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size, watch.Spec.Filter);
        Assert.Equal(FolderWatch.Real, new OpenRequestWatcher(root).Watches);
        Assert.NotNull(new OpenRequestWatcher(root).Clock);
    }

    // 315 AC-7: a show request (with or without \r\n) raises ShowRequested once, no item, and is deleted and counted.
    [Theory]
    [InlineData("show")]
    [InlineData("show\n")]
    [InlineData("show\r\n")]
    public void ShowRequest_RaisesShowOnce(string content)
    {
        using OpenRequestWatcher watcher = Start();

        WriteRaw(Encoding.ASCII.GetBytes(content));
        Arrived();
        WaitProcessed(watcher, 1);

        Assert.Equal(1, Volatile.Read(ref shown));
        Assert.Empty(requested);
        Assert.True(SpinWait.SpinUntil(() => !File.Exists(DesktopRequest.RequestPath(root)), Wait), $"the request file was not deleted within {Wait}");
    }

    // 315 AC-7: the request DesktopRequest.WriteShow leaves at start is handled like any other.
    [Fact]
    public void Start_ExistingShowRequest_Handled()
    {
        DesktopRequest.WriteShow(root);

        using OpenRequestWatcher watcher = Start();

        WaitProcessed(watcher, 1);
        Assert.Equal(1, Volatile.Read(ref shown));
        Assert.Empty(requested);
        Assert.False(File.Exists(DesktopRequest.RequestPath(root)));
    }

    // 315 AC-7: anything close to show raises nothing and is deleted; an item request still works after it.
    [Theory]
    [InlineData("show me")]
    [InlineData("SHOW")]
    [InlineData("show\n\n")]
    [InlineData("show                                                            \n")]
    public void NearShow_DeletedAndIgnored(string content)
    {
        using OpenRequestWatcher watcher = Start();

        WriteRaw(Encoding.ASCII.GetBytes(content));
        Arrived();
        WaitProcessed(watcher, 1);
        Assert.True(SpinWait.SpinUntil(() => !File.Exists(DesktopRequest.RequestPath(root)), Wait), $"the request file was not deleted within {Wait}");
        DesktopRequest.WriteItem(root, 5);
        Arrived();
        WaitProcessed(watcher, 2);

        Assert.Equal(0, Volatile.Read(ref shown));
        Assert.Equal([5], requested.ToArray());
    }

    // 315 AC-7: a 65-byte request that starts with show is deleted and raises nothing.
    [Fact]
    public void OversizeShow_DeletedAndIgnored()
    {
        byte[] bytes = Encoding.ASCII.GetBytes("show\n" + new string(' ', DesktopRequest.MaxBytes - 4));
        Assert.Equal(DesktopRequest.MaxBytes + 1, bytes.Length);
        WriteRaw(bytes);

        using OpenRequestWatcher watcher = Start();

        WaitProcessed(watcher, 1);
        Assert.Equal(0, Volatile.Read(ref shown));
        Assert.Empty(requested);
        Assert.False(File.Exists(DesktopRequest.RequestPath(root)));
    }

    // 315 AC-7: an item request raises no show.
    [Fact]
    public void ItemRequest_RaisesNoShow()
    {
        using OpenRequestWatcher watcher = Start();

        DesktopRequest.WriteItem(root, 3);
        Arrived();
        WaitProcessed(watcher, 1);

        Assert.Equal([3], requested.ToArray());
        Assert.Equal(0, Volatile.Read(ref shown));
    }

    // 518: a watcher whose show requests go to FrontRaise.Bring, as Program.cs wires it.
    private OpenRequestWatcher StartFront(FakeFrontWindow front)
    {
        OpenRequestWatcher watcher = new OpenRequestWatcher(root)
        {
            Watches = watches.Create,
            Clock = ReadClock,
            ProbeInterval = Timeout.InfiniteTimeSpan,
        };
        watcher.ShowRequested += () => FrontRaise.Bring(front);
        watcher.Start();
        return watcher;
    }

    private void ShowArrived(OpenRequestWatcher watcher, int count)
    {
        Assert.True(SpinWait.SpinUntil(() => !File.Exists(DesktopRequest.RequestPath(root)), Wait), $"the request file was not deleted within {Wait}");
        DesktopRequest.WriteShow(root);
        Arrived();
        WaitProcessed(watcher, count);
    }

    // 518 AC-2: each consumed show request reaches the window's thread and its raise; three in a row, the middle one
    // with the window minimized, give three Invokes and one Restore.
    [Fact]
    public void ShowRequests_GoThroughFrontRaise()
    {
        FakeFrontWindow front = new FakeFrontWindow();
        using OpenRequestWatcher watcher = StartFront(front);

        ShowArrived(watcher, 1);
        Assert.Equal(["Invoke", "Raise"], front.Calls);
        front.Minimize();
        PastQuietTime();
        ShowArrived(watcher, 2);
        PastQuietTime();
        ShowArrived(watcher, 3);

        Assert.Equal(["Invoke", "Raise", "Invoke", "Restore", "Raise", "Invoke", "Raise"], front.Calls);
        Assert.Equal(3, front.Calls.Count(c => c == "Invoke"));
        Assert.Single(front.Calls, "Restore");
    }

    // 518 AC-6: a window that throws on the first request still counts it, and the second request is handled.
    [Fact]
    public void ShowRequest_WindowThrows_NextStillHandled()
    {
        FakeFrontWindow front = new FakeFrontWindow { ThrowsFrom = "Invoke", ThrowCount = 1 };
        using OpenRequestWatcher watcher = StartFront(front);

        ShowArrived(watcher, 1);
        PastQuietTime();
        ShowArrived(watcher, 2);

        Assert.Equal(2, watcher.Processed);
        Assert.Equal(["Invoke", "Invoke", "Raise"], front.Calls);
    }

    // 973 AC-1: two show requests within one second bring the window forward once.
    [Fact]
    public void TwoShowsWithinASecond_BringForwardOnce()
    {
        FakeFrontWindow front = new FakeFrontWindow();
        using OpenRequestWatcher watcher = StartFront(front);

        ShowArrived(watcher, 1);
        SetClock(TimeSpan.FromSeconds(0.5));
        ShowArrived(watcher, 2);

        Assert.Single(front.Calls, "Invoke");
        Assert.Equal(2, watcher.Processed);
    }

    // 973 AC-2: a show request more than one second after the last one brings the window forward again.
    [Fact]
    public void ShowAfterMoreThanASecond_BringsForwardAgain()
    {
        FakeFrontWindow front = new FakeFrontWindow();
        using OpenRequestWatcher watcher = StartFront(front);

        ShowArrived(watcher, 1);
        SetClock(TimeSpan.FromSeconds(1.5));
        ShowArrived(watcher, 2);

        Assert.Equal(2, front.Calls.Count(c => c == "Invoke"));
        Assert.Equal(2, watcher.Processed);
    }

    // 973 AC-3: a dropped show is deleted and counted, and does not restart the quiet time: shows at 0 s, 0.6 s
    // (dropped) and 1.1 s bring the window forward at 0 s and at 1.1 s.
    [Fact]
    public void DroppedShow_DeletedCounted_DoesNotRestartQuietTime()
    {
        FakeFrontWindow front = new FakeFrontWindow();
        using OpenRequestWatcher watcher = StartFront(front);

        ShowArrived(watcher, 1);
        Assert.Single(front.Calls, "Invoke");
        SetClock(TimeSpan.FromSeconds(0.6));
        ShowArrived(watcher, 2);
        Assert.Single(front.Calls, "Invoke");
        SetClock(TimeSpan.FromSeconds(1.1));
        ShowArrived(watcher, 3);

        Assert.Equal(2, front.Calls.Count(c => c == "Invoke"));
        Assert.Equal(3, watcher.Processed);
        Assert.True(SpinWait.SpinUntil(() => !File.Exists(DesktopRequest.RequestPath(root)), Wait), $"the request file was not deleted within {Wait}");
    }

    // 973 AC-3: a dropped show raises no ShowRequested and no item.
    [Fact]
    public void DroppedShow_RaisesNoShowRequested()
    {
        using OpenRequestWatcher watcher = Start();

        DesktopRequest.WriteShow(root);
        Arrived();
        WaitProcessed(watcher, 1);
        Assert.True(SpinWait.SpinUntil(() => !File.Exists(DesktopRequest.RequestPath(root)), Wait), $"the request file was not deleted within {Wait}");
        DesktopRequest.WriteShow(root);
        Arrived();
        WaitProcessed(watcher, 2);

        Assert.Equal(1, Volatile.Read(ref shown));
        Assert.Empty(requested);
        Assert.True(SpinWait.SpinUntil(() => !File.Exists(DesktopRequest.RequestPath(root)), Wait), $"the request file was not deleted within {Wait}");
    }

    // 973 AC-4: a show exactly ShowQuietTime after the last handled show is handled.
    [Fact]
    public void ShowExactlyAtQuietTime_Handled()
    {
        FakeFrontWindow front = new FakeFrontWindow();
        using OpenRequestWatcher watcher = StartFront(front);

        ShowArrived(watcher, 1);
        SetClock(TimeSpan.FromSeconds(1));
        Assert.Equal(OpenRequestWatcher.ShowQuietTime, ReadClock());
        ShowArrived(watcher, 2);

        Assert.Equal(2, front.Calls.Count(c => c == "Invoke"));
    }

    // 973 AC-5: item requests right after a show are not throttled.
    [Fact]
    public void ItemsAfterShow_NotThrottled()
    {
        using OpenRequestWatcher watcher = Start();

        DesktopRequest.WriteShow(root);
        Arrived();
        WaitProcessed(watcher, 1);
        Assert.True(SpinWait.SpinUntil(() => !File.Exists(DesktopRequest.RequestPath(root)), Wait), $"the request file was not deleted within {Wait}");
        DesktopRequest.WriteItem(root, 7);
        Arrived();
        WaitProcessed(watcher, 2);
        Assert.True(SpinWait.SpinUntil(() => !File.Exists(DesktopRequest.RequestPath(root)), Wait), $"the request file was not deleted within {Wait}");
        DesktopRequest.WriteItem(root, 8);
        Arrived();
        WaitProcessed(watcher, 3);

        Assert.Equal(1, Volatile.Read(ref shown));
        Assert.Equal([7, 8], requested.ToArray());
    }

    // 973 AC-5: an item request does not start the quiet time; a show right after it is handled.
    [Fact]
    public void ShowAfterItem_Handled()
    {
        using OpenRequestWatcher watcher = Start();

        DesktopRequest.WriteItem(root, 3);
        Arrived();
        WaitProcessed(watcher, 1);
        Assert.True(SpinWait.SpinUntil(() => !File.Exists(DesktopRequest.RequestPath(root)), Wait), $"the request file was not deleted within {Wait}");
        DesktopRequest.WriteShow(root);
        Arrived();
        WaitProcessed(watcher, 2);

        Assert.Equal(1, Volatile.Read(ref shown));
        Assert.Equal([3], requested.ToArray());
    }

    // 978: the live probe's path, and its event as the OS reports the temp file moved into place.
    private string ProbePath => DesktopRequest.ProbePath(root);

    private void ProbeArrived() =>
        watches.Last.RaiseRenamed(DesktopRequest.ProbeFileName, DesktopRequest.ProbeFileName + ".raw.tmp");

    // 978 AC-1: a request written after the first scan but before the watch is live (its own event lost) is handled
    // once, by the scan the live probe's event starts.
    [Fact]
    public void GapRequest_HandledOnceWhenLive()
    {
        using OpenRequestWatcher watcher = Start();
        DesktopRequest.WriteItem(root, 7);
        Assert.Equal(0, watcher.Processed);

        ProbeArrived();
        WaitProcessed(watcher, 1);

        Assert.Equal([7], requested.ToArray());
        Assert.False(File.Exists(DesktopRequest.RequestPath(root)));
        Assert.False(File.Exists(ProbePath));
        ProbeArrived();
        Assert.Equal(1, watcher.Processed);
    }

    // 978 AC-4: Start leaves the probe in .desktop; only an event that names it marks the watch live.
    [Fact]
    public void Start_WritesProbe_OnlyItsEventMarksLive()
    {
        using OpenRequestWatcher watcher = Start();

        Assert.True(File.Exists(ProbePath));
        Assert.Empty(File.ReadAllBytes(ProbePath));
        Assert.False(watcher.Live);
        Assert.Equal(1, watcher.ProbesWritten);
        watches.Last.RaiseCreated("raw.tmp");
        watches.Last.RaiseChanged(DesktopRequest.LockFileName);
        Assert.False(watcher.Live);

        watches.Last.RaiseChanged(DesktopRequest.ProbeFileName);

        Assert.True(watcher.Live);
        Assert.False(File.Exists(ProbePath));
        watcher.ProbeTick();
        Assert.Equal(1, watcher.ProbesWritten);
        Assert.False(File.Exists(ProbePath));
    }

    // 978 AC-4: a Created event of the probe marks the watch live too, and a later one starts no further scan.
    [Fact]
    public void ProbeCreated_MarksLive_LaterProbeEventsScanNothing()
    {
        using OpenRequestWatcher watcher = Start();
        watches.Last.RaiseCreated(DesktopRequest.ProbeFileName);
        Assert.True(watcher.Live);

        DesktopRequest.WriteItem(root, 4);
        watches.Last.RaiseCreated(DesktopRequest.ProbeFileName);
        ProbeArrived();

        Assert.Equal(0, watcher.Processed);
        Assert.True(File.Exists(DesktopRequest.RequestPath(root)));
    }

    // 978 AC-5: with no probe event, each tick writes the probe again; the tick after write 15 scans once more.
    [Fact]
    public void NoProbeEvent_TickAfterLastTryScans()
    {
        using OpenRequestWatcher watcher = Start();
        DesktopRequest.WriteItem(root, 11);

        for (int i = 0; i < OpenRequestWatcher.ProbeTries - 1; i++)
        {
            watcher.ProbeTick();
        }

        Assert.Equal(OpenRequestWatcher.ProbeTries, watcher.ProbesWritten);
        Assert.Equal(0, watcher.Processed);
        Assert.True(File.Exists(ProbePath));

        watcher.ProbeTick();

        WaitProcessed(watcher, 1);
        Assert.Equal([11], requested.ToArray());
        Assert.False(File.Exists(ProbePath));
        Assert.False(watcher.Live);
        watcher.ProbeTick();
        Assert.Equal(OpenRequestWatcher.ProbeTries, watcher.ProbesWritten);
        Assert.False(File.Exists(ProbePath));
    }

    // 978 AC-6: when the live scan and the request's own event both see it, it is handled once, in either order.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ScanAndEventBothSeeRequest_HandledOnce(bool probeFirst)
    {
        using OpenRequestWatcher watcher = Start();

        DesktopRequest.WriteItem(root, 21);
        BothEvents(probeFirst);
        WaitProcessed(watcher, 1);

        Assert.Equal(1, watcher.Processed);
        Assert.Equal([21], requested.ToArray());
        Assert.False(File.Exists(DesktopRequest.RequestPath(root)));
    }

    // 978 AC-6: the same for a show request: one ShowRequested.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ScanAndEventBothSeeShow_ShownOnce(bool probeFirst)
    {
        using OpenRequestWatcher watcher = Start();

        DesktopRequest.WriteShow(root);
        BothEvents(probeFirst);
        WaitProcessed(watcher, 1);

        Assert.Equal(1, watcher.Processed);
        Assert.Equal(1, Volatile.Read(ref shown));
        Assert.Empty(requested);
    }

    private void BothEvents(bool probeFirst)
    {
        if (probeFirst)
        {
            ProbeArrived();
            Arrived();
        }
        else
        {
            Arrived();
            ProbeArrived();
        }
    }

    // 978 AC-7: Dispose stops the probe and deletes it; after it a probe event or a tick writes and handles nothing.
    [Fact]
    public void Dispose_StopsAndDeletesProbe()
    {
        OpenRequestWatcher watcher = Start();
        Assert.True(File.Exists(ProbePath));
        DesktopRequest.WriteItem(root, 5);

        watcher.Dispose();

        Assert.False(File.Exists(ProbePath));
        ProbeArrived();
        watcher.ProbeTick();
        Assert.Equal(0, watcher.Processed);
        Assert.Equal(1, watcher.ProbesWritten);
        Assert.False(watcher.Live);
        Assert.False(File.Exists(ProbePath));
        Assert.True(File.Exists(DesktopRequest.RequestPath(root)));
    }

    // 978 AC-8: a probe that can't be written (its name is a folder) is ignored: Start does not throw, and a request
    // event is still handled.
    [Fact]
    public void ProbeNotWritable_Ignored()
    {
        Directory.CreateDirectory(ProbePath);

        using OpenRequestWatcher watcher = Start();

        Assert.Equal(0, watcher.ProbesWritten);
        Assert.True(Directory.Exists(ProbePath));
        DesktopRequest.WriteItem(root, 6);
        Arrived();
        WaitProcessed(watcher, 1);
        Assert.Equal([6], requested.ToArray());
        watcher.ProbeTick();
        Assert.Equal(0, watcher.ProbesWritten);
    }

    // 978 AC-10: a watch whose Start throws is disposed and not kept; the next Start makes a new one.
    [Fact]
    public void WatchStartThrows_DisposedNotKept()
    {
        watches.ThrowOnStart = new IOException("no watch");
        using OpenRequestWatcher watcher = Start();

        FakeFolderWatch failed = Assert.Single(watches.Made);
        Assert.True(failed.Disposed);
        Assert.False(File.Exists(ProbePath));

        watches.ThrowOnStart = null;
        watcher.Start();

        Assert.Equal(2, watches.Made.Length);
        Assert.True(watches.Last.Started);
        Assert.False(watches.Last.Disposed);
        Assert.True(File.Exists(ProbePath));
    }

    // 978: the probe's timer runs every 2 s in the app.
    [Fact]
    public void ProbeInterval_DefaultsToTwoSeconds()
    {
        Assert.Equal(TimeSpan.FromSeconds(2), new OpenRequestWatcher(root).ProbeInterval);
        Assert.Equal(15, OpenRequestWatcher.ProbeTries);
    }

    // 973 AC-7: the watcher's clock names no Stopwatch (the launcher rule's System.Diagnostics guard covers the rest).
    [Fact]
    public void Source_UsesNoStopwatch()
    {
        string source = File.ReadAllText(Path.Combine(RepoFiles.Root(), "src", "Context.Desktop", "OpenRequestWatcher.cs"));

        Assert.DoesNotContain("Stopwatch", source, StringComparison.Ordinal);
        Assert.DoesNotContain("System.Diagnostics", source, StringComparison.Ordinal);
    }
}
