using System.Text;

namespace Context.Tests;

// 602 AC-4, AC-5, AC-6: the one-off move of the todo boxes to Logseq's keywords.
public sealed class TodoNotationMigrationTests : IDisposable
{
    private static readonly byte[] Bom = [0xEF, 0xBB, 0xBF];
    private static readonly DateTime Now = new(2026, 12, 11, 9, 0, 0, DateTimeKind.Utc);

    private readonly string root = Path.Combine(Path.GetTempPath(), "context-todologseq-" + Guid.NewGuid().ToString("N"));
    private readonly NoteStore store;
    private readonly NoteHistory history;

    public TodoNotationMigrationTests()
    {
        Directory.CreateDirectory(root);
        store = new NoteStore(root);
        history = new NoteHistory(store, () => Now);
    }

    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private string PathOf(string name, string extension = ".md") => Path.Combine(root, name + extension);

    private void Write(string name, byte[] bytes, string extension = ".md")
    {
        string path = PathOf(name, extension);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
    }

    private static byte[] Utf8(string text, bool bom = false) =>
        bom ? [.. Bom, .. Encoding.UTF8.GetBytes(text)] : Encoding.UTF8.GetBytes(text);

    private TodoMarkerConversionResult Run() => RunWithBackupHooks(null);

    // The copies the fake reader was asked to remove (by their real path).
    private readonly List<string> removed = [];

    // The path of the copy last opened, set by the after-open hook, so the fake reader can resolve it by name.
    private string? opened;

    // A stand-in for the desktop's native reader (Core has none): it resolves every link on the copy's path by name,
    // right after the open, and records the copies it is asked to remove (the desktop removes them by handle).
    private RealPathReader FakeReader() => new RealPathReader(
        ResolveFolder,
        _ => Path.Combine(ResolveFolder(Path.GetDirectoryName(opened!)!), Path.GetFileName(opened!)),
        (_, path) => removed.Add(path));

    // A reader that reports every copy at copy and removes nothing.
    private static RealPathReader FixedReader(string copy) =>
        new RealPathReader(folder => folder, _ => copy, (_, _) => { });

