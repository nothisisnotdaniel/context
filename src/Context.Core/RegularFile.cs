using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Context;

/// <summary>
/// Thrown by <see cref="RegularFile.Open"/> when the path is no regular file: a FIFO, a device node, a socket, a folder
/// or a link (job 920). An <see cref="IOException"/>, so broad catches still hold; callers that treat a held lock in a
/// special way catch it first.
/// </summary>
internal sealed class NotRegularFileException : IOException
{
    public NotRegularFileException(string path)
        : base($"Can't use {path}: it is not a regular file.")
    {
    }
}

/// <summary>
/// The one open for the log and lock files (job 920): <c>.logs/update.log</c>, the crash <c>session</c> file,
/// <c>.desktop/running.lock</c> and <c>.todos.lock</c>. Off Windows it opens with libc <c>open</c> and
/// <c>O_NOFOLLOW | O_NONBLOCK | O_NOCTTY | O_CLOEXEC</c> (never <c>O_TRUNC</c>), so a link is refused and a FIFO or
/// device never blocks, then checks on that open descriptor that it is a regular file and refuses anything else with
/// <see cref="NotRegularFileException"/> (the descriptor is closed first). It then takes the share lock .NET's own open
/// would take (<c>flock</c>; <see cref="FileShare.None"/> is exclusive), so a held lock still fails with a plain
/// <see cref="IOException"/>. On Windows it opens through .NET and refuses a reparse point, a folder or a device.
/// </summary>
internal static class RegularFile
{
    // .NET's own create mode when none is given: 0666, less the umask.
    private const UnixFileMode DefaultCreateMode =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.GroupWrite
        | UnixFileMode.OtherRead | UnixFileMode.OtherWrite;

    private const int TypeMask = 0xf000;
    private const int RegularType = 0x8000;
    private const int LockShared = 1;
    private const int LockExclusive = 2;
    private const int LockNoWait = 4;

    /// <summary>
    /// Opens <paramref name="path"/> with <paramref name="mode"/> (<see cref="FileMode.Open"/> or
    /// <see cref="FileMode.OpenOrCreate"/>), <paramref name="access"/> and <paramref name="share"/>. A file it creates
    /// gets <paramref name="createMode"/> off Windows (<c>null</c>: the umask's mode). Throws
    /// <see cref="NotRegularFileException"/> for anything but a regular file, a plain <see cref="IOException"/> while
    /// another holder keeps a conflicting lock.
    /// </summary>
    internal static FileStream Open(string path, FileMode mode, FileAccess access, FileShare share, UnixFileMode? createMode)
    {
        if (mode is not (FileMode.Open or FileMode.OpenOrCreate))
        {
            throw new ArgumentOutOfRangeException(nameof(mode));
        }

        return OperatingSystem.IsWindows()
            ? OpenWindows(path, mode, access, share)
            : OpenUnix(path, mode, access, share, createMode ?? DefaultCreateMode);
    }

    // Windows: .NET's open, with the path checked for a reparse point before and the handle checked after.
    private static FileStream OpenWindows(string path, FileMode mode, FileAccess access, FileShare share)
    {
        FileInfo info = new FileInfo(path);
        if (info.LinkTarget is not null || Directory.Exists(path)
            || (info.Exists && info.Attributes.HasFlag(FileAttributes.ReparsePoint)))
        {
            throw new NotRegularFileException(path);
        }

        FileStream stream = new FileStream(path, new FileStreamOptions { Mode = mode, Access = access, Share = share });
        bool regular;
        try
        {
            FileAttributes attributes = File.GetAttributes(stream.SafeFileHandle);
            regular = stream.CanSeek
                && (attributes & (FileAttributes.ReparsePoint | FileAttributes.Device | FileAttributes.Directory)) == 0;
        }
        catch
        {
            stream.Dispose();
            throw;
        }

        if (!regular)
        {
            stream.Dispose();
            throw new NotRegularFileException(path);
        }

        return stream;
    }

