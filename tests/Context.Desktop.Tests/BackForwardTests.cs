using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace Context.Tests;

// Job 582: Back and Forward in the top bar and on the mouse's side buttons step through the notes opened in this
// session.
public sealed class BackForwardTests : IDisposable
{
    // Opening a note reads it on Task.Run, and the search runs there too; every wait passes this bounded timeout.
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private readonly DesktopFixture data = new();

    public void Dispose() => data.Dispose();

    // AC-1: A then B; Back shows A, Forward shows B again.
    [Fact]
    public async Task BackThenForward_ShowsEachNote()
    {
        WriteNotes("A", "B");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await OpenNote(cut, js, "A");
        await OpenNote(cut, js, "B");

        await Step(cut, js, "button.note-back", "A");
        await Step(cut, js, "button.note-forward", "B");
    }

    // AC-1: a note shown through the Today button is an entry as well.
    [Fact]
    public async Task TodayButton_IsAnEntry()
    {
        WriteNotes("A");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await OpenNote(cut, js, "A");

        int mounts = js.Calls("ContextEditor.mount").Count;
        await StaleClick.ClickAsync(cut, ".top-bar button.today-open");
        WaitForNote(cut, js, mounts, "2026-10-29");

        await Step(cut, js, "button.note-back", "A");
        await Step(cut, js, "button.note-forward", "2026-10-29");
    }

    // AC-2: at start both are disabled; today's note opened at start is the first entry; a second note enables Back,
    // and Forward stays disabled until Back was used.
    [Fact]
    public async Task Disabled_UntilThereIsSomewhereToGo()
    {
        WriteNotes("A");
        EditorJs js = new EditorJs(data.Bunit);
        await data.RefreshAsync();
        await data.Actions!.AutoOpenToday();
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        cut.WaitForAssertion(() => Assert.Equal("2026-10-29", cut.Find(".note-title").GetAttribute("title")), Wait);
        cut.WaitForAssertion(() => Assert.Single(js.Calls("ContextEditor.mount")), Wait);
        WaitForPanels(cut);
        AssertButtons(cut, back: false, forward: false);

        await OpenNote(cut, js, "A");
        AssertButtons(cut, back: true, forward: false);

        await Step(cut, js, "button.note-back", "2026-10-29");
        AssertButtons(cut, back: false, forward: true);
    }

    // AC-2: with no note opened yet, both buttons are disabled.
    [Fact]
    public async Task NoNote_BothDisabled()
    {
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        Assert.Single(cut.FindAll(".top-bar-start button.note-back"));
        Assert.Equal("Back", cut.Find("button.note-back").GetAttribute("aria-label"));
        Assert.Equal("Back", cut.Find("button.note-back").GetAttribute("title"));
        Assert.Equal("button", cut.Find("button.note-back").GetAttribute("type"));
        Assert.Equal("Forward", cut.Find("button.note-forward").GetAttribute("aria-label"));
        Assert.Equal("Forward", cut.Find("button.note-forward").GetAttribute("title"));
        AssertButtons(cut, back: false, forward: false);
    }

    // AC-3: a new note after going back drops the later entries.
    [Fact]
    public async Task OpenAfterBack_DropsForward()
    {
        WriteNotes("A", "B", "C");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await OpenNote(cut, js, "A");
        await OpenNote(cut, js, "B");
        await Step(cut, js, "button.note-back", "A");

        await OpenNote(cut, js, "C");

        AssertButtons(cut, back: true, forward: false);
        await Step(cut, js, "button.note-back", "A");
        AssertButtons(cut, back: false, forward: true);
    }

    // AC-4: reopening the open note adds no entry.
    [Fact]
    public async Task ReopenSameNote_AddsNoEntry()
    {
        WriteNotes("A", "B");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await OpenNote(cut, js, "A");
        await NoteOpener.OpenAsync(cut, "A");
        await data.State!.ReloadsSettled().WaitAsync(Wait);
        await OpenNote(cut, js, "B");

        await Step(cut, js, "button.note-back", "A");

        AssertButtons(cut, back: false, forward: true);
    }

    // AC-5: mouse button 3 is Back, 4 Forward, any other does nothing.
    [Fact]
    public async Task MouseSideButtons_StepBackAndForward()
    {
        WriteNotes("A", "B");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await OpenNote(cut, js, "A");
        await OpenNote(cut, js, "B");
        int mounts = js.Calls("ContextEditor.mount").Count;

        await MouseUp(cut, 0);
        await MouseUp(cut, 1);
        await MouseUp(cut, 2);
        Assert.Equal(mounts, js.Calls("ContextEditor.mount").Count);
        Assert.Equal("B", cut.Find(".note-title").GetAttribute("title"));

        await MouseUp(cut, 3);
        WaitForNote(cut, js, mounts, "A");

        mounts = js.Calls("ContextEditor.mount").Count;
        await MouseUp(cut, 4);
        WaitForNote(cut, js, mounts, "B");
    }

