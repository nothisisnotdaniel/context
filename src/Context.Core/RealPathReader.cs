using Microsoft.Win32.SafeHandles;

namespace Context;

/// <summary>
/// Reads the real path of a folder and of an open file from its handle, not from a name, so a link swapped into the
/// path around an open can't hide where the handle points (job 602: the Logseq-notation backup checks each copy it
/// created before writing a byte). Core is managed code only and has none of its own: the desktop passes its native
/// one (built on <c>JournalDirectory</c>), and only the desktop runs that migration. Both functions throw
/// <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> when a path can't be read.
/// </summary>
internal sealed class RealPathReader
{
    private readonly Func<string, string> folder;
    private readonly Func<SafeFileHandle, string> file;
    private readonly Action<SafeFileHandle, string> removeCreated;

    /// <summary>
    /// A reader from <paramref name="folder"/> and <paramref name="file"/>; <paramref name="removeCreated"/> deletes a
    /// file this process created and still holds open, relative to its folder's handle and only when the entry is
    /// still that file (the desktop's <c>JournalDirectory</c>).
    /// </summary>
    internal RealPathReader(
        Func<string, string> folder,
        Func<SafeFileHandle, string> file,
        Action<SafeFileHandle, string> removeCreated)
    {
        this.folder = folder;
        this.file = file;
        this.removeCreated = removeCreated;
    }

    /// <summary>The real path of the folder <paramref name="path"/>, every link on the way resolved.</summary>
    internal string Folder(string path) => folder(path);

    /// <summary>The real path of the open file <paramref name="handle"/>.</summary>
    internal string File(SafeFileHandle handle) => file(handle);

    /// <summary>
    /// Deletes the open file <paramref name="handle"/>, found at its real path <paramref name="path"/>, through its
    /// folder's handle and only when that entry is still this file. Throws <see cref="IOException"/> when it can't.
    /// </summary>
    internal void RemoveCreated(SafeFileHandle handle, string path) => removeCreated(handle, path);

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
}
