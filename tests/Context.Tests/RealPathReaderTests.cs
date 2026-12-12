namespace Context.Tests;

// Job 602, PR #33 nit: Core's managed real-path reader exists on Linux only and reads paths from handles there.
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

    [Fact]
    public void Managed_OnlyOnLinux()
    {
        Assert.Equal(OperatingSystem.IsLinux(), RealPathReader.Managed is not null);
    }

    [Fact]
    public void Managed_FileThroughLinkedFolder_IsTheLinksTarget()
    {
        if (RealPathReader.Managed is not { } reader)
        {
            return;
        }

        File.WriteAllText(Path.Combine(root, "real", "a.md"), "a");
        string link = Path.Combine(root, "link");
        Directory.CreateSymbolicLink(link, Path.Combine(root, "real"));
        using Microsoft.Win32.SafeHandles.SafeFileHandle handle = File.OpenHandle(Path.Combine(link, "a.md"));

        string real = reader.File(handle);

        Assert.Equal(Path.Combine(reader.Folder(root), "real", "a.md"), real);
        Assert.Equal(reader.Folder(Path.Combine(root, "real")), reader.Folder(link));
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

    [Fact]
    public void RemoveCreated_WithoutRemover_Throws()
    {
        RealPathReader reader = new RealPathReader(folder => folder, _ => "x");
        File.WriteAllText(Path.Combine(root, "real", "a.md"), "");
        using Microsoft.Win32.SafeHandles.SafeFileHandle handle = File.OpenHandle(Path.Combine(root, "real", "a.md"));

        Assert.False(reader.CanRemoveCreated);
        Assert.Throws<IOException>(() => reader.RemoveCreated(handle, "x"));
    }
}
