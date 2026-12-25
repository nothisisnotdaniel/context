namespace Context.Tests;

// Job 920: RegularFile.Open opens only a regular file, never through a link and never blocking on a FIFO or device.
public sealed class RegularFileTests : IDisposable
{
    // The bound of every call that could block; the test waits for the call's own completion.
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    private readonly string folder;

    public RegularFileTests()
    {
        folder = Path.Combine(Path.GetTempPath(), "context-regular-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
    }

    public void Dispose()
    {
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static async Task<Exception?> Opening(string path, FileMode mode, FileAccess access, FileShare share)
    {
        Task<Exception?> open = Task.Run<Exception?>(() => Record.Exception(() =>
        {
            using FileStream stream = RegularFile.Open(path, mode, access, share, PrivateFile.FileBits);
        }));
        return await open.WaitAsync(Wait);
    }

    private static void AssertRefused(Exception? ex, string path)
    {
        NotRegularFileException refused = Assert.IsType<NotRegularFileException>(ex);
        Assert.IsAssignableFrom<IOException>(refused);
        Assert.Equal($"Can't use {path}: it is not a regular file.", refused.Message);
    }

    // AC-6
    [Theory]
    [InlineData(FileMode.Open, FileAccess.Read, FileShare.Read)]
    [InlineData(FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None)]
    [InlineData(FileMode.OpenOrCreate, FileAccess.Write, FileShare.None)]
    public async Task Open_Fifo_IsRefusedWithoutBlocking(FileMode mode, FileAccess access, FileShare share)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string fifo = Path.Combine(folder, "pipe");
        SpecialFiles.MakeFifo(fifo);

        AssertRefused(await Opening(fifo, mode, access, share), fifo);

        Assert.True(SpecialFiles.IsFifo(fifo));
        Assert.Single(Directory.GetFileSystemEntries(folder));
    }

    // AC-6
    [Theory]
    [InlineData(FileMode.Open, FileAccess.Read, FileShare.Read)]
    [InlineData(FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None)]
    public async Task Open_DeviceNode_IsRefused(FileMode mode, FileAccess access, FileShare share)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        AssertRefused(await Opening("/dev/null", mode, access, share), "/dev/null");
    }

