using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace Context.Tests;

// 659: focus mode in Main. /focus, Ctrl/Cmd+Shift+F and the More actions item toggle it; it hides the icon strip, both
// sidebars, the panels around the editor and (unless red or a recovery warning) the status bar; Esc in the editor, a
// page or closing the note ends it; it writes nothing.
public sealed class FocusModeTests : IDisposable
{
    // Opening a note runs DesktopState.ReadForEdit and the note area's panels behind Task.Run.
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private readonly DesktopFixture data = new();

    public void Dispose() => data.Dispose();

    // AC-1: /focus with a note open hides the strip and both sidebars, drops the separators and the panels around
    // the editor, and keeps the editor, its format bar and the top bar.
    [Fact]
    public async Task Focus_HidesEverythingButTheEditor()
    {
        data.WriteNote("Plan", "# Plan\n");
        data.WriteFile(Path.Combine("Plan", "Child.md"), "# Child\n");
        data.WriteFile(Path.Combine("Plan", "Child", "Deep.md"), "# Deep\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan/Child");
        await MainTests.ChooseAsync(cut, "history");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".history-panel")), Wait);
        Assert.NotEmpty(cut.FindAll(".sidebar-resizer"));
        Assert.Single(cut.FindAll("nav.subpages"));
        Assert.Single(cut.FindAll("nav.breadcrumb"));

        await RunPalette(cut, "/focus");

        WaitFocus(cut, true);
        Assert.True(cut.Find("nav.activity-strip").HasAttribute("hidden"));
        Assert.True(cut.Find("aside.notes-region").HasAttribute("hidden"));
        Assert.True(cut.Find("aside.todos-region").HasAttribute("hidden"));
        Assert.Empty(cut.FindAll(".sidebar-resizer"));
        Assert.Empty(cut.FindAll(".links-panel"));
        Assert.Empty(cut.FindAll("nav.subpages"));
        Assert.Empty(cut.FindAll("nav.breadcrumb"));
        Assert.Empty(cut.FindAll(".history-panel"));
        Assert.Single(cut.FindAll(".note-editor"));
        Assert.Single(cut.FindAll(".note-editor .format-bar"));
        Assert.Single(cut.FindAll(".top-bar"));
    }

    // AC-1 with job 660: focus mode drops the Sources box, so Ctrl/Cmd+Shift+O opens nothing while it is on; off again
    // shows the box and the key opens the first source.
    [Fact]
    public async Task Focus_HidesSources_SourceKeyWaits()
    {
        data.WriteNote("Plan", "# Plan\n\nsource:: https://ex.com/a\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        cut.WaitForAssertion(() => Assert.False(cut.Find("section.sources-panel").HasAttribute("hidden")), Wait);

        await RunPalette(cut, "/focus");
        WaitFocus(cut, true);
        Assert.Empty(cut.FindAll("section.sources-panel"));
        await StaleClick.KeyDownAsync(cut, ".layout", new KeyboardEventArgs { Key = "O", CtrlKey = true, ShiftKey = true });
        Assert.Empty(data.UrlLauncher.Opened);

        await RunPalette(cut, "/focus");
        WaitFocus(cut, false);
        cut.WaitForAssertion(() => Assert.False(cut.Find("section.sources-panel").HasAttribute("hidden")), Wait);
        await StaleClick.KeyDownAsync(cut, ".layout", new KeyboardEventArgs { Key = "O", CtrlKey = true, ShiftKey = true });
        cut.WaitForAssertion(() => Assert.Equal("https://ex.com/a", Assert.Single(data.UrlLauncher.Opened).OriginalString), Wait);
    }

    // AC-2: Ctrl+Shift+F and Cmd+Shift+F (f or F) toggle focus mode; with Alt it does nothing.
    [Theory]
    [InlineData("f", true, false)]
    [InlineData("F", true, false)]
    [InlineData("f", false, true)]
    [InlineData("F", false, true)]
    public async Task Shortcut_TogglesOnAndOff(string key, bool ctrl, bool meta)
    {
        IRenderedComponent<Main> cut = await OpenPlan(new EditorJs(data.Bunit));

        await Shortcut(cut, key, ctrl, meta);
        WaitFocus(cut, true);
        await Shortcut(cut, key, ctrl, meta);
        WaitFocus(cut, false);

        await StaleClick.KeyDownAsync(cut, ".layout", new KeyboardEventArgs { Key = key, CtrlKey = ctrl, MetaKey = meta, ShiftKey = true, AltKey = true });
        await cut.InvokeAsync(() => { });
        Assert.False(cut.Find(".layout").ClassList.Contains("focus"));
    }

    // AC-2: the shortcut does nothing while the palette, the quick switcher or a confirm or share dialog is open.
    [Theory]
    [InlineData("palette")]
    [InlineData("switcher")]
    [InlineData("delete")]
    [InlineData("share")]
    public async Task Shortcut_WhileAsking_DoesNothing(string open)
    {
        IRenderedComponent<Main> cut = await OpenPlan(new EditorJs(data.Bunit));
        switch (open)
        {
            case "palette":
                await StaleClick.KeyDownAsync(cut, ".layout", new KeyboardEventArgs { Key = "k", CtrlKey = true });
                cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".palette")), Wait);
                break;
            case "switcher":
                await StaleClick.KeyDownAsync(cut, ".layout", new KeyboardEventArgs { Key = "p", CtrlKey = true });
                cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".switcher")), Wait);
                break;
            default:
                await MainTests.ChooseAsync(cut, open);
                cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".dialog")), Wait);
                break;
        }

        await Shortcut(cut, "f", true, false);
        await cut.InvokeAsync(() => { });

        Assert.False(cut.Find(".layout").ClassList.Contains("focus"));
        Assert.NotEmpty(cut.FindAll(".dialog"));
    }

    // AC-3: Focus mode is a menuitemcheckbox right after Pinned, checked while on; choosing it toggles focus mode.
    [Fact]
    public async Task MenuItem_AfterPinned_CheckedAndToggles()
    {
        IRenderedComponent<Main> cut = await OpenPlan(new EditorJs(data.Bunit));

        await MainTests.OpenMenuAsync(cut);
        string[] ids = cut.FindAll(".page-menu button").Select(b => b.ClassName ?? string.Empty).ToArray();
        Assert.Equal("focus", ids[Array.IndexOf(ids, "pin") + 1]);
        IElement item = cut.Find(".page-menu button.focus");
        Assert.Equal("menuitemcheckbox", item.GetAttribute("role"));
        Assert.Equal("false", item.GetAttribute("aria-checked"));
        Assert.Equal("Focus mode", item.TextContent);
        Assert.Null(item.GetAttribute("title"));
        await StaleClick.ClickAsync(cut, ".page-menu button.focus");
        WaitFocus(cut, true);

        // While on, the item's tooltip says how to leave (the status bar with its hints is hidden then).
        await MainTests.OpenMenuAsync(cut);
        Assert.Equal("true", cut.Find(".page-menu button.focus").GetAttribute("aria-checked"));
        Assert.Equal(Main.FocusLeaveHintFor("Cmd+Shift+F"), cut.Find(".page-menu button.focus").GetAttribute("title"));
        await StaleClick.ClickAsync(cut, ".page-menu button.focus");
        WaitFocus(cut, false);
    }

    // AC-4: Escape in the note editor ends focus mode.
    [Fact]
    public async Task Escape_InTheEditor_EndsFocusMode()
    {
        IRenderedComponent<Main> cut = await OpenPlan(new EditorJs(data.Bunit));
        await RunPalette(cut, "/focus");
        WaitFocus(cut, true);

        await StaleClick.KeyDownAsync(cut, ".note-editor", new KeyboardEventArgs { Key = "Escape" });

        WaitFocus(cut, false);

        // A second Escape with focus mode already off changes nothing.
        await StaleClick.KeyDownAsync(cut, ".note-editor", new KeyboardEventArgs { Key = "Escape" });
        WaitFocus(cut, false);
    }

    // AC-4: an Escape that closes the palette, the switcher, a dialog, the menu, the search or capture field, or
    // cancels the rename, subpage or move field does only that; focus mode stays on.
    [Theory]
    [InlineData("palette", ".palette-input", ".palette")]
    [InlineData("switcher", ".switcher-input", ".switcher")]
    [InlineData("delete", ".dialog", ".dialog")]
    [InlineData("menu", ".page-menu", ".page-menu")]
    [InlineData("search", ".search-pop input", ".search-pop")]
    [InlineData("capture", ".capture-pop input", ".capture-pop")]
    [InlineData("rename", ".rename-title", ".rename-title")]
    [InlineData("new-subpage", ".subpage-title", ".subpage-title")]
    [InlineData("move", ".move-parent", ".move-parent")]
    public async Task Escape_ElsewhereClosesOnlyThat(string open, string target, string shown)
    {
        IRenderedComponent<Main> cut = await OpenPlan(new EditorJs(data.Bunit));
        await RunPalette(cut, "/focus");
        WaitFocus(cut, true);
        switch (open)
        {
            case "palette":
                await StaleClick.KeyDownAsync(cut, ".layout", new KeyboardEventArgs { Key = "k", CtrlKey = true });
                break;
            case "switcher":
                await StaleClick.KeyDownAsync(cut, ".layout", new KeyboardEventArgs { Key = "p", CtrlKey = true });
                break;
            case "menu":
                await MainTests.OpenMenuAsync(cut);
                break;
            case "search":
                await StaleClick.ClickAsync(cut, "button.search-open");
                break;
            case "capture":
                await StaleClick.ClickAsync(cut, "button.capture-open");
                break;
            default:
                await MainTests.ChooseAsync(cut, open);
                break;
        }

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(shown)), Wait);

        await StaleClick.KeyDownAsync(cut, target, new KeyboardEventArgs { Key = "Escape" });

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(shown)), Wait);
        Assert.True(cut.Find(".layout").ClassList.Contains("focus"));
    }

    // 1130 AC-5: an Escape on the closed More actions pill leaves focus mode on too, and the search and palette keys work
    // from there; an Escape in the editor afterwards still ends focus mode.
    [Fact]
    public async Task Escape_OnTheMoreActionsPill_KeepsFocusMode_KeysStillWork()
    {
        IRenderedComponent<Main> cut = await OpenPlan(new EditorJs(data.Bunit));
        await RunPalette(cut, "/focus");
        WaitFocus(cut, true);

        await StaleClick.KeyDownAsync(cut, "button.page-menu-open", new KeyboardEventArgs { Key = "Escape" });
        Assert.True(cut.Find(".layout").ClassList.Contains("focus"));

        await StaleClick.KeyDownAsync(cut, "button.page-menu-open", new KeyboardEventArgs { Key = "k", CtrlKey = true });
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".palette-input")), Wait);
        await StaleClick.KeyDownAsync(cut, ".palette-input", new KeyboardEventArgs { Key = "Escape" });
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".palette-input")), Wait);

        await StaleClick.KeyDownAsync(cut, "button.page-menu-open", new KeyboardEventArgs { Key = "u", CtrlKey = true, ShiftKey = true });
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".search-pop input")), Wait);
        await StaleClick.KeyDownAsync(cut, ".search-pop input", new KeyboardEventArgs { Key = "Escape" });
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".search-pop")), Wait);
        Assert.True(cut.Find(".layout").ClassList.Contains("focus"));

        await StaleClick.KeyDownAsync(cut, ".note-editor", new KeyboardEventArgs { Key = "Escape" });
        WaitFocus(cut, false);
    }

    // AC-6, AC-11: off again, every region and panel is back with the same sidebar layout; nothing under the data
    // folder (settings.json included) was written by on and off.
    [Fact]
    public async Task OnAndOff_RestoresTheLayout_WritesNothing()
    {
        IRenderedComponent<Main> cut = await OpenPlan(new EditorJs(data.Bunit));
        await StaleClick.ClickAsync(cut, "button.right-toggle");
        cut.WaitForAssertion(() => Assert.Contains("right-collapsed", cut.Find(".layout").ClassName), Wait);
        // The click saves the sidebars in the background and nothing renders after it, so poll the file itself: the
        // save moves the finished file into place, so the new value means it is on disk (job 1167).
        Assert.True(
            SpinWait.SpinUntil(() => new SettingsStore(data.Root).ReadSidebars().RightCollapsed, Wait),
            "The collapsed right sidebar was not saved in time.");
        LayoutSnapshot.WaitSaved(cut);
        data.WaitForRecentWrites();
        await data.State!.ReloadsSettled().WaitAsync(Wait);
        string layoutBefore = cut.Find(".layout").ClassName!;
        string[] resizersBefore = Resizers(cut);
        string[] childrenBefore = cut.Find(".layout").Children.Select(c => c.ClassName ?? string.Empty).ToArray();
        SortedDictionary<string, string> before = data.SnapshotUnderIndexGate(syncFirst: true);
        Assert.True(File.Exists(Path.Combine(data.Root, SettingsStore.FileName)));

        await RunPalette(cut, "/focus");
        WaitFocus(cut, true);
        await RunPalette(cut, "/focus");
        WaitFocus(cut, false);
        await data.State!.ReloadsSettled().WaitAsync(Wait);

        Assert.Equal(layoutBefore, cut.Find(".layout").ClassName);
        Assert.Equal(resizersBefore, Resizers(cut));
        Assert.Equal(childrenBefore, cut.Find(".layout").Children.Select(c => c.ClassName ?? string.Empty).ToArray());
        Assert.False(cut.Find("aside.notes-region").HasAttribute("hidden"));
        Assert.False(cut.Find("aside.todos-region").HasAttribute("hidden"));
        Assert.False(cut.Find("nav.activity-strip").HasAttribute("hidden"));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".links-panel")), Wait);
        Assert.Equal(before, data.SnapshotUnderIndexGate(syncFirst: false));
    }

    // AC-7: /focus with no note open, or with a page shown, changes nothing and shows the red hint.
    [Theory]
    [InlineData(null)]
    [InlineData("/tags")]
    [InlineData("/settings")]
    public async Task Focus_NoNoteOrAPage_RedHint(string? page)
    {
        IRenderedComponent<Main> cut;
        if (page is null)
        {
            cut = await data.RenderAsync<Main>();
        }
        else
        {
            cut = await OpenPlan(new EditorJs(data.Bunit));
            await RunPalette(cut, page);
            cut.WaitForAssertion(() => Assert.True(cut.Find(".note-area").HasAttribute("hidden")), Wait);
        }

        await RunPalette(cut, "/focus");

        cut.WaitForAssertion(() => Assert.Equal(Main.FocusNeedsNoteText, cut.Find(".main-status").TextContent), Wait);
        Assert.Contains("red", cut.Find(".main-status").ClassList);
        Assert.False(cut.Find(".layout").ClassList.Contains("focus"));
        Assert.False(cut.Find("footer.status-bar").HasAttribute("hidden"));
    }

    // AC-8: a page ends focus mode and closing it does not bring it back; another note opened through /open keeps it.
    [Fact]
    public async Task Page_EndsFocus_AnotherNoteKeepsIt()
    {
        data.WriteNote("Other", "# Other\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await OpenPlan(js);
        await RunPalette(cut, "/focus");
        WaitFocus(cut, true);

        await RunPalette(cut, "/tags");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".tags-panel")), Wait);
        Assert.False(cut.Find(".layout").ClassList.Contains("focus"));
        await StaleClick.ClickAsync(cut, ".tags-panel button.close");
        cut.WaitForAssertion(() => Assert.False(cut.Find(".note-area").HasAttribute("hidden")), Wait);
        await cut.InvokeAsync(() => { });
        Assert.False(cut.Find(".layout").ClassList.Contains("focus"));

        await RunPalette(cut, "/focus");
        WaitFocus(cut, true);
        int mounts = js.Calls("ContextEditor.mount").Count;
        await NoteOpener.OpenAsync(cut, "Other");
        cut.WaitForAssertion(() => Assert.Equal(mounts + 1, js.Calls("ContextEditor.mount").Count), Wait);
        cut.WaitForAssertion(() => Assert.Equal("Other", cut.Find("h2.note-title").GetAttribute("title")), Wait);
        Assert.True(cut.Find(".layout").ClassList.Contains("focus"));
    }

    // AC-9: in focus mode Ctrl+S, /save and the auto-save write the note, and the format bar still runs its command.
    [Fact]
    public async Task Focus_SavingAndFormatBarKeepWorking()
    {
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await OpenPlan(js);
        await RunPalette(cut, "/focus");
        WaitFocus(cut, true);
        string file = Path.Combine(data.Root, "Plan.md");

        await js.Change(cut, "# Plan\n\nBy key\n");
        await StaleClick.KeyDownAsync(cut, ".note-editor", new KeyboardEventArgs { Key = "s", CtrlKey = true });
        cut.WaitForAssertion(() => Assert.Equal("Saved Plan.", cut.Find(".main-status").TextContent), Wait);
        Assert.Equal("# Plan\n\nBy key\n", File.ReadAllText(file));

        await js.Change(cut, "# Plan\n\nBy palette\n");
        await RunPalette(cut, "/save");
        cut.WaitForAssertion(() => Assert.Equal("# Plan\n\nBy palette\n", File.ReadAllText(file)), Wait);

        await js.Change(cut, "# Plan\n\nBy pause\n");
        cut.WaitForAssertion(() => Assert.Equal(1, data.AutoSave.Pending), Wait);
        data.AutoSave.Elapse();
        cut.WaitForAssertion(() => Assert.Equal("Saved.", cut.Find(".main-status").TextContent), Wait);
        Assert.Equal("# Plan\n\nBy pause\n", File.ReadAllText(file));

        int toggles = js.Calls("ContextEditor.toggleInlineCode").Count;
        await StaleClick.ClickAsync(cut, ".format-bar .format-inline-code");
        cut.WaitForAssertion(() => Assert.Equal(toggles + 1, js.Calls("ContextEditor.toggleInlineCode").Count), Wait);
        Assert.True(cut.Find(".layout").ClassList.Contains("focus"));
    }

    // AC-10: in focus mode the status bar hides for a grey or accent message and shows for a red one or a recovery
    // warning; with focus mode off it is never hidden.
    [Fact]
    public async Task StatusBar_HiddenInFocusUnlessRedOrRecovery()
    {
        IRenderedComponent<Main> cut = await OpenPlan(new EditorJs(data.Bunit));
        await RunPalette(cut, "/open Nowhere");
        cut.WaitForAssertion(() => Assert.Equal("No note named Nowhere.", cut.Find(".main-status").TextContent), Wait);
        Assert.False(cut.Find("footer.status-bar").HasAttribute("hidden"));

        await RunPalette(cut, "/focus");
        WaitFocus(cut, true);
        await RunPalette(cut, "/open Nowhere");
        cut.WaitForAssertion(() => Assert.True(cut.Find("footer.status-bar").HasAttribute("hidden")), Wait);
        Assert.Contains("grey", cut.Find(".main-status").ClassList);

        await RunPalette(cut, "/open");
        cut.WaitForAssertion(() => Assert.Equal("Type /open <note>.", cut.Find(".main-status").TextContent), Wait);
        Assert.False(cut.Find("footer.status-bar").HasAttribute("hidden"));

        await cut.InvokeAsync(() => data.StatusBar.Show("Saved.", "accent"));
        cut.WaitForAssertion(() => Assert.True(cut.Find("footer.status-bar").HasAttribute("hidden")), Wait);

        await cut.InvokeAsync(() => data.StatusBar.ShowRecovery("Marked Plan sensitive, but readable history may remain.", "grey",
            RecoveryPathList.Empty));
        cut.WaitForAssertion(() => Assert.False(cut.Find("footer.status-bar").HasAttribute("hidden")), Wait);
        Assert.Contains("recovery", cut.Find("footer.status-bar").ClassList);

        // 1148 AC-7: an ordinary message leaves the open warning and the footer; closing it brings back the rule above.
        await cut.InvokeAsync(() => data.StatusBar.Show("Saved.", "accent"));
        cut.WaitForAssertion(() => Assert.Equal("Saved.", cut.Find("p.main-status.cut").TextContent), Wait);
        Assert.False(cut.Find("footer.status-bar").HasAttribute("hidden"));

        await StaleClick.ClickAsync(cut, "button.recovery-close");
        cut.WaitForAssertion(() => Assert.True(cut.Find("footer.status-bar").HasAttribute("hidden")), Wait);
        Assert.Equal("Saved.", cut.Find("p.main-status").TextContent);
    }

    // 1077 AC-12: in focus mode the bar shows while an Undo is offered and hides when its pause ends; an undo's result
    // shows for a pause of its own.
    [Fact]
    public async Task StatusBar_ShownInFocusWhileUndoIsOffered()
    {
        data.AddTodo("Call Anna", DesktopFixture.Today);
        data.AddTodo("Buy milk", DesktopFixture.Today);
        IRenderedComponent<Main> cut = await OpenPlan(new EditorJs(data.Bunit));
        await RunPalette(cut, "/focus");
        WaitFocus(cut, true);
        cut.WaitForAssertion(() => Assert.True(cut.Find("footer.status-bar").HasAttribute("hidden")), Wait);

        await RunPalette(cut, "/done anna");
        cut.WaitForAssertion(() => Assert.Equal("Done: Call Anna", cut.Find(".main-status").TextContent), Wait);
        Assert.False(cut.Find("footer.status-bar").HasAttribute("hidden"));
        data.UndoPause.Elapse(0);
        cut.WaitForAssertion(() => Assert.True(cut.Find("footer.status-bar").HasAttribute("hidden")), Wait);

        await RunPalette(cut, "/done milk");
        cut.WaitForAssertion(() => Assert.Equal("Done: Buy milk", cut.Find(".main-status").TextContent), Wait);
        await StaleClick.ClickAsync(cut, "button.undo-done");
        cut.WaitForAssertion(() => Assert.Equal("Reopened: Buy milk", cut.Find(".main-status").TextContent), Wait);
        Assert.False(cut.Find("footer.status-bar").HasAttribute("hidden"));
        data.UndoPause.Elapse(2);
        cut.WaitForAssertion(() => Assert.True(cut.Find("footer.status-bar").HasAttribute("hidden")), Wait);
        Assert.True(cut.Find(".layout").ClassList.Contains("focus"));
    }

    // AC-10: a multi-line message with a red line stays shown in focus mode; one without hides.
    [Fact]
    public void StatusBarView_Lines_RedLineKeepsTheBar()
    {
        data.CreateState();
        IRenderedComponent<StatusBarView> bar = data.Bunit.Render<StatusBarView>(p => p.Add(v => v.Focus, true));

        data.StatusBar.Show([("Attached a.png", "accent"), ("b.exe is too large", "red")]);
        bar.WaitForAssertion(() => Assert.False(bar.Find("footer.status-bar").HasAttribute("hidden")), Wait);

        data.StatusBar.Show([("Attached a.png", "accent"), ("Attached c.png", "accent")]);
        bar.WaitForAssertion(() => Assert.True(bar.Find("footer.status-bar").HasAttribute("hidden")), Wait);

        bar.Render(p => p.Add(v => v.Focus, false));
        Assert.False(bar.Find("footer.status-bar").HasAttribute("hidden"));
    }

    // AC-11: a freshly rendered Main on the same data folder starts without focus mode.
    [Fact]
    public async Task Restart_StartsWithoutFocus()
    {
        IRenderedComponent<Main> cut = await OpenPlan(new EditorJs(data.Bunit));
        await RunPalette(cut, "/focus");
        WaitFocus(cut, true);

        IRenderedComponent<Main> again = data.Bunit.Render<Main>();

        again.WaitForAssertion(() => Assert.Single(again.FindAll(".layout")), Wait);
        Assert.False(again.Find(".layout").ClassList.Contains("focus"));
        Assert.False(again.Find("aside.notes-region").HasAttribute("hidden"));
    }

    private async Task<IRenderedComponent<Main>> OpenPlan(EditorJs js)
    {
        data.WriteNote("Plan", "# Plan\n");
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        return cut;
    }

    // Opens a note through /open and waits until its editor is ready and the links panel has loaded.
    private static async Task Open(IRenderedComponent<Main> cut, EditorJs js, string name)
    {
        int mounts = js.Calls("ContextEditor.mount").Count;
        await NoteOpener.OpenAsync(cut, name);
        cut.WaitForAssertion(() => Assert.Equal(mounts + 1, js.Calls("ContextEditor.mount").Count), Wait);
        cut.WaitForAssertion(() => Assert.True(cut.FindComponent<NoteEditor>().Instance.IsReady), Wait);
        cut.WaitForAssertion(
            () =>
            {
                IReadOnlyList<IElement> links = cut.FindAll(".links-panel");
                Assert.NotEmpty(links);
                Assert.All(links, p => Assert.DoesNotContain("Loading…", p.TextContent, StringComparison.Ordinal));
            },
            Wait);
    }

    private static async Task RunPalette(IRenderedComponent<Main> cut, string line)
    {
        await StaleClick.KeyDownAsync(cut, ".layout", new KeyboardEventArgs { Key = "K", CtrlKey = true });
        await StaleClick.InputAsync(cut, ".palette-input", new ChangeEventArgs { Value = line });
        await StaleClick.KeyDownAsync(cut, ".palette-input", new KeyboardEventArgs { Key = "Enter" });
    }

    private static Task Shortcut(IRenderedComponent<Main> cut, string key, bool ctrl, bool meta) =>
        StaleClick.KeyDownAsync(cut, ".layout", new KeyboardEventArgs { Key = key, CtrlKey = ctrl, MetaKey = meta, ShiftKey = true });

    private static void WaitFocus(IRenderedComponent<Main> cut, bool on) =>
        cut.WaitForAssertion(() => Assert.Equal(on, cut.Find(".layout").ClassList.Contains("focus")), Wait);

    private static string[] Resizers(IRenderedComponent<Main> cut) =>
        cut.FindAll(".sidebar-resizer").Select(r => (r.ClassName ?? string.Empty) + " " + r.GetAttribute("aria-valuenow")).ToArray();
}
