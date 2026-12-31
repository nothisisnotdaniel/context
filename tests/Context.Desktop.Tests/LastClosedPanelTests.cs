using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace Context.Tests;

// 683 AC-4 to AC-6: the Last closed tasks panel through Main, with the page's editor mocked (EditorJs): every
// scrollToLine call is recorded.
public sealed class LastClosedPanelTests : IDisposable
{
    // The panel and the opened note load behind Task.Run; every wait passes this bounded timeout.
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private const string Sidebar = "aside.todos-region > .sidebar-panels";

    private readonly DesktopFixture data = new();

    public void Dispose() => data.Dispose();

    // AC-4: ticking a todo shows the panel right after the todos and before To review, with the todo's text; the open
    // note and page stay as they were.
    [Fact]
    public async Task Main_AfterComplete_PanelBetweenTodosAndReview()
    {
        data.WriteNote("Plan", "# Plan\nreview:2026-10-01\n");
        data.WriteNote("Meeting", "# Meeting\n\n- GLATER call Anna\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll($"{Sidebar} > section.to-review")), Wait);
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("li.note-todo")), Wait);
        Assert.Empty(cut.FindAll("section.last-closed"));
        int mounts = js.Calls("ContextEditor.mount").Count;

        await StaleClick.FireAsync(cut, () => cut.Find("li.note-todo input[type=checkbox]"), e => e.ChangeAsync(new ChangeEventArgs { Value = true }));

        cut.WaitForAssertion(() => Assert.Equal(["call Anna"], RowTexts(cut)), Wait);
        IElement panel = cut.Find($"{Sidebar} > section.last-closed");
        Assert.Equal("Last closed tasks", panel.GetAttribute("aria-label"));
        Assert.Equal("Last closed tasks", panel.QuerySelector("h3")!.TextContent);
        Assert.Equal("todos", panel.PreviousElementSibling!.ClassName);
        Assert.Equal("to-review", panel.NextElementSibling!.ClassName);
        IElement row = cut.Find("li.closed-task button.closed-open");
        Assert.Equal("button", row.GetAttribute("type"));
        Assert.Equal("call Anna — Meeting", row.GetAttribute("title"));
        Assert.Equal("Meeting", row.QuerySelector("span.grey.closed-where")!.TextContent);

