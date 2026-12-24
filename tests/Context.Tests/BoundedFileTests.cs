namespace Context.Tests;

// Job 895: BoundedFile.Read refuses a device path or name before it touches the file.
public sealed class BoundedFileTests : IDisposable
{
    private readonly string folder;

    public BoundedFileTests()
    {
        folder = Path.Combine(Path.GetTempPath(), "context-bounded-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
    }

    public void Dispose()
    {
        DeviceFile.Delete(Path.Combine(folder, "con.md"));
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // AC-1, AC-5: a missing device path or name is refused as not regular, not as missing: the check runs first.
    [Theory]
    [InlineData("con.md")]
    [InlineData("\\\\.\\COM1")]
    [InlineData("\\\\?\\C:\\x.md")]
    public void Read_MissingDevicePath_NotARegularFile(string name)
    {
        string path = name.StartsWith('\\') ? name : Path.Combine(folder, name);

        IOException e = Assert.ThrowsAny<IOException>(() => BoundedFile.Read(path, 1024));

        Assert.IsNotType<FileNotFoundException>(e);
        Assert.Equal("Not a regular file.", e.Message);
    }

    // AC-1, AC-5: an existing con.md with text is refused the same way; a.md next to it still reads.
    [Fact]
    public void Read_ExistingDeviceName_RefusedAndNeighbourReads()
    {
        string device = Path.Combine(folder, "con.md");
        DeviceFile.Write(device, "secret");
        File.WriteAllText(Path.Combine(folder, "a.md"), "plain");

        IOException e = Assert.ThrowsAny<IOException>(() => BoundedFile.Read(device, 1024));

        Assert.Equal("Not a regular file.", e.Message);
        Assert.Equal("plain"u8.ToArray(), BoundedFile.Read(Path.Combine(folder, "a.md"), 1024));
    }
}