    private static FileStream OpenUnix(string path, FileMode mode, FileAccess access, FileShare share, UnixFileMode createMode)
    {
        Flags flags = Flags.Current();
        int open = flags.NoFollow | flags.NonBlock | flags.NoTerminal | flags.CloseOnExec
            | (mode == FileMode.OpenOrCreate ? flags.Create : 0)
            | access switch
            {
                FileAccess.Read => 0,
                FileAccess.Write => flags.WriteOnly,
                _ => flags.ReadWrite,
            };

        int fd;
        int error;
        do
        {
            fd = OpenPath(path, open, (uint)createMode);
            error = fd == -1 ? Marshal.GetLastPInvokeError() : 0;
        }
        while (fd == -1 && error == flags.Interrupted);

        if (fd == -1)
        {
            throw OpenError(path, mode, error, flags);
        }

        SafeFileHandle handle = new SafeFileHandle((IntPtr)fd, ownsHandle: true);
        try
        {
            if (!IsRegular(handle))
            {
                throw new NotRegularFileException(path);
            }

            Lock(handle, path, access, share, flags);
            return Wrap(handle, access);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    // The open file as a stream; the stream owns the descriptor and its lock from here on.
    private static FileStream Wrap(SafeFileHandle handle, FileAccess access) => new FileStream(handle, access);

    // What .NET's open would throw for the same errno; a link, folder, FIFO or socket is refused as no regular file.
    private static Exception OpenError(string path, FileMode mode, int error, Flags flags)
    {
        if (error == flags.Loop || error == flags.IsDirectory || error == flags.NoDevice
            || error == flags.NotSupported || error == flags.OperationNotSupported)
        {
            return new NotRegularFileException(path);
        }

        if (error == flags.NotFound)
        {
            return mode == FileMode.Open
                ? new FileNotFoundException($"Could not find file '{path}'.", path)
                : new DirectoryNotFoundException($"Could not find a part of the path '{path}'.");
        }

        if (error == flags.NotDirectory)
        {
            return new DirectoryNotFoundException($"Could not find a part of the path '{path}'.");
        }

        if (error == flags.AccessDenied || error == flags.NotPermitted)
        {
            return new UnauthorizedAccessException($"Access to the path '{path}' is denied.");
        }

        return new IOException($"Can't open '{path}' (error {error}).");
    }

    // The share lock .NET takes on Unix: exclusive for FileShare.None, shared for a read; a held one fails at once.
    private static void Lock(SafeFileHandle handle, string path, FileAccess access, FileShare share, Flags flags)
    {
        int operation;
        if (share == FileShare.None)
        {
            operation = LockExclusive;
        }
        else if ((access & FileAccess.Write) == 0)
        {
            operation = LockShared;
        }
        else
        {
            return;
        }

        int result;
        int error;
        do
        {
            result = FileLock(handle, operation | LockNoWait);
            error = result == -1 ? Marshal.GetLastPInvokeError() : 0;
        }
        while (result == -1 && error == flags.Interrupted);

        // Any other flock error (ENOTSUP, ENOLCK on a network share) goes on without a lock, as .NET does.
        if (result == -1 && error == flags.WouldBlock)
        {
            throw new IOException($"The process cannot access the file '{path}' because it is being used by another process.");
        }
    }

    // The file type of the open descriptor: fstat on macOS, statx on Linux (as JournalDirectory reads it).
    private static bool IsRegular(SafeFileHandle handle)
    {
        byte[] buffer = new byte[512];
        int mode;
        if (OperatingSystem.IsMacOS())
        {
            // struct stat (64-bit inodes): st_dev (4 bytes), then st_mode (2 bytes).
            int result = RuntimeInformation.ProcessArchitecture == Architecture.Arm64
                ? MacStat(handle, buffer)
                : MacIntelStat(handle, buffer);
            if (result != 0)
            {
                return false;
            }

            mode = BitConverter.ToUInt16(buffer, 4);
        }
        else if (OperatingSystem.IsLinux())
        {
            // struct statx: stx_mask (4 bytes) first, stx_mode (2 bytes) at offset 28.
            const int EmptyPath = 0x1000, TypeOnly = 0x1;
            if (LinuxStat(handle, "", EmptyPath, TypeOnly, buffer) != 0 || (BitConverter.ToUInt32(buffer, 0) & TypeOnly) == 0)
            {
                return false;
            }

            mode = BitConverter.ToUInt16(buffer, 28);
        }
        else
        {
            return false;
        }

        return (mode & TypeMask) == RegularType;
    }

    private static int OpenPath(string path, int flags, uint mode) =>
        OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture == Architecture.Arm64
            ? MacArmOpen(path, flags, 0, 0, 0, 0, 0, 0, mode)
            : UnixOpen(path, flags, mode);

    // This file's own open flags and errno values for macOS and Linux (not shared with JournalDirectory).
    private sealed class Flags
    {
        private static readonly Flags Mac = new Flags
        {
            WriteOnly = 0x1,
            ReadWrite = 0x2,
            NonBlock = 0x4,
            NoFollow = 0x100,
            Create = 0x200,
            NoTerminal = 0x20000,
            CloseOnExec = 0x01000000,
            Loop = 62,
            WouldBlock = 35,
            OperationNotSupported = 102,
            NotSupported = 45,
        };

        private static readonly Flags LinuxIntel = Linux(noFollow: 0x20000);

        private static readonly Flags LinuxArm = Linux(noFollow: 0x8000);

        public int WriteOnly { get; private init; }

        public int ReadWrite { get; private init; }

        public int NonBlock { get; private init; }

        public int NoFollow { get; private init; }

        public int Create { get; private init; }

        public int NoTerminal { get; private init; }

        public int CloseOnExec { get; private init; }

        public int Loop { get; private init; }

        public int WouldBlock { get; private init; }

        public int OperationNotSupported { get; private init; }

        public int NotSupported { get; private init; }

        public int NotPermitted => 1;

        public int NotFound => 2;

        public int Interrupted => 4;

        public int NoDevice => 6;

        public int AccessDenied => 13;

        public int NotDirectory => 20;

        public int IsDirectory => 21;

        public static Flags Current()
        {
            if (OperatingSystem.IsMacOS())
            {
                return Mac;
            }

            return RuntimeInformation.ProcessArchitecture is Architecture.Arm or Architecture.Arm64 ? LinuxArm : LinuxIntel;
        }

        private static Flags Linux(int noFollow) => new Flags
        {
            WriteOnly = 0x1,
            ReadWrite = 0x2,
            NonBlock = 0x800,
            NoFollow = noFollow,
            Create = 0x40,
            NoTerminal = 0x100,
            CloseOnExec = 0x80000,
            Loop = 40,
            WouldBlock = 11,
            OperationNotSupported = 95,
            NotSupported = 95,
        };
    }

    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    private static extern int UnixOpen([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags, uint mode);

    // Darwin arm64 passes open's variadic mode on the stack; its first two arguments are fixed.
    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    private static extern int MacArmOpen([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags,
        nint unused2, nint unused3, nint unused4, nint unused5, nint unused6, nint unused7, uint mode);

    [DllImport("libc", EntryPoint = "fstat", SetLastError = true)]
    private static extern int MacStat(SafeFileHandle file, [Out] byte[] stat);

    [DllImport("libc", EntryPoint = "fstat$INODE64", SetLastError = true)]
    private static extern int MacIntelStat(SafeFileHandle file, [Out] byte[] stat);

    [DllImport("libc", EntryPoint = "statx", SetLastError = true)]
    private static extern int LinuxStat(SafeFileHandle file, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags,
        uint mask, [Out] byte[] stat);

    [DllImport("libc", EntryPoint = "flock", SetLastError = true)]
    private static extern int FileLock(SafeFileHandle file, int operation);
}
