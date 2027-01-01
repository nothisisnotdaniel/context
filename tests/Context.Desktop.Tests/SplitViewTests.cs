using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;

namespace Context.Tests;

// Job 806: the split view in Main: two note panes side by side, the active pane, the divider, the saved layout and
// what a pane's close, a delete, a rename, a page and focus mode do while split.
public sealed class SplitViewTests : IDisposable
{
    // Opening a note reads it on Task.Run, and the settings are written there too; every wait passes this timeout.
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private readonly DesktopFixture data = new();

    public void Dispose() => data.Dispose();

    private SplitLayout? Saved() => new SettingsStore(data.Root).ReadSplit();

    // AC-1, AC-6, AC-12: the button opens the switcher; the pick opens in a new right pane, which is active, 50/50,
    // and the split is saved.
    [Fact]
    public async Task SplitButton_PickOpensInRightPane_Saved()
    {
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenAsync("Alpha", "Beta");
        IElement button = cut.Find(".top-bar button.split-open");
        Assert.Equal("button", button.GetAttribute("type"));
        Assert.Equal("Split view", button.GetAttribute("aria-label"));
        Assert.Equal("Split view", button.GetAttribute("title"));

        await SplitAsync(cut, js, "Beta");

        AssertPanes(cut, ("Alpha", false), ("Beta", true));
        Assert.True(cut.Find(".note-area").ClassList.Contains("split"));
        Assert.True(cut.Find(".layout").ClassList.Contains("split"));
        Assert.True(await data.SplitSet.WaitAsync(Wait));
        Assert.Equal([50], data.Splits());
        cut.WaitForAssertion(() => Assert.Equal(new SplitLayout("Alpha", "Beta", 50), Saved()), Wait);
        Assert.Empty(cut.FindAll(".top-bar button.split-open"));
        Assert.Equal("Beta", Title(cut));
        Assert.Single(cut.FindAll(".links-panel"));
    }

