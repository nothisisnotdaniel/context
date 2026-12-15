using Bunit;

namespace Context.Tests;

// 599 AC-2, AC-3, AC-8: the note editor's side of moving todos, with the page's editor mocked through bunit's JS
// interop (EditorJs). The editor is rendered alone, so no links panel loads next to it.
public sealed class NoteEditorTodoMoveTests : IDisposable
{
    // Saves and loads run behind Task.Run; every wait passes this bounded timeout.
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);

    private readonly DesktopFixture data = new();

    private IRenderedComponent<StatusBarView>? bar;

    // Feedback goes to the status bar, which Main renders; tests render the bar next to the editor.
    private IRenderedComponent<StatusBarView> Bar => bar ??= data.Bunit.Render<StatusBarView>();

    public void Dispose() => data.Dispose();

    private string PathOf(string name) => Path.Combine(data.Root, name + ".md");

    // AC-2: a save that moved a todo removes its line on the page (not markCleanIf), the page is then clean, and the
    // status shows the accent Moved to line.
    [Fact]
    public async Task Save_Moved_RemovesLineOnPage_Clean()
    {
        data.WriteNote("Target", "t\n");
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<NoteEditor> cut = await Render("Plan");
        await js.Change(cut, "# Plan\n\n- LATER Call Bob [=>Target]\n- LATER keep\n");

        data.AutoSave.Elapse();

        Bar.WaitForAssertion(() => Assert.Equal(("Moved to Target.", "accent"), (data.StatusBar.Text, data.StatusBar.Css)), Wait);
        Assert.Equal("# Plan\n\n- LATER keep\n", File.ReadAllText(PathOf("Plan")));
        Assert.Equal("t\n- LATER Call Bob\n", File.ReadAllText(PathOf("Target")));
        // The writer escapes ">" as \u003E (default JSON encoder); JSON.parse reads it back.
        Assert.Equal([("{\"lines\":[[2,\"- LATER Call Bob [=\\u003ETarget]\",[]]]}", "# Plan\n\n- LATER keep\n")], js.TodoMoves());
        Assert.Empty(js.Calls("ContextEditor.markCleanIf"));
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("span.dirty-dot")), Wait);
        Assert.False(await cut.InvokeAsync(() => cut.Instance.IsDirtyAsync()));
        Assert.Equal(0, data.AutoSave.Pending);
    }

    // 685 AC-9: a moved todo's child goes with it: the editor gets the row with its children and the page is clean.
    [Fact]
    public async Task Save_MovedWithChild_PassesChildren_Clean()
    {
        data.WriteNote("Target", "t\n");
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<NoteEditor> cut = await Render("Plan");
        await js.Change(cut, "# Plan\n\n- LATER Call Bob [=>Target]\n  - child\n- LATER keep\n");

        data.AutoSave.Elapse();

        Bar.WaitForAssertion(() => Assert.Equal(("Moved to Target.", "accent"), (data.StatusBar.Text, data.StatusBar.Css)), Wait);
        Assert.Equal("# Plan\n\n- LATER keep\n", File.ReadAllText(PathOf("Plan")));
        Assert.Equal("t\n- LATER Call Bob\n  - child\n", File.ReadAllText(PathOf("Target")));
        Assert.Equal(
            [("{\"lines\":[[2,\"- LATER Call Bob [=\\u003ETarget]\",[\"  - child\"]]]}", "# Plan\n\n- LATER keep\n")],
            js.TodoMoves());
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("span.dirty-dot")), Wait);
        Assert.False(await cut.InvokeAsync(() => cut.Instance.IsDirtyAsync()));
    }

    // AC-8: text typed during that save keeps the page dirty and its pause pending; several moves show their count.
    [Fact]
    public async Task Save_Moved_TypedDuringSave_StaysDirty()
    {
        data.WriteNote("Target", "t\n");
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<NoteEditor> cut = await Render("Plan");
        await js.Change(cut, "# Plan\n\n- LATER a [=>Target]\n- LATER b [=>target]\n");
        js.TypedDuringSave = true;

        data.AutoSave.Elapse();

        Bar.WaitForAssertion(() => Assert.Equal("Moved 2 todos.", data.StatusBar.Text), Wait);
        Assert.Single(js.TodoMoves());
        Assert.True(await cut.InvokeAsync(() => cut.Instance.IsDirtyAsync()));
        cut.WaitForAssertion(() => Assert.Equal(1, data.AutoSave.Pending), Wait);
        Assert.Equal("t\n- LATER a\n- LATER b\n", File.ReadAllText(PathOf("Target")));
    }

    // AC-3: a refused move saves the text as typed, keeps the marker, marks the page clean the usual way and says why
    // in red.
    [Fact]
    public async Task Save_Refused_ShowsRedAndKeepsMarker()
    {
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<NoteEditor> cut = await Render("Plan");
        await js.Change(cut, "# Plan\n\n- LATER a [=>Nowhere]\n");

        data.AutoSave.Elapse();

        Bar.WaitForAssertion(
            () => Assert.Equal(("No page Nowhere. The todo stays.", "red"), (data.StatusBar.Text, data.StatusBar.Css)), Wait);
        Assert.Equal("# Plan\n\n- LATER a [=>Nowhere]\n", File.ReadAllText(PathOf("Plan")));
        Assert.Empty(js.TodoMoves());
        Assert.Single(js.Calls("ContextEditor.markCleanIf"));
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("span.dirty-dot")), Wait);
    }

    // AC-9: the picker asks the open note's targets; a sensitive note's picker gets none.
    [Fact]
    public async Task MoveTargets_FromTheOpenNote()
    {
        data.WriteNote("Target", "t\n");
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<NoteEditor> cut = await Render("Plan");

        string json = await cut.InvokeAsync(() => js.Page().MoveTargets("targ"));

        Assert.Equal("[\"Target\"]", json);
        Assert.Equal("[]", EditorInterop.MoveTargetsJson(["a\nb", new string('x', 201)]));
        Assert.Equal("[\"My Page\"]", EditorInterop.MoveTargetsJson(["My Page"]));
    }

    private async Task<IRenderedComponent<NoteEditor>> Render(string name)
    {
        await data.RefreshAsync();
        IRenderedComponent<NoteEditor> cut = data.Bunit.Render<NoteEditor>(p => p.Add(e => e.Name, name));
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".editor-host")), Wait);
        cut.WaitForAssertion(() => Assert.True(cut.Instance.IsReady), Wait);
        return cut;
    }
}
