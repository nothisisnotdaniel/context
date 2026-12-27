using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components.Web;

namespace Context.Tests;

// 608: the sidebar's icon strip on the left edge (Main's nav.activity-strip with the left toggle and ActivityStrip):
// the page buttons in both sidebar states, and the pinned notes' icons while the left sidebar is collapsed.
public sealed class ActivityStripTests : IDisposable
{
    // Opening a note and the note area's panels load behind Task.Run; every wait passes this bounded timeout.
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private static readonly string[] Buttons = ["triage-open", "people-open", "tags-open", "todos-open", "decisions-open", "settings-open"];

    private static readonly string[] Labels = ["Triage", "People", "Tags", "Todos", "Decisions", "Settings"];

    // The note area's panels that load behind Task.Run; a wait after opening a note waits until each one is in.
    private static readonly string[] BackgroundPanels = [".links-panel", ".person-panel", ".item-panel", ".history-panel"];

    private readonly DesktopFixture data = new();

    public void Dispose() => data.Dispose();

    private static string Layout(bool leftCollapsed) =>
        "{\"sidebars\":{\"left\":{\"width\":240,\"collapsed\":" + (leftCollapsed ? "true" : "false")
        + "},\"right\":{\"width\":280,\"collapsed\":false}}}";

    // Renders Main with the left sidebar in the given state and waits until the layout is applied and every load the
    // page starts by itself has rendered.
    private async Task<IRenderedComponent<Main>> RenderMainAsync(bool leftCollapsed)
    {
        data.WriteFile(SettingsStore.FileName, Layout(leftCollapsed));
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        Assert.True(await data.SidebarsSet.WaitAsync(Wait));
        cut.WaitForAssertion(() => Assert.Equal(leftCollapsed, cut.Find(".layout").ClassList.Contains("left-collapsed")), Wait);
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup, StringComparison.Ordinal), Wait);
        await data.State!.ReloadsSettled().WaitAsync(Wait);
        await cut.InvokeAsync(() => { });
        return cut;
    }

    // Waits until the note area's own loads have rendered after a note was opened.
    private static void WaitForNoteArea(IRenderedComponent<Main> cut)
    {
        foreach (string panel in BackgroundPanels)
        {
            cut.WaitForAssertion(
                () => Assert.All(cut.FindAll(panel), p => Assert.DoesNotContain("Loading…", p.TextContent, StringComparison.Ordinal)),
                Wait);
        }
    }

    private static async Task OpenAsync(IRenderedComponent<Main> cut, EditorJs js, string name)
    {
        int mounts = js.Calls("ContextEditor.mount").Count;
        await NoteOpener.OpenAsync(cut, name);
        cut.WaitForAssertion(() => Assert.Equal(mounts + 1, js.Calls("ContextEditor.mount").Count), Wait);
        cut.WaitForAssertion(() => Assert.True(cut.FindComponent<NoteEditor>().Instance.IsReady), Wait);
        WaitForNoteArea(cut);
    }

    private static string[] PinLabels(IRenderedComponent<Main> cut) =>
        cut.FindAll(".activity-strip button.strip-pin").Select(b => b.GetAttribute("aria-label")!).ToArray();

    // AC-1, AC-2: the strip is the layout's first child with the toggle and the six buttons in order; they are the
    // same, attribute for attribute, after collapsing (except the toggle's label, aria-expanded and chevron).
    [Fact]
    public async Task Main_StripFirst_SameButtonsExpandedAndCollapsed()
    {
        data.WriteNote("Plan", "# Plan\n");
        IRenderedComponent<Main> cut = await RenderMainAsync(false);

        IElement nav = cut.Find(".layout").Children[0];
        Assert.Equal("nav", nav.LocalName);
        Assert.True(nav.ClassList.Contains("activity-strip"));
        Assert.Equal("Sidebar", nav.GetAttribute("aria-label"));
        IElement[] children = nav.Children.ToArray();
        Assert.Equal(7, children.Length);
        Assert.True(children[0].ClassList.Contains("left-toggle"));
        Assert.Equal(Buttons, children.Skip(1).Select(b => b.ClassName!).ToArray());
        Assert.Equal(Labels, children.Skip(1).Select(b => b.GetAttribute("aria-label")!).ToArray());
        Assert.Equal(Labels, children.Skip(1).Select(b => b.GetAttribute("title")!).ToArray());
        string[] expanded = children.Skip(1).Select(b => b.OuterHtml).ToArray();
        Assert.Equal("true", children[0].GetAttribute("aria-expanded"));
        IElement logoSvg = Assert.Single(children[0].QuerySelectorAll("svg"));
        Assert.Equal("true", logoSvg.GetAttribute("aria-hidden"));
        Assert.True(logoSvg.ClassList.Contains("toggle-mark"));
        // 672 AC-1, AC-2, AC-5, 687 AC-8: the app icon's book, one of each part, fixed colours, white outline ring, no id.
        IElement ring = Assert.Single(logoSvg.QuerySelectorAll(".book-ring"));
        Assert.Single(logoSvg.QuerySelectorAll(".book-outer"));
        IElement page = Assert.Single(logoSvg.QuerySelectorAll(".book-page"));
        IElement cover = Assert.Single(logoSvg.QuerySelectorAll(".book-cover"));
        Assert.Single(logoSvg.QuerySelectorAll(".book-spine"));
        IElement mark = Assert.Single(logoSvg.QuerySelectorAll(".book-mark"));
        IElement lines = Assert.Single(logoSvg.QuerySelectorAll(".book-lines"));
        Assert.Equal(2, lines.Children.Count(c => c.LocalName == "path"));
        Assert.Equal(2, lines.Children.Length);
        Assert.Equal("#FFFFFF", ring.GetAttribute("fill"), StringComparer.OrdinalIgnoreCase);
        Assert.Equal("#FFFFFF", ring.GetAttribute("stroke"), StringComparer.OrdinalIgnoreCase);
        Assert.Equal("#222222", cover.GetAttribute("fill"), StringComparer.OrdinalIgnoreCase);
        Assert.Equal("#FFFFFF", page.GetAttribute("fill"), StringComparer.OrdinalIgnoreCase);
        Assert.Equal("#E6007E", mark.GetAttribute("fill"), StringComparer.OrdinalIgnoreCase);
        Assert.Empty(logoSvg.QuerySelectorAll("rect, circle, polyline, defs, [id]"));
        Assert.DoesNotContain("var(", logoSvg.OuterHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("currentColor", logoSvg.OuterHtml, StringComparison.OrdinalIgnoreCase);
        // 672 AC-3, 687 AC-8: the logo's eight paths are the app icon's eight paths, in order.
        System.Xml.Linq.XDocument icon = System.Xml.Linq.XDocument.Load(Path.Combine(RepoFiles.Root(), "src", "Context.Desktop", "Assets", "context-icon.svg"));
        string[] iconPaths = icon.Descendants().Where(e => e.Name.LocalName == "path").Select(e => (string)e.Attribute("d")!).ToArray();
        Assert.Equal(8, iconPaths.Length);
        Assert.Equal(iconPaths, logoSvg.QuerySelectorAll("path").Select(e => e.GetAttribute("d")!).ToArray());
        string logo = logoSvg.OuterHtml;
        Assert.Empty(cut.FindAll(".notes-region .notes-bar"));

        await StaleClick.ClickAsync(cut, ".activity-strip .left-toggle");

        cut.WaitForAssertion(() => Assert.True(cut.Find(".layout").ClassList.Contains("left-collapsed")), Wait);
        IElement collapsedNav = cut.Find(".layout").Children[0];
        Assert.True(collapsedNav.ClassList.Contains("activity-strip"));
        IElement[] after = collapsedNav.Children.ToArray();
        Assert.Equal(7, after.Length);
        Assert.True(after[0].ClassList.Contains("left-toggle"));
        Assert.Equal("false", after[0].GetAttribute("aria-expanded"));
        Assert.Equal("Expand left sidebar", after[0].GetAttribute("aria-label"));
        Assert.Equal("Expand left sidebar", after[0].GetAttribute("title"));
        Assert.Equal(logo, after[0].QuerySelector("svg")!.OuterHtml);
        Assert.Equal(expanded, after.Skip(1).Select(b => b.OuterHtml).ToArray());
        Assert.Empty(cut.FindAll(".strip-pinned"));
    }

    // AC-1: each button is icon-only, typed, named and has one decorative svg in currentColor (26px).
    [Theory]
    [InlineData("triage-open", "Triage")]
    [InlineData("people-open", "People")]
    [InlineData("tags-open", "Tags")]
    [InlineData("todos-open", "Todos")]
    [InlineData("decisions-open", "Decisions")]
    [InlineData("settings-open", "Settings")]
    public async Task Buttons_AreIconOnly_WithSafeSvg(string cls, string label)
    {
        IRenderedComponent<ActivityStrip> cut = await data.RenderAsync<ActivityStrip>();

        IElement button = cut.Find($"button.{cls}");
        Assert.Equal(label, button.GetAttribute("aria-label"));
        Assert.Equal(label, button.GetAttribute("title"));
        Assert.Equal("button", button.GetAttribute("type"));
        Assert.Equal(string.Empty, button.TextContent.Trim());
        IElement svg = Assert.Single(button.QuerySelectorAll("svg"));
        Assert.Equal("true", svg.GetAttribute("aria-hidden"));
        Assert.Equal("false", svg.GetAttribute("focusable"));
        Assert.Equal("26", svg.GetAttribute("width"));
        string markup = svg.OuterHtml;
        foreach (string banned in new[] { "<script", "href", "src=", "url(", "style" })
        {
            Assert.DoesNotContain(banned, markup, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Contains("currentColor", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("#", markup, StringComparison.Ordinal);
    }

    // 488 AC-3, AC-4 (moved from NotesPanel): Todos is a checkbox icon, Decisions the exclamation mark.
    [Fact]
    public async Task TodosAndDecisions_KeepTheirIcons()
    {
        IRenderedComponent<ActivityStrip> cut = await data.RenderAsync<ActivityStrip>();

        IElement todos = cut.Find("button.todos-open svg");
        Assert.Single(todos.QuerySelectorAll("rect"));
        Assert.Single(todos.QuerySelectorAll("polyline"));
        Assert.Empty(todos.QuerySelectorAll("line"));
        IElement decisions = cut.Find("button.decisions-open svg");
        Assert.Single(decisions.QuerySelectorAll("line"));
        Assert.Single(decisions.QuerySelectorAll("circle"));
        Assert.Empty(cut.FindAll("button.search-open"));
    }

    // AC-3 (was 137, 138, 239 AC-1/AC-3 on NotesPanel): each button calls its own callback once and changes nothing.
    [Fact]
    public async Task Buttons_CallTheirCallbacks_ChangeNothing()
    {
        data.WriteNote("Plan", "#work\n");
        Dictionary<string, int> asked = Buttons.ToDictionary(b => b, _ => 0);
        await data.RefreshAsync();
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root);
        IRenderedComponent<ActivityStrip> cut = data.Bunit.Render<ActivityStrip>(p => p
            .Add(s => s.OnTriage, () => asked["triage-open"]++)
            .Add(s => s.OnPeople, () => asked["people-open"]++)
            .Add(s => s.OnTags, () => asked["tags-open"]++)
            .Add(s => s.OnTodos, () => asked["todos-open"]++)
            .Add(s => s.OnDecisions, () => asked["decisions-open"]++)
            .Add(s => s.OnSettings, () => asked["settings-open"]++));

        foreach (string button in Buttons)
        {
            await StaleClick.ClickAsync(cut, "button." + button);
            Assert.Equal(1, asked[button]);
        }

        Assert.All(asked.Values, n => Assert.Equal(1, n));
        Assert.Equal(before, FileSnapshot.Take(data.Root));
    }

    // AC-3: each strip button opens its page in both sidebar states; a collapsed sidebar stays collapsed.
    [Theory]
    [InlineData("triage-open", ".triage-panel", false)]
    [InlineData("people-open", ".people-panel", false)]
    [InlineData("tags-open", ".tags-panel", false)]
    [InlineData("todos-open", ".all-todos-panel", false)]
    [InlineData("decisions-open", ".decisions-panel", false)]
    [InlineData("settings-open", ".settings-panel", false)]
    [InlineData("triage-open", ".triage-panel", true)]
    [InlineData("people-open", ".people-panel", true)]
    [InlineData("tags-open", ".tags-panel", true)]
    [InlineData("todos-open", ".all-todos-panel", true)]
    [InlineData("decisions-open", ".decisions-panel", true)]
    [InlineData("settings-open", ".settings-panel", true)]
    public async Task Button_OpensItsPage(string button, string page, bool collapsed)
    {
        data.WriteNote("Plan", "# Plan\n");
        IRenderedComponent<Main> cut = await RenderMainAsync(collapsed);

        await StaleClick.ClickAsync(cut, ".activity-strip button." + button);

        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Find(page).TextContent, StringComparison.Ordinal), Wait);
        Assert.Single(cut.FindAll(page));
        // Every page, the decisions view too (job 804), replaces the note area.
        Assert.True(cut.Find(".note-area").HasAttribute("hidden"));
        Assert.Equal(collapsed, cut.Find(".layout").ClassList.Contains("left-collapsed"));
    }

    // AC-5, AC-7: collapsed, the strip lists the pinned notes after the buttons in pinned order, the same rows as the
    // panel's pinned list (a missing note left out, a sensitive note included and marked locked).
    [Fact]
    public async Task Collapsed_ShowsPinnedIcons_SameRowsAsPanel()
    {
        data.WriteNote("Alpha", "a");
        data.WriteNote("beta", "b");
        data.Keys = FakeKeyStore.Ready();
        data.WriteSensitive("Secret", "x");
        data.WritePinned("beta", "Gone", "Secret", "Alpha");

        IRenderedComponent<Main> cut = await RenderMainAsync(true);

        cut.WaitForAssertion(() => Assert.Equal(["beta", "Secret (locked)", "Alpha"], PinLabels(cut)), Wait);
        IElement nav = cut.Find("nav.activity-strip");
        IElement list = nav.LastElementChild!;
        Assert.Equal("ul", list.LocalName);
        Assert.True(list.ClassList.Contains("strip-pinned"));
        Assert.Equal("Pinned notes", list.GetAttribute("aria-label"));
        Assert.True(nav.Children[^2].ClassList.Contains("settings-open"));
        IElement[] pins = cut.FindAll(".strip-pin").ToArray();
        Assert.Equal(["beta", "Secret (locked)", "Alpha"], pins.Select(p => p.GetAttribute("title")!).ToArray());
        Assert.Equal(["B", "S", "A"], pins.Select(p => p.TextContent).ToArray());
        Assert.All(pins, p => Assert.Equal("button", p.GetAttribute("type")));
        Assert.All(pins, p => Assert.Null(p.GetAttribute("aria-current")));
        Assert.Equal(
            ["beta", "Secret", "Alpha"],
            cut.FindAll(".notes-region ul.pinned-notes button.name").Select(b => b.GetAttribute("title")!).ToArray());
    }

    // 696 AC-3: folding the panel's Pinned section leaves the collapsed strip's pinned icons as they are.
    [Fact]
    public async Task Collapsed_FoldingPinned_KeepsStripPins()
    {
        data.WriteNote("Alpha", "a");
        data.WriteNote("beta", "b");
        data.WritePinned("beta", "Alpha");

        IRenderedComponent<Main> cut = await RenderMainAsync(true);
        cut.WaitForAssertion(() => Assert.Equal(["beta", "Alpha"], PinLabels(cut)), Wait);

        await StaleClick.ClickAsync(cut, ".notes-region button.section-fold[aria-controls='sidebar-pinned']");

        cut.WaitForAssertion(() => Assert.True(cut.Find("#sidebar-pinned").HasAttribute("hidden")), Wait);
        Assert.Equal(["beta", "Alpha"], PinLabels(cut));
        Assert.Equal(["B", "A"], cut.FindAll(".strip-pin").Select(p => p.TextContent).ToArray());
    }

    // AC-6: expanded, the strip has no pinned icons and the panel shows them; collapsed with no pins, no list either.
    [Fact]
    public async Task Expanded_NoPinnedIcons_PanelShowsThem()
    {
        data.WriteNote("Alpha", "a");
        data.WritePinned("Alpha");

        IRenderedComponent<Main> cut = await RenderMainAsync(false);

        Assert.Single(cut.FindAll(".notes-region ul.pinned-notes button.name[title='Alpha']"));
        Assert.Empty(cut.FindAll(".strip-pinned"));
        Assert.Empty(cut.FindAll(".strip-pin"));
    }

    [Fact]
    public async Task Collapsed_NoPins_NoList()
    {
        data.WriteNote("Alpha", "a");

        IRenderedComponent<Main> cut = await RenderMainAsync(true);

        Assert.Empty(cut.FindAll(".strip-pinned"));
        Assert.Empty(cut.FindAll(".strip-pin"));
    }

    // AC-5, AC-6: the component alone draws the pins only when Collapsed is true.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Component_PinsOnlyWhenCollapsed(bool collapsed)
    {
        data.WriteNote("Alpha", "a");
        data.WritePinned("Alpha");
        await data.RefreshAsync();

        IRenderedComponent<ActivityStrip> cut = data.Bunit.Render<ActivityStrip>(p => p.Add(s => s.Collapsed, collapsed));

        Assert.Equal(collapsed ? 1 : 0, cut.FindAll("ul.strip-pinned button.strip-pin").Count);
        Assert.Equal(6, cut.FindAll("button").Count - (collapsed ? 1 : 0));
    }

    // AC-7: a title with a bidi override shows the placeholder, never the raw character (a control character can't
    // be in a pinned name: NoteStore.ValidateTitle refuses it, so Label is checked with one directly); a locked note
    // adds " (locked)"; the open note's icon has aria-current.
    [Fact]
    public async Task Pin_UnsafeTitle_ShowsPlaceholder_OpenNoteIsCurrent()
    {
        data.WriteNote("\u202Eevil", "x");
        data.WriteNote("Plan", "x");
        data.WritePinned("\u202Eevil", "Plan");
        await data.RefreshAsync();

        IRenderedComponent<ActivityStrip> cut = data.Bunit.Render<ActivityStrip>(p => p.Add(s => s.Collapsed, true).Add(s => s.OpenName, "Plan"));

        IElement[] pins = cut.FindAll(".strip-pin").ToArray();
        Assert.Equal(2, pins.Length);
        Assert.Equal("\uFFFDevil", pins[0].GetAttribute("aria-label"));
        Assert.Equal("\uFFFDevil", pins[0].GetAttribute("title"));
        Assert.Equal("\uFFFD", pins[0].TextContent);
        Assert.Null(pins[0].GetAttribute("aria-current"));
        Assert.Equal("Plan", pins[1].GetAttribute("title"));
        Assert.Equal("P", pins[1].TextContent);
        Assert.Equal("page", pins[1].GetAttribute("aria-current"));
        Assert.DoesNotContain('\u202E', cut.Markup);
    }

    [Theory]
    [InlineData("\u0007Bell", false, "\uFFFDBell")]
    [InlineData("two\nlines", false, "two lines")]
    [InlineData("Secret", true, "Secret (locked)")]
    [InlineData("\u2066x\u2069", true, "\uFFFDx\uFFFD (locked)")]
    public void Label_CleansTheTitle(string title, bool locked, string expected)
    {
        Assert.Equal(expected, ActivityStrip.Label(title, locked));
        Assert.Equal(expected[..1].ToUpperInvariant(), ActivityStrip.Initial(ActivityStrip.Shown(title)));
    }

    // AC-7: the icon text is the first text element upper-cased, so an accented letter or emoji stays whole.
    [Theory]
    [InlineData("plan", "P")]
    [InlineData("éclair", "É")]
    [InlineData("\U0001F680 launch", "\U0001F680")]
    [InlineData("", "")]
    public void Initial_FirstTextElementUpperCased(string title, string expected)
    {
        Assert.Equal(expected, ActivityStrip.Initial(title));
    }

    // AC-8: a click on a pinned icon opens that note like its row in the panel; the sidebar stays collapsed.
    [Fact]
    public async Task PinClick_OpensTheNote_SidebarStaysCollapsed()
    {
        data.WriteNote("Alpha", "# Alpha\n");
        data.WriteNote("Beta", "# Beta\n");
        data.WritePinned("Alpha", "Beta");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await RenderMainAsync(true);
        cut.WaitForAssertion(() => Assert.Equal(["Alpha", "Beta"], PinLabels(cut)), Wait);
        int mounts = js.Calls("ContextEditor.mount").Count;

        await StaleClick.ClickAsync(cut, ".strip-pin[aria-label='Beta']");

        cut.WaitForAssertion(() => Assert.Equal(mounts + 1, js.Calls("ContextEditor.mount").Count), Wait);
        cut.WaitForAssertion(() => Assert.True(cut.FindComponent<NoteEditor>().Instance.IsReady), Wait);
        WaitForNoteArea(cut);
        cut.WaitForAssertion(() => Assert.Equal("page", cut.Find(".strip-pin[aria-label='Beta']").GetAttribute("aria-current")), Wait);
        Assert.Equal("Beta", cut.Find(".current-region .note-title").TextContent);
        Assert.Null(cut.Find(".strip-pin[aria-label='Alpha']").GetAttribute("aria-current"));
        Assert.True(cut.Find(".layout").ClassList.Contains("left-collapsed"));
        Assert.True(new SettingsStore(data.Root).ReadSidebars().LeftCollapsed);

        await StaleClick.ClickAsync(cut, ".strip-pin[aria-label='Alpha']");

        cut.WaitForAssertion(() => Assert.Equal("page", cut.Find(".strip-pin[aria-label='Alpha']").GetAttribute("aria-current")), Wait);
        WaitForNoteArea(cut);
        Assert.Equal("Alpha", cut.Find(".current-region .note-title").TextContent);
        Assert.Null(cut.Find(".strip-pin[aria-label='Beta']").GetAttribute("aria-current"));
    }

    // AC-9: pinning and unpinning through the note menu while collapsed adds and removes the icon, with no expand.
    [Fact]
    public async Task PinThroughMenu_WhileCollapsed_AddsThenRemovesIcon()
    {
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await RenderMainAsync(true);
        await OpenAsync(cut, js, "Plan");
        Assert.Empty(cut.FindAll(".strip-pinned"));

        await MainTests.OpenMenuAsync(cut);
        await StaleClick.FireAsync(cut, () => cut.Find(".page-menu button.pin"), e => e.ClickAsync(new MouseEventArgs()));

        cut.WaitForAssertion(() => Assert.Equal(["Plan"], PinLabels(cut)), Wait);
        Assert.Equal("page", cut.Find(".strip-pin").GetAttribute("aria-current"));
        Assert.True(cut.Find(".layout").ClassList.Contains("left-collapsed"));

        await MainTests.OpenMenuAsync(cut);
        await StaleClick.ClickAsync(cut, ".page-menu button.pin");

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".strip-pinned")), Wait);
        Assert.Empty(new PinnedNotesStore(data.Root).Read());
        Assert.True(cut.Find(".layout").ClassList.Contains("left-collapsed"));
    }

    // Job 1065 AC-11, AC-12: a collapsed pin of a meeting note has its title and date as label and tooltip and the
    // title's initial, for an old and a new note, cleaned and encoded.
    [Fact]
    public async Task Collapsed_MeetingNotes_ShowTitleAndDate()
    {
        data.WriteMeeting("old sync", "2026-10-28", "# 2026-10-28\n");
        data.WriteMeeting("New", "2026-10-29", "# New 2026-10-29\n");
        data.WriteMeeting(DesktopFixture.OddMeeting, "2026-10-29", "# 2026-10-29\n");
        data.WritePinned("Meetings/old sync/2026-10-28", "Meetings/New/2026-10-29", $"Meetings/{DesktopFixture.OddMeeting}/2026-10-29");
        string[] shown = ["old sync 2026-10-28", "New 2026-10-29", DesktopFixture.OddMeetingShown + " 2026-10-29"];

        IRenderedComponent<Main> cut = await RenderMainAsync(true);

        cut.WaitForAssertion(() => Assert.Equal(shown, PinLabels(cut)), Wait);
        IElement[] pins = cut.FindAll(".strip-pin").ToArray();
        Assert.Equal(shown, pins.Select(p => p.GetAttribute("title")!).ToArray());
        Assert.Equal(["O", "N"], pins[..2].Select(p => p.TextContent).ToArray());
    }
}
