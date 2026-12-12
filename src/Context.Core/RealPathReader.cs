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

    internal RealPathReader(Func<string, string> folder, Func<SafeFileHandle, string> file)
    {
        this.folder = folder;
        this.file = file;
    }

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
    /// True when <paramref name="actual"/> and <paramref name="expected"/> name the same place: ordinal on Linux,
    /// ignoring case on Windows and macOS, whose volumes usually ignore it.
    /// </summary>
    internal static bool Same(string actual, string expected) =>
        string.Equals(actual, expected,
            OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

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
