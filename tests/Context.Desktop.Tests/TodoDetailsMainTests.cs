using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;

namespace Context.Tests;

// 1089: a todo's details in the whole window: Show in note opens the note at the todo's line through the usual
// unsaved-changes check, and closing the dialog gives the focus back to the window.
public sealed class TodoDetailsMainTests : IDisposable
{
    // Saves, the snapshot behind them and opening a note run in Task.Run.
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private readonly DesktopFixture data = new();

    public void Dispose() => data.Dispose();

    private static Task OpenDetails(IRenderedComponent<Main> cut) => StaleClick.ClickAsync(cut, ".todos li.todo .todo-body");

    private static void WaitForNote(IRenderedComponent<Main> cut, EditorJs js, int mounts, string name)
    {
        cut.WaitForAssertion(() => Assert.Equal(mounts + 1, js.Calls("ContextEditor.mount").Count), Wait);
        cut.WaitForAssertion(() => Assert.Equal(name, cut.Find(".note-title").TextContent), Wait);
        cut.WaitForAssertion(() => Assert.True(cut.FindComponent<NoteEditor>().Instance.IsReady), Wait);
        cut.WaitForAssertion(
            () => Assert.DoesNotContain("Loading…", cut.Find(".links-panel").TextContent, StringComparison.Ordinal), Wait);
    }

    // AC-5, AC-11: Show in note closes the dialog and opens the note at the todo's line.
    [Fact]
    public async Task ShowInNote_OpensTheNoteAtItsLine()
    {
        data.WriteNote("Meeting", "# Meeting\n\n- GLATER call Anna\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".todos li.note-todo")), Wait);
        int mounts = js.Calls("ContextEditor.mount").Count;
        await OpenDetails(cut);

        await StaleClick.ClickAsync(cut, ".todo-dialog button.show-in-note");

        WaitForNote(cut, js, mounts, "Meeting");
        cut.WaitForAssertion(() => Assert.Equal([3], js.LineJumps()), Wait);
        Assert.Empty(cut.FindAll(".todo-dialog"));
    }

    // AC-11: unsaved changes that can't be saved are asked about first.
    [Fact]
    public async Task ShowInNote_UnsavedChanges_AsksFirst()
    {
        data.WriteNote("Plan", "# Plan\n");
        data.WriteNote("Meeting", "# Meeting\n\n- GLATER call Anna\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        int mounts = js.Calls("ContextEditor.mount").Count;
        await NoteOpener.OpenAsync(cut, "Plan");
        WaitForNote(cut, js, mounts, "Plan");
        js.EditUnsavable("# Plan\n\nUnsaved\n");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".todos li.note-todo")), Wait);
        await OpenDetails(cut);

        await StaleClick.ClickAsync(cut, ".todo-dialog button.show-in-note");

        cut.WaitForAssertion(
            () => Assert.Equal("Discard changes to Plan?", cut.Find("[role=dialog] .question").TextContent), Wait);
        Assert.Equal("Plan", cut.Find(".note-title").TextContent);
        Assert.Empty(js.LineJumps());
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");
        WaitForNote(cut, js, mounts + 1, "Meeting");
        cut.WaitForAssertion(() => Assert.Equal([3], js.LineJumps()), Wait);
    }

    // AC-12: after Escape and after a save the focus goes to the window's layout.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Closing_FocusesTheLayout(bool save)
    {
        data.AddTodo("Send report", DesktopFixture.Today);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".todos li.todo")), Wait);
        await OpenDetails(cut);
        Assert.Equal(ElementRefs.Id<TodoDialog, Main>(cut, "textField"), LastFocusId());

        await StaleClick.KeyDownAsync(cut, "input.todo-dialog-edit", new KeyboardEventArgs { Key = save ? "Enter" : "Escape" });

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".todo-dialog")), Wait);
        cut.WaitForAssertion(() => Assert.Equal(ElementRefs.Id<Main, Main>(cut, "layout"), LastFocusId()), Wait);
    }

    private string? LastFocusId() =>
        data.JsCalls("Blazor._internal.domWrapper.focus").LastOrDefault() is { Arguments: [ElementReference element, ..] } ? element.Id : null;
}
