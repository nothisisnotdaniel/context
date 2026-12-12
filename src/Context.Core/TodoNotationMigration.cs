using System.Globalization;

namespace Context;

/// <summary>
/// The one-off move of job 602 to Logseq's todo keywords: in every plain note, every bullet line outside fences with an
/// old box gets its keyword (<see cref="TodoNotation.ConvertLine"/>: <c>[ ]</c> to <c>LATER</c>, <c>[x]</c> to
/// <c>DONE</c>, <c>{ }</c> to <c>GLATER</c>, <c>{x}</c> to <c>GDONE</c>); only the box changes. Runs like
/// <see cref="TodoMarkerConversion"/> (same note selection, strict UTF-8,
/// <see cref="NoteStore.SaveIfUnchanged(EditableNote, string, out EditableNote?, NoteHistory?)"/> with history, skip
/// rules) and always right after it; the record <c>&lt;root&gt;/.migrations/todo-logseq</c> stops
/// every later run. Before any note changes, the bytes of every note about to change are copied to
/// <c>&lt;root&gt;/.migrations/todo-logseq-backup/</c> under the same relative path; when a copy fails nothing changes
/// and no record is written, so the next start tries again.
/// </summary>
internal static class TodoNotationMigration
{
    /// <summary>The record's file name inside <see cref="TodoMarkerConversion.FolderName"/>.</summary>
    public const string RecordName = "todo-logseq";

    /// <summary>The record's path in the data folder <paramref name="root"/>.</summary>
    public static string RecordPath(string root) => Path.Combine(root, TodoMarkerConversion.FolderName, RecordName);

    /// <summary>The backup folder's name inside <see cref="TodoMarkerConversion.FolderName"/>.</summary>
    public const string BackupName = "todo-logseq-backup";

    /// <summary>The backup folder's path in the data folder <paramref name="root"/>.</summary>
    public static string BackupPath(string root) => Path.Combine(root, TodoMarkerConversion.FolderName, BackupName);

    /// <summary>The report when lines were changed; it names the backup folder and says it can be deleted.</summary>
    public static string ChangedText(int lines, int notes) =>
        $"Changed {lines.ToString(CultureInfo.InvariantCulture)} todo line(s) in "
        + $"{notes.ToString(CultureInfo.InvariantCulture)} note(s) to Logseq notation. "
        + $"Originals in {TodoMarkerConversion.FolderName}/{BackupName}/; delete that folder once you're happy with "
        + "the result.";

    /// <summary>The report when the notes could not be copied to the backup folder, so no note was changed.</summary>
    public static string BackupFailedText =>
        $"Can't copy the notes to {TodoMarkerConversion.FolderName}/{BackupName}/, so no todo was changed to Logseq "
        + "notation. Context tries again on the next start.";

    /// <summary>
    /// The report lines of <paramref name="result"/>: <see cref="BackupFailedText"/> when the backup failed;
    /// <see cref="ChangedText"/> when a line changed, then one
    /// <see cref="TodoMarkerConversion.SkippedText"/> per skipped note (its name through <paramref name="clean"/>).
    /// Empty when nothing changed and nothing was skipped.
    /// </summary>
    public static IReadOnlyList<string> Report(TodoMarkerConversionResult result, Func<string, string> clean)
    {
        List<string> lines = [];
        if (result.BackupFailed)
        {
            lines.Add(BackupFailedText);
        }

        if (result.Lines > 0)
        {
            lines.Add(ChangedText(result.Lines, result.Notes));
        }

        lines.AddRange(result.Skipped.Select(name => TodoMarkerConversion.SkippedText(clean(name))));
        return lines;
    }

    /// <summary>
    /// The one stderr line of the command line (which never runs the one-off todo migrations) when
    /// <see cref="Pending"/> is true.
    /// </summary>
    public const string OpenDesktopText =
        "Some notes still have old todo boxes, which todo commands don't see. Open the Context app once to change "
        + "them to Logseq notation.";

    /// <summary>
    /// True when the braces conversion (<see cref="TodoMarkerConversion"/>, job 329) or this migration would still
    /// change a line in <paramref name="store"/> (<see cref="TodoMarkerConversion.WouldChange"/>: one pass, each note
    /// read once, stopping at the first change; no note read once both records exist). Reads only.
    /// <paramref name="onRead"/> (tests only) gets the name of each note read.
    /// </summary>
    public static bool Pending(NoteStore store, Action<string>? onRead = null) =>
        TodoMarkerConversion.WouldChange(
            store,
            [
                (TodoMarkerConversion.RecordName, TodoMarkerConversion.Convert),
                (RecordName, TodoNotation.Convert),
            ],
            onRead);

    /// <summary>
    /// Converts every plain note of <paramref name="store"/> once, unless the record exists or the data folder doesn't
    /// (then nothing is read or written and <see cref="TodoMarkerConversionResult.Ran"/> is false). The rules are those
    /// of <see cref="TodoMarkerConversion.Run(NoteStore, NoteHistory, Func{DateTime})"/> with
    /// <see cref="TodoNotation.Convert"/>: a note too large, unreadable, failing to write, not strict UTF-8 or changed
    /// in between keeps its bytes and is listed as skipped; the previous text becomes a version in
    /// <paramref name="history"/>; the record is written also when notes were skipped. Never throws for a read or write
    /// failure. The notes about to change are first copied to <see cref="BackupPath"/>; when a copy fails no note
    /// changes, no record is written and <see cref="TodoMarkerConversionResult.BackupFailed"/> is true. Each copy's
    /// real path is checked with <paramref name="realPaths"/> (the desktop's native reader; only the desktop runs
    /// this migration). <paramref name="beforeSave"/> (tests only) runs with the note's name after its read, before
    /// its save.
    /// </summary>
    internal static TodoMarkerConversionResult Run(
        NoteStore store,
        NoteHistory history,
        Func<DateTime> utcNow,
        RealPathReader realPaths,
        Action<string>? beforeSave = null) =>
        TodoMarkerConversion.Run(
            store, history, utcNow, beforeSave, RecordName, TodoNotation.Convert, BackupName, realPaths);
}