    // AC-5: while the palette or the quick switcher is open, the side buttons do nothing.
    [Theory]
    [InlineData("k")]
    [InlineData("p")]
    public async Task MouseSideButtons_PaletteOrSwitcherOpen_DoNothing(string key)
    {
        WriteNotes("A", "B");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await OpenNote(cut, js, "A");
        await OpenNote(cut, js, "B");
        await Step(cut, js, "button.note-back", "A");
        int mounts = js.Calls("ContextEditor.mount").Count;
        await StaleClick.KeyDownAsync(cut, ".layout", new KeyboardEventArgs { Key = key, CtrlKey = true });
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(key == "k" ? ".palette-input" : ".switcher-input")), Wait);

        await MouseUp(cut, 3);
        await MouseUp(cut, 4);

        Assert.Equal(mounts, js.Calls("ContextEditor.mount").Count);
        Assert.Equal("A", cut.Find(".note-title").GetAttribute("title"));
    }

    // AC-5, AC-8: while the discard dialog is shown, the side buttons do nothing.
    [Fact]
    public async Task MouseSideButtons_DiscardDialogShown_DoNothing()
    {
        WriteNotes("A", "B", "C");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await OpenNote(cut, js, "A");
        await OpenNote(cut, js, "B");
        await OpenNote(cut, js, "C");
        await Step(cut, js, "button.note-back", "B");
        int mounts = js.Calls("ContextEditor.mount").Count;
        js.EditUnsavable("# B\n\nUnsaved\n");
        await StaleClick.ClickAsync(cut, "button.note-back");
        cut.WaitForAssertion(() => Assert.Equal("Discard changes to B?", cut.Find("[role=dialog] .question").TextContent), Wait);

        await MouseUp(cut, 4);
        await MouseUp(cut, 3);

        Assert.Equal("Discard changes to B?", cut.Find("[role=dialog] .question").TextContent);
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");
        WaitForNote(cut, js, mounts, "A");
    }

    // AC-6: a deleted note is skipped: A, B (deleted), C; Back from C shows A.
    [Fact]
    public async Task DeletedNote_IsSkipped()
    {
        WriteNotes("A", "B", "C");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await OpenNote(cut, js, "A");
        await OpenNote(cut, js, "B");
        await DeleteOpenNote(cut, "B");
        await OpenNote(cut, js, "C");

        await Step(cut, js, "button.note-back", "A");
        AssertButtons(cut, back: false, forward: true);
    }

    // AC-6: with no earlier note left, Back is disabled and the mouse's back button does nothing.
    [Fact]
    public async Task OnlyEarlierNoteDeleted_BackDisabled_MouseBackDoesNothing()
    {
        WriteNotes("B", "C");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await OpenNote(cut, js, "B");
        await DeleteOpenNote(cut, "B");
        await OpenNote(cut, js, "C");
        AssertButtons(cut, back: false, forward: false);
        int mounts = js.Calls("ContextEditor.mount").Count;

        await MouseUp(cut, 3);

        Assert.Equal(mounts, js.Calls("ContextEditor.mount").Count);
        Assert.Equal("C", cut.Find(".note-title").GetAttribute("title"));
    }

    // AC-7: after a rename the trail names the new name: A, B, rename B to B2, open C, Back shows B2.
    [Fact]
    public async Task RenamedNote_TrailUsesNewName()
    {
        WriteNotes("A", "B", "C");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await OpenNote(cut, js, "A");
        await OpenNote(cut, js, "B");
        int mounts = js.Calls("ContextEditor.mount").Count;

        await MainTests.ChooseAsync(cut, "rename");
        cut.WaitForAssertion(() => Assert.Equal("B", cut.Find(".note-toolbar .rename-title").GetAttribute("value")), Wait);
        await StaleClick.InputAsync(cut, ".rename-title", new ChangeEventArgs { Value = "B2" });
        await StaleClick.KeyDownAsync(cut, ".rename-title", new KeyboardEventArgs { Key = "Enter" });
        WaitForNote(cut, js, mounts, "B2");
        Assert.True(File.Exists(Path.Combine(data.Root, "B2.md")));
        await data.State!.ReloadsSettled().WaitAsync(Wait);

        await OpenNote(cut, js, "C");

        await Step(cut, js, "button.note-back", "B2");
        await Step(cut, js, "button.note-back", "A");
    }

    // AC-7: a move of the open note gives its entry the new name too.
    [Fact]
    public async Task MovedNote_TrailUsesNewName()
    {
        WriteNotes("A", "B", "C");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await OpenNote(cut, js, "B");
        int mounts = js.Calls("ContextEditor.mount").Count;

        await MainTests.ChooseAsync(cut, "move");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".note-toolbar .move-parent")), Wait);
        await StaleClick.InputAsync(cut, ".move-parent", new ChangeEventArgs { Value = "A" });
        await StaleClick.KeyDownAsync(cut, ".move-parent", new KeyboardEventArgs { Key = "Enter" });
        WaitForNote(cut, js, mounts, "A/B");
        await data.State!.ReloadsSettled().WaitAsync(Wait);

        await OpenNote(cut, js, "C");

        await Step(cut, js, "button.note-back", "A/B");
        AssertButtons(cut, back: false, forward: true);
    }

    // AC-8: with unsaved changes, Back saves them first and goes back.
    [Fact]
    public async Task DirtyNote_BackSavesFirst()
    {
        WriteNotes("A", "B");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await OpenNote(cut, js, "A");
        await OpenNote(cut, js, "B");
        js.Edit("# B\n\nTyped\n");

        await Step(cut, js, "button.note-back", "A");

        Assert.Equal("# B\n\nTyped\n", File.ReadAllText(Path.Combine(data.Root, "B.md")));
        Assert.Empty(cut.FindAll("[role=dialog]"));
    }

    // AC-8: when that save fails, the discard dialog asks; Keep editing stays and keeps the position, Discard goes back.
    [Fact]
    public async Task FailedSave_AsksDiscard_KeepEditingStays_DiscardGoesBack()
    {
        WriteNotes("A", "B");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await OpenNote(cut, js, "A");
        await OpenNote(cut, js, "B");
        int mounts = js.Calls("ContextEditor.mount").Count;
        js.EditUnsavable("# B\n\nUnsaved\n");

        await StaleClick.ClickAsync(cut, "button.note-back");
        cut.WaitForAssertion(() => Assert.Equal("Discard changes to B?", cut.Find("[role=dialog] .question").TextContent), Wait);
        await StaleClick.ClickAsync(cut, "[role=dialog] button.cancel");

        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Equal("B", cut.Find(".note-title").GetAttribute("title"));
        Assert.Equal(mounts, js.Calls("ContextEditor.mount").Count);
        AssertButtons(cut, back: true, forward: false);

        await StaleClick.ClickAsync(cut, "button.note-back");
        cut.WaitForAssertion(() => Assert.Equal("Discard changes to B?", cut.Find("[role=dialog] .question").TextContent), Wait);
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");

        WaitForNote(cut, js, mounts, "A");
        Assert.Equal("# B\n", File.ReadAllText(Path.Combine(data.Root, "B.md")));
        AssertButtons(cut, back: false, forward: true);
    }

    // AC-9: Back to search shows only for the note opened from search; a step to another note clears it.
    [Fact]
    public async Task Step_ClearsBackToSearch()
    {
        data.WriteNote("A", "# A\n");
        data.WriteNote("Plan", "# Plan\nbudget for the year\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await OpenNote(cut, js, "A");
        await StaleClick.ClickAsync(cut, ".top-bar button.search-open");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".search-pop input")), Wait);
        await StaleClick.InputAsync(cut, ".search-pop input", new ChangeEventArgs { Value = "budget" });
        await StaleClick.KeyDownAsync(cut, ".search-pop input", new KeyboardEventArgs { Key = "Enter" });
        cut.WaitForAssertion(() =>
        {
            Assert.DoesNotContain("Loading…", cut.Find(".search-panel").TextContent, StringComparison.Ordinal);
            Assert.Single(cut.FindAll(".search-panel .search-hits li"));
        }, Wait);
        int mounts = js.Calls("ContextEditor.mount").Count;
        await data.State!.ReloadsSettled().WaitAsync(Wait);
        await StaleClick.ClickAsync(cut, ".search-hits .note-button");
        WaitForNote(cut, js, mounts, "Plan");
        Assert.Single(cut.FindAll(".note-area button.search-back"));

        // Job 1150: the search is an entry of its own, between the two notes.
        await SearchStep(cut, "button.note-back");
        Assert.Empty(cut.FindAll("button.search-back"));
        await Step(cut, js, "button.note-back", "A");
        Assert.Empty(cut.FindAll("button.search-back"));

        await SearchStep(cut, "button.note-forward");
        await Step(cut, js, "button.note-forward", "Plan");
        Assert.Empty(cut.FindAll("button.search-back"));
    }

    // AC-11: stepping writes nothing apart from the recent-notes list that every opening already writes.
    [Fact]
    public async Task Steps_WriteNothingButRecentNotes()
    {
        WriteNotes("A", "B", "C");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await OpenNote(cut, js, "A");
        await OpenNote(cut, js, "B");
        await OpenNote(cut, js, "C");
        await data.State!.ReloadsSettled().WaitAsync(Wait);
        LayoutSnapshot.WaitSaved(cut);
        SortedDictionary<string, string> before = data.SnapshotUnderIndexGate(syncFirst: true, RecentNotesStore.FileName);

        await Step(cut, js, "button.note-back", "B");
        await Step(cut, js, "button.note-back", "A");
        await Step(cut, js, "button.note-forward", "B");
        int mounts = js.Calls("ContextEditor.mount").Count;
        await MouseUp(cut, 4);
        WaitForNote(cut, js, mounts, "C");
        await data.State!.ReloadsSettled().WaitAsync(Wait);

        LayoutSnapshot.WaitSaved(cut);
        Assert.Equal(before, data.SnapshotUnderIndexGate(syncFirst: false, RecentNotesStore.FileName));
    }

    private void WriteNotes(params string[] names)
    {
        foreach (string name in names)
        {
            data.WriteNote(name, "# " + name + "\n");
        }
    }

    private static void AssertButtons(IRenderedComponent<Main> cut, bool back, bool forward)
    {
        cut.WaitForAssertion(
            () =>
            {
                Assert.Equal(!back, cut.Find("button.note-back").HasAttribute("disabled"));
                Assert.Equal(!forward, cut.Find("button.note-forward").HasAttribute("disabled"));
            },
            Wait);
    }

    private async Task MouseUp(IRenderedComponent<Main> cut, long button)
    {
        await data.State!.ReloadsSettled().WaitAsync(Wait);
        await StaleClick.FireAsync(cut, ".layout", e => e.MouseUpAsync(new MouseEventArgs { Button = button }));
    }

    // Opens a note through /open (the RequestOpen a sidebar click runs) and waits until it is shown and loaded.
    private async Task OpenNote(IRenderedComponent<Main> cut, EditorJs js, string name)
    {
        int mounts = js.Calls("ContextEditor.mount").Count;
        await data.State!.ReloadsSettled().WaitAsync(Wait);
        await NoteOpener.OpenAsync(cut, name);
        WaitForNote(cut, js, mounts, name);
    }

    // Clicks Back or Forward and waits until the note is shown and loaded.
    private async Task Step(IRenderedComponent<Main> cut, EditorJs js, string selector, string name)
    {
        int mounts = js.Calls("ContextEditor.mount").Count;
        await data.State!.ReloadsSettled().WaitAsync(Wait);
        await StaleClick.ClickAsync(cut, selector);
        WaitForNote(cut, js, mounts, name);
    }

    // Clicks Back or Forward and waits until the Search page shows its result again.
    private async Task SearchStep(IRenderedComponent<Main> cut, string selector)
    {
        await data.State!.ReloadsSettled().WaitAsync(Wait);
        await StaleClick.ClickAsync(cut, selector);
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".search-panel .search-hits li")), Wait);
    }

    // Deletes the open note through the page menu's confirmed delete and waits until the state no longer lists it.
    private async Task DeleteOpenNote(IRenderedComponent<Main> cut, string name)
    {
        await MainTests.ChooseAsync(cut, "delete");
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");
        cut.WaitForAssertion(() => Assert.False(File.Exists(Path.Combine(data.Root, name + ".md"))), Wait);
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".current-region p.no-note")), Wait);
        await data.State!.Refresh();
        await data.State!.ReloadsSettled().WaitAsync(Wait);
        Assert.DoesNotContain(data.State!.Snapshot!.Notes, n => n.Name == name);
    }

    // "the editor mounted once more, it is ready, .links-panel shows no Loading… and .note-title is the name".
    private static void WaitForNote(IRenderedComponent<Main> cut, EditorJs js, int mountsBefore, string name)
    {
        cut.WaitForAssertion(() => Assert.Equal(mountsBefore + 1, js.Calls("ContextEditor.mount").Count), Wait);
        cut.WaitForAssertion(() => Assert.Equal(name, cut.Find(".note-title").GetAttribute("title")), Wait);
        cut.WaitForAssertion(() => Assert.True(cut.FindComponent<NoteEditor>().Instance.IsReady), Wait);
        WaitForPanels(cut);
    }

    private static void WaitForPanels(IRenderedComponent<Main> cut) =>
        cut.WaitForAssertion(
            () =>
            {
                IReadOnlyList<AngleSharp.Dom.IElement> links = cut.FindAll(".links-panel");
                Assert.NotEmpty(links);
                Assert.All(links, p => Assert.DoesNotContain("Loading…", p.TextContent, StringComparison.Ordinal));
            },
            Wait);
}
