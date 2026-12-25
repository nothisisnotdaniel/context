using System.Text;

namespace Context.Tests;

// 280: the open request between `context item <n> --open` and the desktop app.
public sealed class DesktopRequestTests : IDisposable
{
    private readonly string parent;
    private readonly string root;

    public DesktopRequestTests()
    {
        parent = Path.Combine(Path.GetTempPath(), "context-request-" + Guid.NewGuid().ToString("N"));
        root = Path.Combine(parent, "Context");
        Directory.CreateDirectory(root);
    }

    public void Dispose()
    {
        if (Directory.Exists(parent))
        {
            Directory.Delete(parent, recursive: true);
        }
    }

    [Theory]
    [InlineData("item 1234\n", 1234)]
    [InlineData("item 1234", 1234)]
    [InlineData("item 1234\r\n", 1234)]
    [InlineData("item 7\n", 7)]
    [InlineData("item #1234\n", null)]
    [InlineData("item 0\n", null)]
    [InlineData("item 0123\n", null)]
    [InlineData("item 1234567890\n", null)]
    [InlineData("item  1234\n", null)]
    [InlineData("Item 1234\n", null)]
    [InlineData("item 1234\n\n", null)]
    [InlineData("item 12 34\n", null)]
    [InlineData("item ../../etc/passwd\n", null)]
    [InlineData("/etc/passwd\n", null)]
    [InlineData("item \n", null)]
    [InlineData("", null)]
    public void ParseItem_OnlyExactlyItemN(string text, int? expected)
    {
        Assert.Equal(expected, DesktopRequest.ParseItem(Encoding.UTF8.GetBytes(text)));
    }

    [Fact]
    public void ParseItem_NonAsciiOrTooLong_IsNull()
    {
        Assert.Null(DesktopRequest.ParseItem(Encoding.UTF8.GetBytes("item ١٢\n")));
        Assert.Null(DesktopRequest.ParseItem(Encoding.ASCII.GetBytes("item 1" + new string(' ', 70))));
    }

    [Fact]
    public void WriteItem_ThenTryTake_DeletesAndParses()
    {
        DesktopRequest.WriteItem(root, 1234);
        Assert.Equal(DesktopRequest.ItemRequest(1234), File.ReadAllBytes(DesktopRequest.RequestPath(root)));
        Assert.Equal([DesktopRequest.RequestFileName], Directory.GetFiles(DesktopRequest.Folder(root)).Select(Path.GetFileName));

        Assert.True(DesktopRequest.TryTake(root, out int? item));

        Assert.Equal(1234, item);
        Assert.False(File.Exists(DesktopRequest.RequestPath(root)));
        Assert.False(DesktopRequest.TryTake(root, out int? none));
        Assert.Null(none);
    }

    // An oversize request is deleted and gives no item.
    [Fact]
    public void TryTake_Oversize_DeletedNoItem()
    {
        Directory.CreateDirectory(DesktopRequest.Folder(root));
        File.WriteAllText(DesktopRequest.RequestPath(root), "item 1234\n" + new string('x', 200));

        Assert.True(DesktopRequest.TryTake(root, out int? item));

        Assert.Null(item);
        Assert.False(File.Exists(DesktopRequest.RequestPath(root)));
    }

