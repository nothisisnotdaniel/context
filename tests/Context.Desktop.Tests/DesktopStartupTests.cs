using System.Globalization;

namespace Context.Tests;

// 315 AC-1 to AC-6: the desktop's start takes the running lock first, so a second copy never touches the crash session.
public sealed class DesktopStartupTests : IDisposable
{
    private static readonly DateTime FixedUtc = new(2026, 11, 20, 9, 30, 0, DateTimeKind.Utc);
    private static readonly DateTime PreviousStart = new(2026, 11, 19, 8, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime SessionWritten = new(2026, 11, 19, 8, 0, 5, DateTimeKind.Utc);

    private readonly string root;

    // 518: the pids the foreground hook was called with, in order.
    private readonly List<int> allowed = [];

    public DesktopStartupTests()
    {
        root = Path.Combine(Path.GetTempPath(), "context-startup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
    }

    private string Logs => Path.Combine(root, CrashLog.FolderName);

    private string SessionPath => Path.Combine(Logs, CrashLog.SessionFileName);

    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private void Allow(int processId) => allowed.Add(processId);

    private CrashLog CreateLog() => new CrashLog(root, () => FixedUtc, "1.2.3-test", "TestOS 1.0 Arm64", "/home/someone");

    private static string Stamp(DateTime time) => time.ToString("O", CultureInfo.InvariantCulture);

    // The session of a copy that is still running (or was killed): `running <previous start>`, with a fixed write time.
    private void WriteRunningSession()
    {
        Directory.CreateDirectory(Logs);
        File.WriteAllText(SessionPath, "running " + Stamp(PreviousStart));
        File.SetLastWriteTimeUtc(SessionPath, SessionWritten);
    }

    private string[] CrashLogs() =>
        Directory.GetFiles(Logs).Select(p => Path.GetFileName(p)!)
            .Where(n => n.StartsWith("crash-", StringComparison.Ordinal)).ToArray();

    private FileStream HoldLock()
    {
        Directory.CreateDirectory(DesktopRequest.Folder(root));
        return PrivateFile.OpenLock(DesktopRequest.LockPath(root));
    }

    // AC-1: a second copy (lock held) gets no hint, writes no crash log and leaves the session byte for byte.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LockHeld_NoHint_NoLog_SessionUnchanged(bool isWindows)
    {
        WriteRunningSession();
        byte[] before = File.ReadAllBytes(SessionPath);
        using FileStream held = HoldLock();

        DesktopStart start = DesktopStartup.Begin(root, CreateLog(), isWindows, Allow);

        Assert.Null(start.Lock);
        Assert.Null(start.Hint);
        Assert.Empty(CrashLogs());
        Assert.Equal(before, File.ReadAllBytes(SessionPath));
        Assert.Equal(SessionWritten, File.GetLastWriteTimeUtc(SessionPath));
    }

    // AC-2: a non-handover second copy that ends with End() still leaves the session alone.
    [Fact]
    public void LockHeld_EndAfterwards_SessionUnchanged()
    {
        WriteRunningSession();
        byte[] before = File.ReadAllBytes(SessionPath);
        using FileStream held = HoldLock();
        CrashLog crashLog = CreateLog();

        DesktopStart start = DesktopStartup.Begin(root, crashLog, isWindows: false, Allow);
        crashLog.End();

        Assert.False(start.HandOver);
        Assert.Empty(CrashLogs());
        Assert.Equal(before, File.ReadAllBytes(SessionPath));
        Assert.Equal(SessionWritten, File.GetLastWriteTimeUtc(SessionPath));
    }

    // AC-3: the first copy (lock free) still finds an unclean exit and starts a new session.
    [Fact]
    public void LockFree_RunningSession_UncleanExitHint_NewSession()
    {
        WriteRunningSession();

        DesktopStart start = DesktopStartup.Begin(root, CreateLog(), isWindows: false, Allow);
        using FileStream? taken = start.Lock;

        Assert.NotNull(taken);
        Assert.NotNull(start.Hint);
        Assert.Single(CrashLogs());
        Assert.Contains("Source: unclean-exit", File.ReadAllText(start.Hint.LogPath), StringComparison.Ordinal);
        string session = File.ReadAllText(SessionPath);
        Assert.StartsWith("running ", session, StringComparison.Ordinal);
        DateTime started = DateTime.Parse(
            session["running ".Length..], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
        Assert.True(started >= FixedUtc, session);
    }

    // AC-4: the returned lock is the running lock: held while open, free once disposed.
    [Fact]
    public void LockFree_LockHeldUntilDisposed()
    {
        DesktopStart start = DesktopStartup.Begin(root, CreateLog(), isWindows: true, Allow);

        Assert.NotNull(start.Lock);
        Assert.False(DesktopRequest.IsLockFree(root));
        start.Lock.Dispose();
        Assert.True(DesktopRequest.IsLockFree(root));
    }

    // AC-5: with the lock held, Windows writes exactly `show\n` and hands over; elsewhere nothing is written.
    [Fact]
    public void LockHeld_Windows_WritesShowAndHandsOver()
    {
        using FileStream held = HoldLock();

        DesktopStart start = DesktopStartup.Begin(root, CreateLog(), isWindows: true, Allow);

        Assert.True(start.HandOver);
        Assert.Equal("show\n"u8.ToArray(), File.ReadAllBytes(DesktopRequest.RequestPath(root)));
    }

    [Fact]
    public void LockHeld_NotWindows_NoRequestNoHandOver()
    {
        using FileStream held = HoldLock();

        DesktopStart start = DesktopStartup.Begin(root, CreateLog(), isWindows: false, Allow);

        Assert.False(start.HandOver);
        Assert.False(File.Exists(DesktopRequest.RequestPath(root)));
    }

    // AC-6: the first copy never writes a request and never hands over.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LockFree_NoRequestNoHandOver(bool isWindows)
    {
        DesktopStart start = DesktopStartup.Begin(root, CreateLog(), isWindows, Allow);
        using FileStream? taken = start.Lock;

        Assert.False(start.HandOver);
        Assert.False(File.Exists(DesktopRequest.RequestPath(root)));
    }

    // Scope: when the lock can't be made (a file where the folder should be), Begin still runs the crash check.
    [Fact]
    public void LockCantBeMade_BeginStillCalled()
    {
        File.WriteAllText(Path.Combine(root, DesktopRequest.FolderName), "not a folder");
        WriteRunningSession();

        DesktopStart start = DesktopStartup.Begin(root, CreateLog(), isWindows: true, Allow);

        Assert.Null(start.Lock);
        Assert.False(start.HandOver);
        Assert.NotNull(start.Hint);
        Assert.NotEqual("running " + Stamp(PreviousStart), File.ReadAllText(SessionPath));
    }

    // 518 AC-7: with the lock held on Windows the hook gets the pid in primary.pid once, before show\n is written.
    [Fact]
    public void LockHeld_Windows_AllowsPrimaryBeforeShow()
    {
        using FileStream held = HoldLock();
        DesktopRequest.WritePrimary(root, 4242);
        List<bool> showWritten = [];

        DesktopStart start = DesktopStartup.Begin(root, CreateLog(), isWindows: true, pid =>
        {
            showWritten.Add(File.Exists(DesktopRequest.RequestPath(root)));
            allowed.Add(pid);
        });

        Assert.Equal([4242], allowed);
        Assert.Equal([false], showWritten);
        Assert.True(start.HandOver);
        Assert.Equal("show\n"u8.ToArray(), File.ReadAllBytes(DesktopRequest.RequestPath(root)));
    }

    // 518 AC-7: no, empty, oversized or non-numeric primary.pid calls no hook; the copy still hands over.
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("abc\n")]
    [InlineData("-5\n")]
    [InlineData("12 34\n")]
    [InlineData("1234                                                                 \n")]
    public void LockHeld_Windows_BadPrimary_NoHook(string? content)
    {
        using FileStream held = HoldLock();
        if (content is not null)
        {
            File.WriteAllText(DesktopRequest.PrimaryPath(root), content);
        }

        DesktopStart start = DesktopStartup.Begin(root, CreateLog(), isWindows: true, Allow);

        Assert.Empty(allowed);
        Assert.True(start.HandOver);
        Assert.Equal("show\n"u8.ToArray(), File.ReadAllBytes(DesktopRequest.RequestPath(root)));
    }

    // 518 AC-7: a throwing hook still gives the hand-over and the show request, no hint, no log, the session untouched.
    [Fact]
    public void LockHeld_Windows_ThrowingHook_StillHandsOver()
    {
        WriteRunningSession();
        byte[] before = File.ReadAllBytes(SessionPath);
        using FileStream held = HoldLock();
        DesktopRequest.WritePrimary(root, 4242);

        DesktopStart start = DesktopStartup.Begin(
            root, CreateLog(), isWindows: true, _ => throw new InvalidOperationException("refused"));

        Assert.True(start.HandOver);
        Assert.Null(start.Lock);
        Assert.Null(start.Hint);
        Assert.Equal("show\n"u8.ToArray(), File.ReadAllBytes(DesktopRequest.RequestPath(root)));
        Assert.Empty(CrashLogs());
        Assert.Equal(before, File.ReadAllBytes(SessionPath));
        Assert.Equal(SessionWritten, File.GetLastWriteTimeUtc(SessionPath));
    }

    // 518 AC-8: on Windows the copy that takes the lock writes its own pid and \n to primary.pid (0600 where modes apply).
    [Fact]
    public void LockFree_Windows_WritesOwnPid()
    {
        DesktopStart start = DesktopStartup.Begin(root, CreateLog(), isWindows: true, Allow);
        using FileStream? taken = start.Lock;

        Assert.NotNull(taken);
        Assert.Equal(
            System.Text.Encoding.ASCII.GetBytes(Environment.ProcessId.ToString(CultureInfo.InvariantCulture) + "\n"),
            File.ReadAllBytes(DesktopRequest.PrimaryPath(root)));
        Assert.Empty(allowed);
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(DesktopRequest.PrimaryPath(root)));
        }
    }

