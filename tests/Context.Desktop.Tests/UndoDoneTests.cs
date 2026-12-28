using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace Context.Tests;

// 1077: one click marks a todo done and the status bar's Undo button, or /undo, takes it back, in the whole window.
public sealed class UndoDoneTests : IDisposable
{
    // Ticks, undos and the snapshot behind them run in Task.Run.
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private const string UndoButton = "footer.status-bar button.undo-done";

    private readonly DesktopFixture data = new();

    public void Dispose() => data.Dispose();

    private async Task<IRenderedComponent<Main>> RenderWithTodo(string box = ".todos input.done")
    {
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(box)), Wait);
        return cut;
    }

    private static Task Tick(IRenderedComponent<Main> cut, string box = ".todos input.done") =>
        StaleClick.FireAsync(cut, () => cut.Find(box), e => e.ChangeAsync(new ChangeEventArgs { Value = true }));

    private static async Task RunPalette(IRenderedComponent<Main> cut, string line)
    {
        await StaleClick.KeyDownAsync(cut, ".layout", new KeyboardEventArgs { Key = "K", CtrlKey = true });
        await StaleClick.InputAsync(cut, ".palette-input", new ChangeEventArgs { Value = line });
        await StaleClick.KeyDownAsync(cut, ".palette-input", new KeyboardEventArgs { Key = "Enter" });
    }

    private static void WaitStatus(IRenderedComponent<Main> cut, string text, string css) =>
        cut.WaitForAssertion(
            () =>
            {
                IElement status = cut.Find(".main-status");
                Assert.Equal(text, status.TextContent);
                Assert.Contains(css, status.ClassList);
            },
            Wait);

    private int LayoutFocuses(IRenderedComponent<Main> cut)
    {
        string id = ElementRefs.Id<Main, Main>(cut, "layout");
        return data.JsCalls().Count(i =>
            i.Identifier == "Blazor._internal.domWrapper.focus" && i.Arguments[0] is ElementReference r && r.Id == id);
    }

    // AC-1, AC-6, AC-9, AC-11: a stored todo is done with one click; Undo is a named native button, announced; a press
    // reopens the todo, says so and ends the offer. The focus goes to the layout after both.
    [Fact]
    public async Task TodoPanel_TickThenUndo_Reopens()
    {
        data.AddTodo("Send report", DesktopFixture.Today);
        IRenderedComponent<Main> cut = await RenderWithTodo();
        Assert.Empty(cut.FindAll(UndoButton));
        Assert.Equal(string.Empty, cut.Find("p.undo-announcement[role=status]").TextContent);
        int focuses = LayoutFocuses(cut);

        await Tick(cut);

        WaitStatus(cut, "Done: Send report", "accent");
        Assert.Empty(cut.FindAll("[role=dialog]"));
        IElement button = cut.Find(UndoButton);
        Assert.Equal("BUTTON", button.TagName);
        Assert.Equal("button", button.GetAttribute("type"));
        Assert.Equal("Undo: Send report", button.GetAttribute("aria-label"));
        Assert.Equal("Undo", button.TextContent);
        Assert.Equal("Undo is available for 10 seconds: Send report", cut.Find("p.undo-announcement[role=status]").TextContent);
        Assert.Empty(data.Todos!.List());
        cut.WaitForAssertion(() => Assert.True(LayoutFocuses(cut) > focuses), Wait);
        focuses = LayoutFocuses(cut);

        await StaleClick.ClickAsync(cut, UndoButton);

        WaitStatus(cut, "Reopened: Send report", "accent");
        Assert.Empty(cut.FindAll(UndoButton));
        Assert.Equal(string.Empty, cut.Find("p.undo-announcement").TextContent);
        Assert.Equal(["Send report"], data.Todos.List().Select(t => t.Text).ToArray());
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".todos input.done")), Wait);
        Assert.False(cut.Find(".todos input.done").HasAttribute("checked"));
        cut.WaitForAssertion(() => Assert.True(LayoutFocuses(cut) > focuses), Wait);
    }

    // AC-1, AC-3: a note todo from the panel and from the All todos page.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NoteTodo_TickThenUndo_RestoresTheLine(bool page)
    {
        const string Text = "# Meeting\r\n- GNOW call Anna\r\n";
        data.WriteNote("Meeting", Text);
        string path = Path.Combine(data.Root, "Meeting.md");
        IRenderedComponent<Main> cut = await RenderWithTodo();
        string box = ".todos input.done";
        if (page)
        {
            await StaleClick.ClickAsync(cut, "button.todos-open");
            box = ".all-todos-panel input.done";
            cut.WaitForAssertion(() => Assert.Single(cut.FindAll(box)), Wait);
        }

        await Tick(cut, box);
        WaitStatus(cut, "Done: call Anna", "accent");
        Assert.Contains("GDONE", File.ReadAllText(path), StringComparison.Ordinal);
        await StaleClick.ClickAsync(cut, UndoButton);

        WaitStatus(cut, "Reopened: call Anna", "accent");
        Assert.Equal(Text, File.ReadAllText(path));
    }

    // AC-2, AC-4, AC-9: what stayed is named: the changed next todo and the log line that is no longer the last.
    [Fact]
    public async Task Undo_NextChangedAndLogLineNotLast_SaysBothStayed()
    {
        data.AddTodo("Stretch", DesktopFixture.Today, TodoRepeat.Daily);
        IRenderedComponent<Main> cut = await RenderWithTodo();
        await Tick(cut);
        WaitStatus(cut, "Done: Stretch. Next due 2026-10-30.", "accent");
        data.Todos!.SetActive(Assert.Single(data.Todos.List()).Id, true);
        File.AppendAllText(Path.Combine(data.Root, "done.md"), "- 2026-10-29 mine\n");

        await StaleClick.ClickAsync(cut, UndoButton);

        WaitStatus(cut, "Reopened: Stretch. The next todo changed, so it stayed. The done log line stayed.", "accent");
        Assert.Equal(2, data.Todos.List().Count);
    }

    // AC-4: a long todo text is cut when a sentence follows it, so the one-line status bar still shows the sentence.
    [Fact]
    public async Task Undo_LongTextAndLogLineNotLast_CutsTheText()
    {
        string text = new string('a', 38) + "😀 and much more after it";
        data.AddTodo(text, DesktopFixture.Today);
        IRenderedComponent<Main> cut = await RenderWithTodo();
        await Tick(cut);
        WaitStatus(cut, $"Done: {text}", "accent");
        File.AppendAllText(Path.Combine(data.Root, "done.md"), "- 2026-10-29 mine\n");

        await StaleClick.ClickAsync(cut, UndoButton);

        WaitStatus(cut, $"Reopened: {new string('a', 38)}…. The done log line stayed.", "accent");
    }

    // AC-8: a refused undo shows the red text and ends the offer.
    [Fact]
    public async Task Undo_TodoGone_RedAndOfferEnds()
    {
        data.AddTodo("Send report", DesktopFixture.Today);
        IRenderedComponent<Main> cut = await RenderWithTodo();
        await Tick(cut);
        WaitStatus(cut, "Done: Send report", "accent");
        data.WriteFile(TodoStore.FileName, "[]");

        await StaleClick.ClickAsync(cut, UndoButton);

        WaitStatus(cut, "The todo list changed. Nothing was undone.", "red");
        Assert.Empty(cut.FindAll(UndoButton));
    }

    // AC-9, AC-10: a failed undo keeps the offer, now named after its todo, until the pause ends; a retry works.
    [Fact]
    public async Task Undo_Failed_OfferStaysForARetry()
    {
        data.AddTodo("Send report", DesktopFixture.Today);
        IRenderedComponent<Main> cut = await RenderWithTodo();
        await Tick(cut);
        WaitStatus(cut, "Done: Send report", "accent");
        string good = File.ReadAllText(Path.Combine(data.Root, TodoStore.FileName));
        data.WriteFile(TodoStore.FileName, "[ {");

        await StaleClick.ClickAsync(cut, UndoButton);

        WaitStatus(cut, DesktopActions.TodosUnreadableUndoText, "red");
        Assert.Equal("Undo: Send report", cut.Find(UndoButton).TextContent);
        data.WriteFile(TodoStore.FileName, good);
        await StaleClick.ClickAsync(cut, UndoButton);
        WaitStatus(cut, "Reopened: Send report", "accent");
    }

    // AC-10: a second press while the undo runs does nothing.
    [Fact]
    public async Task Undo_SecondPressWhileRunning_DoesNothing()
    {
        data.AddTodo("Send report", DesktopFixture.Today);
        IRenderedComponent<Main> cut = await RenderWithTodo();
        await Tick(cut);
        WaitStatus(cut, "Done: Send report", "accent");
        using ManualResetEventSlim entered = new ManualResetEventSlim();
        using ManualResetEventSlim release = new ManualResetEventSlim();
        data.Actions!.BeforeWrite = () =>
        {
            entered.Set();
            release.Wait(Wait);
        };

        Task first = StaleClick.ClickAsync(cut, UndoButton);
        Assert.True(entered.Wait(Wait));
        await StaleClick.ClickAsync(cut, UndoButton);
        Assert.Equal("Done: Send report", cut.Find(".main-status").TextContent);
        release.Set();
        await first;

        WaitStatus(cut, "Reopened: Send report", "accent");
        Assert.Single(data.Todos!.List());
    }

    // AC-1, AC-10, AC-11: when the pause ends the button goes and the message stays; a focused button hands the focus
    // to the layout, and /undo then has nothing to undo.
    [Fact]
    public async Task PauseEnds_ButtonGoes_MessageStays()
    {
        data.AddTodo("Send report", DesktopFixture.Today);
        IRenderedComponent<Main> cut = await RenderWithTodo();
        await Tick(cut);
        WaitStatus(cut, "Done: Send report", "accent");
        await StaleClick.FireAsync(cut, () => cut.Find(UndoButton), e => e.FocusAsync(new FocusEventArgs()));
        int focuses = LayoutFocuses(cut);

        data.UndoPause.Elapse();

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(UndoButton)), Wait);
        Assert.Equal("Done: Send report", cut.Find(".main-status").TextContent);
        cut.WaitForAssertion(() => Assert.True(LayoutFocuses(cut) > focuses), Wait);

        await RunPalette(cut, "/undo");
        WaitStatus(cut, "Nothing to undo.", "red");
        Assert.Empty(data.Todos!.List());
    }

    // AC-6, AC-11: /done marks the one match done, /undo reopens it; both leave the focus on the layout.
    [Fact]
    public async Task Palette_DoneThenUndo()
    {
        data.AddTodo("Send report", DesktopFixture.Today);
        IRenderedComponent<Main> cut = await RenderWithTodo();
        int focuses = LayoutFocuses(cut);

        await RunPalette(cut, "/done report");
        WaitStatus(cut, "Done: Send report", "accent");
        cut.WaitForAssertion(() => Assert.True(LayoutFocuses(cut) > focuses), Wait);
        focuses = LayoutFocuses(cut);

        await RunPalette(cut, "/undo");
        WaitStatus(cut, "Reopened: Send report", "accent");
        Assert.Single(data.Todos!.List());
        cut.WaitForAssertion(() => Assert.True(LayoutFocuses(cut) > focuses), Wait);
    }

    // AC-6: a refused tick shows its red text, offers no undo and leaves the box unticked (drawn again, since the
    // browser ticked it).
    [Fact]
    public async Task RefusedTick_RedAndUnticked()
    {
        data.AddTodo("Send report", DesktopFixture.Today);
        data.CreateState();
        await data.RefreshAsync();
        IRenderedComponent<TodoPanel> cut = data.Bunit.Render<TodoPanel>();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("input.done")), Wait);
        using ManualResetEventSlim entered = new ManualResetEventSlim();
        using ManualResetEventSlim release = new ManualResetEventSlim();
        data.Actions!.BeforeWrite = () =>
        {
            entered.Set();
            release.Wait(Wait);
        };
        Task<ActionResult> other = data.Actions.AddTodo("Other", DesktopFixture.Today);
        Assert.True(entered.Wait(Wait));

        await StaleClick.FireAsync(cut, () => cut.Find("input.done"), e => e.ChangeAsync(new ChangeEventArgs { Value = true }));

        cut.WaitForAssertion(() => Assert.Equal((DesktopActions.BusyText, "red"), (data.StatusBar.Text, data.StatusBar.Css)), Wait);
        Assert.Null(data.StatusBar.Offer);
        Assert.False(cut.Find("input.done").HasAttribute("checked"));
        release.Set();
        await other;
    }

    // AC-1, AC-6: a meeting's todo gives the same Done text and offer as the todo list, and the undo reopens it.
    [Fact]
    public async Task MeetingTodo_Tick_OffersUndo()
    {
        MeetingCalendar.WriteAll(data);
        TodoStore store = MeetingCalendar.Store(data);
        store.Add("Finish", DesktopFixture.Today, TodoRepeat.Daily, null, MeetingCalendar.SyncLink(0));
        data.CreateState();
        await data.RefreshAsync();
        IRenderedComponent<MeetingTodosPanel> cut = data.Bunit.Render<MeetingTodosPanel>(p => p
            .Add(c => c.Day, DesktopFixture.Today)
            .Add(c => c.Title, "Sync"));
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("input.done")), Wait);

        await StaleClick.FireAsync(cut, () => cut.Find("input.done"), e => e.ChangeAsync(new ChangeEventArgs { Value = true }));

        cut.WaitForAssertion(() => Assert.Equal("Done: Finish. Next due 2026-10-30.", data.StatusBar.Text), Wait);
        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Equal(ActionKind.Done, (await data.Actions!.UndoDone(data.StatusBar.Offer!.Undo)).Kind);
        Assert.Equal([DesktopFixture.Today], store.List().Select(t => t.Due).ToArray());
    }
}
