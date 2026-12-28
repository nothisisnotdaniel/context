using Microsoft.Win32.SafeHandles;

namespace Context;

/// <summary>
/// The one place Context creates files and folders in its data folder (job 274). Off Windows a new file is mode
/// <c>0600</c> and a new folder (and every missing parent) <c>0700</c>, so other local accounts can't read the user's
/// notes; on Windows the plain calls are used. Umask can only remove bits, so these modes hold under any umask.
/// Job 834: inside a <see cref="SkipModes"/> scope (the command line under <c>CONTEXT_HOME</c>) no mode is set or
/// checked: new files and folders get the umask's modes and existing ones keep theirs.
/// </summary>
internal static class PrivateFile
{
    // Job 834: set for the calling flow only (and the tasks it starts), so parallel work and later runs keep the modes.
    private static readonly AsyncLocal<bool> Skipping = new AsyncLocal<bool>();

    /// <summary>Owner read and write: <c>0600</c>.</summary>
    internal const UnixFileMode FileBits = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    /// <summary>Owner read, write and search: <c>0700</c>.</summary>
    internal const UnixFileMode FolderBits = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    internal const UnixFileMode GroupOrOther =
        UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute
        | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

    /// <summary>True while a <see cref="SkipModes"/> scope is open in the calling flow.</summary>
    internal static bool ModesSkipped => Skipping.Value;

    /// <summary>
    /// Job 834: until the returned scope is disposed, the calling flow (and the tasks it starts) sets and checks no
    /// mode: <see cref="OpenNew(string, FileShare)"/>, <see cref="OpenLock"/>, <see cref="OpenAppend"/> and
    /// <see cref="Rewrite"/> pass no create mode and set none, <see cref="CreateFolder"/> uses the umask's modes, and
    /// <see cref="Tighten"/> and <see cref="CloseFolder"/> do nothing. Only the command line opens it, and only under
    /// <c>CONTEXT_HOME</c>. Disposing restores the earlier value.
    /// </summary>
    internal static IDisposable SkipModes()
    {
        bool earlier = Skipping.Value;
        Skipping.Value = true;
        return new SkipScope(earlier);
    }

    /// <summary>
    /// Opens a new file at <paramref name="path"/> for writing (<see cref="FileMode.CreateNew"/>, no
    /// sharing by default, mode <c>0600</c> off Windows). Throws <see cref="IOException"/> when it exists.
    /// </summary>
    internal static FileStream OpenNew(string path, FileShare share = FileShare.None) => OpenNew(path, FileMode.CreateNew, FileAccess.Write, share);

    // The journal adapter creates a new Unix file relative to an open directory.
    internal static FileStream OpenNew(Func<UnixFileMode, SafeFileHandle> create)
    {
        SafeFileHandle file = create(FileBits);
        if (file.IsInvalid)
        {
            file.Dispose();
            throw new IOException("Can't create a private file.");
        }
        return new FileStream(file, FileAccess.Write);
    }

    // The one unshared open behind OpenNew: a file this creates is 0600 off Windows.
    private static FileStream OpenNew(string path, FileMode mode, FileAccess access, FileShare share = FileShare.None)
    {
        FileStreamOptions options = new FileStreamOptions
        {
            Mode = mode,
            Access = access,
            Share = share,
        };
        if (!OperatingSystem.IsWindows() && !Skipping.Value)
        {
            options.UnixCreateMode = FileBits;
        }

        return new FileStream(path, options);
    }

    /// <summary>
    /// Opens (or creates, mode <c>0600</c> off Windows) the lock file <paramref name="path"/> with no sharing, so a
    /// second open of it, in this or another process, fails with <see cref="IOException"/> while the returned stream
    /// is open (job 280: the desktop's <c>.desktop/running.lock</c>). Nothing is written to it. Job 920: it opens
    /// through <see cref="RegularFile.Open"/>, so a link, FIFO, device or folder at <paramref name="path"/> throws
    /// <see cref="NotRegularFileException"/> at once (never blocks); callers catch it before <see cref="IOException"/>.
    /// </summary>
    internal static FileStream OpenLock(string path) => RegularFile.Open(
        path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, CreateMode());

