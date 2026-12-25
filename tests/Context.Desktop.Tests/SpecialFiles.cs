using System.Runtime.InteropServices;

namespace Context.Tests;

// Job 920: FIFOs for the tests that put one in place of a log or lock file (off Windows only). The FIFO is made with
// libc's mkfifo in this process, never by starting a process: a fork in a parallel test briefly shares every open
// descriptor, and with it the flock of a lock file another test has just closed.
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

    [DllImport("libc", EntryPoint = "mkfifo", SetLastError = true)]
    private static extern int Mkfifo([MarshalAs(UnmanagedType.LPUTF8Str)] string path, uint mode);
}