    // AC-6
    [Theory]
    [InlineData(FileMode.Open, FileAccess.Read, FileShare.Read)]
    [InlineData(FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None)]
    [InlineData(FileMode.OpenOrCreate, FileAccess.Write, FileShare.None)]
    public async Task Open_SymlinkToRegularFile_IsRefused_TargetUnchanged(FileMode mode, FileAccess access, FileShare share)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string target = Path.Combine(folder, "target.txt");
        File.WriteAllText(target, "kept");
        File.SetUnixFileMode(target, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
        string link = Path.Combine(folder, "link");
        File.CreateSymbolicLink(link, target);

        AssertRefused(await Opening(link, mode, access, share), link);

        Assert.Equal("kept", File.ReadAllText(target));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead, File.GetUnixFileMode(target));
        Assert.Equal(target, new FileInfo(link).LinkTarget);
    }

    // AC-6: a folder is no regular file either.
    [Fact]
    public async Task Open_Folder_IsRefused()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string sub = Path.Combine(folder, "sub");
        Directory.CreateDirectory(sub);

        AssertRefused(await Opening(sub, FileMode.Open, FileAccess.Read, FileShare.Read), sub);
        AssertRefused(await Opening(sub, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None), sub);
    }

    // AC-6
    [Fact]
    public void Open_RegularFile_ReadsAndWrites()
    {
        string path = Path.Combine(folder, "plain.txt");
        File.WriteAllText(path, "hello");

        using (FileStream read = RegularFile.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read, null))
        using (StreamReader reader = new StreamReader(read))
        {
            Assert.Equal("hello", reader.ReadToEnd());
        }

        using (FileStream write = RegularFile.Open(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None, null))
        {
            Assert.Equal(0, write.Position);
            Assert.Equal(5, write.Length);
            write.Write("J"u8);
        }

        Assert.Equal("Jello", File.ReadAllText(path));
    }

    // AC-6: Open never creates.
    [Fact]
    public void Open_MissingWithOpen_ThrowsFileNotFound_CreatesNothing()
    {
        string path = Path.Combine(folder, "missing.txt");

        Assert.Throws<FileNotFoundException>(() => RegularFile.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read, null));
        Assert.False(File.Exists(path));
    }

    // AC-6
    [Fact]
    public void OpenLock_Missing_CreatesOwnerOnlyFile()
    {
        string path = Path.Combine(folder, "running.lock");

        using (FileStream held = PrivateFile.OpenLock(path))
        {
            Assert.True(held.CanWrite);
        }

        Assert.True(File.Exists(path));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(PrivateFile.FileBits, File.GetUnixFileMode(path));
        }
    }

    // AC-6: inside SkipModes the new lock file gets the umask's mode, as a plain .NET create does.
    [Fact]
    public void OpenLock_MissingInsideSkipModes_GetsTheUmasksMode()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string plain = Path.Combine(folder, "plain");
        using (FileStream created = new FileStream(plain, FileMode.CreateNew, FileAccess.Write))
        {
            created.WriteByte(1);
        }

        string path = Path.Combine(folder, "skipped.lock");
        using (PrivateFile.SkipModes())
        {
            using FileStream held = PrivateFile.OpenLock(path);
        }

        Assert.Equal(File.GetUnixFileMode(plain), File.GetUnixFileMode(path));
    }

    // AC-7: a held lock is still a plain IOException, and free again once the stream is disposed.
    [Fact]
    public void OpenLock_Held_SecondOpenThrowsPlainIOException_FreeAfterDispose()
    {
        string path = Path.Combine(folder, ".todos.lock");

        using (FileStream held = PrivateFile.OpenLock(path))
        {
            IOException busy = Assert.ThrowsAny<IOException>(() => PrivateFile.OpenLock(path));
            Assert.IsNotType<NotRegularFileException>(busy);
        }

        using FileStream again = PrivateFile.OpenLock(path);
        Assert.True(again.CanWrite);
    }

    // Round 2: the lock is lifted when the stream is disposed, even while a copy of the descriptor is still open
    // (a forked child before its exec), as .NET's own handle lifts it; a close alone would leave it held.
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Dispose_WhileADescriptorCopyIsOpen_LiftsTheLock(bool dotNet, bool async)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string path = Path.Combine(folder, ".todos.lock");
        FileStream held = dotNet
            ? new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None)
            : PrivateFile.OpenLock(path);
        held.Write("x"u8);
        using IDisposable copy = SpecialFiles.Duplicate(held);
        if (async)
        {
            await held.DisposeAsync();
        }
        else
        {
            held.Dispose();
        }

        using FileStream again = PrivateFile.OpenLock(path);
        Assert.Equal(1, again.Length);
    }

    // Round 2: a shared read lock (UpdateLog, the crash session) is lifted the same way, so a rewrite gets in after it.
    [Fact]
    public void Dispose_ReadWhileADescriptorCopyIsOpen_LiftsTheSharedLock()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string path = Path.Combine(folder, "session");
        File.WriteAllText(path, "before");
        FileStream read = RegularFile.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read, null);
        using IDisposable copy = SpecialFiles.Duplicate(read);
        read.Dispose();

        PrivateFile.Rewrite(path, "after"u8.ToArray());
        Assert.Equal("after", File.ReadAllText(path));
    }

    // AC-7: a held lock also keeps a rewrite out, as .NET's unshared open did.
    [Fact]
    public void Rewrite_WhileLockHeld_ThrowsPlainIOException_FileUnchanged()
    {
        string path = Path.Combine(folder, "session");
        File.WriteAllText(path, "before");

        using (FileStream held = PrivateFile.OpenLock(path))
        {
            IOException busy = Assert.ThrowsAny<IOException>(() => PrivateFile.Rewrite(path, "after"u8.ToArray()));
            Assert.IsNotType<NotRegularFileException>(busy);
        }

        Assert.Equal("before", File.ReadAllText(path));
        PrivateFile.Rewrite(path, "after"u8.ToArray());
        Assert.Equal("after", File.ReadAllText(path));
    }

    // Rule: a regular file is rewritten as today: truncated, set to 0600, then written.
    [Fact]
    public void Rewrite_LongerExistingFile_IsTruncatedAndOwnerOnly()
    {
        string path = Path.Combine(folder, "update.log");
        File.WriteAllText(path, "a much longer line than the new one\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, PrivateFile.FileBits | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        }

        PrivateFile.Rewrite(path, "short\n"u8.ToArray());

        Assert.Equal("short\n", File.ReadAllText(path));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(PrivateFile.FileBits, File.GetUnixFileMode(path));
        }
    }
}
