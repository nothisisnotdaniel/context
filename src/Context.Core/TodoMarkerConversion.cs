using System.Globalization;
using System.Text;

namespace Context;

/// <summary>What one <see cref="TodoMarkerConversion.Run(NoteStore, NoteHistory, Func{DateTime})"/> did.</summary>
internal sealed record TodoMarkerConversionResult
{
    public TodoMarkerConversionResult(
        bool ran, int lines, int notes, IReadOnlyList<string> skipped, bool backupFailed = false)
    {
        Ran = ran;
        Lines = lines;
        Notes = notes;
        Skipped = skipped;
        BackupFailed = backupFailed;
    }

    /// <summary>False when the record already existed or there is no data folder: nothing was read or written.</summary>
    public bool Ran { get; }

    /// <summary>The todo lines that became <c>- { }</c> / <c>- {x}</c>.</summary>
    public int Lines { get; }

    /// <summary>The notes those lines are in.</summary>
    public int Notes { get; }

    /// <summary>
    /// The names (raw) of the notes that had todo lines but were not converted: too large, unreadable, failed to write
    /// not strict UTF-8 or changed in between. Each one keeps its bytes.
    /// </summary>
    public IReadOnlyList<string> Skipped { get; }

    /// <summary>
    /// True when a migration with a backup folder (job 602) could not copy a note it was about to change: then no note
    /// was changed and no record was written (<see cref="Ran"/> false), so the next start tries again.
    /// </summary>
    public bool BackupFailed { get; }

    /// <summary>Only the type name, so note names never leak through formatting.</summary>
    public override string ToString() => nameof(TodoMarkerConversionResult);
}

/// <summary>
/// The one-off conversion of job 329: note todos became <c>- { } text</c> and <c>- [ ] text</c> a checkbox that stays in
/// its note, so every old todo line <c>- [ ] text</c> / <c>- [x] text</c> is rewritten once per data folder to
/// <c>- { } text</c> / <c>- {x} text</c>. Called by the command-line tool before every todo read and by the desktop
/// actions once at start; the record <c>&lt;root&gt;/.migrations/todo-braces</c> stops every later run.
/// </summary>
internal static class TodoMarkerConversion
{
    /// <summary>A note's text rewritten by a one-off migration, and how many lines changed.</summary>
    internal delegate string Converter(string text, out int changed);

    /// <summary>The folder of the one-off migration records, in the data folder.</summary>
    public const string FolderName = ".migrations";

    /// <summary>The record's file name inside <see cref="FolderName"/>.</summary>
    public const string RecordName = "todo-braces";

    /// <summary>The record's path in the data folder <paramref name="root"/>.</summary>
    public static string RecordPath(string root) => Path.Combine(root, FolderName, RecordName);

    private static readonly byte[] Utf8Bom = [0xEF, 0xBB, 0xBF];

