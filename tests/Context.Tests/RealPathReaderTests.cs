namespace Context.Tests;

// Job 602, PR #33 nit: how the real path a reader returns is compared with the expected one.
public sealed class RealPathReaderTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "context-realpath-" + Guid.NewGuid().ToString("N"));

    public RealPathReaderTests()
    {
        Directory.CreateDirectory(Path.Combine(root, "real"));
    }

    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    // PR #33 nit (pr-nits review-security 2): the folder part, read from handles, is compared ordinally; only the
    // tail made from names ignores case, and only on Windows and macOS.
    [Fact]
    public void Same_FolderOrdinal_TailByOs()
    {
        string folder = Path.Combine(root, "data");
        string tail = Path.Combine(".migrations", "x.md");

        Assert.True(RealPathReader.Same(Path.Combine(folder, tail), folder, tail));
        Assert.True(RealPathReader.Same(
            Path.Combine(folder, tail), folder + Path.DirectorySeparatorChar, tail));
        Assert.False(RealPathReader.Same(Path.Combine(root, "Data", tail), folder, tail));
        Assert.False(RealPathReader.Same(Path.Combine(root, "data2", tail), folder, tail));
        Assert.False(RealPathReader.Same(Path.Combine(folder, ".migrations", "y.md"), folder, tail));
        Assert.Equal(!OperatingSystem.IsLinux(),
            RealPathReader.Same(Path.Combine(folder, ".Migrations", "x.md"), folder, tail));
    }
}