    // 518 AC-8: off Windows Begin never writes primary.pid and never calls the hook, lock free or held.
    [Fact]
    public void NotWindows_NoPrimaryNoHook()
    {
        DesktopStart first = DesktopStartup.Begin(root, CreateLog(), isWindows: false, Allow);
        using FileStream? taken = first.Lock;
        Assert.NotNull(taken);
        Assert.False(File.Exists(DesktopRequest.PrimaryPath(root)));
        taken.Dispose();

        using FileStream held = HoldLock();
        DesktopRequest.WritePrimary(root, 4242);
        DesktopStart second = DesktopStartup.Begin(root, CreateLog(), isWindows: false, Allow);

        Assert.False(second.HandOver);
        Assert.Empty(allowed);
    }

    // Job 920 AC-1, AC-9: a FIFO or a symlink (to a regular file) as running.lock is refused at once: no held lock, the
    // crash session is still begun (the unclean exit is found and a new session written), no hand-over, no show request.
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task LockNotARegularFile_RunsWithoutLock_BeginsTheSession(bool isWindows, bool fifo)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        WriteRunningSession();
        Directory.CreateDirectory(DesktopRequest.Folder(root));
        string lockPath = DesktopRequest.LockPath(root);
        string target = Path.Combine(root, "elsewhere.txt");
        if (fifo)
        {
            SpecialFiles.MakeFifo(lockPath);
        }
        else
        {
            File.WriteAllText(target, "kept");
            File.CreateSymbolicLink(lockPath, target);
        }

        DesktopStart start = await Task.Run(() => DesktopStartup.Begin(root, CreateLog(), isWindows, Allow))
            .WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Null(start.Lock);
        Assert.False(start.HandOver);
        Assert.NotNull(start.Hint);
        Assert.Contains("Source: unclean-exit", File.ReadAllText(start.Hint.LogPath), StringComparison.Ordinal);
        Assert.StartsWith("running ", File.ReadAllText(SessionPath), StringComparison.Ordinal);
        Assert.NotEqual(SessionWritten, File.GetLastWriteTimeUtc(SessionPath));
        Assert.False(File.Exists(DesktopRequest.RequestPath(root)));
        Assert.Empty(allowed);
        if (fifo)
        {
            Assert.True(SpecialFiles.IsFifo(lockPath));
        }
        else
        {
            Assert.Equal(target, new FileInfo(lockPath).LinkTarget);
            Assert.Equal("kept", File.ReadAllText(target));
        }
    }
}
