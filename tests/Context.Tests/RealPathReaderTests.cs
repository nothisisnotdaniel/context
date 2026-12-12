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

    [Theory]
    [InlineData("/a/b", "/a/b", true)]
    [InlineData("/a/b", "/a/c", false)]
    public void Same_ComparesPaths(string actual, string expected, bool same)
    {
        Assert.Equal(same, RealPathReader.Same(actual, expected));
    }
}
