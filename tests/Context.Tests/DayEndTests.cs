namespace Context.Tests;

// 171: the day's end in the daily note; 632: it only moves due todos.
public sealed class DayEndTests : IDisposable
{
    private static readonly DateOnly Day = new(2026, 11, 14);
    private static readonly DateOnly Next = new(2026, 11, 15);
    private const string SealedFixture = "{\"v\":1,\"text\":\"c2VhbGVk\"}";

    private const string NewDayNote =
        "# 2026-11-14\n\n## Appointments\n- No appointments.\n\n## Todos\n- Nothing due.\n";

    private readonly string parent;
    private readonly string root;
    private DateTime clock = new(2026, 11, 1, 9, 0, 0, DateTimeKind.Utc);

    public DayEndTests()
    {
        parent = Path.Combine(Path.GetTempPath(), "context-dayend-" + Guid.NewGuid().ToString("N"));
        root = Path.Combine(parent, "Context");
    }

    public void Dispose()
    {
        if (Directory.Exists(parent))
        {
            Directory.Delete(parent, recursive: true);
        }
    }

    private TodoStore Todos() => new(root, () => clock = clock.AddMinutes(1));

    private NoteStore Notes() => new(root);

    private string SettingsPath => Path.Combine(root, SettingsStore.FileName);

    private DayEnd Make() => new(Notes(), Todos(), new CalendarStore(root, IcsParserTests.Zone), null);

