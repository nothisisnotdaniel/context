using System.Text;

namespace Context.Tests;

// 201: ticking a todo inside a note (AC-6, AC-7) and the merged order of todos.json and note todos (AC-4).
public sealed class NoteTodoTests : IDisposable
{
    private static readonly byte[] Bom = [0xEF, 0xBB, 0xBF];
    private static readonly DateTime Created = new(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly string root = Path.Combine(Path.GetTempPath(), "context-notetodo-" + Guid.NewGuid().ToString("N"));
    private readonly NoteStore store;
    private readonly TagIndex index;

    public NoteTodoTests()
    {
        Directory.CreateDirectory(root);
        store = new NoteStore(root);
        index = new TagIndex(root);
    }

    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private string PathOf(string name) => Path.Combine(root, name + ".md");

    private void Write(string name, byte[] bytes) => File.WriteAllBytes(PathOf(name), bytes);

    private static byte[] Utf8(string text, bool bom = false) =>
        bom ? [.. Bom, .. Encoding.UTF8.GetBytes(text)] : Encoding.UTF8.GetBytes(text);

    private NoteTodo Only() => Assert.Single(NoteTodos.Load(store, index));

    // AC-6, 602 AC-3: only the line's "GLATER" becomes "GDONE"; CRLF, BOM and every other byte stay.
    [Fact]
    public void Complete_UnchangedLine_TicksOnlyItsBox_KeepingCrlfAndBom()
    {
        Write("Meeting", Utf8("# Meeting\r\n\r\n  - GLATER call Anna { } due:2026-11-20\r\nend { }\r\n", bom: true));
        NoteTodo todo = Only();

        Assert.Equal(NoteTodoResult.Done, NoteTodos.Complete(store, todo));

        Assert.Equal(
            Utf8("# Meeting\r\n\r\n  - GDONE call Anna { } due:2026-11-20\r\nend { }\r\n", bom: true),
            File.ReadAllBytes(PathOf("Meeting")));
        Assert.Empty(NoteTodos.Load(store, index));
    }

    // AC-6: a later line of several is the one ticked.
    [Fact]
    public void Complete_PicksTheIndexedLine_AmongEqualOnes()
    {
        Write("Meeting", Utf8("- GLATER same\n- GLATER same\n"));
        NoteTodo second = NoteTodos.Load(store, index)[1];

        Assert.Equal(NoteTodoResult.Done, NoteTodos.Complete(store, second));

        Assert.Equal(Utf8("- GLATER same\n- GDONE same\n"), File.ReadAllBytes(PathOf("Meeting")));
    }

    // AC-7: an edited, moved or already ticked line writes nothing.
    [Theory]
    [InlineData("- GLATER call Anna today\n")]
    [InlineData("intro\n- GLATER call Anna\n")]
    [InlineData("- GDONE call Anna\n")]
    [InlineData("```\n- GLATER call Anna\n```\n")]
    [InlineData("")]
    public void Complete_ChangedLine_WritesNothing(string now)
    {
        Write("Meeting", Utf8("- GLATER call Anna\n"));
        NoteTodo todo = Only();
        Write("Meeting", Utf8(now));

        Assert.Equal(NoteTodoResult.Changed, NoteTodos.Complete(store, todo));

        Assert.Equal(Utf8(now), File.ReadAllBytes(PathOf("Meeting")));
    }

    // AC-7: a note that is gone (or now only differs in case) is Missing.
    [Fact]
    public void Complete_MissingNote_IsMissing()
    {
        Write("Meeting", Utf8("- GLATER call Anna\n"));
        NoteTodo todo = Only();
        File.Delete(PathOf("Meeting"));

        Assert.Equal(NoteTodoResult.Missing, NoteTodos.Complete(store, todo));
        Assert.Equal(
            NoteTodoResult.Missing, NoteTodos.Complete(store, new NoteTodo("meeting", 1, "call Anna", null, "- GLATER call Anna")));
        Assert.False(File.Exists(PathOf("Meeting")));
    }

    // AC-6: the file changing between the read and the save gives Changed, and the other writer's bytes stay.
    [Fact]
    public void Complete_FileChangedBeforeSave_IsChanged()
    {
        Write("Meeting", Utf8("- GLATER call Anna\n"));
        NoteTodo todo = Only();
        byte[] other = Utf8("- GLATER call Anna\nmore\n");

        NoteTodoResult result = NoteTodos.Complete(store, todo, null, () => Write("Meeting", other));

        Assert.Equal(NoteTodoResult.Changed, result);
        Assert.Equal(other, File.ReadAllBytes(PathOf("Meeting")));
    }

    // AC-7: a note that can't be read is Failed, never an exception.
    [Fact]
    public void Complete_UnreadableNote_IsFailed()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        Write("Meeting", Utf8("- GLATER call Anna\n"));
        NoteTodo todo = Only();
        File.SetUnixFileMode(PathOf("Meeting"), UnixFileMode.None);
        try
        {
            Assert.Equal(NoteTodoResult.Failed, NoteTodos.Complete(store, todo));
        }
        finally
        {
            File.SetUnixFileMode(PathOf("Meeting"), UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    // 329 AC-2: a note with a checkbox and a todo lists only the "GLATER" todo.
    [Fact]
    public void Load_CheckboxAndTodo_ListsOnlyTheTodo()
    {
        Write("Meeting", Utf8("- LATER a\n- GLATER b\n"));

        NoteTodo todo = Only();

        Assert.Equal(("b", 2), (todo.Text, todo.Line));
    }

    // 329 AC-3: ticking writes "GDONE", keeps CRLF and BOM, and the old bytes become a history version.
    [Fact]
    public void Complete_WithHistory_WritesBraceX_KeepsOldBytesAsVersion()
    {
        byte[] before = Utf8("# Meeting\r\n- LATER keep\r\n- GLATER call Anna\r\n", bom: true);
        Write("Meeting", before);
        NoteTodo todo = Only();
        NoteHistory history = new NoteHistory(store, () => Created);

        Assert.Equal(NoteTodoResult.Done, NoteTodos.Complete(store, todo, history));

        Assert.Equal(Utf8("# Meeting\r\n- LATER keep\r\n- GDONE call Anna\r\n", bom: true), File.ReadAllBytes(PathOf("Meeting")));
        NoteInfo note = store.List().Single(n => n.Name == "Meeting");
        NoteVersion version = Assert.Single(history.Versions(note));
        Assert.True(history.TryRead(note, version.Id, out byte[]? kept));
        Assert.Equal(before, kept);
    }

    // AC-4: by due date; stored todos first on a date; note todos by name ignoring case, then ordinal, then line;
    // undated note todos last.
    [Fact]
    public void Merge_OrdersByDue_StoredFirst_ThenNoteAndLine_UndatedLast()
    {
        DateOnly d1 = new(2026, 11, 1);
        DateOnly d2 = new(2026, 11, 2);
        DateOnly d3 = new(2026, 11, 3);
        TodoItem[] stored =
        [
            new(Guid.NewGuid(), "s1", d1, Created),
            new(Guid.NewGuid(), "s2a", d2, Created),
            new(Guid.NewGuid(), "s2b", d2, Created),
            new(Guid.NewGuid(), "s3", d3, Created),
        ];
        NoteTodo[] notes =
        [
            new("beta", 1, "n-undated-beta", null, "r"),
            new("b", 9, "n2-b9", d2, "r"),
            new("B", 3, "n2-B3", d2, "r"),
            new("a", 5, "n2-a5", d2, "r"),
            new("a", 2, "n2-a2", d2, "r"),
            new("Alpha", 1, "n-undated-Alpha", null, "r"),
            new("z", 1, "n0", new DateOnly(2026, 10, 30), "r"),
            new("z", 2, "n4", new DateOnly(2026, 11, 4), "r"),
        ];

        IReadOnlyList<TodoEntry> merged = NoteTodos.Merge(stored, notes);

        Assert.Equal(
            ["n0", "s1", "s2a", "s2b", "n2-a2", "n2-a5", "n2-B3", "n2-b9", "s3", "n4", "n-undated-Alpha", "n-undated-beta"],
            merged.Select(e => e.Text));
        Assert.Same(stored[0], merged[1].Stored);
        Assert.Null(merged[1].Note);
        Assert.Same(notes[6], merged[0].Note);
        Assert.Null(merged[0].Stored);
        Assert.Null(merged[^1].Due);
    }

    [Fact]
    public void Merge_EmptyLists_IsEmpty()
    {
        Assert.Empty(NoteTodos.Merge([], []));
    }

    // AC-11: the picker's rules over the merged list.
    [Fact]
    public void PickEntry_PicksNoteTodosByText()
    {
        TodoEntry[] entries =
        [
            new(new TodoItem(Guid.NewGuid(), "Buy milk", new DateOnly(2026, 11, 1), Created)),
            new(new NoteTodo("Meeting", 2, "call Anna", null, "- GLATER call Anna")),
            new(new NoteTodo("Meeting", 3, "call Anna back", null, "- GLATER call Anna back")),
        ];

        TodoPick equal = TodoPicker.PickEntry(entries, "CALL ANNA");
        TodoPick only = TodoPicker.PickEntry(entries, "back");
        TodoPick several = TodoPicker.PickEntry(entries, "a");

        Assert.Same(entries[1], equal.Entry);
        Assert.Null(equal.Todo);
        Assert.Same(entries[2], only.Entry);
        Assert.Null(several.Entry);
        Assert.Equal(2, several.Matches);
        Assert.Same(entries[0].Stored, TodoPicker.PickEntry(entries, "milk").Todo);
    }

    // A missing data folder has no note todos and is not created.
    [Fact]
    public void Load_MissingFolder_EmptyAndNotCreated()
    {
        string missing = Path.Combine(root, "missing");

        Assert.Empty(NoteTodos.Load(new NoteStore(missing), new TagIndex(missing)));
        Assert.False(Directory.Exists(missing));
    }

    // 578 ------------------------------------------------------------------------------------------

    private const string Report = "Send report";

    private static readonly DateTime Edited = new(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private int edits;

    private static Appointment Weekly(int day) =>
        new("Weekly", null, new DateTime(2026, 12, day, 9, 0, 0), new DateTime(2026, 12, day, 9, 30, 0), false, null);

    private string NestedPath(string name) => Path.Combine([root, .. name.Split('/')]) + ".md";

    // Writes a note under subfolders (missing parent notes written as "# <title>") and gives it a write time of its
    // own, so the index sees it.
    private void WriteNested(string name, string text)
    {
        string[] parts = name.Split('/');
        for (int i = 1; i < parts.Length; i++)
        {
            string parent = NestedPath(string.Join('/', parts.Take(i)));
            if (!File.Exists(parent))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(parent)!);
                File.WriteAllBytes(parent, Utf8("# " + parts[i - 1] + "\n"));
            }
        }

        string path = NestedPath(name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, Utf8(text));
        edits++;
        File.SetLastWriteTimeUtc(path, Edited.AddMinutes(edits));
    }

    private void EditNested(string name, string from, string to)
    {
        string text = File.ReadAllText(NestedPath(name));
        Assert.Contains(from, text, StringComparison.Ordinal);
        WriteNested(name, text.Replace(from, to, StringComparison.Ordinal));
    }

    // Weekly 2026-12-01 with the todo, then the 12-08 and 12-15 occurrences created by the carry-over.
    private void ThreeOccurrences()
    {
        WriteNested("Meetings", "# Meetings\n");
        WriteNested("Meetings/Weekly", "# Weekly\n");
        WriteNested("Meetings/Weekly/2026-12-01", "# 2026-12-01\n\n- GLATER Send report due:2026-12-20\n");
        Assert.Equal(MeetingNoteKind.Created, MeetingNote.Ensure(store, Weekly(8)).Kind);
        Assert.Equal(MeetingNoteKind.Created, MeetingNote.Ensure(store, Weekly(15)).Kind);
        Assert.Contains("- GLATER Send report due:2026-12-20", File.ReadAllText(NestedPath("Meetings/Weekly/2026-12-15")));
    }

    private List<NoteTodo> Named(string text) => NoteTodos.Load(store, index).Where(t => t.Text == text).ToList();

    // 578 AC-1: a todo carried into two later occurrences shows once, from the latest, with its due date.
    [Fact]
    public void Load_CarriedTodo_ShowsOnceFromLatestOccurrence()
    {
        ThreeOccurrences();

        NoteTodo todo = Assert.Single(NoteTodos.Load(store, index));

        Assert.Equal(("Meetings/Weekly/2026-12-15", Report, new DateOnly(2026, 12, 20)), (todo.Note, todo.Text, todo.Due));
    }

    // 578 AC-2: ticking the one todo leaves none with that text; the older notes are not written.
    [Fact]
    public void Complete_CarriedTodo_HidesEveryCopy_OldNotesUnchanged()
    {
        ThreeOccurrences();
        byte[] first = File.ReadAllBytes(NestedPath("Meetings/Weekly/2026-12-01"));
        byte[] second = File.ReadAllBytes(NestedPath("Meetings/Weekly/2026-12-08"));
        NoteTodo todo = Assert.Single(Named(Report));

        Assert.Equal(NoteTodoResult.Done, NoteTodos.Complete(store, todo));

        Assert.Empty(Named(Report));
        Assert.Equal(first, File.ReadAllBytes(NestedPath("Meetings/Weekly/2026-12-01")));
        Assert.Equal(second, File.ReadAllBytes(NestedPath("Meetings/Weekly/2026-12-08")));
    }

    // 578 AC-3: ticking the line by hand in the latest occurrence ("GDONE") hides every copy.
    [Theory]
    [InlineData("GDONE")]
    public void Load_TickedInLatestFile_ShowsNone(string box)
    {
        ThreeOccurrences();
        Assert.Single(Named(Report));

        EditNested("Meetings/Weekly/2026-12-15", "- GLATER Send report", "- " + box + " Send report");

        Assert.Empty(Named(Report));
    }

    // 578 AC-3: ticking it only in an older occurrence leaves the latest one shown, once.
    [Fact]
    public void Load_TickedInOlderFile_LatestStillShownOnce()
    {
        ThreeOccurrences();
        EditNested("Meetings/Weekly/2026-12-08", "- GLATER Send report", "- GDONE Send report");

        NoteTodo todo = Assert.Single(Named(Report));

        Assert.Equal("Meetings/Weekly/2026-12-15", todo.Note);
    }

    // 578 AC-4: deleting the copy from the latest occurrence brings back the previous occurrence's todo, once.
    [Fact]
    public void Load_CopyDeletedFromLatest_PreviousShowsAgain()
    {
        ThreeOccurrences();
        EditNested("Meetings/Weekly/2026-12-15", "- GLATER Send report due:2026-12-20\n", string.Empty);

        NoteTodo todo = Assert.Single(Named(Report));

        Assert.Equal("Meetings/Weekly/2026-12-08", todo.Note);
    }

    // 578 AC-5: daily notes, different pages, a non-date subpage, an edited text and two lines in one note are never
    // filtered.
    [Fact]
    public void Load_NotCarriedCopies_EveryLineKept()
    {
        WriteNested("2026-12-01", "- GLATER Send report\n");
        WriteNested("2026-12-08", "- GLATER Send report\n");
        WriteNested("Meetings/A/2026-12-01", "- GLATER Send report\n");
        WriteNested("Meetings/B/2026-12-08", "- GLATER Send report\n");
        WriteNested("Meetings/A/Notes", "- GLATER Send report\n");
        WriteNested("Meetings/C/2026-12-01", "- GLATER Send report\n");
        WriteNested("Meetings/C/2026-12-08", "- GLATER Send reports\n");
        WriteNested("Meetings/D/2026-12-08", "- GLATER Send report\n- GLATER Send report\n");

        List<string> found = NoteTodos.Load(store, index)
            .Select(t => t.Note + ":" + t.Line + ":" + t.Text)
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.Equal(
            [
                "2026-12-01:1:Send report",
                "2026-12-08:1:Send report",
                "Meetings/A/2026-12-01:1:Send report",
                "Meetings/A/Notes:1:Send report",
                "Meetings/B/2026-12-08:1:Send report",
                "Meetings/C/2026-12-01:1:Send report",
                "Meetings/C/2026-12-08:1:Send reports",
                "Meetings/D/2026-12-08:1:Send report",
                "Meetings/D/2026-12-08:2:Send report",
            ],
            found);
    }

    // 578 AC-6: a differing due date alone still counts as the same todo; the latest line's date is shown.
    [Fact]
    public void Load_DifferentDueOnly_SameTodo_LatestDue()
    {
        WriteNested("Meetings/Weekly/2026-12-01", "- GLATER Send report due:2026-12-20\n");
        WriteNested("Meetings/Weekly/2026-12-08", "- GLATER Send   report due:2026-12-30\n");

        NoteTodo todo = Assert.Single(NoteTodos.Load(store, index));

        Assert.Equal(("Meetings/Weekly/2026-12-08", new DateOnly(2026, 12, 30)), (todo.Note, todo.Due));
    }

    // 578 AC-10: the person page and the board, which read the index's note todos, show the carried todo once.
    [Fact]
    public void PersonAndBoard_CarriedTodo_ShownOnce()
    {
        WriteNested("Meetings", "# Meetings\n");
        WriteNested("Meetings/Weekly", "# Weekly\n");
        WriteNested("Meetings/Weekly/2026-12-01", "- GLATER Send report to @[Anna] #launch\n");
        MeetingNote.Ensure(store, Weekly(8));
        MeetingNote.Ensure(store, Weekly(15));

        PersonView person = PersonView.Build(index, store, new CalendarStore(root, TimeZoneInfo.Utc), null, "Anna");
        BoardView board = BoardView.Build(store, index, new BoardSetting("launch", ["todo", "done"]));

        NoteTodo mentioned = Assert.Single(person.NoteTodos);
        Assert.Equal("Meetings/Weekly/2026-12-15", mentioned.Note);
        BoardCard card = Assert.Single(board.Columns.SelectMany(c => c.Cards), c => c.Todo is not null);
        Assert.Equal("Meetings/Weekly/2026-12-15", card.Note);
    }

    private static NoteTodo Open(string note, string text, int line = 1) => new(note, line, text, null, "- GLATER " + text);

    private static string[] Kept(IReadOnlyList<NoteTodo> open, params (string Note, string Text)[] done) =>
        NoteTodos.DropCarriedCopies(open, done).Select(t => t.Note + ":" + t.Line).ToArray();

    // 578 AC-6: the page compares ignoring case, the text ordinally.
    [Fact]
    public void DropCarriedCopies_PageIgnoresCase_TextOrdinal()
    {
        NoteTodo old = Open("Meetings/Weekly/2026-12-01", "Send report");

        Assert.Equal(
            ["Meetings/weekly/2026-12-08:1"],
            Kept([old, Open("Meetings/weekly/2026-12-08", "Send report")]));
        Assert.Equal(
            ["Meetings/Weekly/2026-12-01:1", "Meetings/Weekly/2026-12-08:1"],
            Kept([old, Open("Meetings/Weekly/2026-12-08", "send report")]));
    }

    // 578: a later done copy hides the open one; an earlier done copy or one in another page does not; order is kept.
    [Fact]
    public void DropCarriedCopies_DoneCopies_OnlyLaterSamePage()
    {
        NoteTodo a = Open("P/2026-12-08", "a");
        NoteTodo b = Open("P/2026-12-08", "b", 2);
        NoteTodo c = Open("Plain", "a");

        Assert.Equal(
            ["P/2026-12-08:2", "Plain:1"],
            Kept([a, b, c], ("p/2026-12-15", "a"), ("P/2026-12-01", "b"), ("Q/2026-12-15", "b"), ("2026-12-20", "b")));
    }

    // 578: no occurrence: an empty page, a date title that is no real date or has other characters, a plain note.
    [Theory]
    [InlineData("/2026-12-15")]
    [InlineData("P/2026-02-30")]
    [InlineData("P/2026-12-1x")]
    [InlineData("P/2026-12-150")]
    [InlineData("P/Agenda")]
    [InlineData("2026-12-15")]
    public void DropCarriedCopies_NoOccurrence_NeverHides(string later)
    {
        Assert.Equal(
            ["P/2026-12-01:1", later + ":1"],
            Kept([Open("P/2026-12-01", "a"), Open(later, "a")], (later, "a")));
    }

    // 675 AC-6: equal values with distinct but equal child lists are equal with equal hashes; other children are not.
    [Fact]
    public void NoteTodo_Equality_ComparesChildrenElementWise()
    {
        DateOnly due = new(2026, 12, 1);
        NoteTodo first = new("N", 1, "a", due, "- GLATER a", [new NoteTodoChild(1, "b"), new NoteTodoChild(2, "c")]);
        NoteTodo second = new("N", 1, "a", due, "- GLATER a", [new NoteTodoChild(1, "b"), new NoteTodoChild(2, "c")]);
        NoteTodo otherText = new("N", 1, "a", due, "- GLATER a", [new NoteTodoChild(1, "b"), new NoteTodoChild(2, "x")]);
        NoteTodo otherDepth = new("N", 1, "a", due, "- GLATER a", [new NoteTodoChild(1, "b"), new NoteTodoChild(1, "c")]);
        NoteTodo none = new("N", 1, "a", due, "- GLATER a");

        Assert.True(first.Equals(second));
        Assert.True(first == second);
        Assert.Equal(first.GetHashCode(), second.GetHashCode());
        Assert.NotEqual(first, otherText);
        Assert.NotEqual(first, otherDepth);
        Assert.NotEqual(first, none);
        Assert.Empty(none.Children);
        Assert.Equal(none, new NoteTodo("N", 1, "a", due, "- GLATER a", []));
    }

    // 675 AC-6: two loads of the same index give equal todos with their children.
    [Fact]
    public void Load_Twice_TodosWithChildrenEqual()
    {
        Write("N", Utf8("- GLATER a\n  - b\n"));

        NoteTodo first = Only();
        NoteTodo second = Only();

        Assert.Single(first.Children);
        Assert.Equal(first, second);
        Assert.Equal(first.GetHashCode(), second.GetHashCode());
    }

    // 1077 AC-3, AC-8: undoing a tick gives back the note's exact bytes, with the marker it had.
    [Theory]
    [InlineData("# Meeting\n- GLATER call Anna\n", false)]
    [InlineData("# Meeting\r\n  - GNOW call Anna GDONE due:2026-11-20\r\nend\r\n", false)]
    [InlineData("- GLATER call Anna", true)]
    [InlineData("a\r\n- GNOW call Anna\r\n", true)]
    public void Reopen_AfterComplete_RestoresTheBytes(string text, bool bom)
    {
        byte[] before = Utf8(text, bom);
        Write("Meeting", before);
        NoteTodo todo = Only();
        Assert.Equal(NoteTodoResult.Done, NoteTodos.Complete(store, todo));
        Assert.NotEqual(before, File.ReadAllBytes(PathOf("Meeting")));

        Assert.Equal(NoteTodoResult.Done, NoteTodos.Reopen(store, todo));

        Assert.Equal(before, File.ReadAllBytes(PathOf("Meeting")));
    }

    // 1077 AC-8: an edited, shifted, fenced or still open line is Changed and nothing is written.
    [Theory]
    [InlineData("- GDONE call Anna today\n")]
    [InlineData("intro\n- GDONE call Anna\n")]
    [InlineData("- GLATER call Anna\n")]
    [InlineData("")]
    public void Reopen_LineNotAsTicked_ChangedAndUntouched(string text)
    {
        Write("Meeting", Utf8("- GLATER call Anna\n"));
        NoteTodo todo = Only();
        Write("Meeting", Utf8(text));

        Assert.Equal(NoteTodoResult.Changed, NoteTodos.Reopen(store, todo));

        Assert.Equal(Utf8(text), File.ReadAllBytes(PathOf("Meeting")));
    }

    // 1077 AC-8: the ticked line inside a fence is not the todo's line.
    [Fact]
    public void Reopen_FencedLine_Changed()
    {
        Write("Meeting", Utf8("intro\n- GLATER call Anna\n"));
        NoteTodo todo = Only();
        byte[] fenced = Utf8("```\n- GDONE call Anna\n```\n");
        Write("Meeting", fenced);

        Assert.Equal(NoteTodoResult.Changed, NoteTodos.Reopen(store, todo));

        Assert.Equal(fenced, File.ReadAllBytes(PathOf("Meeting")));
    }

    // 1077 AC-8: a gone note is Missing; a change between the read and the save is Changed and stays.
    [Fact]
    public void Reopen_NoteGoneOrChangedMeanwhile_WritesNothing()
    {
        Write("Meeting", Utf8("- GLATER call Anna\n"));
        NoteTodo todo = Only();
        Assert.Equal(NoteTodoResult.Done, NoteTodos.Complete(store, todo));
        byte[] other = Utf8("- GDONE call Anna\nmore text\n");

        Assert.Equal(NoteTodoResult.Changed, NoteTodos.Reopen(store, todo, null, () => Write("Meeting", other)));
        Assert.Equal(other, File.ReadAllBytes(PathOf("Meeting")));

        File.Delete(PathOf("Meeting"));
        Assert.Equal(NoteTodoResult.Missing, NoteTodos.Reopen(store, todo));
        Assert.False(File.Exists(PathOf("Meeting")));
    }
}
