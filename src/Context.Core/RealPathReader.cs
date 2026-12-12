using System.Globalization;
using Microsoft.Win32.SafeHandles;

namespace Context;

/// <summary>
/// Reads the real path of a folder and of an open file from its handle, not from a name, so a link swapped into the
/// path around an open can't hide where the handle points (job 602: the Logseq-notation backup checks each copy it
/// created before writing a byte). Core is managed code only, so <see cref="Managed"/> exists on Linux alone
/// (<c>/proc/self/fd</c>); the desktop passes its native one (built on <c>JournalDirectory</c>). Both functions throw
/// <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> when a path can't be read.
/// </summary>
internal sealed class RealPathReader
{
    private const int MaxLinks = 40;

    private readonly Func<string, string> folder;
    private readonly Func<SafeFileHandle, string> file;
    private readonly Action<SafeFileHandle, string>? removeCreated;

    /// <summary>
    /// A reader from <paramref name="folder"/> and <paramref name="file"/>; <paramref name="removeCreated"/>, when
    /// given, deletes a file this process created and still holds open, relative to its folder's handle and only when
    /// the entry is still that file (the desktop's <c>JournalDirectory</c>); without it <see cref="CanRemoveCreated"/>
    /// is false.
    /// </summary>
    internal RealPathReader(
        Func<string, string> folder,
        Func<SafeFileHandle, string> file,
        Action<SafeFileHandle, string>? removeCreated = null)
    {
        this.folder = folder;
        this.file = file;
        this.removeCreated = removeCreated;
    }

    /// <summary>True when <see cref="RemoveCreated"/> deletes by handle, not by name.</summary>
    internal bool CanRemoveCreated => removeCreated is not null;

    /// <summary>
    /// The managed reader on Linux; <c>null</c> on every other OS (no managed way to read a handle's path).
    /// </summary>
    internal static RealPathReader? Managed =>
        OperatingSystem.IsLinux() ? new RealPathReader(LinuxFolder, LinuxFile) : null;

    /// <summary>The real path of the folder <paramref name="path"/>, every link on the way resolved.</summary>
    internal string Folder(string path) => folder(path);

    /// <summary>The real path of the open file <paramref name="handle"/>.</summary>
    internal string File(SafeFileHandle handle) => file(handle);

    /// <summary>
    /// Deletes the open file <paramref name="handle"/>, found at its real path <paramref name="path"/>, through its
    /// folder's handle and only when that entry is still this file. Throws <see cref="IOException"/> when it can't.
    /// </summary>
    internal void RemoveCreated(SafeFileHandle handle, string path) =>
        (removeCreated ?? throw new IOException("Can't remove by handle."))(handle, path);

    /// <summary>
    /// True when <paramref name="actual"/> (a real path read from a handle) is <paramref name="realFolder"/> (also read
    /// from a handle by the same reader) followed by <paramref name="tail"/>. The folder part is compared ordinally:
    /// both sides come from the same handle-based reader, which returns the stored case, so a sibling folder whose name
    /// differs only in case (on a case-sensitive volume) never counts. Only <paramref name="tail"/>, made from names
    /// (<c>.migrations</c>, the backup folder, the note's relative path), ignores case on Windows and macOS: their
    /// volumes usually ignore case, so a folder left by an earlier run may be stored in another case. It is ordinal on
    /// Linux.
    /// </summary>
    internal static bool Same(string actual, string realFolder, string tail)
    {
        string prefix = Path.EndsInDirectorySeparator(realFolder)
            ? realFolder
            : realFolder + Path.DirectorySeparatorChar;
        return actual.StartsWith(prefix, StringComparison.Ordinal)
            && string.Equals(actual[prefix.Length..], tail,
                OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The identity of the open file <paramref name="handle"/> (its mount id and inode, from
    /// <c>/proc/self/fdinfo</c>, managed code), or <c>null</c> where that can't be read: off Linux, and on Linux
    /// kernels before 5.14, whose fdinfo has no <c>ino</c> line.
    /// </summary>
    internal static string? Identity(SafeFileHandle handle)
    {
        if (!OperatingSystem.IsLinux() || handle.IsInvalid || handle.IsClosed)
        {
            return null;
        }

        string info = "/proc/self/fdinfo/"
            + handle.DangerousGetHandle().ToInt64().ToString(CultureInfo.InvariantCulture);
        string? mount = null;
        string? inode = null;
        foreach (string line in System.IO.File.ReadLines(info))
        {
            if (line.StartsWith("mnt_id:", StringComparison.Ordinal))
            {
                mount = line["mnt_id:".Length..].Trim();
            }
            else if (line.StartsWith("ino:", StringComparison.Ordinal))
            {
                inode = line["ino:".Length..].Trim();
            }
        }

        return mount is null || inode is null ? null : mount + ":" + inode;
    }

    private static string LinuxFile(SafeFileHandle handle)
    {
        string link = "/proc/self/fd/" + handle.DangerousGetHandle().ToInt64().ToString(CultureInfo.InvariantCulture);
        return new FileInfo(link).LinkTarget ?? throw new IOException("Can't read the real path.");
    }

    private static string LinuxFolder(string path) => Resolve(Path.GetFullPath(path), 0);

    // Walks the path from "/", replacing each link by its resolved target.
    private static string Resolve(string full, int depth)
    {
        if (depth > MaxLinks)
        {
            throw new IOException("Too many links.");
        }

        string current = "/";
        foreach (string part in full.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            string next = Path.Combine(current, part);
            string? link = new FileInfo(next).LinkTarget;
            current = link is null ? next : Resolve(Path.GetFullPath(link, current), depth + 1);
        }

        return current;
    }
}