    private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, throwOnInvalidBytes: true);

    /// <summary>The report when lines were changed.</summary>
    public static string ChangedText(int lines, int notes) =>
        $"Changed {lines.ToString(CultureInfo.InvariantCulture)} todo line(s) in "
        + $"{notes.ToString(CultureInfo.InvariantCulture)} note(s) to - {{ }}.";

    /// <summary>The report line for one skipped note; <paramref name="note"/> is the shown (cleaned) note name.</summary>
    public static string SkippedText(string note) => $"Can't convert the todos in {note}.";

    /// <summary>
    /// The report lines of <paramref name="result"/>: <see cref="ChangedText"/> when a line changed, then one
    /// <see cref="SkippedText"/> per skipped note (its name through <paramref name="clean"/>). Empty when nothing
    /// changed and nothing was skipped.
    /// </summary>
    public static IReadOnlyList<string> Report(TodoMarkerConversionResult result, Func<string, string> clean)
    {
        List<string> lines = [];
        if (result.Lines > 0)
        {
            lines.Add(ChangedText(result.Lines, result.Notes));
        }

        lines.AddRange(result.Skipped.Select(name => SkippedText(clean(name))));
        return lines;
    }

    /// <summary>
    /// Converts every plain note of <paramref name="store"/> once, unless the record exists or the data folder doesn't
    /// (then nothing is read or written and <see cref="TodoMarkerConversionResult.Ran"/> is false). In each note
    /// (<see cref="NoteStore.List"/>: <c>.md</c> only, a sensitive <c>.ctxs</c> note is never opened) every line outside
    /// fences that is <see cref="IsOldTodo"/> gets its box replaced (<c>[ ]</c> by <c>{ }</c>, <c>[x]</c>/<c>[X]</c> by
    /// <c>{x}</c>); every other byte stays (CRLF, BOM, indent). The note is read with
    /// <see cref="NoteStore.ReadForEdit"/> and saved through
    /// <see cref="NoteStore.SaveIfUnchanged(EditableNote, string, out EditableNote?, NoteHistory?)"/>, so a note that
    /// changed in between is not written and the old bytes become a version in <paramref name="history"/>. A note that
    /// is too large, can't be read or written, is not strict UTF-8 (an invalid byte, a UTF-16/32 note) or changed in
    /// between keeps its bytes and is listed as skipped. When the
    /// notes are done the record is written through <see cref="PrivateFile"/> with the time from
    /// <paramref name="utcNow"/> (also when notes were skipped). Never throws for a read or write failure.
    /// </summary>
    public static TodoMarkerConversionResult Run(NoteStore store, NoteHistory history, Func<DateTime> utcNow) =>
        Run(store, history, utcNow, null);

    /// <summary>Like <see cref="Run(NoteStore, NoteHistory, Func{DateTime})"/>; <paramref name="beforeSave"/> runs with the note's name after its read, before its save.</summary>
    internal static TodoMarkerConversionResult Run(
        NoteStore store, NoteHistory history, Func<DateTime> utcNow, Action<string>? beforeSave) =>
        Run(store, history, utcNow, beforeSave, RecordName, Convert, null);

    /// <summary>
    /// The one-off rewrite of every plain note under the record <paramref name="recordName"/> in
    /// <see cref="FolderName"/>, by the rules of <see cref="Run(NoteStore, NoteHistory, Func{DateTime})"/>, with
    /// <paramref name="convert"/> in place of <see cref="Convert"/> (it returns the text, <c>\n</c> line ends, and how
    /// many lines changed). <see cref="TodoNotationMigration"/> (job 602) runs through it too. Every note is read and
    /// converted first; with a <paramref name="backupName"/> (a folder in <see cref="FolderName"/>) the bytes of each
    /// note about to change are then copied there under the note's path relative to the root, and when any copy fails
    /// no note is changed and no record is written (<see cref="TodoMarkerConversionResult.BackupFailed"/>). Then the
    /// notes are saved. <paramref name="realPaths"/> checks where each open copy really is (see the backup below);
    /// without it a backup fails, so a run with <paramref name="backupName"/> changes no note;
    /// <paramref name="beforeBackupOpen"/> and <paramref name="afterBackupOpen"/> (tests only) run with each copy's
    /// path after its link check, just before and just after the copy is opened.
    /// </summary>
    internal static TodoMarkerConversionResult Run(
        NoteStore store,
        NoteHistory history,
        Func<DateTime> utcNow,
        Action<string>? beforeSave,
        string recordName,
        Converter convert,
        string? backupName,
        RealPathReader? realPaths = null,
        Action<string>? beforeBackupOpen = null,
        Action<string>? afterBackupOpen = null)
    {
        string record = Path.Combine(store.Root, FolderName, recordName);
        if (Stopped(store.Root, record))
        {
            return new TodoMarkerConversionResult(false, 0, 0, []);
        }

        IReadOnlyList<NoteInfo> notes;
        try
        {
            notes = store.List();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Nothing could be listed: no record, so the next start tries again.
            return new TodoMarkerConversionResult(false, 0, 0, []);
        }

        List<Pending> pending = [];
        List<string> skipped = [];
        foreach (NoteInfo note in notes)
        {
            Pending? read = ReadNote(store, note, convert, out bool skip);
            if (read is not null)
            {
                pending.Add(read);
            }
            else if (skip)
            {
                skipped.Add(note.Name);
            }
        }

        // A backup needs a real-path reader (only the desktop has one); without one it fails and nothing changes.
        if (backupName is not null && pending.Count > 0
            && (realPaths is null
                || !Backup(store.Root, backupName, pending, realPaths, beforeBackupOpen, afterBackupOpen)))
        {
            return new TodoMarkerConversionResult(false, 0, 0, [], backupFailed: true);
        }

        int lines = 0;
        int changedNotes = 0;
        foreach (Pending item in pending)
        {
            int changed = SaveNote(store, history, item, beforeSave);
            if (changed > 0)
            {
                lines += changed;
                changedNotes++;
            }
            else if (changed < 0)
            {
                skipped.Add(item.Note.Name);
            }
        }

        WriteRecord(store.Root, record, recordName, utcNow(), lines, changedNotes, skipped.Count);
        return new TodoMarkerConversionResult(true, lines, changedNotes, skipped);
    }

    /// <summary>
    /// True when one of <paramref name="runs"/> (a record name and its converter) would change a line: the data folder
    /// exists and, for some run without its record, a plain note it can read has a line that run's converter changes.
    /// Runs whose record exists are left out; when every one is, no note is listed or read. Otherwise each note is read
    /// once (<paramref name="onRead"/>, tests only, gets its name), every remaining converter checks that text, and the
    /// scan stops at the first change. Reads only, writes nothing; a note it can't read counts as unchanged, and so
    /// does every note when none can be listed.
    /// </summary>
    internal static bool WouldChange(
        NoteStore store, IReadOnlyList<(string RecordName, Converter Convert)> runs, Action<string>? onRead = null)
    {
        List<Converter> open = [.. runs
            .Where(run => !Stopped(store.Root, Path.Combine(store.Root, FolderName, run.RecordName)))
            .Select(run => run.Convert)];
        if (open.Count == 0)
        {
            return false;
        }

        IReadOnlyList<NoteInfo> notes;
        try
        {
            notes = store.List();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }

        foreach (NoteInfo note in notes)
        {
            string text;
            try
            {
                onRead?.Invoke(note.Name);
                text = store.ReadForEdit(note).Text;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Unreadable or too large: a run would skip it too.
                continue;
            }

            foreach (Converter convert in open)
            {
                convert(text, out int changed);
                if (changed > 0)
                {
                    return true;
                }
            }
        }

        return false;
    }

    // True when no run happens: the data folder is missing or the record is there.
    private static bool Stopped(string root, string record) =>
        !Directory.Exists(root) || File.Exists(record) || Directory.Exists(record) || IsLink(record);

    // A link at the record path (also a dangling one) counts as the record: PrivateFile would refuse to write through it.
    private static bool IsLink(string record)
    {
        try
        {
            return new FileInfo(record).LinkTarget is not null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// True when <paramref name="line"/> (one line, no line end) is an old note todo: optional spaces or tabs,
    /// <c>-</c>, <c>*</c> or <c>+</c>, one space, <c>[ ]</c>, <c>[x]</c> or <c>[X]</c>, one space, then text, and its
    /// open form (the box written <c>LATER</c>, job 602) is a line <see cref="NoteTodoParser.ParseCheckboxes"/> takes
    /// (non-empty text, no topic).
    /// <paramref name="box"/> is the index of the <c>[</c>.
    /// </summary>
    internal static bool IsOldTodo(int number, string line, out int box)
    {
        box = -1;
        int i = 0;
        while (i < line.Length && (line[i] == ' ' || line[i] == '\t'))
        {
            i++;
        }

        if (line.Length - i < 7
            || line[i] is not ('-' or '*' or '+')
            || line[i + 1] != ' '
            || line[i + 2] != '['
            || line[i + 3] is not (' ' or 'x' or 'X')
            || line[i + 4] != ']'
            || line[i + 5] != ' ')
        {
            return false;
        }

        // Job 602: the open checkbox is now written "LATER"; the old box's line is read in that form.
        string open = string.Concat(line.AsSpan(0, i + 2), NoteTodoParser.Later, line.AsSpan(i + 5));
        if (NoteTodoParser.ParseCheckboxLine(number, open) is null)
        {
            return false;
        }

        box = i + 2;
        return true;
    }

    /// <summary>
    /// <paramref name="text"/> (<c>\n</c> line ends) with every old todo line's box replaced, and how many lines
    /// changed.
    /// </summary>
    internal static string Convert(string text, out int changed)
    {
        changed = 0;
        StringBuilder? converted = null;
        foreach ((int number, int start, string line) in TagParser.IndexedLinesOutsideFences(text))
        {
            if (!IsOldTodo(number, line, out int box))
            {
                continue;
            }

            converted ??= new StringBuilder(text);
            int at = start + box;
            bool done = text[at + 1] != ' ';
            converted[at] = '{';
            converted[at + 1] = done ? 'x' : ' ';
            converted[at + 2] = '}';
            changed++;
        }

        return converted?.ToString() ?? text;
    }

    // A note read and converted, with the bytes it was read from, waiting for its save.
    private sealed record Pending(NoteInfo Note, EditableNote Opened, string Converted, int Changed, byte[] Original);

    // The note read and converted; null when it has no line to change (or is gone; skip false) or can't be converted
    // (skip true: too large, unreadable, not strict UTF-8 or changed since the read).
    private static Pending? ReadNote(NoteStore store, NoteInfo note, Converter convert, out bool skip)
    {
        skip = false;
        try
        {
            EditableNote opened = store.ReadForEdit(note);
            string converted = convert(opened.Text, out int changed);
            if (changed == 0)
            {
                return null;
            }

            byte[]? original = StrictUtf8Original(note, opened);
            if (original is null)
            {
                // Not strict UTF-8 (an invalid byte, a UTF-16/32 note) or changed since the read: a save would change
                // more than the box characters.
                skip = true;
                return null;
            }

            return new Pending(note, opened, converted, changed, original);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Too large (FileTooLargeException) or unreadable.
            skip = true;
            return null;
        }
    }

    // The number of lines changed in the note; 0 when it is gone; -1 when it was skipped.
    private static int SaveNote(NoteStore store, NoteHistory history, Pending item, Action<string>? beforeSave)
    {
        try
        {
            beforeSave?.Invoke(item.Note.Name);
            return store.SaveIfUnchanged(item.Opened, item.Converted, out _, history) switch
            {
                NoteSaveResult.Saved => item.Changed,
                NoteSaveResult.Missing => 0,
                _ => -1,
            };
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The write or the history failed.
            return -1;
        }
    }

    // Copies the original bytes of every pending note to <root>/.migrations/<backupName>/<note path relative to root>
    // (folders and files private; an existing copy, left by an earlier run that failed, is deleted and written anew).
    // False when any copy fails or a folder or file on the way is a link (a copy must never be written outside the data
    // folder). The copy is created new (CreateNew never follows a link put in its place). Then, before any note byte
    // is written, the open copy's real path, read from its handle by realPaths (the desktop's native reader; only the
    // desktop runs a backup), must be the expected one below the data folder's real path, so a folder on the way
    // swapped for a link (and maybe back) around the open fails the backup, and the empty file it made there is
    // removed again by handle. A copy lives only as long as its note: TodoBackupCopies removes it when the desktop
    // deletes or seals the note and moves it with a rename or move (#602).
    private static bool Backup(
        string root, string backupName, IReadOnlyList<Pending> pending, RealPathReader realPaths,
        Action<string>? beforeOpen, Action<string>? afterOpen)
    {
        string folder = Path.Combine(root, FolderName, backupName);
        try
        {
            string realRoot = realPaths.Folder(root);
            foreach (Pending item in pending)
            {
                string relative = Path.GetRelativePath(root, item.Note.Path);
                if (Path.IsPathRooted(relative) || relative.StartsWith("..", StringComparison.Ordinal))
                {
                    return false;
                }

                string target = Path.Combine(folder, relative);
                if (HasLink(root, target))
                {
                    return false;
                }

                PrivateFile.CreateFolder(Path.GetDirectoryName(target)!);
                File.Delete(target);
                beforeOpen?.Invoke(target);
                // Shared for delete only, so the desktop can remove a stray copy through its folder's handle on
                // Windows.
                using FileStream copy = PrivateFile.OpenNew(target, FileShare.Delete);
                afterOpen?.Invoke(target);
                string actual = realPaths.File(copy.SafeFileHandle);
                if (!RealPathReader.Same(actual, realRoot, Path.Combine(FolderName, backupName, relative)))
                {
                    RemoveStray(realPaths, copy, actual);
                    return false;
                }

                copy.Write(item.Original);
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException)
        {
            return false;
        }
    }

    // Deletes the empty file the backup created at a place it must not write to (at its real path, read from its
    // handle): it is unlinked through its folder's handle while still open, and only when that entry is still this
    // file. Best effort: the backup has failed either way.
    private static void RemoveStray(RealPathReader realPaths, FileStream copy, string path)
    {
        try
        {
            realPaths.RemoveCreated(copy.SafeFileHandle, path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort: the backup has failed either way.
        }
    }

    // True when path or a folder between root and it is a link (also a dangling one). Also the link walk of
    // TodoBackupCopies, which removes or moves these copies (#602).
    internal static bool HasLink(string root, string path)
    {
        string current = path;
        while (current.Length > root.Length)
        {
            if (new FileInfo(current).LinkTarget is not null)
            {
                return true;
            }

            current = Path.GetDirectoryName(current)!;
        }

        return false;
    }

    // The note's bytes when they are still the ones opened was read from and are strict UTF-8 (an optional UTF-8 BOM,
    // then no invalid byte), so decoding and the save's UTF-8 encoding give back every byte but the changed ones;
    // otherwise null.
    private static byte[]? StrictUtf8Original(NoteInfo note, EditableNote opened)
    {
        byte[] raw = BoundedFile.Read(note.Path, NoteStore.MaxEditBytes);
        return SameStrictUtf8(raw, opened) ? raw : null;
    }

    // True when the note's bytes are still the ones opened was read from and are strict UTF-8 (an optional UTF-8 BOM,
    // then no invalid byte), so decoding and the save's UTF-8 encoding give back every byte but the changed ones.
    private static bool SameStrictUtf8(byte[] raw, EditableNote opened)
    {
        if (EditableNote.Hash(raw) != opened.Version)
        {
            return false;
        }

        ReadOnlySpan<byte> body = raw.AsSpan();
        if (body.StartsWith(Utf8Bom))
        {
            body = body[Utf8Bom.Length..];
        }

        try
        {
            StrictUtf8.GetCharCount(body);
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }

    // The record of the run; a failed write leaves no record, so the next start runs again (and finds nothing left).
    private static void WriteRecord(
        string root, string record, string recordName, DateTime utc, int lines, int notes, int skipped)
    {
        string body = string.Create(
            CultureInfo.InvariantCulture,
            $"{recordName}\nconverted: {utc.ToUniversalTime():yyyy-MM-ddTHH:mm:ssZ}\nlines: {lines}\nnotes: {notes}\nskipped: {skipped}\n");
        try
        {
            PrivateFile.CreateFolder(Path.Combine(root, FolderName));
            PrivateFile.Write(record, Encoding.UTF8.GetBytes(body));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Another run wrote it first, or the folder can't be written.
        }
    }
}
