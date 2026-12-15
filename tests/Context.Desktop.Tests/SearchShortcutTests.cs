using System.Reflection;
using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace Context.Tests;

// 681: Ctrl/Cmd+Shift+U opens the top bar's search popover with its input focused; the page editor's selected text
// (SearchShortcut.Prefill) becomes its text. Ctrl/Cmd+Shift+F stays with focus mode.
public sealed class SearchShortcutTests : IDisposable
{
    // Opening a note runs DesktopState.ReadForEdit and the note area's panels behind Task.Run.
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private readonly DesktopFixture data = new();

    public void Dispose() => data.Dispose();

    // AC-1: Ctrl+Shift+U and Cmd+Shift+U (u or U) with no selection open the popover, empty, with the input focused.
    [Theory]
    [InlineData("u", true, false)]
    [InlineData("U", true, false)]
    [InlineData("u", false, true)]
    [InlineData("U", false, true)]
    public async Task Shortcut_OpensEmptyFocusedSearch(string key, bool ctrl, bool meta)
    {
        IRenderedComponent<Main> cut = await OpenPlan(new EditorJs(data.Bunit));

        await StaleClick.KeyDownAsync(cut, ".layout", new KeyboardEventArgs { Key = key, CtrlKey = ctrl, MetaKey = meta, ShiftKey = true });

        WaitSearchText(cut, string.Empty);
        WaitSearchFocused(cut, 1);
    }

    // AC-1: with Alt, or without Shift (Ctrl/Cmd+U), nothing opens.
    [Theory]
    [InlineData(true, false, true, true)]
    [InlineData(false, true, true, true)]
    [InlineData(true, false, false, false)]
    [InlineData(false, true, false, false)]
    public async Task Shortcut_AltOrNoShift_OpensNothing(bool ctrl, bool meta, bool shift, bool alt)
    {
        IRenderedComponent<Main> cut = await OpenPlan(new EditorJs(data.Bunit));

        await StaleClick.KeyDownAsync(cut, ".layout", new KeyboardEventArgs { Key = "u", CtrlKey = ctrl, MetaKey = meta, ShiftKey = shift, AltKey = alt });
        await cut.InvokeAsync(() => { });

        Assert.Empty(cut.FindAll(".search-pop"));
    }

    // AC-2: the editor's selected text, made one line, is the search text, and the live search runs once for it when
    // the pause elapses.
    [Fact]
    public async Task Shortcut_SelectedText_PrefillsAndSearchesLive()
    {
        data.WriteNote("Notes", "# Notes\n\nfoo bar and more\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await OpenPlan(js);
        js.Selected = "  foo\nbar  ";

        await Shortcut(cut);

        WaitSearchText(cut, "foo bar");
        WaitSearchFocused(cut, 1);
        Assert.Single(js.Calls("ContextEditor.selectedText"));
        Assert.Equal(1, data.SearchPause.Started);
        data.SearchPause.Elapse();
        cut.WaitForAssertion(
            () => Assert.Equal(["Notes"], cut.FindAll("ul.search-pop-hits button .name").Select(b => b.TextContent).ToArray()),
            Wait);
        Assert.Equal(1, data.SearchPause.Started);
    }

    // AC-4: a sensitive note never prefills, and its editor is not asked for the selection.
    [Fact]
    public async Task Shortcut_SensitiveNote_OpensEmpty_NeverAsks()
    {
        data.Keys = FakeKeyStore.Ready();
        data.WriteSensitive("Secret", "# Secret\n");
        EditorJs js = new EditorJs(data.Bunit);
        js.Selected = "secret words";
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await NoteOpener.OpenAsync(cut, "Secret");
        cut.WaitForAssertion(() => Assert.Contains(cut.FindAll(".links-panel p"), p => p.TextContent == "Sensitive notes have no links."), Wait);
        cut.WaitForAssertion(() => Assert.True(cut.FindComponent<NoteEditor>().Instance.IsReady), Wait);

        await Shortcut(cut);

        WaitSearchText(cut, string.Empty);
        Assert.Empty(js.Calls("ContextEditor.selectedText"));
    }

    // AC-4: with a page shown, or no note open, the popover opens empty.
    [Theory]
    [InlineData(null)]
    [InlineData("/tags")]
    public async Task Shortcut_PageOrNoNote_OpensEmpty(string? page)
    {
        EditorJs js = new EditorJs(data.Bunit);
        js.Selected = "hidden words";
        IRenderedComponent<Main> cut;
        if (page is null)
        {
            cut = await data.RenderAsync<Main>();
            cut.WaitForAssertion(() => Assert.Single(cut.FindAll("button.search-open")), Wait);
        }
        else
        {
            cut = await OpenPlan(js);
            await RunPalette(cut, page);
            cut.WaitForAssertion(() => Assert.True(cut.Find(".note-area").HasAttribute("hidden")), Wait);
        }

        await Shortcut(cut);

        WaitSearchText(cut, string.Empty);
        Assert.Empty(js.Calls("ContextEditor.selectedText"));
    }

    // AC-5: pressed again while the popover is open with typed text, it stays open, keeps the text and refocuses.
    [Fact]
    public async Task Shortcut_AlreadyOpen_KeepsTextAndRefocuses()
    {
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await OpenPlan(js);
        await Shortcut(cut);
        WaitSearchText(cut, string.Empty);
        WaitSearchFocused(cut, 1);
        await StaleClick.InputAsync(cut, ".search-pop input", new ChangeEventArgs { Value = "abc" });
        js.Selected = "other";

        await Shortcut(cut);

        WaitSearchFocused(cut, 2);
        WaitSearchText(cut, "abc");
        Assert.Single(cut.FindAll(".search-pop"));
    }

    // AC-6: nothing opens while the palette, the switcher or a dialog is open, or an action runs.
    [Theory]
    [InlineData("palette")]
    [InlineData("switcher")]
    [InlineData("discard")]
    [InlineData("delete")]
    [InlineData("rename")]
    [InlineData("mark-sensitive")]
    [InlineData("make-plain")]
    [InlineData("share")]
    [InlineData("restore")]
    [InlineData("running")]
    public async Task Shortcut_WhileAsking_OpensNothing(string open)
    {
        data.Keys = FakeKeyStore.Ready();
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut;
        if (open == "make-plain")
        {
            data.WriteSensitive("Secret", "# Secret\n");
            cut = await data.RenderAsync<Main>();
            await NoteOpener.OpenAsync(cut, "Secret");
            cut.WaitForAssertion(() => Assert.Contains(cut.FindAll(".links-panel p"), p => p.TextContent == "Sensitive notes have no links."), Wait);
            cut.WaitForAssertion(() => Assert.True(cut.FindComponent<NoteEditor>().Instance.IsReady), Wait);
        }
        else
        {
            data.WriteNote("Other", "see [[Plan]]\n");
            string folder = Path.Combine(data.Root, NoteHistory.FolderName, "Plan");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "20261029T080000000Z.md"), "old\n");
            cut = await OpenPlan(js);
        }