    // AC-6, AC-7: no note open, no button; Esc in the switcher splits nothing and saves nothing.
    [Fact]
    public async Task SwitcherClosed_NothingSplitNothingSaved()
    {
        data.WriteNote("Alpha", "# Alpha\n");
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await data.State!.ReloadsSettled().WaitAsync(Wait);
        await cut.InvokeAsync(() => { });
        Assert.Empty(cut.FindAll("button.split-open"));
        EditorJs js = new EditorJs(data.Bunit);
        await OpenNote(cut, js, "Alpha");

        await StaleClick.ClickAsync(cut, ".top-bar button.split-open");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".switcher-input")), Wait);
        await StaleClick.KeyDownAsync(cut, ".switcher-input", new KeyboardEventArgs { Key = "Escape" });
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".switcher-input")), Wait);

        await data.State!.ReloadsSettled().WaitAsync(Wait);
        await cut.InvokeAsync(() => { });
        Assert.Empty(cut.FindAll(".note-pane"));
        Assert.False(cut.Find(".note-area").ClassList.Contains("split"));
        Assert.Empty(data.Splits());
        Assert.Null(Saved());
        Assert.False(File.Exists(Path.Combine(data.Root, SettingsStore.FileName)));

        // The switcher opened by Ctrl+P afterwards opens in the single page again.
        await NoteOpener.OpenAsync(cut, "Alpha");
        Assert.Empty(cut.FindAll(".note-pane"));
    }

    // AC-6: a page hides the button.
    [Fact]
    public async Task PageShown_NoButton()
    {
        (IRenderedComponent<Main> cut, _) = await OpenAsync("Alpha");
        await RunPalette(cut, "/settings");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".settings-panel")), Wait);
        Assert.Empty(cut.FindAll("button.split-open"));
    }

    // AC-2: picking the open note splits nothing; opening the other pane's note makes that pane active.
    [Fact]
    public async Task SameNote_NeverInBothPanes()
    {
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenAsync("Alpha", "Beta");
        await StaleClick.ClickAsync(cut, ".top-bar button.split-open");
        await PickAsync(cut, "Alpha");
        await data.State!.ReloadsSettled().WaitAsync(Wait);
        await cut.InvokeAsync(() => { });
        Assert.Empty(cut.FindAll(".note-pane"));
        Assert.Empty(data.Splits());

        await SplitAsync(cut, js, "Beta");
        int mounts = js.Calls("ContextEditor.mount").Count;
        await NoteOpener.OpenAsync(cut, "Alpha");

        cut.WaitForAssertion(() => AssertPanes(cut, ("Alpha", true), ("Beta", false)), Wait);
        Assert.Equal(mounts, js.Calls("ContextEditor.mount").Count);
        Assert.Equal("Alpha", Title(cut));
    }

    // AC-3, AC-8: opens go to the active pane; each pane has its own Back trail; a press makes a pane active.
    [Fact]
    public async Task Opens_GoToActivePane_EachPaneHasItsTrail()
    {
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenAsync("Alpha", "Beta", "Gamma");
        await SplitAsync(cut, js, "Beta");
        Assert.True(cut.Find("button.note-back").HasAttribute("disabled"));

        await OpenNote(cut, js, "Gamma");
        AssertPanes(cut, ("Alpha", false), ("Gamma", true));
        Assert.False(cut.Find("button.note-back").HasAttribute("disabled"));

        await StaleClick.ClickAsync(cut, "button.note-back");
        cut.WaitForAssertion(() => AssertPanes(cut, ("Alpha", false), ("Beta", true)), Wait);
        WaitForReady(cut);

        await StaleClick.FireAsync(cut, ".note-pane:first-child", e => e.TriggerEventAsync("onpointerdown", new PointerEventArgs { Button = 0 }));
        cut.WaitForAssertion(() => AssertPanes(cut, ("Alpha", true), ("Beta", false)), Wait);
        Assert.True(cut.Find("button.note-back").HasAttribute("disabled"));
        Assert.True(cut.Find("button.note-forward").HasAttribute("disabled"));
        Assert.Equal("Alpha", Title(cut));

        await StaleClick.FireAsync(cut, () => cut.FindAll(".note-pane")[1], e => e.TriggerEventAsync("onfocusin", new FocusEventArgs()));
        cut.WaitForAssertion(() => AssertPanes(cut, ("Alpha", false), ("Beta", true)), Wait);
        Assert.True(cut.Find("button.note-back").HasAttribute("disabled"));
        Assert.False(cut.Find("button.note-forward").HasAttribute("disabled"));
    }

    // 1130 AC-8: only the active pane has the More actions pill, and its actions act on that pane's note; making the other
    // pane active moves the pill there and mounts no editor again.
    [Fact]
    public async Task MoreActions_OnlyInTheActivePane_ActsOnItsNote()
    {
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenAsync("Alpha", "Beta");
        await SplitAsync(cut, js, "Beta");
        AssertPillIn(cut, 1);
        int mounts = js.Calls("ContextEditor.mount").Count;

        await StaleClick.FireAsync(cut, ".note-pane:first-child", e => e.TriggerEventAsync("onpointerdown", new PointerEventArgs { Button = 0 }));
        cut.WaitForAssertion(() => AssertPanes(cut, ("Alpha", true), ("Beta", false)), Wait);
        AssertPillIn(cut, 0);
        Assert.Equal(mounts, js.Calls("ContextEditor.mount").Count);

        await MainTests.ChooseAsync(cut, "delete");
        cut.WaitForAssertion(() => Assert.Contains("Alpha", cut.Find(".dialog").TextContent, StringComparison.Ordinal), Wait);
        Assert.DoesNotContain("Beta", cut.Find(".dialog").TextContent, StringComparison.Ordinal);
    }

    private static void AssertPillIn(IRenderedComponent<Main> cut, int pane)
    {
        MainTests.AssertPill(cut);
        Assert.Single(cut.FindAll(".note-pane")[pane].QuerySelectorAll("button.page-menu-open"));
    }

    // AC-4, AC-13: a saved split whose notes both exist comes back with the left pane active and its divider, and
    // today's start note is not opened.
    [Fact]
    public async Task Restart_SavedSplitComesBack()
    {
        data.WriteNote("Alpha", "# Alpha\n");
        data.WriteNote("Beta", "# Beta\n");
        data.WriteFile(SettingsStore.FileName, "{\"split\":{\"left\":\"Alpha\",\"right\":\"Beta\",\"divider\":30}}");
        EditorJs js = new EditorJs(data.Bunit);
        await data.RefreshAsync();
        await data.Actions!.AutoOpenToday();

        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        cut.WaitForAssertion(() => AssertPanes(cut, ("Alpha", true), ("Beta", false)), Wait);
        Assert.True(await data.SplitSet.WaitAsync(Wait));
        Assert.Equal([30], data.Splits());
        Assert.Equal("30", cut.Find(".pane-divider").GetAttribute("aria-valuenow"));
        WaitForReady(cut);
        Assert.DoesNotContain(js.Calls("ContextEditor.mount"), c => (string?)c.Arguments[4] == "2026-10-29");
        Assert.Equal(new SplitLayout("Alpha", "Beta", 30), Saved());
    }

    // AC-13: with one of the two notes gone it opens as the single page and the saved split is cleared; with both gone
    // the start is the same as without a saved split.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Restart_MissingNotes(bool oneLeft)
    {
        if (oneLeft)
        {
            data.WriteNote("Beta", "# Beta\n");
        }

        data.WriteFile(SettingsStore.FileName, "{\"split\":{\"left\":\"Alpha\",\"right\":\"Beta\",\"divider\":30}}");
        EditorJs js = new EditorJs(data.Bunit);
        await data.RefreshAsync();
        await data.Actions!.AutoOpenToday();

        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        string expected = oneLeft ? "Beta" : "2026-10-29";
        cut.WaitForAssertion(() => Assert.Equal(expected, Title(cut)), Wait);
        WaitForReady(cut);
        Assert.Empty(cut.FindAll(".note-pane"));
        if (oneLeft)
        {
            cut.WaitForAssertion(() => Assert.Null(Saved()), Wait);
        }
        else
        {
            await data.State!.ReloadsSettled().WaitAsync(Wait);
            await cut.InvokeAsync(() => { });
            Assert.Equal(new SplitLayout("Alpha", "Beta", 30), Saved());
        }

        Assert.Empty(data.Splits());
    }

    // AC-5, AC-12: closing a pane leaves the other as the single page and saves no split.
    [Theory]
    [InlineData(0, "Beta")]
    [InlineData(1, "Alpha")]
    public async Task ClosePane_OtherStaysSingle(int pane, string left)
    {
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenAsync("Alpha", "Beta");
        await SplitAsync(cut, js, "Beta");
        cut.WaitForAssertion(() => Assert.NotNull(Saved()), Wait);

        await StaleClick.FireAsync(cut, () => cut.FindAll(".note-pane .pane-close")[pane], e => e.ClickAsync(new MouseEventArgs()));

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".note-pane")), Wait);
        cut.WaitForAssertion(() => Assert.Equal(left, Title(cut)), Wait);
        WaitForReady(cut);
        Assert.False(cut.Find(".note-area").ClassList.Contains("split"));
        cut.WaitForAssertion(() => Assert.Null(Saved()), Wait);
        Assert.Single(cut.FindAll(".top-bar button.split-open"));
    }

    // AC-7: not split, no pane, no split class and no setSplit call.
    [Fact]
    public async Task NotSplit_NoPanes()
    {
        (IRenderedComponent<Main> cut, _) = await OpenAsync("Alpha");

        Assert.Empty(cut.FindAll(".note-pane"));
        Assert.Empty(cut.FindAll(".pane-divider"));
        Assert.False(cut.Find(".note-area").ClassList.Contains("split"));
        Assert.False(cut.Find(".layout").ClassList.Contains("split"));
        Assert.Empty(data.Splits());
    }

    // AC-9, AC-12: the divider's drag sets the divider from the box and the pointer without a render, clamped, and
    // its release saves once; its keys step by 5 and jump to the bounds.
    [Fact]
    public async Task Divider_DragAndKeys()
    {
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenAsync("Alpha", "Beta");
        await SplitAsync(cut, js, "Beta");
        cut.WaitForAssertion(() => Assert.NotNull(Saved()), Wait);
        IElement divider = cut.Find(".pane-divider");
        Assert.Equal("separator", divider.GetAttribute("role"));
        Assert.Equal("vertical", divider.GetAttribute("aria-orientation"));
        Assert.Equal("Resize panes", divider.GetAttribute("aria-label"));
        Assert.Equal("0", divider.GetAttribute("tabindex"));
        Assert.Equal("50", divider.GetAttribute("aria-valuenow"));
        Assert.Equal("20", divider.GetAttribute("aria-valuemin"));
        Assert.Equal("80", divider.GetAttribute("aria-valuemax"));
        int saves = 0;
        data.Actions!.BeforeWrite = () => Interlocked.Increment(ref saves);

        await StaleClick.FireAsync(cut, ".pane-divider", e => e.TriggerEventAsync("onpointerdown", new PointerEventArgs { Button = 0, Buttons = 1, ClientX = 500 }));
        int renders = cut.RenderCount;
        await StaleClick.FireAsync(cut, ".layout", e => e.TriggerEventAsync("onpointermove", new PointerEventArgs { Buttons = 1, ClientX = 300 }));
        await StaleClick.FireAsync(cut, ".layout", e => e.TriggerEventAsync("onpointermove", new PointerEventArgs { Buttons = 1, ClientX = 50 }));
        Assert.Equal(renders, cut.RenderCount);
        Assert.Equal([50, 30, 20], data.Splits());
        Assert.Equal(0, saves);

        await StaleClick.FireAsync(cut, ".layout", e => e.TriggerEventAsync("onpointerup", new PointerEventArgs { ClientX = 50 }));
        cut.WaitForAssertion(() => Assert.Equal(new SplitLayout("Alpha", "Beta", 20), Saved()), Wait);
        Assert.Equal("20", cut.Find(".pane-divider").GetAttribute("aria-valuenow"));
        Assert.Equal(1, Volatile.Read(ref saves));

        await StaleClick.KeyDownAsync(cut, ".pane-divider", new KeyboardEventArgs { Key = "ArrowRight" });
        cut.WaitForAssertion(() => Assert.Equal(new SplitLayout("Alpha", "Beta", 25), Saved()), Wait);
        await StaleClick.KeyDownAsync(cut, ".pane-divider", new KeyboardEventArgs { Key = "End" });
        cut.WaitForAssertion(() => Assert.Equal(new SplitLayout("Alpha", "Beta", 80), Saved()), Wait);
        await StaleClick.KeyDownAsync(cut, ".pane-divider", new KeyboardEventArgs { Key = "ArrowRight" });
        await StaleClick.KeyDownAsync(cut, ".pane-divider", new KeyboardEventArgs { Key = "Home" });
        cut.WaitForAssertion(() => Assert.Equal(new SplitLayout("Alpha", "Beta", 20), Saved()), Wait);
        await StaleClick.KeyDownAsync(cut, ".pane-divider", new KeyboardEventArgs { Key = "ArrowLeft" });
        await StaleClick.KeyDownAsync(cut, ".pane-divider", new KeyboardEventArgs { Key = "ArrowRight" });
        cut.WaitForAssertion(() => Assert.Equal(new SplitLayout("Alpha", "Beta", 25), Saved()), Wait);
        Assert.Equal([50, 30, 20, 25, 80, 20, 25], data.Splits());
        Assert.Equal(5, Volatile.Read(ref saves));
    }

    // AC-10, 1144: a page opens in the active pane, the other pane keeps its note; closing it keeps the split and shows
    // the same two notes, active pane and divider.
    [Fact]
    public async Task Page_OpensInTheActivePane_ClosingKeepsSplit()
    {
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenAsync("Alpha", "Beta");
        await SplitAsync(cut, js, "Beta");
        await StaleClick.KeyDownAsync(cut, ".pane-divider", new KeyboardEventArgs { Key = "ArrowLeft" });
        cut.WaitForAssertion(() => Assert.Equal(new SplitLayout("Alpha", "Beta", 45), Saved()), Wait);
        int mounts = js.Calls("ContextEditor.mount").Count;

        await RunPalette(cut, "/settings");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".note-pane.active > .settings-panel")), Wait);
        Assert.Equal([false, true], cut.FindAll(".note-pane > .pane-note").Select(note => note.HasAttribute("hidden")));

        await StaleClick.ClickAsync(cut, ".settings-panel button.close");
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".settings-panel")), Wait);
        Assert.All(cut.FindAll(".note-pane > .pane-note"), note => Assert.False(note.HasAttribute("hidden")));
        AssertPanes(cut, ("Alpha", false), ("Beta", true));
        Assert.Equal("45", cut.Find(".pane-divider").GetAttribute("aria-valuenow"));
        Assert.Equal(mounts, js.Calls("ContextEditor.mount").Count);
    }

    // AC-11: focus mode while split keeps both panes and hides the strip and both sidebars; the CSS does not cap the
    // split note column at 72ch and marks the active pane with a 2px accent top border (--accent-strong, see build.md).
    [Fact]
    public async Task FocusMode_KeepsBothPanes()
    {
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenAsync("Alpha", "Beta");
        await SplitAsync(cut, js, "Beta");

        await RunPalette(cut, "/focus");

        cut.WaitForAssertion(() => Assert.True(cut.Find(".layout").ClassList.Contains("focus")), Wait);
        Assert.True(cut.Find(".layout").ClassList.Contains("split"));
        Assert.Equal(2, cut.FindAll(".note-pane").Count);
        Assert.Equal(2, cut.FindAll(".note-pane .note-editor").Count);
        Assert.True(cut.Find("nav.activity-strip").HasAttribute("hidden"));
        Assert.True(cut.Find("aside.notes-region").HasAttribute("hidden"));
        Assert.True(cut.Find("aside.todos-region").HasAttribute("hidden"));
        Assert.Empty(cut.FindAll(".sidebar-resizer"));

        string css = ThemeContrastCssTests.Css();
        Assert.Matches(@"\.layout\.focus\.split > \.current-region \{\s*max-width: none;", css);
        Assert.Matches(@"\.note-pane \{[^}]*border-top: 2px solid transparent;", css);
        Assert.Matches(@"\.note-pane\.active \{\s*border-top-color: var\(--accent-strong\);", css);
    }

    // AC-12: a refused save shows the red line and keeps the split for the session.
    [Fact]
    public async Task SaveFails_RedLine_SplitKept()
    {
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenAsync("Alpha", "Beta");
        Directory.CreateDirectory(Path.Combine(data.Root, SettingsStore.FileName));

        await SplitAsync(cut, js, "Beta");

        cut.WaitForAssertion(() => Assert.Equal(DesktopActions.SplitNotSavedText, cut.Find(".main-status").TextContent), Wait);
        Assert.Contains("red", cut.Find(".main-status").ClassName, StringComparison.Ordinal);
        AssertPanes(cut, ("Alpha", false), ("Beta", true));
    }

    // AC-12, AC-15: a rename of a shown note keeps it in its pane under the new name and saves the split again.
    [Fact]
    public async Task Rename_KeepsPane_Saved()
    {
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenAsync("Alpha", "Beta");
        await SplitAsync(cut, js, "Beta");
        cut.WaitForAssertion(() => Assert.Equal(new SplitLayout("Alpha", "Beta", 50), Saved()), Wait);

        await MainTests.ChooseAsync(cut, "rename");
        await StaleClick.InputAsync(cut, ".rename-title", new ChangeEventArgs { Value = "Delta" });
        await StaleClick.KeyDownAsync(cut, ".rename-title", new KeyboardEventArgs { Key = "Enter" });

        cut.WaitForAssertion(() => AssertPanes(cut, ("Alpha", false), ("Delta", true)), Wait);
        cut.WaitForAssertion(() => Assert.Equal(new SplitLayout("Alpha", "Delta", 50), Saved()), Wait);
        await data.State!.ReloadsSettled().WaitAsync(Wait);
        await cut.InvokeAsync(() => { });
        AssertPanes(cut, ("Alpha", false), ("Delta", true));
    }

    // AC-15: a note deleted in the app or outside it closes its pane; the other stays as the single page.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Delete_ClosesItsPane(bool inApp)
    {
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenAsync("Alpha", "Beta");
        await SplitAsync(cut, js, "Beta");

        if (inApp)
        {
            await MainTests.ChooseAsync(cut, "delete");
            await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");
        }
        else
        {
            File.Delete(Path.Combine(data.Root, "Alpha.md"));
            await data.State!.Refresh();
        }

        string left = inApp ? "Alpha" : "Beta";
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".note-pane")), Wait);
        cut.WaitForAssertion(() => Assert.Equal(left, Title(cut)), Wait);
        WaitForReady(cut);
        cut.WaitForAssertion(() => Assert.Null(Saved()), Wait);
    }

    // AC-14: closing a pane whose save fails asks first; Cancel keeps both panes, Discard closes it.
    [Fact]
    public async Task ClosePane_SaveFails_AsksFirst()
    {
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenAsync("Alpha", "Beta");
        await SplitAsync(cut, js, "Beta");
        EditorInterop beta = PageOf(js, "Beta");
        js.EditUnsavable("# Beta\n\nUnsaved\n");
        await cut.InvokeAsync(() => beta.OnDirty(true));

        await StaleClick.FireAsync(cut, () => cut.FindAll(".note-pane .pane-close")[1], e => e.ClickAsync(new MouseEventArgs()));

        cut.WaitForAssertion(() => Assert.Equal("Discard changes to Beta?", cut.Find("[role=dialog] .question").TextContent), Wait);
        await StaleClick.ClickAsync(cut, "[role=dialog] button.cancel");
        Assert.Equal(2, cut.FindAll(".note-pane").Count);

        await StaleClick.FireAsync(cut, () => cut.FindAll(".note-pane .pane-close")[1], e => e.ClickAsync(new MouseEventArgs()));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[role=dialog]")), Wait);
        js.Edit("# Alpha\n");
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".note-pane")), Wait);
        cut.WaitForAssertion(() => Assert.Equal("Alpha", Title(cut)), Wait);
        Assert.Equal("# Beta\n", File.ReadAllText(Path.Combine(data.Root, "Beta.md")));
    }

    // AC-14: opening another note in a pane saves its unsaved text first.
    [Fact]
    public async Task OpenInPane_SavesFirst()
    {
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenAsync("Alpha", "Beta", "Gamma");
        await SplitAsync(cut, js, "Beta");
        await js.Change(cut, "# Beta\n\nTyped\n");

        await OpenNote(cut, js, "Gamma");

        AssertPanes(cut, ("Alpha", false), ("Gamma", true));
        Assert.Equal("# Beta\n\nTyped\n", File.ReadAllText(Path.Combine(data.Root, "Beta.md")));
    }

    // AC-14: closing the window saves the unsaved text of the pane that is not active too.
    [Fact]
    public async Task WindowClose_SavesInactivePane()
    {
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenAsync("Alpha", "Beta");
        await SplitAsync(cut, js, "Beta");
        EditorInterop alpha = PageOf(js, "Alpha");
        // The editors share one fake page: the active pane's editor (Beta) reports no edit, so only Alpha's text is new.
        string betaHost = HostOf(js, "Beta");
        data.Bunit.JSInterop.Setup<bool>("ContextEditor.isDirty", i => ((ElementReference)i.Arguments[0]!).Id == betaHost).SetResult(false);
        js.Edit("# Alpha\n\nClosing\n");
        await cut.InvokeAsync(async () =>
        {
            await alpha.OnDirty(true);
            await alpha.OnChanged();
        });

        Assert.True(data.Guard.Closing());

        await data.Closed.WaitAsync(Wait);
        Assert.Equal(1, data.CloseCalls);
        Assert.Equal("# Alpha\n\nClosing\n", File.ReadAllText(Path.Combine(data.Root, "Alpha.md")));
        Assert.Equal("# Beta\n", File.ReadAllText(Path.Combine(data.Root, "Beta.md")));
    }

    // 1070 AC-14: changing the meeting headings saves the inactive pane's unsaved text first (a failed save holds the
    // change back) and then shows the new text in both panes.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MeetingHeadings_InactivePane_SavedFirst_BothReloaded(bool saveFails)
    {
        const string Meeting = "Meetings/Weekly/2026-10-22";
        data.WriteNote("Meetings", "# Meetings\n");
        data.WriteFile(Path.Combine("Meetings", "Weekly.md"), "# Weekly\n");
        data.WriteFile(Path.Combine("Meetings", "Weekly", "2026-10-22.md"), "# 2026-10-22\n");
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenAsync("Alpha", "Beta");
        await SplitAsync(cut, js, "Beta");
        File.WriteAllText(Path.Combine(data.Root, "Beta.md"), $"[[{Meeting}#2026-10-22]]\n");
        await cut.InvokeAsync(() => cut.FindComponents<NoteEditor>().Single(e => e.Instance.Name == "Beta").Instance.ReloadAsync());
        // The editors share one fake page: only Alpha's editor, in the inactive pane, reports the edit.
        string betaHost = HostOf(js, "Beta");
        data.Bunit.JSInterop.Setup<bool>("ContextEditor.isDirty", i => ((ElementReference)i.Arguments[0]!).Id == betaHost).SetResult(false);
        string typed = $"# Alpha\n\n[[{Meeting}#2026-10-22]]\n";
        if (saveFails)
        {
            js.EditUnsavable(typed);
        }
        else
        {
            js.Edit(typed);
        }

        await RunPalette(cut, "/settings");
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Find(".settings-panel").TextContent, StringComparison.Ordinal), Wait);
        await StaleClick.ClickAsync(cut, "button.meeting-headings-check");

        if (saveFails)
        {
            cut.WaitForAssertion(() => Assert.Equal("Save Alpha first.", cut.Find(".meeting-headings-result").TextContent), Wait);
            Assert.Equal("# Alpha\n", File.ReadAllText(Path.Combine(data.Root, "Alpha.md")));
            Assert.Empty(cut.FindAll("[role=dialog]"));
            return;
        }

        cut.WaitForAssertion(
            () => Assert.Equal(
                "Change the heading of 1 meeting note to title and date? Links in 2 notes are updated too.",
                cut.Find("[role=dialog] .question").TextContent),
            Wait);
        Assert.Equal(typed, File.ReadAllText(Path.Combine(data.Root, "Alpha.md")));
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".meeting-headings-result")), Wait);
        cut.WaitForAssertion(() => Assert.False(cut.Find("button.meeting-headings-check").HasAttribute("disabled")), Wait);

        string link = $"[[{Meeting}#Weekly 2026-10-22]]\n";
        Assert.Equal("# Alpha\n\n" + link, LastText(js, "Alpha"));
        Assert.Equal(link, LastText(js, "Beta"));

        // An edit in the inactive pane after the run saves without a conflict.
        js.Edit("# Alpha\n\nLater\n");
        NoteEditor alpha = cut.FindComponents<NoteEditor>().Single(e => e.Instance.Name == "Alpha").Instance;
        Assert.True(await cut.InvokeAsync(() => alpha.SaveFirstAsync()));
        Assert.Equal("# Alpha\n\nLater\n", File.ReadAllText(Path.Combine(data.Root, "Alpha.md")));
    }

    // 1079 AC-13: a backup saves the inactive pane's unsaved text first; a failed save means no backup.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Backup_InactivePane_SavedFirst(bool saveFails)
    {
        string target = data.Outside("backups");
        Directory.CreateDirectory(target);
        data.Dialog.BackupFolder = target;
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenAsync("Alpha", "Beta");
        await SplitAsync(cut, js, "Beta");
        // The editors share one fake page: only Alpha's editor, in the inactive pane, reports the edit.
        string betaHost = HostOf(js, "Beta");
        data.Bunit.JSInterop.Setup<bool>("ContextEditor.isDirty", i => ((ElementReference)i.Arguments[0]!).Id == betaHost).SetResult(false);
        if (saveFails)
        {
            js.EditUnsavable("# Alpha\n");
        }
        else
        {
            js.Edit("# Alpha\n\nTyped\n");
        }

        await RunPalette(cut, "/settings");
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Find(".settings-panel").TextContent, StringComparison.Ordinal), Wait);
        await StaleClick.ClickAsync(cut, "button.backup-now");
        // Any result ends the wait, so a refusal fails with its own text (job 1167).
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".backup-result")), Wait);
        IElement result = cut.Find(".backup-result");

        if (saveFails)
        {
            Assert.Equal("Save Alpha first.", result.TextContent);
            Assert.Contains("red", result.ClassList);
            Assert.Empty(Directory.GetFileSystemEntries(target));
            return;
        }

        Assert.StartsWith("Backed up ", result.TextContent, StringComparison.Ordinal);
        Assert.Contains("accent", result.ClassList);
        using System.IO.Compression.ZipArchive zip = System.IO.Compression.ZipFile.OpenRead(Assert.Single(Directory.GetFiles(target)));
        using StreamReader reader = new StreamReader(zip.GetEntry("Alpha.md")!.Open());
        Assert.Equal("# Alpha\n\nTyped\n", await reader.ReadToEndAsync());
    }

    // The markdown of the note's latest mount.
    private static string LastText(EditorJs js, string name) =>
        (string)js.Calls("ContextEditor.mount").Last(c => (string?)c.Arguments[4] == name).Arguments[1]!;

    // Writes the notes, renders Main and opens the first one as the single page.
    private async Task<(IRenderedComponent<Main> Cut, EditorJs Js)> OpenAsync(params string[] names)
    {
        foreach (string name in names)
        {
            data.WriteNote(name, $"# {name}\n");
        }

        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await OpenNote(cut, js, names[0]);
        return (cut, js);
    }

    private async Task OpenNote(IRenderedComponent<Main> cut, EditorJs js, string name)
    {
        await data.State!.ReloadsSettled().WaitAsync(Wait);
        await NoteOpener.OpenAsync(cut, name);
        cut.WaitForAssertion(() => Assert.Equal(name, js.MountedName()), Wait);
        cut.WaitForAssertion(() => Assert.Equal(name, Title(cut)), Wait);
        WaitForReady(cut);
    }

    // Clicks Split view, picks the note in the switcher and waits until both panes show and are loaded.
    private async Task SplitAsync(IRenderedComponent<Main> cut, EditorJs js, string name)
    {
        await data.State!.ReloadsSettled().WaitAsync(Wait);
        await StaleClick.ClickAsync(cut, ".top-bar button.split-open");
        await PickAsync(cut, name);
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".note-pane").Count), Wait);
        cut.WaitForAssertion(() => Assert.Equal(name, Title(cut)), Wait);
        cut.WaitForAssertion(() => Assert.Contains(js.Calls("ContextEditor.mount"), c => (string?)c.Arguments[4] == name), Wait);
        WaitForReady(cut);
    }

    private static async Task PickAsync(IRenderedComponent<Main> cut, string name)
    {
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".switcher-input")), Wait);
        await StaleClick.InputAsync(cut, ".switcher-input", new ChangeEventArgs { Value = name });
        await StaleClick.KeyDownAsync(cut, ".switcher-input", new KeyboardEventArgs { Key = "Enter" });
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".switcher-input")), Wait);
    }

    // Every editor shown is ready and the links panel shows no Loading….
    private static void WaitForReady(IRenderedComponent<Main> cut)
    {
        cut.WaitForAssertion(() => Assert.All(cut.FindComponents<NoteEditor>(), e => Assert.True(e.Instance.IsReady)), Wait);
        cut.WaitForAssertion(
            () =>
            {
                IReadOnlyList<IElement> links = cut.FindAll(".links-panel");
                Assert.NotEmpty(links);
                Assert.All(links, p => Assert.DoesNotContain("Loading…", p.TextContent, StringComparison.Ordinal));
            },
            Wait);
    }

    // The two panes, left first: each one's note and whether it is the active one (class and aria-current).
    private static void AssertPanes(IRenderedComponent<Main> cut, (string Name, bool Active) left, (string Name, bool Active) right)
    {
        IReadOnlyList<IElement> panes = cut.FindAll(".note-area.split > .note-pane");
        Assert.Equal(2, panes.Count);
        foreach ((IElement pane, (string name, bool active)) in panes.Zip([left, right]))
        {
            Assert.Equal(name, pane.GetAttribute("aria-label"));
            Assert.Equal(active, pane.ClassList.Contains("active"));
            Assert.Equal(active ? "true" : null, pane.GetAttribute("aria-current"));
            Assert.Equal(name, pane.QuerySelector(".note-title")!.GetAttribute("title"));
            Assert.Equal(active, pane.QuerySelector(".links-panel") is not null);
        }
    }

    // The title of the note the active pane shows, or of the single page's note.
    private static string? Title(IRenderedComponent<Main> cut) =>
        (cut.FindAll(".note-pane.active .note-title").FirstOrDefault() ?? cut.Find(".note-title")).GetAttribute("title");

    // The id of the element the latest mount of the note was given.
    private static string HostOf(EditorJs js, string name) =>
        ((ElementReference)js.Calls("ContextEditor.mount").Last(c => (string?)c.Arguments[4] == name).Arguments[0]!).Id;

    // The .NET object the latest mount of the note handed to the page.
    private static EditorInterop PageOf(EditorJs js, string name) =>
        ((DotNetObjectReference<EditorInterop>)js.Calls("ContextEditor.mount").Last(c => (string?)c.Arguments[4] == name).Arguments[2]!).Value;

    private static async Task RunPalette(IRenderedComponent<Main> cut, string line)
    {
        await StaleClick.KeyDownAsync(cut, ".layout", new KeyboardEventArgs { Key = "K", CtrlKey = true });
        await StaleClick.InputAsync(cut, ".palette-input", new ChangeEventArgs { Value = line });
        await StaleClick.KeyDownAsync(cut, ".palette-input", new KeyboardEventArgs { Key = "Enter" });
    }
}