    // The folder's path with every link on the way replaced by its target.
    private static string ResolveFolder(string path)
    {
        string full = Path.GetFullPath(path);
        string current = Path.GetPathRoot(full)!;
        foreach (string part in full[current.Length..].Split(
            Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            string next = Path.Combine(current, part);
            string? link = new FileInfo(next).LinkTarget;
            current = link is null ? next : ResolveFolder(Path.GetFullPath(link, current));
        }

        return current;
    }

    private NoteInfo Note(string name) => store.List().Single(n => n.Name == name);

    // AC-4: only the box of each bullet line outside fences changes (topic lines included); CRLF, BOM, indent, fences,
    // "[>]" lines, numbered lists, shapes that are no box line and every other byte stay. The old bytes are a version.
    [Fact]
    public void Run_ConvertsOnlyBoxLines_KeepingEveryOtherByte()
    {
        string before = "# A\r\n- [ ] one due:2026-11-20\r\n\t  * [x] two\r\n+ [X] three\r\n- { } four\r\n- {x} five\r\n"
            + "- {X} six\r\n```\r\n- [ ] fenced\r\n```\r\n1. [ ] numbered\r\n- [ ] next: @[Ann] topic\r\n"
            + "- [x] next: @[Ann] done topic\r\n- [>] carried\r\n- [ ]x no\r\n-  [ ] two spaces\r\n- { } four [ ] boxes\r\nend";
        string after = "# A\r\n- LATER one due:2026-11-20\r\n\t  * DONE two\r\n+ DONE three\r\n- GLATER four\r\n"
            + "- GDONE five\r\n- GDONE six\r\n```\r\n- [ ] fenced\r\n```\r\n1. [ ] numbered\r\n- LATER next: @[Ann] topic\r\n"
            + "- DONE next: @[Ann] done topic\r\n- [>] carried\r\n- [ ]x no\r\n-  [ ] two spaces\r\n"
            + "- GLATER four [ ] boxes\r\nend";
        Write("A", Utf8(before, bom: true));
        Write("B", Utf8("- { } b\n"));
        Write("C", Utf8("no todos\n- GLATER already\n"));

        TodoMarkerConversionResult result = Run();

        Assert.True(result.Ran);
        Assert.Equal((10, 2), (result.Lines, result.Notes));
        Assert.Empty(result.Skipped);
        Assert.Equal(Utf8(after, bom: true), File.ReadAllBytes(PathOf("A")));
        Assert.Equal(Utf8("- GLATER b\n"), File.ReadAllBytes(PathOf("B")));
        Assert.Equal(Utf8("no todos\n- GLATER already\n"), File.ReadAllBytes(PathOf("C")));
        NoteVersion version = Assert.Single(history.Versions(Note("A")));
        Assert.True(history.TryRead(Note("A"), version.Id, out byte[]? kept));
        Assert.Equal(Utf8(before, bom: true), kept);
        Assert.Empty(history.Versions(Note("C")));
        Assert.Equal(
            ["Changed 10 todo line(s) in 2 note(s) to Logseq notation. Originals in .migrations/todo-logseq-backup/; "
                + "delete that folder once you're happy with the result."],
            TodoNotationMigration.Report(result, name => name));
    }

    // AC-4: a sensitive .ctxs note is never opened, so its bytes stay.
    [Fact]
    public void Run_SensitiveNote_BytesUnchanged()
    {
        byte[] sealedBytes = Utf8("- { } not plain text at all");
        Write("Secret", sealedBytes, ".ctxs");

        TodoMarkerConversionResult result = Run();

        Assert.Equal((true, 0, 0), (result.Ran, result.Lines, result.Notes));
        Assert.Equal(sealedBytes, File.ReadAllBytes(PathOf("Secret", ".ctxs")));
        Assert.Empty(TodoNotationMigration.Report(result, name => name));
    }

    // AC-5: the record is written through PrivateFile with the injected time; a second run reads and writes nothing.
    [Fact]
    public void Run_WritesRecord_SecondRunChangesNothing()
    {
        Write("A", Utf8("- { } one\n"));

        Assert.True(Run().Ran);

        string record = TodoNotationMigration.RecordPath(root);
        Assert.Equal(Path.Combine(root, ".migrations", "todo-logseq"), record);
        Assert.Equal(
            "todo-logseq\nconverted: 2026-12-11T09:00:00Z\nlines: 1\nnotes: 1\nskipped: 0\n",
            File.ReadAllText(record));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(record));
        }

        Write("A", Utf8("- GLATER one\n- [ ] later\n"));
        TodoMarkerConversionResult second = Run();

