using System.Runtime.InteropServices;

namespace Context.Tests;

// Job 920: FIFOs for the tests that put one in place of a log or lock file (off Windows only). The FIFO is made with
// libc's mkfifo in this process, so these tests start no process.
internal static class SpecialFiles
{
    /// <summary>Makes a FIFO (mode 0600) at <paramref name="path"/>; fails the test when it can't.</summary>
    public static void MakeFifo(string path)
    {
        Assert.Equal(0, Mkfifo(path, 0x180));
        Assert.True(IsFifo(path), path + " is no FIFO");
    }

    /// <summary>
    /// True when <paramref name="path"/> is still the special file the test made: there, no link, no folder, and refused
    /// as no regular file by a read open that never blocks.
    /// </summary>
    public static bool IsFifo(string path)
    {
        FileInfo info = new FileInfo(path);
        if (!info.Exists || info.LinkTarget is not null || Directory.Exists(path))
        {
            return false;
        }

        try
        {
            using FileStream stream = RegularFile.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read, null);
            return false;
        }
        catch (NotRegularFileException)
        {
            return true;
        }
    }

    /// <summary>
    /// A second descriptor for the open file behind <paramref name="stream"/> (libc <c>dup</c>), as a forked child holds
    /// one until it execs; it shares the file's <c>flock</c>. Dispose the result to close it.
    /// </summary>
    public static IDisposable Duplicate(FileStream stream)
    {
        int copy = Dup(stream.SafeFileHandle.DangerousGetHandle().ToInt32());
        Assert.True(copy >= 0, "dup failed: " + Marshal.GetLastPInvokeError());
        return new Microsoft.Win32.SafeHandles.SafeFileHandle(copy, ownsHandle: true);
    }

    [DllImport("libc", EntryPoint = "dup", SetLastError = true)]
    private static extern int Dup(int fd);

    [DllImport("libc", EntryPoint = "mkfifo", SetLastError = true)]
    private static extern int Mkfifo([MarshalAs(UnmanagedType.LPUTF8Str)] string path, uint mode);
}