    private void WriteNote(string name, string text)
    {
        string path = Path.Combine(root, name + ".md");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private void Seal(string name)
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, name + NoteStore.SensitiveExtension), SealedFixture);
    }

    private string Note(DateOnly day) => File.ReadAllText(Path.Combine(root, DailyNote.NameFor(day) + ".md"));

    private bool NoteExists(DateOnly day) => File.Exists(Path.Combine(root, DailyNote.NameFor(day) + ".md"));

    // AC-5 and AC-6: the moved todos in both notes; D+1's note is created after the move; done and later todos stay.
    [Fact]
    public void MoveTodos_ListsMovedTodosInBothNotes()
    {
        TodoStore todos = Todos();
        TodoItem late = todos.Add("Late\nline", new DateOnly(2026, 11, 10));
        TodoItem due = todos.Add("Due", Day);
        TodoItem later = todos.Add("Later", new DateOnly(2026, 11, 16));
        TodoItem done = todos.Add("Done", Day);
        todos.Complete(done);
        WriteNote("2026-11-14", "# 2026-11-14\n\n## Worked\n- Absent (sick).\n\n## Notes\nkeep\n");

        DayEndResult result = Make().MoveTodos(Day);

        Assert.Equal(DayEndKind.Done, result.Kind);
        Assert.Equal([late.Id, due.Id], result.Moved.Select(t => t.Id));
        Assert.Equal(Next, result.To);
        Assert.Equal(
            "# 2026-11-14\n\n## Worked\n- Absent (sick).\n\n## Moved to tomorrow\n- Late line\n- Due\n\n## Notes\nkeep\n",
            Note(Day));
        Assert.Equal(
            "# 2026-11-15\n- ## Appointments\n  - No appointments.\n- ## Todos\n  - Late line\n  - Due\n" +
            "- ## Moved from 2026-11-14\n  - Late line\n  - Due\n",
            Note(Next));
        Assert.Equal(new DateOnly(2026, 11, 16), todos.List().Single(t => t.Id == later.Id).Due);
        Assert.Equal(Day, todos.ListDone().Single().Due);

        // A second run moves nothing and keeps the lists.
        string here = Note(Day);
        string there = Note(Next);
        DayEndResult again = Make().MoveTodos(Day);
        Assert.Empty(again.Moved);
        Assert.False(again.Changed);
        Assert.Equal(here, Note(Day));
        Assert.Equal(there, Note(Next));
    }

    // AC-5 and AC-6: existing sections get the new lines at their end; the rest is unchanged byte for byte.
    [Fact]
    public void MoveTodos_ExistingSections_AppendAtTheirEnd()
    {
        Todos().Add("Second", Day);
        WriteNote("2026-11-14", "# 2026-11-14\r\n## Moved to tomorrow\r\n- First\r\n\r\n## Later\r\nx\r\n");
        WriteNote("2026-11-15", "# 2026-11-15\n## Moved from 2026-11-14\n- First\n## Moved from 2026-11-13\n- Old\n");

        Make().MoveTodos(Day);

        Assert.Equal(
            "# 2026-11-14\r\n## Moved to tomorrow\r\n- First\r\n- Second\r\n\r\n## Later\r\nx\r\n",
            File.ReadAllText(Path.Combine(root, "2026-11-14.md")));
        Assert.Equal(
            "# 2026-11-15\n## Moved from 2026-11-14\n- First\n- Second\n## Moved from 2026-11-13\n- Old\n",
            Note(Next));
    }

    // AC-5: without a Worked section the moved list goes at the end; a Worked section at the very end is followed.
    [Fact]
    public void MoveTodos_NoWorkedSection_AppendsAtTheEnd()
    {
        Todos().Add("Task", Day);
        WriteNote("2026-11-14", "# 2026-11-14\nnotes");

        Make().MoveTodos(Day);

        Assert.Equal("# 2026-11-14\nnotes\n\n## Moved to tomorrow\n- Task\n", Note(Day));

        Todos().Add("Other", Day);
        WriteNote("2026-11-14", "# 2026-11-14\n## Worked\n- Absent (sick).");
        Make().MoveTodos(Day);
        Assert.Equal("# 2026-11-14\n## Worked\n- Absent (sick).\n\n## Moved to tomorrow\n- Other\n", Note(Day));
    }

    // AC-6: nothing due writes no list and creates neither note.
    [Fact]
    public void MoveTodos_NothingDue_WritesNothing()
    {
        Todos().Add("Later", new DateOnly(2026, 11, 20));
        SortedDictionary<string, string> before = FileSnapshot.Take(root);

        DayEndResult result = Make().MoveTodos(Day);

        Assert.Equal(DayEndKind.Done, result.Kind);
        Assert.False(result.Changed);
        Assert.Equal(before, FileSnapshot.Take(root));
    }

    // AC-7: a sensitive D: nothing is read or written (notes, todos.json, settings.json).
    [Fact]
    public void Sensitive_Day_ReadsAndWritesNothing()
    {
        Todos().Add("Task", Day);
        Seal("2026-11-14");
        File.WriteAllText(SettingsPath, "broken");
        File.WriteAllText(Path.Combine(root, TodoStore.FileName), "also broken");
        SortedDictionary<string, string> before = FileSnapshot.Take(root);

        DayEndResult closed = Make().CloseDay(Day);
        DayEndResult moved = Make().MoveTodos(Day);

        Assert.Equal(DayEndKind.Sensitive, closed.Kind);
        Assert.Equal("2026-11-14", closed.Name);
        Assert.Equal(DayEndKind.Sensitive, moved.Kind);
        Assert.Equal(before, FileSnapshot.Take(root));
    }

    // AC-7: a sensitive D+1: no todo moves, no list, neither note written.
    [Fact]
    public void Sensitive_NextDay_MovesNothing()
    {
        Todos().Add("Task", Day);
        Seal("2026-11-15");
        string todosBefore = File.ReadAllText(Path.Combine(root, TodoStore.FileName));

        DayEndResult result = Make().CloseDay(Day);

        Assert.Equal(DayEndKind.Sensitive, result.Kind);
        Assert.Equal("2026-11-15", result.Name);
        Assert.Empty(result.Moved);
        Assert.False(NoteExists(Day));
        Assert.Equal(todosBefore, File.ReadAllText(Path.Combine(root, TodoStore.FileName)));
        Assert.False(NoteExists(Next));
        Assert.Equal(SealedFixture, File.ReadAllText(Path.Combine(root, "2026-11-15.ctxs")));
    }

    // AC-7: an unreadable todos.json moves nothing and writes nothing; the file is left alone.
    [Fact]
    public void TodosUnreadable_WritesNothing()
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, TodoStore.FileName), "not json");

        DayEndResult result = Make().CloseDay(Day);

        Assert.Equal(DayEndKind.TodosUnreadable, result.Kind);
        Assert.Equal("not json", File.ReadAllText(Path.Combine(root, TodoStore.FileName)));
        Assert.False(NoteExists(Day));
        Assert.False(NoteExists(Next));
    }

    // AC-7: a note that can't be written.
    [Fact]
    public void WriteFailed_NamesTheNote()
    {
        Todos().Add("Task", Day);
        WriteNote("2026-11-14", "# 2026-11-14\n" + new string('x', (int)NoteStore.MaxEditBytes - 20));

        DayEndResult result = Make().CloseDay(Day);

        Assert.Equal(DayEndKind.WriteFailed, result.Kind);
        Assert.Equal("2026-11-14", result.Name);
    }

    // 614 AC-11: a todos.json another writer keeps locked is a failed write, not an unreadable file.
    [Fact]
    public void MoveTodos_TodosLocked_WriteFailed()
    {
        Todos().Add("Due", Day);
        byte[] before = File.ReadAllBytes(Path.Combine(root, TodoStore.FileName));
        TodoStore todos = new TodoStore(root, () => clock) { WaitForLock = _ => { } };
        DayEnd dayEnd = new DayEnd(Notes(), todos, new CalendarStore(root, IcsParserTests.Zone), null);

        DayEndResult result;
        using (FileStream held = PrivateFile.OpenLock(todos.LockPath))
        {
            result = dayEnd.MoveTodos(Day);
        }

        Assert.Equal(DayEndKind.WriteFailed, result.Kind);
        Assert.Equal(TodoStore.FileName, result.Name);
        Assert.Empty(result.Moved);
        Assert.Equal(before, File.ReadAllBytes(Path.Combine(root, TodoStore.FileName)));
        Assert.False(NoteExists(Next));
    }

    // 632 AC-6: CloseDay only moves todos; it writes no Worked section and never touches settings.json.
    [Fact]
    public void CloseDay_OnlyMovesTodos()
    {
        Todos().Add("Task", Day);

        DayEndResult result = Make().CloseDay(Day);

        Assert.Equal(DayEndKind.Done, result.Kind);
        Assert.Equal("2026-11-14", result.Name);
        Assert.Single(result.Moved);
        Assert.EndsWith("- ## Moved to tomorrow\n  - Task\n", Note(Day), StringComparison.Ordinal);
        Assert.DoesNotContain("Worked", Note(Day), StringComparison.Ordinal);
        Assert.EndsWith("\n- ## Moved from 2026-11-14\n  - Task\n", Note(Next), StringComparison.Ordinal);
        Assert.DoesNotContain("Worked", Note(Next), StringComparison.Ordinal);
        Assert.False(File.Exists(SettingsPath));
    }

    // Job 584 AC-15: the form of a daily note's text.
    [Theory]
    [InlineData("# 2026-11-14\n- ## Appointments\n  - x\n", true)]
    [InlineData("# 2026-11-14\n\n- a\n\n  more\n", true)]
    [InlineData("- a\n- b\n", true)]
    [InlineData("# 2026-11-14\n", false)]
    [InlineData("# 2026-11-14\n\n\n", false)]
    [InlineData("", false)]
    [InlineData(NewDayNote, false)]
    [InlineData("# 2026-11-14\n- a\ntext\n", false)]
    [InlineData("# 2026-11-14\n- a\n * b\n", false)]
    [InlineData("# 2026-11-14\r\n- a\r\n  - b\r\n", true)]
    public void DailyForm_BulletOnlyWhenEveryLineIsInTheList(string text, bool bullet)
    {
        Assert.Equal(bullet ? DailyNoteForm.Bullet : DailyNoteForm.Prose, DayEnd.DailyForm(text));
    }

    // Job 584 AC-15: a prose daily note (one written before job 584) gets prose sections, byte for byte as before.
    [Fact]
    public void CloseDay_ProseNote_KeepsTheProseForm()
    {
        Todos().Add("Task", Day);
        WriteNote("2026-11-14", NewDayNote);
        WriteNote("2026-11-15", "# 2026-11-15\n\n## Todos\n- Task\n");

        Make().CloseDay(Day);

        Assert.Equal(NewDayNote + "\n## Moved to tomorrow\n- Task\n", Note(Day));
        Assert.Equal("# 2026-11-15\n\n## Todos\n- Task\n\n## Moved from 2026-11-14\n- Task\n", Note(Next));
    }

    // 632 AC-6: moved todos are added as children at the end of existing bullets in both notes; a new moved bullet
    // goes at the note's end, and an existing Worked bullet is kept byte for byte.
    [Fact]
    public void MoveTodos_BulletNotes_ChildrenOfTheirBullets()
    {
        Todos().Add("Second", Day);
        WriteNote("2026-11-14", "# 2026-11-14\n- ## Worked\n  - Absent (sick).\n- ## Notes\n  - keep\n");
        WriteNote("2026-11-15", "# 2026-11-15\n- ## Moved from 2026-11-14\n  - First\n- ## Later\n  - x\n");

        Make().MoveTodos(Day);

        Assert.Equal(
            "# 2026-11-14\n- ## Worked\n  - Absent (sick).\n- ## Notes\n  - keep\n- ## Moved to tomorrow\n  - Second\n",
            Note(Day));
        Assert.Equal("# 2026-11-15\n- ## Moved from 2026-11-14\n  - First\n  - Second\n- ## Later\n  - x\n", Note(Next));

        Todos().Add("Third", Day);
        Make().MoveTodos(Day);
        Assert.Equal(
            "# 2026-11-14\n- ## Worked\n  - Absent (sick).\n- ## Notes\n  - keep\n- ## Moved to tomorrow\n  - Second\n  - Third\n",
            Note(Day));
    }

    // Job 584 AC-16: the moved bullet goes at the end; D+1 created by the move is bullet form.
    [Fact]
    public void MoveTodos_BulletNoteWithoutWorked_AppendsAndCreatesBulletNextDay()
    {
        Todos().Add("Task", Day);
        WriteNote("2026-11-14", "# 2026-11-14\n- notes\n");

        Make().MoveTodos(Day);

        Assert.Equal("# 2026-11-14\n- notes\n- ## Moved to tomorrow\n  - Task\n", Note(Day));
        Assert.Equal(
            "# 2026-11-15\n- ## Appointments\n  - No appointments.\n- ## Todos\n  - Task\n- ## Moved from 2026-11-14\n  - Task\n",
            Note(Next));
        Assert.Contains("2026-11-15", new OutlineNotesStore(root).Read());
    }

    // 1181 AC-1: closing the day creates a missing D+1 note from the graph's template, filled for that day with the
    // injected clock's time; the day's own note exists, so no problem is named.
    [Fact]
    public void CloseDay_MissingNextNote_FromTemplate()
    {
        Todos().Add("Task", Day);
        WriteNote("2026-11-14", "# 2026-11-14\n");
        WriteNote(Path.Combine(NoteTemplates.FolderName, "day"), "template-for:: daily notes\n# {{date}} at {{time}}\n## Plan\n- {{todos}}\n");
        DayEnd dayEnd = new DayEnd(
            Notes(), Todos(), new CalendarStore(root, IcsParserTests.Zone), null, () => new DateTime(2026, 11, 14, 18, 30, 0));

        DayEndResult result = dayEnd.CloseDay(Day);

        Assert.Equal(DayEndKind.Done, result.Kind);
        Assert.Null(result.TemplateProblem);
        string next = Note(Next);
        Assert.StartsWith("# 2026-11-15 at 18:30\n## Plan\n", next, StringComparison.Ordinal);
        Assert.DoesNotContain("template-for", next, StringComparison.Ordinal);
        Assert.DoesNotContain("## Appointments", next, StringComparison.Ordinal);
        Assert.DoesNotContain("## Todos", next, StringComparison.Ordinal);
    }

    // 1181 AC-7: a day's end that creates both notes with a template problem names the day's note, once.
    [Fact]
    public void CloseDay_BothNotesCreated_ProblemNamesTheDaysNote()
    {
        Todos().Add("Task", Day);
        WriteNote(Path.Combine(NoteTemplates.FolderName, "a"), "template-for:: daily notes\n");
        WriteNote(Path.Combine(NoteTemplates.FolderName, "b"), "template-for:: daily notes\n");

        DayEndResult result = Make().CloseDay(Day);

        Assert.Equal(DayEndKind.Done, result.Kind);
        Assert.Equal(DailyTemplateKind.Several, result.TemplateProblem!.Kind);
        Assert.Equal(["a", "b"], result.TemplateProblem.Names);
        Assert.Equal("2026-11-14", result.TemplateProblem.Note);
        Assert.Contains("## Todos", Note(Next), StringComparison.Ordinal);
    }

    // 1181 AC-7: only the next day's note was created: its problem is the one named.
    [Fact]
    public void CloseDay_OnlyNextCreated_ProblemNamesTheNextNote()
    {
        Todos().Add("Task", Day);
        WriteNote("2026-11-14", "# 2026-11-14\n");
        WriteNote(Path.Combine(NoteTemplates.FolderName, "a"), "template-for:: weekly notes\n");

        DayEndResult result = Make().CloseDay(Day);

        Assert.Equal(DailyTemplateKind.UnknownValue, result.TemplateProblem!.Kind);
        Assert.Equal("2026-11-15", result.TemplateProblem.Note);
    }

    // 1181: the Standup item creates a missing day's note from the template too, and says so.
    [Fact]
    public void RefreshStandup_MissingNote_TemplateProblem()
    {
        WriteNote(Path.Combine(NoteTemplates.FolderName, "a"), "template-for:: daily notes\n");
        WriteNote(Path.Combine(NoteTemplates.FolderName, "b"), "template-for:: daily notes\n");

        DayEndResult result = Make().RefreshStandup(Day, IcsParserTests.Zone);

        Assert.Equal(DayEndKind.Done, result.Kind);
        Assert.Equal(DailyTemplateKind.Several, result.TemplateProblem!.Kind);
        Assert.Equal("2026-11-14", result.TemplateProblem.Note);
    }

    [Fact]
    public void Results_ToStringIsTheTypeName()
    {
        Assert.Equal(nameof(DayEndResult), new DayEndResult(DayEndKind.Done, "x", [], Day, false).ToString());
    }
}
