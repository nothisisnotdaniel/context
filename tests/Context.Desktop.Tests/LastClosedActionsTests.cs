namespace Context.Tests;

// 683 AC-3: completing a todo through the actions, then reading DesktopState.LastClosed().
public sealed class LastClosedActionsTests : IDisposable
{
    private readonly DesktopFixture data = new();

    public void Dispose() => data.Dispose();

    private string DonePath => Path.Combine(data.Root, "done.md");

    // AC-3: a ticked note todo is listed first and opens its note at its line.
    [Fact]
    public async Task CompleteNoteTodo_ListedFirst_TargetsNoteAndLine()
    {
        data.WriteNote("done", "# done\n- 2026-10-01 earlier\n");
        data.WriteNote("Meeting", "# Meeting\n\nnotes\n- GLATER call Anna\n");
        NoteTodo todo = Assert.Single((await data.RefreshAsync()).NoteTodos);

        ActionResult result = await data.Actions!.CompleteNoteTodo(todo, new Confirmation());
        LastClosedView view = await data.State!.LastClosed();

        Assert.Equal((ActionKind.Done, ActionReason.None), (result.Kind, result.Reason));
        Assert.False(view.Unreadable);
        Assert.Equal(["call Anna", "earlier"], view.Tasks.Select(t => t.Text).ToArray());
        Assert.Equal(("Meeting", 4, true), (view.Tasks[0].Note, view.Tasks[0].Line, view.Tasks[0].FromNote));
        Assert.Equal((DoneLog.NoteName, 2, false), (view.Tasks[1].Note, view.Tasks[1].Line, view.Tasks[1].FromNote));
    }

    // AC-3: a done stored todo is listed first and opens done.md at its line there.
    [Fact]
    public async Task CompleteTodo_ListedFirst_TargetsDoneLogLine()
    {
        data.WriteNote("done", "# done\n- 2026-10-01 earlier\n");
        data.AddTodo("Send report", DesktopFixture.Today);
        DesktopSnapshot before = await data.RefreshAsync();

        ActionResult result = await data.Actions!.CompleteTodo(before.Todos[0], new Confirmation());
        LastClosedView view = await data.State!.LastClosed();

        Assert.Equal(ActionKind.Done, result.Kind);
        Assert.Equal("Send report", view.Tasks[0].Text);
        Assert.Equal((DoneLog.NoteName, 3, false), (view.Tasks[0].Note, view.Tasks[0].Line, view.Tasks[0].FromNote));
    }

    // AC-3: a refused (no confirmation) or changed completion records no source and adds nothing.
    [Fact]
    public async Task CompleteNoteTodo_RefusedOrChanged_RecordsNothing()
    {
        data.WriteNote("Meeting", "# Meeting\n- GLATER call Anna\n");
        NoteTodo todo = Assert.Single((await data.RefreshAsync()).NoteTodos);

        ActionResult refused = await data.Actions!.CompleteNoteTodo(todo, null);
        data.WriteNote("Meeting", "# Meeting\n- GLATER call Bob\n");
        ActionResult changed = await data.Actions.CompleteNoteTodo(todo, new Confirmation());

        Assert.Equal([ActionReason.NotConfirmed, ActionReason.Changed], new[] { refused.Reason, changed.Reason });
        Assert.Empty((await data.State!.LastClosed()).Tasks);

        // The log line written by hand later still targets the done log: no source was kept for it.
        data.WriteNote("done", "# done\n- 2026-10-29 call Anna\n");
        ClosedTask task = Assert.Single((await data.State.LastClosed()).Tasks);
        Assert.Equal((DoneLog.NoteName, 2, false), (task.Note, task.Line, task.FromNote));
    }

    // AC-3: a failed completion (the note is gone) records no source.
    [Fact]
    public async Task CompleteNoteTodo_NoteGone_RecordsNothing()
    {
        data.WriteNote("Meeting", "# Meeting\n- GLATER call Anna\n");
        NoteTodo todo = Assert.Single((await data.RefreshAsync()).NoteTodos);
        File.Delete(Path.Combine(data.Root, "Meeting.md"));

        ActionResult result = await data.Actions!.CompleteNoteTodo(todo, new Confirmation());

        Assert.NotEqual(ActionKind.Done, result.Kind);
        data.WriteNote("Meeting", "# Meeting\n- GDONE call Anna\n");
        data.WriteNote("done", "# done\n- 2026-10-29 call Anna\n");
        ClosedTask task = Assert.Single((await data.State!.LastClosed()).Tasks);
        Assert.False(task.FromNote);
    }

    // AC-3: when the done-log append fails the todo is still done, but no source is kept.
    [Fact]
    public async Task CompleteNoteTodo_DoneLogAppendFails_RecordsNothing()
    {
        data.WriteNote("Meeting", "# Meeting\n- GLATER call Anna\n");
        data.WriteNote("done", "# done\n");
        NoteTodo todo = Assert.Single((await data.RefreshAsync()).NoteTodos);
        int calls = 0;
        data.Actions!.BeforeDoneLogSave = () =>
        {
            calls++;
            File.AppendAllText(DonePath, $"- theirs {calls}\n");
        };

        ActionResult result = await data.Actions.CompleteNoteTodo(todo, new Confirmation());
        data.Actions.BeforeDoneLogSave = null;
        // The same line written later by someone else: without a source it opens the done log.
        File.AppendAllText(DonePath, "- 2026-10-29 call Anna\n");
        LastClosedView view = await data.State!.LastClosed();

        Assert.Equal((ActionKind.Done, ActionReason.DoneLogLeft), (result.Kind, result.Reason));
        ClosedTask task = view.Tasks[0];
        Assert.Equal(("call Anna", DoneLog.NoteName, false), (task.Text, task.Note, task.FromNote));
    }

    // Unreadable done log: an empty, unreadable view, never an exception.
    [Fact]
    public async Task LastClosed_DoneLogTooLarge_Unreadable()
    {
        Directory.CreateDirectory(data.Root);
        File.WriteAllText(DonePath, "# done\n" + new string('a', (int)NoteStore.MaxNoteBytes + 1) + "\n");
        await data.RefreshAsync();

        LastClosedView view = await data.State!.LastClosed();

        Assert.True(view.Unreadable);
        Assert.Empty(view.Tasks);
    }

    // The state keeps at most MaxClosedSources sources, newest first.
    [Fact]
    public async Task RecordClosedNote_KeepsNewestTwenty()
    {
        data.WriteNote("Plan", "x\n");
        DesktopState state = data.CreateState();
        for (int i = 0; i <= DesktopState.MaxClosedSources; i++)
        {
            state.RecordClosedNote(new ClosedNoteSource("Plan", 100 + i, DoneLog.Line(DesktopFixture.Today, $"t{i}", null)));
        }

        // 21 sources were recorded: t1 (one of the newest 20) is kept, t0 (the oldest) is dropped.
        data.WriteNote("done", "# done\n" + DoneLog.Line(DesktopFixture.Today, "t0", null) + "\n"
            + DoneLog.Line(DesktopFixture.Today, "t1", null) + "\n");
        LastClosedView view = await state.LastClosed();

        Assert.Equal(
            [("t1", "Plan", 101, true), ("t0", DoneLog.NoteName, 2, false)],
            view.Tasks.Select(t => (t.Text, t.Note, t.Line, t.FromNote)).ToArray());
    }
}