    // The lock: free until someone holds it.
    [Fact]
    public void IsLockFree_FalseWhileHeld()
    {
        Assert.True(DesktopRequest.IsLockFree(root));
        using (FileStream held = PrivateFile.OpenLock(DesktopRequest.LockPath(root)))
        {
            Assert.False(DesktopRequest.IsLockFree(root));
        }

        Assert.True(DesktopRequest.IsLockFree(root));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(DesktopRequest.LockPath(root)));
        }
    }

    // 315 AC-8: show is no item, and only exactly show (optional final \n or \r\n) is a show request.
    [Theory]
    [InlineData("show", true)]
    [InlineData("show\n", true)]
    [InlineData("show\r\n", true)]
    [InlineData("show\n\n", false)]
    [InlineData("SHOW\n", false)]
    [InlineData("show me\n", false)]
    [InlineData(" show\n", false)]
    [InlineData("item 3\n", false)]
    [InlineData("item 3", false)]
    [InlineData("", false)]
    public void IsShow_OnlyExactlyShow(string text, bool expected)
    {
        Assert.Equal(expected, DesktopRequest.IsShow(Encoding.ASCII.GetBytes(text)));
    }

    [Fact]
    public void ShowRequest_IsNoItem_AndItemIsNoShow()
    {
        Assert.Equal("show\n"u8.ToArray(), DesktopRequest.ShowRequest());
        Assert.Null(DesktopRequest.ParseItem(DesktopRequest.ShowRequest()));
        Assert.False(DesktopRequest.IsShow(DesktopRequest.ItemRequest(3)));
        Assert.False(DesktopRequest.IsShow(Encoding.ASCII.GetBytes("show" + new string(' ', DesktopRequest.MaxBytes))));
    }

    // 315: WriteShow uses the same temp + move as WriteItem, and TryTake tells it apart.
    [Fact]
    public void WriteShow_ThenTryTake_IsShow()
    {
        DesktopRequest.WriteShow(root);
        Assert.Equal(DesktopRequest.ShowRequest(), File.ReadAllBytes(DesktopRequest.RequestPath(root)));
        Assert.Equal([DesktopRequest.RequestFileName], Directory.GetFiles(DesktopRequest.Folder(root)).Select(Path.GetFileName));

        Assert.True(DesktopRequest.TryTake(root, out int? item, out bool show));

        Assert.Null(item);
        Assert.True(show);
        Assert.False(File.Exists(DesktopRequest.RequestPath(root)));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
                File.GetUnixFileMode(DesktopRequest.Folder(root)));
        }
    }

    [Fact]
    public void TryTake_Item_IsNoShow()
    {
        DesktopRequest.WriteItem(root, 3);

        Assert.True(DesktopRequest.TryTake(root, out int? item, out bool show));

        Assert.Equal(3, item);
        Assert.False(show);
    }

    // 978: the live probe is an empty live-probe in .desktop, written through the same temp + move, owner-only off
    // Windows (folder 0700); TryTake never reads it, and DeleteProbe removes it.
    [Fact]
    public void WriteProbe_EmptyOwnerOnly_NoRequest()
    {
        DesktopRequest.WriteProbe(root);
        DesktopRequest.WriteProbe(root);

        Assert.Equal("live-probe", DesktopRequest.ProbeFileName);
        Assert.Equal(Path.Combine(root, ".desktop", "live-probe"), DesktopRequest.ProbePath(root));
        Assert.Empty(File.ReadAllBytes(DesktopRequest.ProbePath(root)));
        Assert.Equal([DesktopRequest.ProbeFileName], Directory.GetFiles(DesktopRequest.Folder(root)).Select(Path.GetFileName));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(DesktopRequest.ProbePath(root)));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
                File.GetUnixFileMode(DesktopRequest.Folder(root)));
        }

        Assert.False(DesktopRequest.TryTake(root, out int? item, out bool show));
        Assert.Null(item);
        Assert.False(show);
        Assert.True(File.Exists(DesktopRequest.ProbePath(root)));

        DesktopRequest.DeleteProbe(root);
        Assert.False(File.Exists(DesktopRequest.ProbePath(root)));
        DesktopRequest.DeleteProbe(root);
    }

    // 978: a probe that can't be written (its name is a folder) throws IOException or UnauthorizedAccessException and
    // leaves no temp file; DeleteProbe on it does not throw.
    [Fact]
    public void WriteProbe_NameIsAFolder_ThrowsLeavesNoTemp()
    {
        Directory.CreateDirectory(DesktopRequest.ProbePath(root));

        Exception thrown = Assert.ThrowsAny<Exception>(() => DesktopRequest.WriteProbe(root));

        Assert.True(thrown is IOException or UnauthorizedAccessException, thrown.GetType().Name);
        Assert.Empty(Directory.GetFiles(DesktopRequest.Folder(root)));
        DesktopRequest.DeleteProbe(root);
        Assert.True(Directory.Exists(DesktopRequest.ProbePath(root)));
    }

    // 518 AC-8: the running copy's pid is written as <pid>\n (ASCII) into .desktop/primary.pid, owner-only off Windows,
    // through a temp file that is moved into place, and read back.
    [Fact]
    public void WritePrimary_ThenReadPrimary()
    {
        DesktopRequest.WritePrimary(root, 4242);
        DesktopRequest.WritePrimary(root, 17);

        Assert.Equal(Path.Combine(root, ".desktop", "primary.pid"), DesktopRequest.PrimaryPath(root));
        Assert.Equal("17\n"u8.ToArray(), File.ReadAllBytes(DesktopRequest.PrimaryPath(root)));
        Assert.Equal([DesktopRequest.PrimaryFileName], Directory.GetFiles(DesktopRequest.Folder(root)).Select(Path.GetFileName));
        Assert.Equal(17, DesktopRequest.ReadPrimary(root));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(DesktopRequest.PrimaryPath(root)));
        }
    }

    // 518 AC-7: only a plain positive decimal int with an optional final \n or \r\n gives a pid.
    [Theory]
    [InlineData("4242\n", 4242)]
    [InlineData("4242", 4242)]
    [InlineData("4242\r\n", 4242)]
    [InlineData("2147483647\n", 2147483647)]
    [InlineData("2147483648\n", null)]
    [InlineData("99999999999\n", null)]
    [InlineData("0\n", null)]
    [InlineData("0042\n", null)]
    [InlineData("-5\n", null)]
    [InlineData("+5\n", null)]
    [InlineData(" 5\n", null)]
    [InlineData("5 \n", null)]
    [InlineData("5\n\n", null)]
    [InlineData("12 34\n", null)]
    [InlineData("0x10\n", null)]
    [InlineData("abc\n", null)]
    [InlineData("\n", null)]
    [InlineData("", null)]
    public void ReadPrimary_OnlyPlainPositiveInt(string text, int? expected)
    {
        Directory.CreateDirectory(DesktopRequest.Folder(root));
        File.WriteAllText(DesktopRequest.PrimaryPath(root), text);

        Assert.Equal(expected, DesktopRequest.ReadPrimary(root));
    }

    // 518 AC-7: a missing, oversized, non-ASCII or unreadable (a folder) primary.pid gives null and never throws.
    [Fact]
    public void ReadPrimary_MissingOversizedOrUnreadable_IsNull()
    {
        Assert.Null(DesktopRequest.ReadPrimary(root));
        Directory.CreateDirectory(DesktopRequest.Folder(root));
        Assert.Null(DesktopRequest.ReadPrimary(root));

        File.WriteAllText(DesktopRequest.PrimaryPath(root), "42" + new string(' ', DesktopRequest.MaxBytes) + "\n");
        Assert.Null(DesktopRequest.ReadPrimary(root));

        File.WriteAllBytes(DesktopRequest.PrimaryPath(root), Encoding.UTF8.GetBytes("\u0664\u0662\n"));
        Assert.Null(DesktopRequest.ReadPrimary(root));

        File.Delete(DesktopRequest.PrimaryPath(root));
        Directory.CreateDirectory(DesktopRequest.PrimaryPath(root));
        Assert.Null(DesktopRequest.ReadPrimary(root));
    }

    // Job 920 AC-1: a FIFO or a symlink as running.lock can't be held by any desktop app: the lock counts as free, at
    // once, and the path is left as it was.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task IsLockFree_LockNotARegularFile_True(bool fifo)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        Directory.CreateDirectory(DesktopRequest.Folder(root));
        string lockPath = DesktopRequest.LockPath(root);
        string target = Path.Combine(parent, "elsewhere.txt");
        if (fifo)
        {
            SpecialFiles.MakeFifo(lockPath);
        }
        else
        {
            File.WriteAllText(target, "kept");
            File.CreateSymbolicLink(lockPath, target);
        }

        Assert.True(await Task.Run(() => DesktopRequest.IsLockFree(root)).WaitAsync(TimeSpan.FromSeconds(10)));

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
