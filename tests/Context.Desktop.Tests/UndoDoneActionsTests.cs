namespace Context.Tests;

// 1077: DesktopActions.UndoDone takes back what one Done wrote, in the todo store or the note and in the done log.
public sealed class UndoDoneActionsTests : IDisposable
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private readonly DesktopFixture data = new();

    public void Dispose() => data.Dispose();

    private string DonePath => Path.Combine(data.Root, "done.md");

    private SortedDictionary<string, string> Files() =>
        FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName);

    private async Task<DoneUndo> DoneStored(TodoRepeat? repeat = null)
    {
        data.AddTodo("Send report", DesktopFixture.Today, repeat);
        TodoItem todo = Assert.Single((await data.RefreshAsync()).Todos);
        ActionResult result = await data.Actions!.CompleteTodo(todo);
        Assert.Equal(ActionKind.Done, result.Kind);
        return Assert.IsType<DoneUndo>(result.Undo);
    }

    private async Task<DoneUndo> DoneNote()
    {
        data.WriteNote("Meeting", "# Meeting\n- GNOW call Anna\n");
        NoteTodo todo = Assert.Single((await data.RefreshAsync()).NoteTodos);
        ActionResult result = await data.Actions!.CompleteNoteTodo(todo);
        Assert.Equal(ActionKind.Done, result.Kind);
        return Assert.IsType<DoneUndo>(result.Undo);
    }

    // AC-1, AC-2, AC-4, AC-7: a repeating stored todo: todo, next todo and log line are as before, and the snapshot
    // follows.
    [Fact]
    public async Task UndoDone_Stored_TakesEverythingBack()
    {
        data.WriteNote("done", "# done\n- 2026-10-01 earlier\n");
        data.AddTodo("Send report", DesktopFixture.Today, TodoRepeat.Daily);
        TodoItem before = Assert.Single((await data.RefreshAsync()).Todos);
        DoneUndo undo = Assert.IsType<DoneUndo>((await data.Actions!.CompleteTodo(before)).Undo);
        Assert.Contains("Send report", File.ReadAllText(DonePath), StringComparison.Ordinal);

        ActionResult result = await data.Actions.UndoDone(undo);

        Assert.Equal((ActionKind.Done, "Send report", false, false), (result.Kind, result.Text, result.NextTodoStayed, result.DoneLogLineStayed));
        Assert.Equal([before], data.Todos!.List().ToArray());
        Assert.Empty(data.Todos.ListDone());
        Assert.Equal("# done\n- 2026-10-01 earlier\n", File.ReadAllText(DonePath));
        Assert.Equal([before], data.State!.Snapshot!.Todos.ToArray());
        Assert.Equal(nameof(DoneUndo), undo.ToString());
    }

    // AC-2, AC-7: a next todo started meanwhile stays and the result says so.
    [Fact]
    public async Task UndoDone_NextStarted_Stays()
    {
        DoneUndo undo = await DoneStored(TodoRepeat.Daily);
        TodoItem next = Assert.Single(data.Todos!.List());
        Assert.Equal(ActionKind.Done, (await data.Actions!.SetTodoActive(next, true)).Kind);

        ActionResult result = await data.Actions.UndoDone(undo);

        Assert.Equal((ActionKind.Done, true, false), (result.Kind, result.NextTodoStayed, result.DoneLogLineStayed));
        Assert.Equal(2, data.Todos.List().Count);
    }

    // AC-3, AC-4: a note todo gets its GNOW back, the log line goes, and the last closed tasks forget the note.
    [Fact]
    public async Task UndoDone_Note_TakesEverythingBack()
    {
        DoneUndo undo = await DoneNote();
        Assert.True(Assert.Single((await data.State!.LastClosed()).Tasks).FromNote);

        ActionResult result = await data.Actions!.UndoDone(undo);

        Assert.Equal((ActionKind.Done, "call Anna", false), (result.Kind, result.Text, result.DoneLogLineStayed));
        Assert.Equal("# Meeting\n- GNOW call Anna\n", File.ReadAllText(Path.Combine(data.Root, "Meeting.md")));
        Assert.Equal("# done\n", File.ReadAllText(DonePath));
        Assert.Empty((await data.State.LastClosed()).Tasks);

        // The same line written by hand later opens the done log, not the note.
        data.WriteNote("done", "# done\n- 2026-10-29 call Anna\n");
        Assert.False(Assert.Single((await data.State.LastClosed()).Tasks).FromNote);
    }

    // AC-4, AC-9: a log line that is no longer the last one stays; the todo is open again.
    [Fact]
    public async Task UndoDone_LogLineNotLast_Stays()
    {
        DoneUndo undo = await DoneStored();
        File.AppendAllText(DonePath, "- 2026-10-29 mine\n");
        string log = File.ReadAllText(DonePath);

        ActionResult result = await data.Actions!.UndoDone(undo);

        Assert.Equal((ActionKind.Done, true), (result.Kind, result.DoneLogLineStayed));
        Assert.Equal(["Send report"], data.Todos!.List().Select(t => t.Text).ToArray());
        Assert.Equal(log, File.ReadAllText(DonePath));
    }

    // AC-9: a Done that added no log line leaves the log alone, even when its last line reads the same.
    [Fact]
    public async Task UndoDone_DoneWithoutLogLine_LogUntouched()
    {
        data.WriteNote("done", "# done\n");
        data.AddTodo("Send report", DesktopFixture.Today);
        TodoItem todo = Assert.Single((await data.RefreshAsync()).Todos);
        int calls = 0;
        data.Actions!.BeforeDoneLogSave = () => File.AppendAllText(DonePath, $"- theirs {calls++}\n");
        ActionResult done = await data.Actions.CompleteTodo(todo);
        data.Actions.BeforeDoneLogSave = null;
        Assert.Equal(ActionReason.DoneLogLeft, done.Reason);
        File.AppendAllText(DonePath, DoneLog.Line(DesktopFixture.Today, "Send report", DesktopFixture.Today) + "\n");
        string log = File.ReadAllText(DonePath);

        ActionResult result = await data.Actions.UndoDone(done.Undo!);

        Assert.Equal((ActionKind.Done, false), (result.Kind, result.DoneLogLineStayed));
        Assert.Equal(log, File.ReadAllText(DonePath));
        Assert.Single(data.Todos!.List());
    }

    // AC-8: a stored todo that is no longer as the Done left it: refused, nothing written, the log neither.
    [Fact]
    public async Task UndoDone_StoredGone_RefusedUnchanged()
    {
        DoneUndo undo = await DoneStored();
        data.WriteFile(TodoStore.FileName, "[]");
        SortedDictionary<string, string> files = Files();

        ActionResult result = await data.Actions!.UndoDone(undo);

        Assert.Equal(
            (ActionKind.Refused, ActionReason.Changed, "The todo list changed. Nothing was undone."),
            (result.Kind, result.Reason, result.Text));
        Assert.Equal(files, Files());
    }

    // AC-8: the same for a note todo whose line changed or whose note is gone.
    [Theory]
    [InlineData(false, "The todo's line in Meeting changed. Nothing was undone.")]
    [InlineData(true, "Meeting no longer exists. Nothing was undone.")]
    public async Task UndoDone_NoteChangedOrGone_RefusedUnchanged(bool gone, string text)
    {
        DoneUndo undo = await DoneNote();
        if (gone)
        {
            File.Delete(Path.Combine(data.Root, "Meeting.md"));
        }
        else
        {
            data.WriteNote("Meeting", "# Meeting\n- GDONE call Bob\n");
        }

        SortedDictionary<string, string> files = Files();

        ActionResult result = await data.Actions!.UndoDone(undo);

        Assert.Equal(
            (ActionKind.Refused, gone ? ActionReason.Missing : ActionReason.Changed, text), (result.Kind, result.Reason, result.Text));
        Assert.Equal(files, Files());
    }

    // AC-9: an unreadable todos.json fails, and the undo works once the file is back.
    [Fact]
    public async Task UndoDone_Unreadable_FailedThenWorks()
    {
        DoneUndo undo = await DoneStored();
        string good = File.ReadAllText(Path.Combine(data.Root, TodoStore.FileName));
        data.WriteFile(TodoStore.FileName, "[ {");
        string log = File.ReadAllText(DonePath);

        ActionResult failed = await data.Actions!.UndoDone(undo);

        Assert.Equal((ActionKind.Failed, DesktopActions.TodosUnreadableUndoText), (failed.Kind, failed.Text));
        Assert.Equal(log, File.ReadAllText(DonePath));
        data.WriteFile(TodoStore.FileName, good);
        Assert.Equal(ActionKind.Done, (await data.Actions.UndoDone(undo)).Kind);
        Assert.Equal("# done\n", File.ReadAllText(DonePath));
    }

    // AC-9: while another write runs the undo is refused as busy and writes nothing.
    [Fact]
    public async Task UndoDone_Busy_Refused()
    {
        DoneUndo undo = await DoneStored();
        data.AddTodo("Other", DesktopFixture.Today);
        using ManualResetEventSlim entered = new ManualResetEventSlim();
        using ManualResetEventSlim release = new ManualResetEventSlim();
        data.Actions!.BeforeWrite = () =>
        {
            entered.Set();
            release.Wait(Wait);
        };
        Task<ActionResult> other = data.Actions.CompleteTodo(Assert.Single(data.Todos!.List()));
        Assert.True(entered.Wait(Wait));

        ActionResult busy = await data.Actions.UndoDone(undo);
        release.Set();
        await other;

        Assert.Equal((ActionKind.Refused, ActionReason.Busy, DesktopActions.BusyText), (busy.Kind, busy.Reason, busy.Text));
        Assert.Empty(data.Todos.List());
    }
}
