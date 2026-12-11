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

    private TodoMarkerConversionResult Run() => TodoNotationMigration.Run(store, history, () => Now);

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
            ["Changed 10 todo line(s) in 2 note(s) to Logseq notation."],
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

        TodoMarkerConversionResult result = TodoNotationMigration.Run(other, new NoteHistory(other, () => Now), () => Now);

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
            ["Changed 1 todo line(s) in 1 note(s) to Logseq notation.", "Can't convert the todos in Big."],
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

        TodoMarkerConversionResult result = TodoNotationMigration.Run(store, history, () => Now, _ => Write("A", edited));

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