    /// <summary>
    /// Opens (or creates, mode <c>0600</c> off Windows) <paramref name="path"/> at its end, for adding to it (job 1094:
    /// the AI cost log). It can be read too, to look at the last byte. Others may have it open meanwhile, so the caller
    /// holds a lock of its own. Throws like <see cref="OpenLock"/> for a link, FIFO, device or folder.
    /// </summary>
    internal static FileStream OpenAppend(string path)
    {
        FileStream stream = RegularFile.Open(
            path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite, CreateMode());
        stream.Seek(0, SeekOrigin.End);
        return stream;
    }

    /// <summary>Creates <paramref name="path"/> (it must not exist) holding <paramref name="bytes"/>, like <see cref="OpenNew"/>.</summary>
    internal static void Write(string path, byte[] bytes)
    {
        using FileStream stream = OpenNew(path);
        stream.Write(bytes);
    }

    /// <summary>
    /// Writes <paramref name="bytes"/> to <paramref name="path"/> in place, creating it when missing or truncating it
    /// (no temp file, no move). Off Windows a new file is <c>0600</c> and an existing one is set to <c>0600</c> before
    /// any byte is written. The caller checks that the path is no link. Job 920: it opens through
    /// <see cref="RegularFile.Open"/> and truncates only the opened file, so a link, FIFO, device or folder at
    /// <paramref name="path"/> throws (<see cref="NotRegularFileException"/> or another <see cref="IOException"/>)
    /// before anything is written, and never blocks.
    /// </summary>
    internal static void Rewrite(string path, byte[] bytes)
    {
        bool setsModes = !Skipping.Value;
        using FileStream stream = RegularFile.Open(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None, CreateMode());
        stream.SetLength(0);
        if (!OperatingSystem.IsWindows() && setsModes)
        {
            File.SetUnixFileMode(stream.SafeFileHandle, FileBits);
        }

        stream.Write(bytes);
    }

    // The mode a lock or rewritten file is created with: 0600, or the umask's inside SkipModes (and on Windows).
    private static UnixFileMode? CreateMode() => OperatingSystem.IsWindows() || Skipping.Value ? null : FileBits;

    /// <summary>
    /// Creates the folder <paramref name="path"/> and any missing parents (mode <c>0700</c> off Windows). Folders that
    /// already exist keep their mode.
    /// </summary>
    internal static DirectoryInfo CreateFolder(string path)
    {
        if (OperatingSystem.IsWindows() || Skipping.Value)
        {
            return Directory.CreateDirectory(path);
        }

        // Directory.CreateDirectory(path, mode) gives the mode only to the last folder, so each missing parent is
        // created on its own, outermost first.
        string full = Path.GetFullPath(path);
        Stack<string> missing = new Stack<string>();
        for (string? folder = full; folder is not null && !Directory.Exists(folder); folder = Path.GetDirectoryName(folder))
        {
            missing.Push(folder);
        }

        while (missing.Count > 0)
        {
            Directory.CreateDirectory(missing.Pop(), FolderBits);
        }

        return new DirectoryInfo(full);
    }

    /// <summary>
    /// Off Windows, sets an existing file that has any group or other bits to <c>0600</c>; nothing else changes. A
    /// missing file is left alone.
    /// </summary>
    internal static void Tighten(string path)
    {
        if (OperatingSystem.IsWindows() || Skipping.Value || !File.Exists(path))
        {
            return;
        }

        if ((File.GetUnixFileMode(path) & GroupOrOther) != 0)
        {
            File.SetUnixFileMode(path, FileBits);
        }
    }

    /// <summary>
    /// Job 1088: off Windows, sets the existing folder <paramref name="path"/> to <c>0700</c> (a restore's picked folder,
    /// which the user confirmed); a folder that has that mode is left alone. Throws when it isn't the user's.
    /// </summary>
    internal static void CloseFolder(string path)
    {
        if (OperatingSystem.IsWindows() || Skipping.Value || File.GetUnixFileMode(path) == FolderBits)
        {
            return;
        }

        File.SetUnixFileMode(path, FolderBits);
    }

    // Puts back the value SkipModes found, once.
    private sealed class SkipScope : IDisposable
    {
        private readonly bool earlier;
        private bool disposed;

        public SkipScope(bool earlier)
        {
            this.earlier = earlier;
        }

        public void Dispose()
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            Skipping.Value = earlier;
        }
    }
}