        switch (open)
        {
            case "palette":
                await StaleClick.KeyDownAsync(cut, ".layout", new KeyboardEventArgs { Key = "k", CtrlKey = true });
                cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".palette")), Wait);
                break;
            case "switcher":
                await StaleClick.KeyDownAsync(cut, ".layout", new KeyboardEventArgs { Key = "p", MetaKey = true });
                cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".switcher")), Wait);
                break;
            case "discard":
                js.EditUnsavable("# Plan\n\nUnsaved\n");
                await NoteOpener.OpenAsync(cut, "Other");
                cut.WaitForAssertion(() => Assert.Equal("Discard changes to Plan?", cut.Find("[role=dialog] .question").TextContent), Wait);
                break;
            case "rename":
                await MainTests.ChooseAsync(cut, "rename");
                await StaleClick.InputAsync(cut, ".rename-title", new ChangeEventArgs { Value = "Project" });
                await StaleClick.KeyDownAsync(cut, ".note-toolbar .rename-title", new KeyboardEventArgs { Key = "Enter" });
                cut.WaitForElement("[role=dialog]", Wait);
                break;
            case "restore":
                await MainTests.ChooseAsync(cut, "history");
                cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".history-row button")), Wait);
                await StaleClick.ClickAsync(cut, ".history-row button");
                cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("button.restore-version")), Wait);
                await StaleClick.ClickAsync(cut, "button.restore-version");
                cut.WaitForElement("[role=dialog]", Wait);
                break;
            case "running":
                // No action can be held mid-run from a test, so the flag every action Main starts sets is set directly.
                FieldInfo running = typeof(Main).GetField("running", BindingFlags.Instance | BindingFlags.NonPublic)!;
                await cut.InvokeAsync(() => running.SetValue(cut.Instance, true));
                break;
            default:
                await MainTests.ChooseAsync(cut, open);
                cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[role=dialog]")), Wait);
                break;
        }

        js.Selected = "foo";
        await Shortcut(cut);
        await Shortcut(cut, meta: true);
        await cut.InvokeAsync(() => { });

        Assert.Empty(cut.FindAll(".search-pop"));
        Assert.Empty(js.Calls("ContextEditor.selectedText"));
    }

    // AC-6: Ctrl/Cmd+K and Ctrl/Cmd+P still open the palette and the switcher.
    [Theory]
    [InlineData("k", true, false, ".palette")]
    [InlineData("k", false, true, ".palette")]
    [InlineData("p", true, false, ".switcher")]
    [InlineData("p", false, true, ".switcher")]
    public async Task PaletteAndSwitcherKeys_StillOpen(string key, bool ctrl, bool meta, string shown)
    {
        IRenderedComponent<Main> cut = await OpenPlan(new EditorJs(data.Bunit));

        await StaleClick.KeyDownAsync(cut, ".layout", new KeyboardEventArgs { Key = key, CtrlKey = ctrl, MetaKey = meta });

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(shown)), Wait);
        Assert.Empty(cut.FindAll(".search-pop"));
    }

    // AC-7: Ctrl/Cmd+Shift+F still toggles focus mode and opens no search; Ctrl/Cmd+Shift+U does not toggle focus mode.
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task FocusKey_StaysWithFocusMode(bool ctrl, bool meta)
    {
        IRenderedComponent<Main> cut = await OpenPlan(new EditorJs(data.Bunit));

        await StaleClick.KeyDownAsync(cut, ".layout", new KeyboardEventArgs { Key = "F", CtrlKey = ctrl, MetaKey = meta, ShiftKey = true });
        cut.WaitForAssertion(() => Assert.True(cut.Find(".layout").ClassList.Contains("focus")), Wait);
        Assert.Empty(cut.FindAll(".search-pop"));

        await Shortcut(cut, meta);
        WaitSearchText(cut, string.Empty);
        Assert.True(cut.Find(".layout").ClassList.Contains("focus"));

        await StaleClick.KeyDownAsync(cut, ".search-pop input", new KeyboardEventArgs { Key = "Escape" });
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".search-pop")), Wait);
        await StaleClick.KeyDownAsync(cut, ".layout", new KeyboardEventArgs { Key = "f", CtrlKey = ctrl, MetaKey = meta, ShiftKey = true });
        cut.WaitForAssertion(() => Assert.False(cut.Find(".layout").ClassList.Contains("focus")), Wait);
        Assert.Empty(cut.FindAll(".search-pop"));
    }

    // AC-3: controls, newlines and tabs become single spaces, the text is trimmed and cut to 200 chars.
    [Theory]
    [InlineData("", "")]
    [InlineData("   ", "")]
    [InlineData("\r\n\t \u0085 ", "")]
    [InlineData("  foo\nbar  ", "foo bar")]
    [InlineData("a\r\nb\tc\u0001d\u007fe\u0090f", "a b c d e f")]
    [InlineData("one  \t two\n\n\nthree", "one two three")]
    public void Prefill_MakesOneTrimmedLine(string selected, string expected) =>
        Assert.Equal(expected, SearchShortcut.Prefill(selected));

    // AC-3: longer text is cut to 200 chars; a surrogate pair at chars 199-200 (0-based, across the cut) is dropped whole.
    [Fact]
    public void Prefill_CutsTo200_WithoutSplittingAPair()
    {
        Assert.Equal(new string('a', 200), SearchShortcut.Prefill(new string('a', 250)));

        string pair = "\U0001F600";
        Assert.Equal(new string('b', 199), SearchShortcut.Prefill(new string('b', 199) + pair + "tail"));

        // A pair that ends at the 200th char fits and is kept.
        Assert.Equal(new string('c', 198) + pair, SearchShortcut.Prefill(new string('c', 198) + pair + "tail"));

        // A cut that ends on a space leaves no trailing space.
        Assert.Equal(new string('d', 199), SearchShortcut.Prefill(new string('d', 199) + " more"));
    }

    private async Task<IRenderedComponent<Main>> OpenPlan(EditorJs js)
    {
        data.WriteNote("Plan", "# Plan\n");
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        int mounts = js.Calls("ContextEditor.mount").Count;
        await NoteOpener.OpenAsync(cut, "Plan");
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
        return cut;
    }

    private static async Task RunPalette(IRenderedComponent<Main> cut, string line)
    {
        await StaleClick.KeyDownAsync(cut, ".layout", new KeyboardEventArgs { Key = "K", CtrlKey = true });
        await StaleClick.InputAsync(cut, ".palette-input", new ChangeEventArgs { Value = line });
        await StaleClick.KeyDownAsync(cut, ".palette-input", new KeyboardEventArgs { Key = "Enter" });
    }

    private static Task Shortcut(IRenderedComponent<Main> cut, bool meta = false) =>
        StaleClick.KeyDownAsync(cut, ".layout", new KeyboardEventArgs { Key = "U", CtrlKey = !meta, MetaKey = meta, ShiftKey = true });

    // Waits until the popover's input exists with the expected value.
    private static void WaitSearchText(IRenderedComponent<Main> cut, string text) =>
        cut.WaitForAssertion(
            () => Assert.Equal(text, Assert.Single(cut.FindAll(".search-pop input")).GetAttribute("value") ?? string.Empty),
            Wait);

    // Waits until the popover's input was given the focus count times (the id comes from TopBar's field; job 491).
    private void WaitSearchFocused(IRenderedComponent<Main> cut, int count)
    {
        string id = ElementRefs.Id<TopBar, Main>(cut, "searchField");
        cut.WaitForAssertion(
            () => Assert.Equal(
                count,
                data.JsCalls().Count(i => i.Identifier == "Blazor._internal.domWrapper.focus" && i.Arguments[0] is ElementReference r && r.Id == id)),
            Wait);
    }
}