        Assert.Equal((false, 0, 0), (second.Ran, second.Lines, second.Notes));
        Assert.Equal(Utf8("- GLATER one\n- [ ] later\n"), File.ReadAllBytes(PathOf("A")));
        Assert.Empty(TodoNotationMigration.Report(second, name => name));
    }

    // AC-5: an existing record (a file or a folder) stops the run before any note is read; the braces record does not.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Run_RecordExists_NothingConverted(bool folder)
    {
        string record = TodoNotationMigration.RecordPath(root);
        Directory.CreateDirectory(Path.GetDirectoryName(record)!);
        File.WriteAllText(TodoMarkerConversion.RecordPath(root), "todo-braces\n");
        if (folder)
        {
            Directory.CreateDirectory(record);
        }
        else
        {
            File.WriteAllText(record, "x");
        }

        Write("A", Utf8("- { } one\n"));

        Assert.False(Run().Ran);
        Assert.Equal(Utf8("- { } one\n"), File.ReadAllBytes(PathOf("A")));
    }

    // AC-5: without a data folder nothing is read or written, and no folder is made.
    [Fact]
    public void Run_NoRoot_NothingWritten()
    {
        string missing = Path.Combine(root, "missing");
        NoteStore other = new NoteStore(missing);

        TodoMarkerConversionResult result = TodoNotationMigration.Run(
            other, new NoteHistory(other, () => Now), () => Now, FakeReader());

        Assert.False(result.Ran);
        Assert.False(Directory.Exists(missing));
    }

    // AC-5: a note over MaxNoteBytes is skipped and named; it keeps its bytes; the record is still written.
    [Fact]
    public void Run_TooLargeNote_SkippedAndNamed()
    {
        byte[] big = new byte[NoteStore.MaxNoteBytes + 1];
        Array.Fill(big, (byte)'a');
        Utf8("- { } one\n").CopyTo(big, 0);
        Write("Big", big);
        Write("Small", Utf8("- [ ] two\n"));

        TodoMarkerConversionResult result = Run();

        Assert.Equal(["Big"], result.Skipped);
        Assert.Equal(big, File.ReadAllBytes(PathOf("Big")));
        Assert.Equal(Utf8("- LATER two\n"), File.ReadAllBytes(PathOf("Small")));
        Assert.Equal(
            [
                "Changed 1 todo line(s) in 1 note(s) to Logseq notation. Originals in .migrations/todo-logseq-backup/; "
                    + "delete that folder once you're happy with the result.",
                "Can't convert the todos in Big.",
            ],
            TodoNotationMigration.Report(result, name => name));
        Assert.Contains("skipped: 1\n", File.ReadAllText(TodoNotationMigration.RecordPath(root)), StringComparison.Ordinal);
    }

    // AC-5: a note in a read-only folder (no write) and an unreadable note are skipped, named and unchanged.
    [Fact]
    public void Run_ReadOnlyAndUnreadableNotes_Skipped()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        Write("Locked", Utf8("parent page\n"));
        Write(Path.Combine("Locked", "Plan"), Utf8("- { } one\n"));
        Write("Hidden", Utf8("- { } two\n"));
        string locked = Path.Combine(root, "Locked");
        UnixFileMode mode = File.GetUnixFileMode(locked);
        File.SetUnixFileMode(PathOf(Path.Combine("Locked", "Plan")), UnixFileMode.UserRead);
        File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        File.SetUnixFileMode(PathOf("Hidden"), UnixFileMode.None);
        TodoMarkerConversionResult result;
        try
        {
            result = Run();
        }
        finally
        {
            File.SetUnixFileMode(locked, mode);
            File.SetUnixFileMode(PathOf(Path.Combine("Locked", "Plan")), UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.SetUnixFileMode(PathOf("Hidden"), UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        Assert.Equal(["Hidden", "Locked/Plan"], result.Skipped.Order(StringComparer.Ordinal));
        Assert.Equal(0, result.Lines);
        Assert.Equal(Utf8("- { } one\n"), File.ReadAllBytes(PathOf(Path.Combine("Locked", "Plan"))));
        Assert.Equal(Utf8("- { } two\n"), File.ReadAllBytes(PathOf("Hidden")));
        Assert.True(File.Exists(TodoNotationMigration.RecordPath(root)));
    }

    // AC-5: an edit between the read and the save wins: the note is not written and is named.
    [Fact]
    public void Run_EditInBetween_NotWritten_Skipped()
    {
        Write("A", Utf8("- { } one\n"));
        byte[] edited = Utf8("- { } one\nedited\n");

        TodoMarkerConversionResult result = TodoNotationMigration.Run(
            store, history, () => Now, FixedReader(Path.Combine(TodoNotationMigration.BackupPath(root), "A.md")),
            _ => Write("A", edited));

        Assert.Equal(["A"], result.Skipped);
        Assert.Equal(edited, File.ReadAllBytes(PathOf("A")));
        Assert.Empty(history.Versions(Note("A")));
    }

    // AC-5: a note with a box line that is not strict UTF-8 (an invalid byte, UTF-16 LE, UTF-32 LE with BOM) would
    // change beyond the box on save, so it is skipped, named and keeps its bytes. A note with no box line is not named.
    [Fact]
    public void Run_NotStrictUtf8_SkippedBytesUnchanged()
    {
        byte[] invalid = [.. Utf8("- { } one caf"), 0xE9, .. Utf8("\n")];
        byte[] utf16 = [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("- [ ] two\n")];
        byte[] utf32 = [.. Encoding.UTF32.GetPreamble(), .. Encoding.UTF32.GetBytes("- {x} three\n")];
        byte[] quiet = [.. Utf8("no todo caf"), 0xE9, .. Utf8("\n")];
        Write("Invalid", invalid);
        Write("Wide", utf16);
        Write("Wider", utf32);
        Write("Quiet", quiet);
        Write("Fine", Utf8("- [x] four\r\n", bom: true));

        TodoMarkerConversionResult result = Run();

        Assert.Equal(["Invalid", "Wide", "Wider"], result.Skipped.Order(StringComparer.Ordinal));
        Assert.Equal((1, 1), (result.Lines, result.Notes));
        Assert.Equal(invalid, File.ReadAllBytes(PathOf("Invalid")));
        Assert.Equal(utf16, File.ReadAllBytes(PathOf("Wide")));
        Assert.Equal(utf32, File.ReadAllBytes(PathOf("Wider")));
        Assert.Equal(quiet, File.ReadAllBytes(PathOf("Quiet")));
        Assert.Equal(Utf8("- DONE four\r\n", bom: true), File.ReadAllBytes(PathOf("Fine")));
        Assert.Empty(history.Versions(Note("Invalid")));
        Assert.Empty(history.Versions(Note("Wide")));
    }

    // AC-6: on a folder without either record, the braces conversion and then this one turn a pre-329 "- [ ]" todo
    // into "- GLATER" and "- [x]" into "- GDONE"; a topic line ends up "- LATER next:".
    [Fact]
    public void BracesThenLogseq_OldTodos_BecomeGlobalKeywords()
    {
        Write("A", Utf8("- [ ] a\n- [x] b\n- [ ] next: @[Ann] t\n"));

        TodoMarkerConversionResult braces = TodoMarkerConversion.Run(store, history, () => Now);
        TodoMarkerConversionResult logseq = Run();

        Assert.Equal((2, 3), (braces.Lines, logseq.Lines));
        Assert.Equal(Utf8("- GLATER a\n- GDONE b\n- LATER next: @[Ann] t\n"), File.ReadAllBytes(PathOf("A")));
        Assert.Equal(2, history.Versions(Note("A")).Count);
        Assert.Equal(["a"], NoteTodoParser.Parse(File.ReadAllText(PathOf("A"))).Select(t => t.Text));
    }

    // Round 2 (feedback 2): before any note changes, every note about to change is copied byte for byte to
    // .migrations/todo-logseq-backup/ under its relative path (a sub page included); a note without a box line, a
    // skipped note and a .ctxs note are not copied. The copies are private and no note list shows them.
    [Fact]
    public void Run_CopiesNotesAboutToChange_ByteForByte()
    {
        byte[] a = Utf8("# A\r\n- [ ] one\r\n- {x} two\r\n", bom: true);
        byte[] sub = Utf8("- { } sub\n");
        byte[] quiet = Utf8("no todos\n");
        byte[] invalid = [.. Utf8("- { } caf"), 0xE9, .. Utf8("\n")];
        byte[] secret = Utf8("- { } sealed");
        Write("A", a);
        Write(Path.Combine("A", "Sub"), sub);
        Write("Quiet", quiet);
        Write("Invalid", invalid);
        Write("Secret", secret, ".ctxs");

        TodoMarkerConversionResult result = Run();

        string backup = TodoNotationMigration.BackupPath(root);
        Assert.Equal(Path.Combine(root, ".migrations", "todo-logseq-backup"), backup);
        Assert.Equal((true, false, 3, 2), (result.Ran, result.BackupFailed, result.Lines, result.Notes));
        Assert.Equal(
            ["A.md", "A/Sub.md"],
            Directory.GetFiles(backup, "*", SearchOption.AllDirectories)
                .Select(path => Path.GetRelativePath(backup, path).Replace('\\', '/'))
                .Order(StringComparer.Ordinal));
        Assert.Equal(a, File.ReadAllBytes(Path.Combine(backup, "A.md")));
        Assert.Equal(sub, File.ReadAllBytes(Path.Combine(backup, "A", "Sub.md")));
        Assert.Equal(Utf8("# A\r\n- LATER one\r\n- GDONE two\r\n", bom: true), File.ReadAllBytes(PathOf("A")));
        Assert.Equal(["A", "A/Sub", "Invalid", "Quiet"], store.List().Select(n => n.Name).Order(StringComparer.Ordinal));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(backup, "A.md")));
            Assert.Equal(
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
                File.GetUnixFileMode(Path.Combine(backup, "A")));
        }
    }

    // Round 2 (feedback 2): when the backup folder can't be made (a file is in its place), no note changes, no
    // version and no record is written and the report says so; once the folder can be made the next start converts.
    [Fact]
    public void Run_BackupFails_NothingChanged_RetriedNextStart()
    {
        byte[] a = Utf8("- [ ] one\n");
        Write("A", a);
        string backup = TodoNotationMigration.BackupPath(root);
        Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
        File.WriteAllText(backup, "in the way");

        TodoMarkerConversionResult failed = Run();

        Assert.Equal((false, true, 0, 0), (failed.Ran, failed.BackupFailed, failed.Lines, failed.Notes));
        Assert.Equal(a, File.ReadAllBytes(PathOf("A")));
        Assert.Empty(history.Versions(Note("A")));
        Assert.False(File.Exists(TodoNotationMigration.RecordPath(root)));
        Assert.Equal([TodoNotationMigration.BackupFailedText], TodoNotationMigration.Report(failed, name => name));
        Assert.Equal(
            "Can't copy the notes to .migrations/todo-logseq-backup/, so no todo was changed to Logseq notation. "
            + "Context tries again on the next start.",
            TodoNotationMigration.BackupFailedText);

        File.Delete(backup);
        TodoMarkerConversionResult retried = Run();

        Assert.Equal((true, false, 1), (retried.Ran, retried.BackupFailed, retried.Lines));
        Assert.Equal(Utf8("- LATER one\n"), File.ReadAllBytes(PathOf("A")));
        Assert.Equal(a, File.ReadAllBytes(Path.Combine(backup, "A.md")));
        Assert.True(File.Exists(TodoNotationMigration.RecordPath(root)));
    }

    // Round 2 (feedback 2): a copy that fails after others succeeded (the second note's folder is a file) still
    // changes no note at all, also not the one whose copy was written.
    [Fact]
    public void Run_SecondCopyFails_NoNoteChanged()
    {
        byte[] a = Utf8("- [ ] one\n");
        byte[] sub = Utf8("- { } two\n");
        Write("A", a);
        Write("B", Utf8("parent\n"));
        Write(Path.Combine("B", "Sub"), sub);
        string backup = TodoNotationMigration.BackupPath(root);
        Directory.CreateDirectory(backup);
        File.WriteAllText(Path.Combine(backup, "B"), "in the way");

        TodoMarkerConversionResult result = Run();

        Assert.True(result.BackupFailed);
        Assert.Equal(a, File.ReadAllBytes(PathOf("A")));
        Assert.Equal(sub, File.ReadAllBytes(PathOf(Path.Combine("B", "Sub"))));
        Assert.Empty(history.Versions(Note("A")));
        Assert.False(File.Exists(TodoNotationMigration.RecordPath(root)));
    }

    // Round 2 (feedback 2): a backup folder that is a link counts as a failed copy, so nothing is written through it.
    [Fact]
    public void Run_BackupFolderIsLink_NothingWritten()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string outside = Path.Combine(root, "outside-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outside);
        string backup = TodoNotationMigration.BackupPath(root);
        Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
        Directory.CreateSymbolicLink(backup, outside);
        Write("A", Utf8("- [ ] one\n"));

        TodoMarkerConversionResult result = Run();

        Assert.True(result.BackupFailed);
        Assert.Empty(Directory.GetFileSystemEntries(outside));
        Assert.Equal(Utf8("- [ ] one\n"), File.ReadAllBytes(PathOf("A")));
        Assert.False(File.Exists(TodoNotationMigration.RecordPath(root)));
    }

    // PR #33 nit (review-security 2): a link put at the copy's path after the link check, before the open, is not
    // followed; the backup fails and nothing is written through it.
    [Fact]
    public void Run_CopyBecomesLinkBeforeOpen_NothingWrittenThroughIt()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string outside = Path.Combine(root, "outside-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outside);
        string victim = Path.Combine(outside, "victim");
        File.WriteAllText(victim, "keep");
        Write("A", Utf8("- [ ] one\n"));

        TodoMarkerConversionResult result = RunWithBackupHooks(target => File.CreateSymbolicLink(target, victim));

        Assert.True(result.BackupFailed);
        Assert.Equal("keep", File.ReadAllText(victim));
        Assert.Equal(Utf8("- [ ] one\n"), File.ReadAllBytes(PathOf("A")));
        Assert.False(File.Exists(TodoNotationMigration.RecordPath(root)));
    }

    // PR #33 nit (review-security 2): a backup folder swapped for a link after the link check, before the open, fails
    // the backup before any byte of the note is written outside the data folder, and the empty file made there is
    // handed to the reader for removal.
    [Fact]
    public void Run_BackupFolderBecomesLinkBeforeOpen_NoteBytesNotWritten()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string outside = Path.Combine(root, "outside-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outside);
        string backup = TodoNotationMigration.BackupPath(root);
        Write("A", Utf8("- [ ] one\n"));

        TodoMarkerConversionResult result = RunWithBackupHooks(_ =>
        {
            Directory.Delete(backup, recursive: true);
            Directory.CreateSymbolicLink(backup, outside);
        });

        Assert.True(result.BackupFailed);
        Assert.All(Directory.GetFiles(outside), f => Assert.Empty(File.ReadAllBytes(f)));
        Assert.Equal([Path.Combine(ResolveFolder(outside), "A.md")], removed);
        Assert.Equal(Utf8("- [ ] one\n"), File.ReadAllBytes(PathOf("A")));
        Assert.False(File.Exists(TodoNotationMigration.RecordPath(root)));
    }

    // #603 (in #602) AC-2: a parent folder of a copy (backup/B/, the parent of B/Sub.md) swapped for a link between the
    // link walk and the open fails the backup: the handle's real path is checked, no note byte lands outside, B/Sub.md
    // keeps its bytes and no record is written.
    [Fact]
    public void Run_CopyParentFolderBecomesLinkBeforeOpen_BackupFails()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string outside = Path.Combine(root, "outside-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outside);
        string parent = Path.Combine(TodoNotationMigration.BackupPath(root), "B");
        Write("B", Utf8("- [ ] parent\n"));
        Write(Path.Combine("B", "Sub"), Utf8("- [ ] sub\n"));

        TodoMarkerConversionResult result = RunWithBackupHooks(target =>
        {
            if (target == Path.Combine(parent, "Sub.md"))
            {
                Directory.Delete(parent, recursive: true);
                Directory.CreateSymbolicLink(parent, outside);
            }
        });

        Assert.True(result.BackupFailed);
        Assert.All(Directory.GetFiles(outside), f => Assert.Empty(File.ReadAllBytes(f)));
        Assert.Equal([Path.Combine(ResolveFolder(outside), "Sub.md")], removed);
        Assert.Equal(Utf8("- [ ] sub\n"), File.ReadAllBytes(PathOf(Path.Combine("B", "Sub"))));
        Assert.Equal(Utf8("- [ ] parent\n"), File.ReadAllBytes(PathOf("B")));
        Assert.False(File.Exists(TodoNotationMigration.RecordPath(root)));
    }

    // PR #33 round 9: Pending reads each note once, checking both converters on that one text.
    [Fact]
    public void Pending_NoOldLines_EachNoteReadOnce()
    {
        Write("A", Utf8("- GLATER a\n"));
        Write("B", Utf8("- LATER b\n"));
        Write("C", Utf8("plain\n"));
        List<string> reads = [];

        bool pending = TodoNotationMigration.Pending(store, reads.Add);

        Assert.False(pending);
        Assert.Equal(["A", "B", "C"], reads.Order(StringComparer.Ordinal));
    }

    // PR #33 round 9: the scan stops at the first note with a line either migration would change.
    [Fact]
    public void Pending_OldLines_StopsAtFirstHit()
    {
        Write("A", Utf8("- [ ] a\n"));
        Write("B", Utf8("- { } b\n"));
        Write("C", Utf8("- [x] c\n"));
        List<string> reads = [];

        bool pending = TodoNotationMigration.Pending(store, reads.Add);

        Assert.True(pending);
        Assert.Single(reads);
    }

    // PR #33 round 9: with only the braces record, a "{ }" line still counts (the Logseq check alone finds it); with
    // both records no note is listed or read.
    [Fact]
    public void Pending_Records_SkipTheirCheck_BothSkipTheScan()
    {
        Write("A", Utf8("- { } a\n"));
        string braces = TodoMarkerConversion.RecordPath(root);
        Directory.CreateDirectory(Path.GetDirectoryName(braces)!);
        File.WriteAllText(braces, "todo-braces\n");

        Assert.True(TodoNotationMigration.Pending(store));

        File.WriteAllText(TodoNotationMigration.RecordPath(root), "todo-logseq\n");
        List<string> reads = [];

        Assert.False(TodoNotationMigration.Pending(store, reads.Add));
        Assert.Empty(reads);
    }

    // PR #33 round 8: only the desktop has a real-path reader; without one the backup fails and nothing changes.
    [Fact]
    public void Run_NoRealPathReader_BackupFailsNothingChanged()
    {
        Write("A", Utf8("- [ ] one\n"));

        TodoMarkerConversionResult result = TodoMarkerConversion.Run(store, history, () => Now, null,
            TodoNotationMigration.RecordName, TodoNotation.Convert, TodoNotationMigration.BackupName);

        Assert.True(result.BackupFailed);
        Assert.False(Directory.Exists(TodoNotationMigration.BackupPath(root)));
        Assert.Equal(Utf8("- [ ] one\n"), File.ReadAllBytes(PathOf("A")));
        Assert.False(File.Exists(TodoNotationMigration.RecordPath(root)));
    }

    // PR #33 nit (pr-nits review-security 1): a reader that removes by handle gets the open copy and its real path,
    // and nothing is deleted by name.
    [Fact]
    public void Run_CopyRealPathElsewhere_RemovedByHandleNotByName()
    {
        string outside = Path.Combine(root, "outside-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outside);
        string stray = Path.Combine(outside, "A.md");
        File.WriteAllBytes(stray, []);
        Write("A", Utf8("- [ ] one\n"));
        List<(bool Open, string Path)> removed = [];
        RealPathReader elsewhere = new RealPathReader(
            folder => folder, _ => stray, (handle, path) => removed.Add((!handle.IsClosed, path)));

        TodoMarkerConversionResult result = TodoMarkerConversion.Run(store, history, () => Now, null,
            TodoNotationMigration.RecordName, TodoNotation.Convert, TodoNotationMigration.BackupName, elsewhere);

        Assert.True(result.BackupFailed);
        Assert.Equal([(true, stray)], removed);
        Assert.True(File.Exists(stray));
        Assert.Equal(Utf8("- [ ] one\n"), File.ReadAllBytes(PathOf("A")));
    }

    // The real path check passes for a copy where it belongs, so the note converts.
    [Fact]
    public void Run_CopyRealPathAsExpected_Converts()
    {
        Write("A", Utf8("- [ ] one\n"));
        string copy = Path.Combine(TodoNotationMigration.BackupPath(root), "A.md");
        RealPathReader same = FixedReader(copy);

        TodoMarkerConversionResult result = TodoMarkerConversion.Run(store, history, () => Now, null,
            TodoNotationMigration.RecordName, TodoNotation.Convert, TodoNotationMigration.BackupName, same);

        Assert.False(result.BackupFailed);
        Assert.Equal(Utf8("- [ ] one\n"), File.ReadAllBytes(copy));
        Assert.Equal(Utf8("- LATER one\n"), File.ReadAllBytes(PathOf("A")));
    }

    // An earlier copy left by a failed run is replaced by the note's current bytes.
    [Fact]
    public void Run_EarlierCopy_Replaced()
    {
        byte[] a = Utf8("- [ ] one\n");
        Write("A", a);
        string copy = Path.Combine(TodoNotationMigration.BackupPath(root), "A.md");
        Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
        File.WriteAllText(copy, "an older, longer copy of the note");

        TodoMarkerConversionResult result = Run();

        Assert.False(result.BackupFailed);
        Assert.Equal(a, File.ReadAllBytes(copy));
    }

    private TodoMarkerConversionResult RunWithBackupHooks(Action<string>? beforeBackupOpen) =>
        TodoMarkerConversion.Run(store, history, () => Now, null, TodoNotationMigration.RecordName,
            TodoNotation.Convert, TodoNotationMigration.BackupName, FakeReader(), beforeBackupOpen,
            target => opened = target);

    // AC-4: a carried "[>]" line stays byte for byte, also next to a converted line.
    [Theory]
    [InlineData("- [>] text", "- [>] text", 0)]
    [InlineData("  * [>] text\r\n", "  * [>] text\r\n", 0)]
    [InlineData("+ [>] a\n- [ ] b\n", "+ [>] a\n- LATER b\n", 1)]
    [InlineData("- [ ]\n- { }", "- LATER\n- GLATER", 2)]
    public void Convert_CarryLine_Unchanged(string text, string expected, int lines)
    {
        string converted = TodoNotation.Convert(text, out int changed);

        Assert.Equal(expected, converted);
        Assert.Equal(lines, changed);
    }
}