        Assert.Equal("Plan", cut.Find(".note-title").TextContent);
        Assert.Equal(mounts, js.Calls("ContextEditor.mount").Count);
        Assert.Empty(js.LineJumps());
    }

    // 1158 AC-1: a todo ticked while the save of a just opened split still runs is done once that save goes on; it is not
    // refused as busy.
    [Fact]
    public async Task Tick_WhileSplitIsSaved_IsDone()
    {
        data.WriteNote("Plan", "# Plan\n");
        data.WriteNote("Beta", "# Beta\n");
        data.WriteNote("Meeting", "# Meeting\n\n- GLATER call Anna\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("li.note-todo")), Wait);
        await data.State!.ReloadsSettled().WaitAsync(Wait);
        using ManualResetEventSlim entered = new ManualResetEventSlim();
        using ManualResetEventSlim release = new ManualResetEventSlim();
        int writes = 0;
        data.Actions!.BeforeWrite = () =>
        {
            if (Interlocked.Increment(ref writes) == 1)
            {
                entered.Set();
                release.Wait(Wait);
            }
        };

        try
        {
            await StaleClick.ClickAsync(cut, ".top-bar button.split-open");
            cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".switcher-input")), Wait);
            await StaleClick.InputAsync(cut, ".switcher-input", new ChangeEventArgs { Value = "Beta" });
            await StaleClick.KeyDownAsync(cut, ".switcher-input", new KeyboardEventArgs { Key = "Enter" });
            Assert.True(entered.Wait(Wait));
            cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".note-pane").Count), Wait);
            await data.State.ReloadsSettled().WaitAsync(Wait);
            Assert.False(cut.Instance.SplitSaved);

            ChangeEventArgs ticked = new ChangeEventArgs { Value = true };
            Task tick = StaleClick.ChangeAsync(cut, "li.note-todo input[type=checkbox]", ticked);
            // The dispatcher runs its work in order, so after this empty call the tick has reached its action.
            await cut.InvokeAsync(() => { });
            Assert.NotEqual(DesktopActions.BusyText, data.StatusBar.Shown.Message.Text);
            Assert.False(tick.IsCompleted);
            release.Set();
            await tick.WaitAsync(Wait);
        }
        finally
        {
            release.Set();
        }

        cut.WaitForAssertion(() => Assert.Equal(["call Anna"], RowTexts(cut)), Wait);
        cut.WaitForAssertion(
            () => Assert.StartsWith("Done: ", cut.Find("p.main-status").TextContent, StringComparison.Ordinal),
            Wait);
        Assert.Equal("# Meeting\n\n- GDONE call Anna\n", File.ReadAllText(Path.Combine(data.Root, "Meeting.md")));
        Assert.Single(
            File.ReadAllLines(Path.Combine(data.Root, "done.md")),
            l => l.Contains("call Anna", StringComparison.Ordinal));
        cut.WaitForAssertion(() => Assert.True(cut.Instance.SplitSaved), Wait);
        Assert.Equal(new SplitLayout("Plan", "Beta", 50), data.State.SplitSetting());
    }

    // AC-4, AC-6: with no done log the panel renders nothing and To review still follows the todos.
    [Fact]
    public async Task Main_NoDoneLog_PanelHidden()
    {
        data.WriteNote("Plan", "review:2026-10-01\n");
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll($"{Sidebar} > section.to-review")), Wait);
        await data.State!.ReloadsSettled().WaitAsync(Wait);
        await cut.InvokeAsync(() => { });

        Assert.Empty(cut.FindAll("section.last-closed"));
        Assert.Equal("todos", cut.Find($"{Sidebar} > section.to-review").PreviousElementSibling!.ClassName);
    }

    // AC-6: a done log with no entries renders nothing either.
    [Fact]
    public async Task Main_DoneLogWithoutEntries_PanelHidden()
    {
        data.WriteNote("done", "# done\n\nnot an entry\n");
        data.AddTodo("Send report", DesktopFixture.Today);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("li.todo")), Wait);
        await data.State!.ReloadsSettled().WaitAsync(Wait);
        await cut.InvokeAsync(() => { });

        Assert.Empty(cut.FindAll("section.last-closed"));
    }

    // AC-5: clicking a note todo's row opens its note, and the editor jumps to the todo's line.
    [Fact]
    public async Task Click_NoteTodoRow_OpensNoteAtLine()
    {
        data.WriteNote("Plan", "# Plan\n");
        data.WriteNote("Meeting", "# Meeting\n\nnotes\n- GLATER call Anna\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        NoteTodo todo = Assert.Single(data.State!.Snapshot!.NoteTodos);
        Assert.Equal(ActionKind.Done, (await data.Actions!.CompleteNoteTodo(todo)).Kind);
        cut.WaitForAssertion(() => Assert.Equal(["call Anna"], RowTexts(cut)), Wait);
        int mounts = js.Calls("ContextEditor.mount").Count;

        await StaleClick.ClickAsync(cut, "li.closed-task button.closed-open");

        WaitForNote(cut, js, mounts, "Meeting");
        cut.WaitForAssertion(() => Assert.Equal([4], js.LineJumps()), Wait);
    }

    // AC-5: clicking a stored todo's row opens the done log at the entry's line.
    [Fact]
    public async Task Click_StoredTodoRow_OpensDoneLogAtLine()
    {
        data.WriteNote("done", "# done\n- 2026-10-01 earlier\n");
        data.AddTodo("Send report", DesktopFixture.Today);
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        Assert.Equal(ActionKind.Done, (await data.Actions!.CompleteTodo(data.State!.Snapshot!.Todos[0])).Kind);
        cut.WaitForAssertion(() => Assert.Equal(["Send report", "earlier"], RowTexts(cut)), Wait);
        Assert.Equal(
            ["Done log", "Done log"],
            cut.FindAll("span.closed-where").Select(e => e.TextContent).ToArray());
        int mounts = js.Calls("ContextEditor.mount").Count;

        await StaleClick.ClickAsync(cut, "li.closed-task button.closed-open");

        WaitForNote(cut, js, mounts, "done");
        cut.WaitForAssertion(() => Assert.Equal([3], js.LineJumps()), Wait);
    }

    // AC-5: the open note itself jumps to the line without opening again, keeping its unsaved text.
    [Fact]
    public async Task Click_RowOfOpenNote_JumpsWithoutReopening()
    {
        data.WriteNote("Meeting", "# Meeting\n- GLATER call Anna\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Meeting");
        NoteTodo todo = Assert.Single(data.State!.Snapshot!.NoteTodos);
        Assert.Equal(ActionKind.Done, (await data.Actions!.CompleteNoteTodo(todo)).Kind);
        cut.WaitForAssertion(() => Assert.Equal(["call Anna"], RowTexts(cut)), Wait);
        cut.WaitForAssertion(() => Assert.True(cut.FindComponent<NoteEditor>().Instance.IsReady), Wait);
        await data.State.ReloadsSettled().WaitAsync(Wait);
        await cut.InvokeAsync(() => { });
        await js.Change(cut, "# Meeting\n- GDONE call Anna\n\nUnsaved\n");
        int mounts = js.Calls("ContextEditor.mount").Count;

        await StaleClick.ClickAsync(cut, "li.closed-task button.closed-open");

        cut.WaitForAssertion(() => Assert.Equal([2], js.LineJumps()), Wait);
        Assert.Equal(mounts, js.Calls("ContextEditor.mount").Count);
        Assert.True(js.Dirty);
        Assert.Empty(cut.FindAll("[role=dialog]"));
    }

    // AC-5: with unsaved changes that can't be saved, the discard dialog asks first; the note opens at its line only
    // after the user discards them.
    [Fact]
    public async Task Click_WithUnsavedChanges_AsksThenOpensAtLine()
    {
        data.WriteNote("Plan", "# Plan\n");
        data.WriteNote("Meeting", "# Meeting\n\n- GLATER call Anna\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        NoteTodo todo = Assert.Single(data.State!.Snapshot!.NoteTodos);
        Assert.Equal(ActionKind.Done, (await data.Actions!.CompleteNoteTodo(todo)).Kind);
        cut.WaitForAssertion(() => Assert.Equal(["call Anna"], RowTexts(cut)), Wait);
        js.EditUnsavable("# Plan\n\nUnsaved\n");
        int mounts = js.Calls("ContextEditor.mount").Count;

        await StaleClick.ClickAsync(cut, "li.closed-task button.closed-open");

        cut.WaitForAssertion(() => Assert.Equal("Discard changes to Plan?", cut.Find("[role=dialog] .question").TextContent), Wait);
        Assert.Equal("Plan", cut.Find(".note-title").TextContent);
        Assert.Empty(js.LineJumps());
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");
        WaitForNote(cut, js, mounts, "Meeting");
        cut.WaitForAssertion(() => Assert.Equal([3], js.LineJumps()), Wait);
    }

    // AC-5: Keep editing drops the pending line: a later plain open jumps nowhere.
    [Fact]
    public async Task Click_WithUnsavedChanges_KeepEditing_DropsLine()
    {
        data.WriteNote("Plan", "# Plan\n");
        data.WriteNote("Meeting", "# Meeting\n\n- GLATER call Anna\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        NoteTodo todo = Assert.Single(data.State!.Snapshot!.NoteTodos);
        Assert.Equal(ActionKind.Done, (await data.Actions!.CompleteNoteTodo(todo)).Kind);
        cut.WaitForAssertion(() => Assert.Equal(["call Anna"], RowTexts(cut)), Wait);
        js.EditUnsavable("# Plan\n\nUnsaved\n");

        await StaleClick.ClickAsync(cut, "li.closed-task button.closed-open");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[role=dialog] button.cancel")), Wait);
        await StaleClick.ClickAsync(cut, "[role=dialog] button.cancel");
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[role=dialog]")), Wait);
        // Now the edit can be saved, so the next open saves it first and opens the note with no line.
        js.Edit("# Plan\n\nSaved\n");
        await Open(cut, js, "Meeting");

        Assert.Equal("Meeting", cut.Find(".note-title").TextContent);

        Assert.Empty(js.LineJumps());
    }

    // AC-6: an unreadable done log shows the red line.
    [Fact]
    public async Task Main_DoneLogUnreadable_RedLine()
    {
        Directory.CreateDirectory(data.Root);
        File.WriteAllText(Path.Combine(data.Root, "done.md"), "# done\n" + new string('a', (int)NoteStore.MaxNoteBytes + 1) + "\n");
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        cut.WaitForAssertion(() =>
        {
            IElement line = cut.Find("section.last-closed p.red");
            Assert.Equal("Can't read the done log.", line.TextContent);
        }, Wait);
        Assert.Empty(cut.FindAll("li.closed-task"));
    }

    // AC-6: a task text with control characters is shown through OneLine, with no raw control character.
    [Fact]
    public async Task Main_ControlCharacters_ShownCleaned()
    {
        data.WriteNote("done", "# done\n- 2026-10-28 bad\u0007bell\u001b[31m\n");
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("li.closed-task")), Wait);
        IElement row = cut.Find("li.closed-task button.closed-open");
        string expected = DesktopText.OneLine("bad\u0007bell\u001b[31m");
        Assert.Equal(expected + " — Done log", row.GetAttribute("title"));
        Assert.Equal(expected + "Done log", row.TextContent);
        Assert.DoesNotContain(row.TextContent + row.GetAttribute("title"), c => char.IsControl(c));
    }

    // The rows' own text (the button's text before the grey note name), in order.
    private static string[] RowTexts(IRenderedComponent<Main> cut) =>
        cut.FindAll("li.closed-task button.closed-open")
            .Select(b => b.TextContent[..^(b.QuerySelector("span.closed-where")?.TextContent.Length ?? 0)])
            .ToArray();

    private static void WaitForNote(IRenderedComponent<Main> cut, EditorJs js, int mounts, string name)
    {
        cut.WaitForAssertion(() => Assert.Equal(mounts + 1, js.Calls("ContextEditor.mount").Count), Wait);
        cut.WaitForAssertion(() => Assert.Equal(name, cut.Find(".note-title").TextContent), Wait);
        cut.WaitForAssertion(() => Assert.True(cut.FindComponent<NoteEditor>().Instance.IsReady), Wait);
    }

    // Opens a note and waits until it is mounted and the note area's own Task.Run loads (the links panel) are in.
    private static async Task Open(IRenderedComponent<Main> cut, EditorJs js, string name)
    {
        int mounts = js.Calls("ContextEditor.mount").Count;
        await NoteOpener.OpenAsync(cut, name);
        cut.WaitForAssertion(() => Assert.Equal(mounts + 1, js.Calls("ContextEditor.mount").Count), Wait);
        cut.WaitForAssertion(() => Assert.True(cut.FindComponent<NoteEditor>().Instance.IsReady), Wait);
        cut.WaitForAssertion(
            () => Assert.DoesNotContain("Loading…", cut.Find(".links-panel").TextContent, StringComparison.Ordinal),
            Wait);
    }
}
