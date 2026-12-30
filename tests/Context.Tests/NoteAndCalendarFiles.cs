namespace Context.Tests;

/// <summary>
/// Job 1115: the note and calendar files under a folder with their bytes, to compare before and after a read.
/// </summary>
internal static class NoteAndCalendarFiles
{
    /// <summary>Path and bytes (hex) of every <c>.md</c> and <c>.ics</c> file under <paramref name="root"/>, sorted.</summary>
    public static IReadOnlyList<string> Snapshot(string root) =>
        Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Where(p => Path.GetExtension(p) is ".md" or ".ics")
            .Order(StringComparer.Ordinal)
            .Select(p => Path.GetRelativePath(root, p) + "|" + Convert.ToHexString(File.ReadAllBytes(p)))
            .ToList();
}
