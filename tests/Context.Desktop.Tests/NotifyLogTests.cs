namespace Context.Tests;

// 945 AC-9: the notify log, each test in its own temp root with a fixed fake clock.
public sealed class NotifyLogTests : IDisposable
{
    private const string Stamp = "2026-11-23T08:15:30Z";

    private static readonly DateTime Now = new(2026, 11, 23, 8, 15, 30, DateTimeKind.Utc);

    private readonly string root;

    public NotifyLogTests()
    {
        root = Path.Combine(Path.GetTempPath(), "context-notifylog-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
    }

    private string Logs => Path.Combine(root, CrashLog.FolderName);

    private string LogPath => Path.Combine(Logs, NotifyLog.FileName);

    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private NotifyLog Create() => new NotifyLog(root, () => Now);

    private string[] Lines() => File.ReadAllText(LogPath).Split('\n', StringSplitOptions.RemoveEmptyEntries);

    // One dated line per write, appended, in a .logs folder created when missing; owner-only off Windows.
    [Fact]
    public void Write_AppendsOneDatedLine_FolderCreated_OwnerOnly()
    {
        NotifyLog log = Create();

        log.Write("first");
        Assert.Equal([Stamp + " first"], Lines());
        log.Write("second");

        Assert.Equal([Stamp + " first", Stamp + " second"], Lines());
        Assert.EndsWith("\n", File.ReadAllText(LogPath), StringComparison.Ordinal);
        Assert.Equal(Path.Combine(Logs, "notify.log"), log.LogPath);
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(LogPath));
            Assert.Equal(
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
                File.GetUnixFileMode(Logs));
        }
    }

    // A line with breaks or longer than the update log's limit is written as one cut line.
    [Fact]
    public void Write_LongLineWithBreaks_OneCutLine()
    {
        new NotifyLog(root, () => Now).Write("a\nb\r\n" + new string('x', 2000));

        string line = Assert.Single(Lines());
        Assert.Equal(UpdateLog.MaxLineLength, line.Length);
        Assert.StartsWith(Stamp + " a b  x", line, StringComparison.Ordinal);
    }

    // A linked .logs folder is never written through.
    [Fact]
    public void Write_FolderIsASymlink_WritesNothingThere()
    {
        string target = Path.Combine(root, "elsewhere");
        Directory.CreateDirectory(target);
        try
        {
            Directory.CreateSymbolicLink(Logs, target);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            // This OS refuses symlinks here; there is nothing to check.
            return;
        }

        Create().Write("line");

        Assert.Empty(Directory.GetFileSystemEntries(target));
    }

    // A linked notify.log is never written through.
    [Fact]
    public void Write_LogIsASymlink_WritesNothingThere()
    {
        Directory.CreateDirectory(Logs);
        string target = Path.Combine(root, "target.txt");
        File.WriteAllText(target, "target");
        try
        {
            File.CreateSymbolicLink(LogPath, target);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return;
        }

        Create().Write("line");

        Assert.Equal("target", File.ReadAllText(target));
        Assert.NotNull(new FileInfo(LogPath).LinkTarget);
    }

    // .logs as a file or notify.log as a folder: nothing is written and nothing throws.
    [Fact]
    public void Write_FolderIsAFile_OrLogIsAFolder_WritesNothing()
    {
        File.WriteAllText(Logs, "not a folder");
        Create().Write("line");
        Assert.Equal("not a folder", File.ReadAllText(Logs));

        File.Delete(Logs);
        Directory.CreateDirectory(LogPath);
        Create().Write("line");
        Assert.True(Directory.Exists(LogPath));
        Assert.Empty(Directory.GetFileSystemEntries(LogPath));
    }

    // A root that can't hold a folder never makes Write throw.
    [Fact]
    public void Write_RootIsAFile_DoesNotThrow()
    {
        string file = Path.Combine(root, "plain");
        File.WriteAllText(file, "x");

        new NotifyLog(file, () => Now).Write("line");

        Assert.Equal("x", File.ReadAllText(file));
    }
}
