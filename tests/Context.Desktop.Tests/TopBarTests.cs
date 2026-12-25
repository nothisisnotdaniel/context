using System.Reflection;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;

namespace Context.Tests;

// 200: the top bar's More actions menu, and 213: its month calendar, rendered on their own (no files; Today and
// Selected are fixed parameters, never the clock). 492: the Search popover's live results, with FakeSearchPause and a
// fake live search whose results the test completes; the only waits are for those results to render.
public sealed class TopBarTests : IDisposable
{
    // The live search's pause continues on the thread pool before it renders; every wait passes this bounded timeout.
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private readonly BunitContext context = new();
    private readonly FakeSearchPause pause = new();
    private readonly FakeLiveSearch liveSearch = new();
    private readonly List<(string Note, string Text)> openedHits = [];
    private readonly List<string> chosen = [];
    private readonly List<DateOnly> picked = [];
    private readonly List<string> searched = [];

    public TopBarTests()
    {
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddSingleton<ISearchPause>(pause);
        // Job 948: the calendar's DayPicker prevents its move keys' default through EditorInterop.
        context.Services.AddTransient<EditorInterop>();
    }

    public void Dispose() => context.Dispose();

    private static IReadOnlyList<PageAction> Actions() =>
    [
        new PageAction("rename", "Rename"),
        new PageAction("history", "History", false),
        new PageAction("delete", "Delete"),
    ];

    private IRenderedComponent<TopBar> Render(IReadOnlyList<PageAction> actions, bool disabled = false) =>
        context.Render<TopBar>(p => p
            .Add(c => c.PageActions, actions)
            .Add(c => c.PageActionsDisabled, disabled)
            .Add(c => c.OnPageAction, EventCallback.Factory.Create<string>(this, id => chosen.Add(id)))
            .Add(c => c.OnSearch, EventCallback.Factory.Create<string>(this, text => searched.Add(text))));

    private IRenderedComponent<TopBar> RenderCalendar(DateOnly today, DateOnly? selected) =>
        context.Render<TopBar>(p => p
            .Add(c => c.Today, today)
            .Add(c => c.Selected, selected)
            .Add(c => c.OnPick, EventCallback.Factory.Create<DateOnly>(this, day => picked.Add(day))));

    private static IRenderedComponent<TopBar> OpenCalendar(IRenderedComponent<TopBar> cut)
    {
        StaleClick.Fire(() => cut.Find("button.day-pick-open"), e => e.ClickAsync(new MouseEventArgs()));
        return cut;
    }

    private static string GridLabel(IRenderedComponent<TopBar> cut) =>
        cut.Find(".day-pick table[role=grid]").GetAttribute("aria-label") ?? string.Empty;

    private static IElement FocusDay(IRenderedComponent<TopBar> cut)
    {
        IReadOnlyList<IElement> stops = cut.FindAll(".day-pick button.day[tabindex='0']");
        return Assert.Single(stops);
    }

    private static IElement Day(IRenderedComponent<TopBar> cut, DateOnly day) =>
        cut.Find($".day-pick button.day[aria-label='{day.ToString("dddd, d MMMM yyyy", System.Globalization.CultureInfo.InvariantCulture)}']");

    private static void DayKey(IRenderedComponent<TopBar> cut, string key) =>
        StaleClick.Fire(() => FocusDay(cut), e => e.KeyDownAsync(new KeyboardEventArgs { Key = key }));

    private static void MenuKey(IRenderedComponent<TopBar> cut, string key) =>
        StaleClick.Fire(() => cut.Find(".page-menu"), e => e.KeyDownAsync(new KeyboardEventArgs { Key = key }));

    // The id of the TopBar element reference at the path (job 491: read from the field, not from the markup, which a
    // later render leaves without it).
    private static string Ref(IRenderedComponent<TopBar> cut, string path) => ElementRefs.Id<TopBar, TopBar>(cut, path);

    // The id of the calendar's focus day button (tabindex 0): its index in the grid names its DayPicker field item.
    private static string FocusDayRef(IRenderedComponent<TopBar> cut)
    {
        int index = cut.FindAll(".day-pick button.day").ToList().FindIndex(b => b.GetAttribute("tabindex") == "0");
        Assert.True(index >= 0, "no focus day in the calendar");
        return ElementRefs.Id<DayPicker, TopBar>(cut, $"dayButtons[{index}]");
    }

    private string? LastFocusId()
    {
        // Read on the renderer's dispatcher, where the calls are recorded (job 491).
        IReadOnlyList<JSRuntimeInvocation> calls = BoundedWait.Result(
            context.Renderer.Dispatcher.InvokeAsync(() => context.JSInterop.Invocations
                .Where(i => i.Identifier == "Blazor._internal.domWrapper.focus")
                .ToList()),
            BoundedWait.Dispatcher,
            "TopBarTests.LastFocusId on the renderer's dispatcher");
        if (calls.Count == 0)
        {
            return null;
        }

        return Assert.IsType<ElementReference>(calls[^1].Arguments[0]).Id;
    }

    // Job 1005 AC-4, AC-10: On this day shows only when there are matches, right after Journal, as an icon button with
    // an inline svg; a click calls OnOnThisDay.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OnThisDayButton_ShowsOnlyWithMatches(bool hasMatches)
    {
        int opens = 0;
        IRenderedComponent<TopBar> cut = context.Render<TopBar>(p => p
            .Add(c => c.PageActions, Actions())
            .Add(c => c.HasOnThisDay, hasMatches)
            .Add(c => c.OnOnThisDay, EventCallback.Factory.Create(this, () => opens++)));

        string[] classes = cut.FindAll(".top-bar-buttons > button").Select(b => b.ClassName ?? string.Empty).ToArray();
        if (!hasMatches)
        {
            Assert.Equal(["today-open", "journal-page-open", "capture-open", "day-pick-open", "page-menu-open"], classes);
            Assert.Empty(cut.FindAll("button.on-this-day-open"));
            return;
        }

        Assert.Equal(
            ["today-open", "journal-page-open", "on-this-day-open", "capture-open", "day-pick-open", "page-menu-open"], classes);
        IElement button = cut.Find("button.on-this-day-open");
        Assert.Equal("button", button.GetAttribute("type"));
        Assert.Equal("On this day", button.GetAttribute("aria-label"));
        Assert.Equal("On this day", button.GetAttribute("title"));
        Assert.NotNull(button.QuerySelector("svg"));
        Assert.Equal(string.Empty, button.TextContent.Trim());
        StaleClick.Fire(() => cut.Find("button.on-this-day-open"), e => e.ClickAsync(new MouseEventArgs()));
        Assert.Equal(1, opens);
    }

    // Job 806 AC-6: Split view shows only when the page allows it, after Pick a day and before More actions; a click
    // calls OnSplit.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SplitButton_ShowsOnlyWhenAllowed(bool canSplit)
    {
        int splits = 0;
        IRenderedComponent<TopBar> cut = context.Render<TopBar>(p => p
            .Add(c => c.PageActions, Actions())
            .Add(c => c.CanSplit, canSplit)
            .Add(c => c.OnSplit, EventCallback.Factory.Create(this, () => splits++)));

        string[] classes = cut.FindAll(".top-bar-buttons > button").Select(b => b.ClassName ?? string.Empty).ToArray();
        if (!canSplit)
        {
            Assert.Equal(["today-open", "journal-page-open", "capture-open", "day-pick-open", "page-menu-open"], classes);
            return;
        }

        Assert.Equal(["today-open", "journal-page-open", "capture-open", "day-pick-open", "split-open", "page-menu-open"], classes);
        IElement split = cut.Find("button.split-open");
        Assert.Equal("button", split.GetAttribute("type"));
        Assert.Equal("Split view", split.GetAttribute("aria-label"));
        Assert.Equal("Split view", split.GetAttribute("title"));
        StaleClick.Fire(() => cut.Find("button.split-open"), e => e.ClickAsync(new MouseEventArgs()));
        Assert.Equal(1, splits);
    }

    // AC-1: the … button is last, after Pick a day, closed; a click opens the menu.
    [Fact]
    public void Render_MenuButtonLast_ClickOpensMenu()
    {
        IRenderedComponent<TopBar> cut = Render(Actions());

        IReadOnlyList<IElement> buttons = cut.FindAll(".top-bar-buttons > button");
        Assert.Equal(
            ["today-open", "journal-page-open", "capture-open", "day-pick-open", "page-menu-open"],
            buttons.Select(b => b.ClassName ?? string.Empty).ToArray());
        IElement open = buttons[^1];
        Assert.Equal("button", open.GetAttribute("type"));
        Assert.Equal("More actions", open.GetAttribute("aria-label"));
        Assert.Equal("More actions", open.GetAttribute("title"));
        Assert.Equal("menu", open.GetAttribute("aria-haspopup"));
        Assert.Equal("false", open.GetAttribute("aria-expanded"));
        Assert.False(open.HasAttribute("disabled"));
        Assert.Empty(cut.FindAll(".page-menu"));

        StaleClick.Fire(() => cut.Find("button.page-menu-open"), e => e.ClickAsync(new MouseEventArgs()));

        Assert.Equal("true", cut.Find("button.page-menu-open").GetAttribute("aria-expanded"));
        IElement menu = cut.Find("div.page-menu[role=menu]");
        Assert.Equal("More actions", menu.GetAttribute("aria-label"));
        IReadOnlyList<IElement> items = cut.FindAll(".page-menu button");
        Assert.Equal(["Rename", "History", "Delete"], items.Select(b => b.TextContent).ToArray());
        Assert.Equal(["rename", "history", "delete"], items.Select(b => b.ClassName ?? string.Empty).ToArray());
        Assert.Equal(["menuitem", "menuitemcheckbox", "menuitem"], items.Select(b => b.GetAttribute("role") ?? string.Empty).ToArray());
        Assert.Equal("false", items[1].GetAttribute("aria-checked"));
        Assert.All(items, b => Assert.Equal("button", b.GetAttribute("type")));
        Assert.All(items, b => Assert.Equal("-1", b.GetAttribute("tabindex")));

        StaleClick.Fire(() => cut.Find("button.page-menu-open"), e => e.ClickAsync(new MouseEventArgs()));

        Assert.Empty(cut.FindAll(".page-menu"));
        Assert.Equal("false", cut.Find("button.page-menu-open").GetAttribute("aria-expanded"));
    }

    // 241 AC-3: labels, titles and svgs stay, and no button sets a tabindex (DOM order is Tab order). 695: the search
    // pill sits in .top-bar-search and keeps its label, its one svg and no tabindex.
    [Fact]
    public void Render_ButtonsKeepLabelsAndNoTabindex()
    {
        IRenderedComponent<TopBar> cut = Render(Actions());

        string[] expected = ["Today", "Journal", "Capture", "Pick a day", "More actions"];
        IReadOnlyList<IElement> buttons = cut.FindAll(".top-bar-buttons > button");
        Assert.Equal(expected, buttons.Select(b => b.GetAttribute("aria-label") ?? string.Empty).ToArray());
        Assert.Equal(expected, buttons.Select(b => b.GetAttribute("title") ?? string.Empty).ToArray());
        Assert.All(buttons, b => Assert.Single(b.QuerySelectorAll("svg")));
        Assert.All(buttons, b => Assert.False(b.HasAttribute("tabindex")));

        IElement pill = cut.Find(".top-bar-search > button.search-open");
        Assert.Equal("Search", pill.GetAttribute("aria-label"));
        Assert.Equal("Search", pill.GetAttribute("title"));
        Assert.Single(pill.QuerySelectorAll("svg"));
        Assert.False(pill.HasAttribute("tabindex"));
    }

    // 703 AC-2, AC-3: the Journal button sits right after Today with the stacked-pages icon, and a click calls
    // OnJournal once (Main shows the journal, as /journal does).
    [Fact]
    public async Task Journal_AfterToday_StackedPagesIcon_ClickCallsOnJournal()
    {
        int journals = 0;
        IRenderedComponent<TopBar> cut = context.Render<TopBar>(p => p
            .Add(c => c.OnJournal, EventCallback.Factory.Create(this, () => journals++)));

        IElement button = cut.Find(".top-bar-buttons > button.today-open + button.journal-page-open");
        Assert.Equal("button", button.GetAttribute("type"));
        Assert.Equal("Journal", button.GetAttribute("aria-label"));
        Assert.Equal("Journal", button.GetAttribute("title"));
        Assert.False(button.HasAttribute("tabindex"));
        IElement svg = Assert.Single(button.QuerySelectorAll("svg"));
        Assert.Equal(
            ["0 0 24 24", "18", "18", "none", "currentColor", "2", "round", "round", "true", "false"],
            new[] { "viewBox", "width", "height", "fill", "stroke", "stroke-width", "stroke-linecap", "stroke-linejoin", "aria-hidden", "focusable" }
                .Select(a => svg.GetAttribute(a) ?? string.Empty).ToArray());
        IElement rect = Assert.Single(svg.QuerySelectorAll("rect"));
        Assert.Equal(
            ["8", "3", "13", "15", "2"],
            new[] { "x", "y", "width", "height", "rx" }.Select(a => rect.GetAttribute(a) ?? string.Empty).ToArray());
        Assert.Equal(
            ["M4 7v12a2 2 0 0 0 2 2h10", "M11.5 8h6M11.5 12h6"],
            svg.QuerySelectorAll("path").Select(e => e.GetAttribute("d") ?? string.Empty).ToArray());
        Assert.Equal(3, svg.Children.Length);
        Assert.Empty(button.QuerySelectorAll("img"));

        await cut.InvokeAsync(() => cut.Find("button.journal-page-open").ClickAsync(new MouseEventArgs()));

        Assert.Equal(1, journals);
        Assert.Empty(cut.FindAll(".capture-pop, .search-pop, .day-pick, .page-menu"));
    }

    // AC-7: no actions, no … button.
    [Fact]
    public void Render_NoActions_NoMenuButton()
    {
        IRenderedComponent<TopBar> cut = Render([]);

        Assert.Empty(cut.FindAll("button.page-menu-open"));
        Assert.Equal(
            ["today-open", "journal-page-open", "capture-open", "day-pick-open"],
            cut.FindAll(".top-bar-buttons > button").Select(b => b.ClassName ?? string.Empty).ToArray());
    }

    // AC-8: disabled while busy, and an open menu closes when the parent disables it.
    [Fact]
    public void Disabled_ButtonDisabled_OpenMenuHidden()
    {
        IRenderedComponent<TopBar> cut = Render(Actions(), disabled: true);
        Assert.True(cut.Find("button.page-menu-open").HasAttribute("disabled"));

        IRenderedComponent<TopBar> other = Render(Actions());
        StaleClick.Fire(() => other.Find("button.page-menu-open"), e => e.ClickAsync(new MouseEventArgs()));
        Assert.Single(other.FindAll(".page-menu"));
        other.Render(p => p.Add(c => c.PageActionsDisabled, true));

        Assert.Empty(other.FindAll(".page-menu"));
        Assert.True(other.Find("button.page-menu-open").HasAttribute("disabled"));
        Assert.Equal("false", other.Find("button.page-menu-open").GetAttribute("aria-expanded"));
        Assert.Empty(chosen);
    }

    // A menu hidden by an empty list or by disabling stays closed when the actions come back.
    [Fact]
    public void HiddenMenu_StaysClosed_WhenActionsReturn()
    {
        IRenderedComponent<TopBar> cut = Render(Actions());

        StaleClick.Fire(() => cut.Find("button.page-menu-open"), e => e.ClickAsync(new MouseEventArgs()));
        cut.Render(p => p.Add(c => c.PageActions, []));
        Assert.Empty(cut.FindAll("button.page-menu-open"));
        cut.Render(p => p.Add(c => c.PageActions, Actions()));
        Assert.Empty(cut.FindAll(".page-menu"));
        Assert.Equal("false", cut.Find("button.page-menu-open").GetAttribute("aria-expanded"));

        StaleClick.Fire(() => cut.Find("button.page-menu-open"), e => e.ClickAsync(new MouseEventArgs()));
        cut.Render(p => p.Add(c => c.PageActionsDisabled, true));
        cut.Render(p => p.Add(c => c.PageActionsDisabled, false));
        Assert.Empty(cut.FindAll(".page-menu"));
        Assert.Empty(chosen);
    }

    // AC-9: opening focuses the first item; arrows move and wrap; Return runs the focused item and closes the menu.
    [Fact]
    public void Keys_ArrowsWrap_EnterRunsFocusedItem()
    {
        IRenderedComponent<TopBar> cut = Render(Actions());

        StaleClick.Fire(() => cut.Find("button.page-menu-open"), e => e.ClickAsync(new MouseEventArgs()));
        string? first = Ref(cut, "items[0]");
        string? second = Ref(cut, "items[1]");
        string? last = Ref(cut, "items[^1]");
        Assert.Equal(first, LastFocusId());

        MenuKey(cut, "ArrowDown");
        Assert.Equal(second, LastFocusId());

        MenuKey(cut, "ArrowDown");
        MenuKey(cut, "ArrowDown");
        Assert.Equal(first, LastFocusId());

        MenuKey(cut, "ArrowUp");
        Assert.Equal(last, LastFocusId());
        Assert.Empty(chosen);

        MenuKey(cut, "Enter");

        Assert.Equal(["delete"], chosen);
        Assert.Empty(cut.FindAll(".page-menu"));
        Assert.Equal("false", cut.Find("button.page-menu-open").GetAttribute("aria-expanded"));
    }

    // AC-9: Esc closes the menu, runs nothing and gives the focus back to the … button.
    [Fact]
    public void Keys_Escape_ClosesAndFocusesMenuButton()
    {
        IRenderedComponent<TopBar> cut = Render(Actions());
        string? button = Ref(cut, "menuButton");

        StaleClick.Fire(() => cut.Find("button.page-menu-open"), e => e.ClickAsync(new MouseEventArgs()));
        MenuKey(cut, "ArrowDown");
        MenuKey(cut, "Escape");

        Assert.Empty(cut.FindAll(".page-menu"));
        Assert.Empty(chosen);
        Assert.Equal(button, LastFocusId());
    }

    // OnPageAction receives the clicked item's id once; the menu closes.
    [Fact]
    public void Click_Item_RaisesItsIdOnce()
    {
        IRenderedComponent<TopBar> cut = Render(Actions());

        StaleClick.Fire(() => cut.Find("button.page-menu-open"), e => e.ClickAsync(new MouseEventArgs()));
        StaleClick.Fire(() => cut.Find(".page-menu button.history"), e => e.ClickAsync(new MouseEventArgs()));

        Assert.Equal(["history"], chosen);
        Assert.Empty(cut.FindAll(".page-menu"));
    }

    // AC-10: the backdrop closes the menu and raises nothing.
    [Fact]
    public void Backdrop_ClosesWithoutRunning()
    {
        IRenderedComponent<TopBar> cut = Render(Actions());

        StaleClick.Fire(() => cut.Find("button.page-menu-open"), e => e.ClickAsync(new MouseEventArgs()));
        StaleClick.Fire(() => cut.Find(".page-menu-backdrop"), e => e.ClickAsync(new MouseEventArgs()));

        Assert.Empty(cut.FindAll(".page-menu"));
        Assert.Empty(cut.FindAll(".page-menu-backdrop"));
        Assert.Empty(chosen);
        Assert.Equal("false", cut.Find("button.page-menu-open").GetAttribute("aria-expanded"));
    }

    // 213 AC-1: the calendar opens with its backdrop; no input, a grid labelled with the month, the same visible header.
    [Fact]
    public void Calendar_Opens_GridLabelledWithMonth_NoInput()
    {
        IRenderedComponent<TopBar> cut = OpenCalendar(RenderCalendar(new DateOnly(2026, 11, 18), new DateOnly(2026, 11, 18)));

        Assert.Single(cut.FindAll(".day-pick-backdrop"));
        Assert.Empty(cut.FindAll(".day-pick input"));
        Assert.Equal("November 2026", GridLabel(cut));
        Assert.Equal("November 2026", cut.Find(".day-pick .day-pick-month").TextContent);
        Assert.Equal("true", cut.Find("button.day-pick-open").GetAttribute("aria-expanded"));
    }

    // 213 AC-2: prev and next are icon-only, named, and show the month before or after.
    [Fact]
    public void Calendar_PrevNext_IconOnly_ChangeMonth()
    {
        IRenderedComponent<TopBar> cut = OpenCalendar(RenderCalendar(new DateOnly(2026, 11, 18), null));

        foreach ((string css, string label) in new[] { ("day-pick-prev", "Previous month"), ("day-pick-next", "Next month") })
        {
            IElement button = cut.Find($".day-pick button.{css}");
            Assert.Equal("button", button.GetAttribute("type"));
            Assert.Equal(label, button.GetAttribute("aria-label"));
            Assert.Equal(label, button.GetAttribute("title"));
            Assert.Equal(string.Empty, button.TextContent.Trim());
            Assert.Equal("true", button.QuerySelector("svg")?.GetAttribute("aria-hidden"));
            Assert.False(button.HasAttribute("disabled"));
        }

        StaleClick.Fire(() => cut.Find(".day-pick button.day-pick-next"), e => e.ClickAsync(new MouseEventArgs()));
        Assert.Equal("December 2026", GridLabel(cut));
        StaleClick.Fire(() => cut.Find(".day-pick button.day-pick-next"), e => e.ClickAsync(new MouseEventArgs()));
        Assert.Equal("January 2027", GridLabel(cut));
        StaleClick.Fire(() => cut.Find(".day-pick button.day-pick-prev"), e => e.ClickAsync(new MouseEventArgs()));
        StaleClick.Fire(() => cut.Find(".day-pick button.day-pick-prev"), e => e.ClickAsync(new MouseEventArgs()));
        StaleClick.Fire(() => cut.Find(".day-pick button.day-pick-prev"), e => e.ClickAsync(new MouseEventArgs()));
        Assert.Equal("October 2026", cut.Find(".day-pick .day-pick-month").TextContent);
        Assert.Single(cut.FindAll(".day-pick button.day[tabindex='0']"));
        Assert.Empty(picked);
    }

    // 213 AC-2: Previous month is disabled on January 1900, Next month on December 2100.
    [Fact]
    public void Calendar_PrevNext_DisabledAtTheRangeEnds()
    {
        IRenderedComponent<TopBar> cut = OpenCalendar(RenderCalendar(new DateOnly(2026, 11, 18), new DateOnly(1900, 1, 15)));
        Assert.Equal("January 1900", GridLabel(cut));
        Assert.True(cut.Find(".day-pick button.day-pick-prev").HasAttribute("disabled"));
        Assert.False(cut.Find(".day-pick button.day-pick-next").HasAttribute("disabled"));

        IRenderedComponent<TopBar> late = OpenCalendar(RenderCalendar(new DateOnly(2026, 11, 18), new DateOnly(2100, 12, 2)));
        Assert.Equal("December 2100", GridLabel(late));
        Assert.True(late.Find(".day-pick button.day-pick-next").HasAttribute("disabled"));
        Assert.False(late.Find(".day-pick button.day-pick-prev").HasAttribute("disabled"));
    }

    // 213 AC-3: an empty week-number header, then Mo to Su.
    [Fact]
    public void Calendar_ColumnHeaders_WeekThenMondayFirst()
    {
        IRenderedComponent<TopBar> cut = OpenCalendar(RenderCalendar(new DateOnly(2026, 11, 18), null));

        Assert.Equal(
            ["", "Mo", "Tu", "We", "Th", "Fr", "Sa", "Su"],
            cut.FindAll(".day-pick th[role=columnheader]").Select(th => th.TextContent).ToArray());
    }

    // 213 AC-4: 6 rows of 7 days from the Monday on or before the 1st; each row starts with its ISO week number.
    [Fact]
    public void Calendar_SixWeeks_FromMonday_WithIsoWeeks()
    {
        IRenderedComponent<TopBar> cut = OpenCalendar(RenderCalendar(new DateOnly(2026, 11, 18), null));

        IReadOnlyList<IElement> rows = cut.FindAll(".day-pick tbody tr");
        Assert.Equal(6, rows.Count);
        IReadOnlyList<IElement> days = cut.FindAll(".day-pick td[role=gridcell] button.day");
        Assert.Equal(42, days.Count);
        Assert.Equal("Monday, 26 October 2026", days[0].GetAttribute("aria-label"));
        Assert.Equal("Sunday, 6 December 2026", days[41].GetAttribute("aria-label"));
        string[] weeks = cut.FindAll(".day-pick th[role=rowheader]").Select(th => th.TextContent).ToArray();
        Assert.Equal(["44", "45", "46", "47", "48", "49"], weeks);
        foreach (IElement row in rows)
        {
            IElement first = Assert.IsAssignableFrom<IElement>(row.FirstElementChild);
            Assert.Equal("th", first.LocalName);
            Assert.Equal("rowheader", first.GetAttribute("role"));
            Assert.Contains("week", first.ClassList);
            Assert.Equal($"Week {first.TextContent}", first.GetAttribute("aria-label"));
        }

        StaleClick.Fire(() => cut.Find(".day-pick button.day-pick-next"), e => e.ClickAsync(new MouseEventArgs()));
        StaleClick.Fire(() => cut.Find(".day-pick button.day-pick-next"), e => e.ClickAsync(new MouseEventArgs()));
        Assert.Equal("January 2027", GridLabel(cut));
        Assert.Equal("Monday, 28 December 2026", cut.FindAll(".day-pick button.day")[0].GetAttribute("aria-label"));
        Assert.Equal("53", cut.FindAll(".day-pick th[role=rowheader]")[0].TextContent);
    }

    // 213 AC-5: every day is a button in a gridcell with its full date; other months' days are outside and clickable;
    // days past 2100-12-31 are disabled.
    [Fact]
    public void Calendar_Days_FullDateLabels_OutsideAndDisabled()
    {
        IRenderedComponent<TopBar> cut = OpenCalendar(RenderCalendar(new DateOnly(2026, 11, 18), null));

        Assert.Equal(42, cut.FindAll(".day-pick td[role=gridcell] > button.day").Count);
        IElement wednesday = Day(cut, new DateOnly(2026, 11, 18));
        Assert.Equal("Wednesday, 18 November 2026", wednesday.GetAttribute("aria-label"));
        Assert.Equal("18", wednesday.TextContent);
        Assert.DoesNotContain("outside", wednesday.ClassList);
        IElement october = Day(cut, new DateOnly(2026, 10, 26));
        Assert.Contains("outside", october.ClassList);
        Assert.Contains("outside", Day(cut, new DateOnly(2026, 12, 6)).ClassList);
        Assert.Empty(cut.FindAll(".day-pick button.day[disabled]"));

        StaleClick.Fire(() => Day(cut, new DateOnly(2026, 10, 26)), e => e.ClickAsync(new MouseEventArgs()));
        Assert.Equal([new DateOnly(2026, 10, 26)], picked);

        IRenderedComponent<TopBar> late = OpenCalendar(RenderCalendar(new DateOnly(2026, 11, 18), new DateOnly(2100, 12, 31)));
        Assert.False(Day(late, new DateOnly(2100, 12, 31)).HasAttribute("disabled"));
        Assert.True(Day(late, new DateOnly(2101, 1, 1)).HasAttribute("disabled"));
        // December 2100 runs from Mon 29 Nov 2100 to Sun 9 Jan 2101: the nine January days are disabled.
        Assert.Equal(9, late.FindAll(".day-pick button.day[disabled]").Count);
        Assert.Equal("Sunday, 9 January 2101", late.FindAll(".day-pick button.day")[41].GetAttribute("aria-label"));
    }

    // 213 AC-6: today and the selected day carry their marks; nothing else does.
    [Fact]
    public void Calendar_TodayAndSelected_Marked()
    {
        IRenderedComponent<TopBar> cut = OpenCalendar(RenderCalendar(new DateOnly(2026, 11, 18), new DateOnly(2026, 11, 20)));

        IElement today = Assert.Single(cut.FindAll(".day-pick button.day.today"));
        Assert.Equal("Wednesday, 18 November 2026", today.GetAttribute("aria-label"));
        Assert.Equal("date", today.GetAttribute("aria-current"));
        Assert.Single(cut.FindAll(".day-pick [aria-current]"));
        IElement selected = Assert.Single(cut.FindAll(".day-pick button.day.selected"));
        Assert.Equal("Friday, 20 November 2026", selected.GetAttribute("aria-label"));
        IElement cell = Assert.Single(cut.FindAll(".day-pick td[aria-selected]"));
        Assert.Equal("true", cell.GetAttribute("aria-selected"));
        Assert.Same(selected, cell.QuerySelector("button.day"));
    }

    // 213 AC-6: Today == Selected puts both marks on one button; no Selected selects nothing.
    [Fact]
    public void Calendar_TodayIsSelected_BothMarks_NullSelectsNothing()
    {
        IRenderedComponent<TopBar> cut = OpenCalendar(RenderCalendar(new DateOnly(2026, 11, 18), new DateOnly(2026, 11, 18)));
        IElement both = Assert.Single(cut.FindAll(".day-pick button.day.today.selected"));
        Assert.Equal("date", both.GetAttribute("aria-current"));
        Assert.Equal("true", both.ParentElement?.GetAttribute("aria-selected"));
        Assert.Single(cut.FindAll(".day-pick button.day.today"));
        Assert.Single(cut.FindAll(".day-pick button.day.selected"));
        Assert.Single(cut.FindAll(".day-pick td[aria-selected]"));

        IRenderedComponent<TopBar> none = OpenCalendar(RenderCalendar(new DateOnly(2026, 11, 18), null));
        Assert.Empty(none.FindAll(".day-pick button.day.selected"));
        Assert.Empty(none.FindAll(".day-pick td[aria-selected]"));
        Assert.Single(none.FindAll(".day-pick button.day.today"));
    }

    // 213 AC-7: the calendar opens on Selected's month with the focus day on it, and that button takes the focus.
    [Fact]
    public void Calendar_OpensOnSelected_FocusDayFocused()
    {
        IRenderedComponent<TopBar> cut = OpenCalendar(RenderCalendar(new DateOnly(2026, 11, 18), new DateOnly(2027, 3, 9)));

        Assert.Equal("March 2027", GridLabel(cut));
        IElement focus = FocusDay(cut);
        Assert.Equal("Tuesday, 9 March 2027", focus.GetAttribute("aria-label"));
        Assert.Equal(41, cut.FindAll(".day-pick button.day[tabindex='-1']").Count);
        Assert.Equal(FocusDayRef(cut), LastFocusId());
    }

    // 213 AC-7: without Selected it opens on today; every opening starts again from that month.
    [Fact]
    public void Calendar_OpensOnToday_ForgetsBrowsedMonth()
    {
        IRenderedComponent<TopBar> cut = OpenCalendar(RenderCalendar(new DateOnly(2026, 11, 18), null));
        Assert.Equal("Wednesday, 18 November 2026", FocusDay(cut).GetAttribute("aria-label"));
        Assert.Equal(FocusDayRef(cut), LastFocusId());

        StaleClick.Fire(() => cut.Find(".day-pick button.day-pick-next"), e => e.ClickAsync(new MouseEventArgs()));
        DayKey(cut, "PageDown");
        Assert.Equal("January 2027", GridLabel(cut));
        StaleClick.Fire(() => cut.Find("button.day-pick-open"), e => e.ClickAsync(new MouseEventArgs()));
        Assert.Empty(cut.FindAll(".day-pick"));
        StaleClick.Fire(() => cut.Find("button.day-pick-open"), e => e.ClickAsync(new MouseEventArgs()));

        Assert.Equal("November 2026", GridLabel(cut));
        Assert.Equal("Wednesday, 18 November 2026", FocusDay(cut).GetAttribute("aria-label"));
        Assert.Empty(picked);
    }

    // 213 AC-8: clicking a day raises OnPick once with that date and closes the calendar.
    [Fact]
    public void Calendar_ClickDay_PicksOnceAndCloses()
    {
        IRenderedComponent<TopBar> cut = OpenCalendar(RenderCalendar(new DateOnly(2026, 11, 18), null));

        StaleClick.Fire(() => Day(cut, new DateOnly(2026, 11, 20)), e => e.ClickAsync(new MouseEventArgs()));

        Assert.Equal([new DateOnly(2026, 11, 20)], picked);
        Assert.Empty(cut.FindAll(".day-pick"));
        Assert.Empty(cut.FindAll(".day-pick-backdrop"));
        Assert.Equal("false", cut.Find("button.day-pick-open").GetAttribute("aria-expanded"));
    }

    // 213 AC-9: arrows move by a day or a week, and crossing the month edge shows the next month.
    [Fact]
    public void Calendar_Arrows_MoveFocusDay_AcrossMonthEdge()
    {
        IRenderedComponent<TopBar> cut = OpenCalendar(RenderCalendar(new DateOnly(2026, 11, 18), new DateOnly(2026, 11, 30)));

        DayKey(cut, "ArrowRight");
        Assert.Equal("December 2026", GridLabel(cut));
        Assert.Equal("Tuesday, 1 December 2026", FocusDay(cut).GetAttribute("aria-label"));
        DayKey(cut, "ArrowLeft");
        Assert.Equal("November 2026", GridLabel(cut));
        Assert.Equal("Monday, 30 November 2026", FocusDay(cut).GetAttribute("aria-label"));
        DayKey(cut, "ArrowUp");
        Assert.Equal("Monday, 23 November 2026", FocusDay(cut).GetAttribute("aria-label"));
        DayKey(cut, "ArrowDown");
        DayKey(cut, "ArrowDown");
        Assert.Equal("December 2026", GridLabel(cut));
        Assert.Equal("Monday, 7 December 2026", FocusDay(cut).GetAttribute("aria-label"));
        Assert.Empty(picked);
    }

    // 213 AC-9: PageDown on 31 Jan 2028 gives 29 Feb 2028 (leap year); PageUp goes back to 29 Jan.
    [Fact]
    public void Calendar_PageKeys_MoveByMonth_ClampDay()
    {
        IRenderedComponent<TopBar> cut = OpenCalendar(RenderCalendar(new DateOnly(2026, 11, 18), new DateOnly(2028, 1, 31)));

        DayKey(cut, "PageDown");
        Assert.Equal("February 2028", GridLabel(cut));
        Assert.Equal("Tuesday, 29 February 2028", FocusDay(cut).GetAttribute("aria-label"));
        DayKey(cut, "PageUp");
        Assert.Equal("January 2028", GridLabel(cut));
        Assert.Equal("Saturday, 29 January 2028", FocusDay(cut).GetAttribute("aria-label"));
    }

    // 213 AC-9: no move leaves 1900-01-01..2100-12-31.
    [Theory]
    [InlineData(1900, 1, 1, "ArrowLeft")]
    [InlineData(1900, 1, 1, "ArrowUp")]
    [InlineData(1900, 1, 1, "PageUp")]
    [InlineData(2100, 12, 31, "ArrowRight")]
    [InlineData(2100, 12, 31, "ArrowDown")]
    [InlineData(2100, 12, 31, "PageDown")]
    public void Calendar_Moves_ClampedToRange(int year, int month, int day, string key)
    {
        DateOnly edge = new DateOnly(year, month, day);
        IRenderedComponent<TopBar> cut = OpenCalendar(RenderCalendar(new DateOnly(2026, 11, 18), edge));

        DayKey(cut, key);

        Assert.Equal(edge.ToString("MMMM yyyy", System.Globalization.CultureInfo.InvariantCulture), GridLabel(cut));
        Assert.Equal(edge.ToString("dddd, d MMMM yyyy", System.Globalization.CultureInfo.InvariantCulture), FocusDay(cut).GetAttribute("aria-label"));
    }

    // 213 AC-9: Enter picks the focus day once and closes; the click the browser sends after it calls nothing more.
    [Fact]
    public void Calendar_Enter_PicksOnce_ClickAfterDoesNothing()
    {
        IRenderedComponent<TopBar> cut = OpenCalendar(RenderCalendar(new DateOnly(2026, 11, 18), new DateOnly(2026, 11, 18)));
        DayKey(cut, "ArrowRight");
        IElement focus = FocusDay(cut);

        StaleClick.Fire(() => FocusDay(cut), e => e.KeyDownAsync(new KeyboardEventArgs { Key = "Enter" }));
        Assert.Empty(cut.FindAll(".day-pick"));
        // The day buttons are gone with the closed calendar, so the follow-up click reaches no handler (in the browser
        // a click already queued before that render finds the calendar closed and picks nothing).
        Assert.IsType<Bunit.Rendering.UnknownEventHandlerIdException>(Record.Exception(() => focus.Click()));

        Assert.Equal([new DateOnly(2026, 11, 19)], picked);
        Assert.Empty(cut.FindAll(".day-pick-backdrop"));
    }

    // 213 AC-9: Esc on a day closes the calendar and picks nothing.
    [Fact]
    public void Calendar_Escape_Closes()
    {
        IRenderedComponent<TopBar> cut = OpenCalendar(RenderCalendar(new DateOnly(2026, 11, 18), null));

        StaleClick.Fire(() => cut.Find(".top-bar"), e => e.KeyDownAsync(new KeyboardEventArgs { Key = "Escape" }));

        Assert.Empty(cut.FindAll(".day-pick"));
        Assert.Empty(picked);
    }

    // 948 AC-6: each opening of the calendar prevents the default of exactly DayKey's move keys on its grid, once;
    // closing it (Esc, a pick, the backdrop) releases that grid.
    [Theory]
    [InlineData("escape")]
    [InlineData("pick")]
    [InlineData("backdrop")]
    public void Calendar_Opens_PreventsDayKeysOnGrid_ReleasesOnClose(string close)
    {
        IRenderedComponent<TopBar> cut = OpenCalendar(RenderCalendar(new DateOnly(2026, 11, 18), null));
        string grid = ElementRefs.Id<DayPicker, TopBar>(cut, "grid");
        JSRuntimeInvocation prevent = Assert.Single(KeyCalls("ContextKeys.prevent"));
        Assert.Equal(grid, Assert.IsType<ElementReference>(prevent.Arguments[0]).Id);
        Assert.Equal(grid, prevent.Arguments[1]);
        Assert.Equal(
            ["ArrowLeft", "ArrowRight", "ArrowUp", "ArrowDown", "PageUp", "PageDown"],
            Assert.IsAssignableFrom<IEnumerable<string>>(prevent.Arguments[2]));
        Assert.Contains("day-pick-grid", cut.Find(".day-pick table[role=grid]").ClassList);
        Assert.Empty(KeyCalls("ContextKeys.release"));

        switch (close)
        {
            case "escape":
                StaleClick.Fire(() => cut.Find(".day-pick"), e => e.KeyDownAsync(new KeyboardEventArgs { Key = "Escape" }));
                break;
            case "pick":
                StaleClick.Fire(() => Day(cut, new DateOnly(2026, 11, 20)), e => e.ClickAsync(new MouseEventArgs()));
                break;
            default:
                StaleClick.Fire(() => cut.Find(".day-pick-backdrop"), e => e.ClickAsync(new MouseEventArgs()));
                break;
        }

        Assert.Empty(cut.FindAll(".day-pick"));
        cut.WaitForAssertion(
            () => Assert.Equal(grid, Assert.Single(KeyCalls("ContextKeys.release")).Arguments[0]), Wait);

        OpenCalendar(cut);
        Assert.Equal(2, KeyCalls("ContextKeys.prevent").Count);
        Assert.Single(KeyCalls("ContextKeys.release"));
    }

    // The ContextKeys calls so far, read on the renderer's dispatcher, where they are recorded (job 491).
    private IReadOnlyList<JSRuntimeInvocation> KeyCalls(string identifier) =>
        BoundedWait.Result(
            context.Renderer.Dispatcher.InvokeAsync(() => context.JSInterop.Invocations
                .Where(i => i.Identifier == identifier)
                .ToList()),
            BoundedWait.Dispatcher,
            $"TopBarTests.KeyCalls(\"{identifier}\") on the renderer's dispatcher");

    // 213 AC-11: every colour in the calendar rules is a theme variable, and today stays visible on the selected day.
    [Fact]
    public void Css_CalendarRules_UseThemeVariablesOnly()
    {
        string css = File.ReadAllText(Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "wwwroot", "app.css"));
        List<string> rules = [];
        int at = 0;
        while (at < css.Length)
        {
            int open = css.IndexOf('{', at);
            if (open < 0)
            {
                break;
            }

            int close = css.IndexOf('}', open);
            string selector = css[at..open];
            int comment = selector.LastIndexOf("*/", StringComparison.Ordinal);
            selector = (comment >= 0 ? selector[(comment + 2)..] : selector).Trim();
            if (selector.Split(',').Any(part => part.Trim().StartsWith(".day-pick", StringComparison.Ordinal)))
            {
                rules.Add(selector + " {" + css[(open + 1)..close] + "}");
            }

            at = close + 1;
        }

        Assert.Contains(rules, rule => rule.StartsWith(".day-pick .day.today.selected", StringComparison.Ordinal));
        Assert.Contains(rules, rule => rule.Contains(".day-pick .day.selected", StringComparison.Ordinal));
        foreach (string rule in rules)
        {
            Assert.DoesNotMatch(@"#[0-9a-fA-F]{3,8}\b", rule);
            Assert.DoesNotMatch(@"\b(rgb|rgba|hsl|hsla)\(", rule);
            foreach (string declaration in rule[(rule.IndexOf('{') + 1)..^1].Split(';'))
            {
                string[] pair = declaration.Split(':', 2);
                if (pair.Length == 2 && pair[0].Trim() is "color" or "background" or "background-color" or "border-color")
                {
                    string value = pair[1].Trim();
                    Assert.True(value == "transparent" || value.StartsWith("var(--", StringComparison.Ordinal), rule);
                }
            }
        }
    }

    // AC-10 (and 213 AC-10): at most one popover: each of the menu, Capture and the calendar closes the other two.
    [Fact]
    public void Popovers_MutuallyExclusive()
    {
        IRenderedComponent<TopBar> cut = Render(Actions());

        StaleClick.Fire(() => cut.Find("button.capture-open"), e => e.ClickAsync(new MouseEventArgs()));
        Assert.Equal(["capture"], Open(cut));
        StaleClick.Fire(() => cut.Find("button.page-menu-open"), e => e.ClickAsync(new MouseEventArgs()));
        Assert.Equal(["menu"], Open(cut));
        StaleClick.Fire(() => cut.Find("button.day-pick-open"), e => e.ClickAsync(new MouseEventArgs()));
        Assert.Equal(["day"], Open(cut));
        StaleClick.Fire(() => cut.Find("button.page-menu-open"), e => e.ClickAsync(new MouseEventArgs()));
        Assert.Equal(["menu"], Open(cut));
        StaleClick.Fire(() => cut.Find("button.capture-open"), e => e.ClickAsync(new MouseEventArgs()));
        Assert.Equal(["capture"], Open(cut));
        Assert.Equal("false", cut.Find("button.page-menu-open").GetAttribute("aria-expanded"));
        // 213 AC-10: the calendar and Capture close each other too.
        StaleClick.Fire(() => cut.Find("button.day-pick-open"), e => e.ClickAsync(new MouseEventArgs()));
        Assert.Equal(["day"], Open(cut));
        Assert.Equal("false", cut.Find("button.capture-open").GetAttribute("aria-expanded"));
        StaleClick.Fire(() => cut.Find("button.capture-open"), e => e.ClickAsync(new MouseEventArgs()));
        Assert.Equal(["capture"], Open(cut));
        Assert.Equal("false", cut.Find("button.day-pick-open").GetAttribute("aria-expanded"));
        // 218 AC-7: Search closes the other three, and each of them closes Search.
        StaleClick.Fire(() => cut.Find("button.search-open"), e => e.ClickAsync(new MouseEventArgs()));
        Assert.Equal(["search"], Open(cut));
        Assert.Equal("false", cut.Find("button.capture-open").GetAttribute("aria-expanded"));
        StaleClick.Fire(() => cut.Find("button.capture-open"), e => e.ClickAsync(new MouseEventArgs()));
        Assert.Equal(["capture"], Open(cut));
        Assert.Equal("false", cut.Find("button.search-open").GetAttribute("aria-expanded"));
        StaleClick.Fire(() => cut.Find("button.search-open"), e => e.ClickAsync(new MouseEventArgs()));
        StaleClick.Fire(() => cut.Find("button.day-pick-open"), e => e.ClickAsync(new MouseEventArgs()));
        Assert.Equal(["day"], Open(cut));
        StaleClick.Fire(() => cut.Find("button.search-open"), e => e.ClickAsync(new MouseEventArgs()));
        Assert.Equal(["search"], Open(cut));
        Assert.Equal("false", cut.Find("button.day-pick-open").GetAttribute("aria-expanded"));
        StaleClick.Fire(() => cut.Find("button.page-menu-open"), e => e.ClickAsync(new MouseEventArgs()));
        Assert.Equal(["menu"], Open(cut));
        StaleClick.Fire(() => cut.Find("button.search-open"), e => e.ClickAsync(new MouseEventArgs()));
        Assert.Equal(["search"], Open(cut));
        Assert.Equal("false", cut.Find("button.page-menu-open").GetAttribute("aria-expanded"));
        Assert.Empty(chosen);
        Assert.Empty(searched);
    }

    private static IElement SearchField(IRenderedComponent<TopBar> cut) => Assert.Single(cut.FindAll(".search-pop input"));

    private static void SearchKey(IRenderedComponent<TopBar> cut, string key) =>
        StaleClick.Fire(() => SearchField(cut), e => e.KeyDownAsync(new KeyboardEventArgs { Key = key }));

    // 218 AC-1: Search is typed, named, closed, with one safe decorative svg. 695: it is the pill in .top-bar-search,
    // with the grey text "Search notes" and the search key (none here, so no kbd).
    [Fact]
    public void Search_Button_IconOnly_WithSafeSvg()
    {
        IRenderedComponent<TopBar> cut = Render(Actions());

        IElement button = cut.Find(".top-bar-search > button.search-open");
        Assert.Equal("button", button.GetAttribute("type"));
        Assert.Equal("Search", button.GetAttribute("aria-label"));
        Assert.Equal("Search", button.GetAttribute("title"));
        Assert.Equal("false", button.GetAttribute("aria-expanded"));
        Assert.Equal("Search notes", button.TextContent.Trim());
        Assert.Equal("Search notes", button.QuerySelector("span.search-open-text")?.TextContent);
        Assert.Empty(button.QuerySelectorAll("kbd"));
        IElement svg = Assert.Single(button.QuerySelectorAll("svg"));
        Assert.Equal("true", svg.GetAttribute("aria-hidden"));
        string markup = svg.OuterHtml;
        foreach (string banned in new[] { "<script", "href", "src=", "url(", "style", "#" })
        {
            Assert.DoesNotContain(banned, markup, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Contains("currentColor", markup, StringComparison.Ordinal);
        Assert.Empty(cut.FindAll(".search-pop"));
        Assert.Empty(cut.FindAll(".search-pop-backdrop"));
    }

    // 695 AC-3, AC-4: the bar holds Back/Forward, the pill and the other buttons, in that order; the pill is the only
    // child of its slot and shows the key hint it is given as a kbd after its text.
    [Theory]
    [InlineData("Cmd+Shift+U")]
    [InlineData("Ctrl+Shift+U")]
    public void Pill_ShowsTheSearchKeyHint(string hint)
    {
        IRenderedComponent<TopBar> cut = context.Render<TopBar>(p => p
            .Add(c => c.PageActions, Actions())
            .Add(c => c.SearchKeyHint, hint));

        Assert.Equal(
            ["top-bar-start", "top-bar-search", "top-bar-buttons"],
            cut.Find(".top-bar").Children.Take(3).Select(c => c.ClassName ?? string.Empty).ToArray());
        IElement slot = cut.Find(".top-bar-search");
        IElement pill = Assert.Single(slot.Children);
        Assert.Equal("button", pill.TagName.ToLowerInvariant());
        Assert.Equal("search-open", pill.ClassName);
        Assert.Equal(["svg", "span", "kbd"], pill.Children.Select(c => c.TagName.ToLowerInvariant()).ToArray());
        Assert.Equal("true", pill.Children[0].GetAttribute("aria-hidden"));
        Assert.Equal(hint, Assert.Single(pill.QuerySelectorAll("kbd.search-open-key")).TextContent);
        Assert.Equal(["note-back", "note-forward"], cut.FindAll(".top-bar-start > button").Select(b => b.ClassName ?? string.Empty).ToArray());
    }

    // 695 AC-5: a click on the pill opens the popover with the input focused and empty; Esc closes it and gives the
    // focus back to the pill (its searchButton reference).
    [Fact]
    public void Pill_Click_Esc_FocusesThePill()
    {
        IRenderedComponent<TopBar> cut = context.Render<TopBar>(p => p
            .Add(c => c.PageActions, Actions())
            .Add(c => c.SearchKeyHint, "Ctrl+Shift+U"));

        StaleClick.Fire(() => cut.Find(".top-bar-search > button.search-open"), e => e.ClickAsync(new MouseEventArgs()));
        Assert.Equal(string.Empty, SearchField(cut).GetAttribute("value") ?? string.Empty);
        Assert.Equal(Ref(cut, "searchField"), LastFocusId());

        SearchKey(cut, "Escape");

        Assert.Empty(cut.FindAll(".search-pop"));
        Assert.Equal("false", cut.Find(".top-bar-search > button.search-open").GetAttribute("aria-expanded"));
        Assert.Equal(Ref(cut, "searchButton"), LastFocusId());
    }

    // 218 AC-3: a click opens the popover with one empty, named text field that takes the focus; a second click closes it.
    [Fact]
    public void Search_Click_OpensPopover_FocusesField_SecondClickCloses()
    {
        IRenderedComponent<TopBar> cut = Render(Actions());

        StaleClick.Fire(() => cut.Find("button.search-open"), e => e.ClickAsync(new MouseEventArgs()));

        Assert.Single(cut.FindAll(".search-pop-backdrop"));
        Assert.Single(cut.FindAll(".search-pop"));
        IElement input = SearchField(cut);
        Assert.Equal("text", input.GetAttribute("type"));
        Assert.Equal("Search", input.GetAttribute("aria-label"));
        Assert.Equal("Search notes", input.GetAttribute("placeholder"));
        Assert.Equal("200", input.GetAttribute("maxlength"));
        Assert.Equal(string.Empty, input.GetAttribute("value") ?? string.Empty);
        Assert.Equal("true", cut.Find("button.search-open").GetAttribute("aria-expanded"));
        Assert.Equal(Ref(cut, "searchField"), LastFocusId());

        StaleClick.Fire(() => cut.Find("button.search-open"), e => e.ClickAsync(new MouseEventArgs()));

        Assert.Empty(cut.FindAll(".search-pop"));
        Assert.Empty(cut.FindAll(".search-pop-backdrop"));
        Assert.Equal("false", cut.Find("button.search-open").GetAttribute("aria-expanded"));
        Assert.Empty(searched);
    }

    // 218 AC-4: Return hands the typed text over once and closes; other keys do nothing; reopening shows an empty field.
    [Fact]
    public void Search_Enter_RaisesTextOnce_Closes_ReopensEmpty()
    {
        IRenderedComponent<TopBar> cut = Render(Actions());

        StaleClick.Fire(() => cut.Find("button.search-open"), e => e.ClickAsync(new MouseEventArgs()));
        StaleClick.Fire(() => SearchField(cut), e => e.InputAsync(new ChangeEventArgs { Value = "budget" }));
        SearchKey(cut, "a");
        SearchKey(cut, "ArrowDown");
        Assert.Empty(searched);

        SearchKey(cut, "Enter");

        Assert.Equal(["budget"], searched);
        Assert.Empty(cut.FindAll(".search-pop"));
        Assert.Equal("false", cut.Find("button.search-open").GetAttribute("aria-expanded"));

        StaleClick.Fire(() => cut.Find("button.search-open"), e => e.ClickAsync(new MouseEventArgs()));

        Assert.Equal(string.Empty, SearchField(cut).GetAttribute("value") ?? string.Empty);
        Assert.Equal(["budget"], searched);
    }

    // 218 AC-4 (moved from NotesPanelTests 207 AC-3): Return on an empty field asks for the panel with an empty text.
    [Fact]
    public void Search_EnterEmpty_RaisesEmptyText()
    {
        IRenderedComponent<TopBar> cut = Render(Actions());

        StaleClick.Fire(() => cut.Find("button.search-open"), e => e.ClickAsync(new MouseEventArgs()));
        SearchKey(cut, "Enter");

        Assert.Equal([string.Empty], searched);
        Assert.Empty(cut.FindAll(".search-pop"));
    }

    // 218 AC-4: typed text that is closed away (a second click) is not kept for the next opening.
    [Fact]
    public void Search_ClosedWithText_ReopensEmpty()
    {
        IRenderedComponent<TopBar> cut = Render(Actions());

        StaleClick.Fire(() => cut.Find("button.search-open"), e => e.ClickAsync(new MouseEventArgs()));
        StaleClick.Fire(() => SearchField(cut), e => e.InputAsync(new ChangeEventArgs { Value = "left over" }));
        StaleClick.Fire(() => cut.Find("button.search-open"), e => e.ClickAsync(new MouseEventArgs()));
        StaleClick.Fire(() => cut.Find("button.search-open"), e => e.ClickAsync(new MouseEventArgs()));

        Assert.Equal(string.Empty, SearchField(cut).GetAttribute("value") ?? string.Empty);
        Assert.Empty(searched);
    }

    // 218 AC-6: Esc closes the popover, raises nothing and gives the focus back to the Search icon.
    [Fact]
    public void Search_Escape_ClosesAndFocusesSearchButton()
    {
        IRenderedComponent<TopBar> cut = Render(Actions());
        string? button = Ref(cut, "searchButton");

        StaleClick.Fire(() => cut.Find("button.search-open"), e => e.ClickAsync(new MouseEventArgs()));
        StaleClick.Fire(() => SearchField(cut), e => e.InputAsync(new ChangeEventArgs { Value = "budget" }));
        SearchKey(cut, "Escape");

        Assert.Empty(cut.FindAll(".search-pop"));
        Assert.Empty(searched);
        Assert.Equal("false", cut.Find("button.search-open").GetAttribute("aria-expanded"));
        Assert.Equal(button, LastFocusId());
    }

    // 218 AC-6: the backdrop closes the popover and raises nothing.
    [Fact]
    public void Search_Backdrop_Closes()
    {
        IRenderedComponent<TopBar> cut = Render(Actions());

        StaleClick.Fire(() => cut.Find("button.search-open"), e => e.ClickAsync(new MouseEventArgs()));
        StaleClick.Fire(() => cut.Find(".search-pop-backdrop"), e => e.ClickAsync(new MouseEventArgs()));

        Assert.Empty(cut.FindAll(".search-pop"));
        Assert.Empty(cut.FindAll(".search-pop-backdrop"));
        Assert.Empty(searched);
        Assert.Equal("false", cut.Find("button.search-open").GetAttribute("aria-expanded"));
    }

    // 681 AC-2: OpenSearch (the Ctrl/Cmd+Shift+U shortcut) closes the other popovers, opens Search with the text and
    // the input focused, and the live search runs once for that text when the pause elapses.
    [Fact]
    public async Task OpenSearch_WithText_OpensFocused_SearchesOnce()
    {
        IRenderedComponent<TopBar> cut = RenderLive();
        StaleClick.Fire(() => cut.Find("button.day-pick-open"), e => e.ClickAsync(new MouseEventArgs()));
        Assert.Equal(["day"], Open(cut));

        await cut.InvokeAsync(() => cut.Instance.OpenSearch("foo bar"));

        Assert.Equal(["search"], Open(cut));
        Assert.Equal("foo bar", SearchField(cut).GetAttribute("value"));
        Assert.Equal(Ref(cut, "searchField"), LastFocusId());
        Assert.Equal(1, pause.Started);
        pause.Elapse();
        await liveSearch.WaitForCalls(1, Wait);
        Assert.Equal(["foo bar"], liveSearch.Texts);
        Assert.Equal(1, pause.Started);
        Assert.Empty(searched);
    }

    // 681 AC-1: OpenSearch with no text opens an empty, focused field and starts no pause.
    [Fact]
    public async Task OpenSearch_Empty_OpensFocused_NoPause()
    {
        IRenderedComponent<TopBar> cut = RenderLive();

        await cut.InvokeAsync(() => cut.Instance.OpenSearch(string.Empty));

        Assert.Equal(["search"], Open(cut));
        Assert.Equal(string.Empty, SearchField(cut).GetAttribute("value") ?? string.Empty);
        Assert.Equal(Ref(cut, "searchField"), LastFocusId());
        Assert.Equal(0, pause.Started);
    }

    // 681 AC-5: already open with typed text, OpenSearch keeps the popover and the text and focuses the input again.
    [Fact]
    public async Task OpenSearch_AlreadyOpen_KeepsTypedText_Refocuses()
    {
        IRenderedComponent<TopBar> cut = RenderLive();
        OpenSearch(cut);
        Type(cut, "abc");
        int started = pause.Started;
        string field = Ref(cut, "searchField");
        int focused = FocusCalls(field);

        await cut.InvokeAsync(() => cut.Instance.OpenSearch("other"));

        Assert.Equal(["search"], Open(cut));
        Assert.Equal("abc", SearchField(cut).GetAttribute("value"));
        Assert.Equal(focused + 1, FocusCalls(field));
        Assert.Equal(started, pause.Started);
    }

    private int FocusCalls(string id) =>
        BoundedWait.Result(
            context.Renderer.Dispatcher.InvokeAsync(() => context.JSInterop.Invocations
                .Count(i => i.Identifier == "Blazor._internal.domWrapper.focus" && i.Arguments[0] is ElementReference r && r.Id == id)),
            BoundedWait.Dispatcher,
            "TopBarTests.FocusCalls on the renderer's dispatcher");

    private IRenderedComponent<TopBar> RenderLive(bool live = true) =>
        context.Render<TopBar>(p =>
        {
            p.Add(c => c.OnSearch, EventCallback.Factory.Create<string>(this, text => searched.Add(text)));
            p.Add(c => c.OnOpenHit, EventCallback.Factory.Create<(string Note, string Text)>(this, hit => openedHits.Add(hit)));
            if (live)
            {
                p.Add(c => c.OnLiveSearch, liveSearch.Search);
            }
        });

    private static void OpenSearch(IRenderedComponent<TopBar> cut) =>
        StaleClick.Fire(() => cut.Find("button.search-open"), e => e.ClickAsync(new MouseEventArgs()));

    private static void Type(IRenderedComponent<TopBar> cut, string text) =>
        StaleClick.Fire(() => SearchField(cut), e => e.InputAsync(new ChangeEventArgs { Value = text }));

    private static void RowKey(IRenderedComponent<TopBar> cut, int row, string key) =>
        StaleClick.Fire(() => cut.FindAll("ul.search-pop-hits button")[row], e => e.KeyDownAsync(new KeyboardEventArgs { Key = key }));

    private static SearchView Found(params string[] notes) =>
        new SearchView(
            SearchViewKind.Found,
            "budget",
            notes.Select(n => new SearchHit(n, 2, "The budget for " + n, 4, [], null)).ToList());

    private static string[] LiveNames(IRenderedComponent<TopBar> cut) =>
        cut.FindAll("ul.search-pop-hits button .name").Select(b => b.TextContent).ToArray();

    // Types the text, lets the pause elapse and waits until the live search was called with it.
    private async Task TypeAndSearch(IRenderedComponent<TopBar> cut, string text, int callsBefore)
    {
        Type(cut, text);
        pause.Elapse();
        await liveSearch.WaitForCalls(callsBefore + 1, Wait);
    }

    // "the popover lists exactly these notes".
    private static void WaitForRows(IRenderedComponent<TopBar> cut, params string[] names) =>
        cut.WaitForAssertion(() => Assert.Equal(names, LiveNames(cut)), Wait);

    // 492 AC-1: the popover's input is 560px wide and still fits a narrow window.
    [Fact]
    public void AppCss_SearchPopInput_Is560Wide_WithMaxWidth()
    {
        string css = File.ReadAllText(Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "wwwroot", "app.css"));

        int at = css.IndexOf("\n.search-pop input {", StringComparison.Ordinal);
        Assert.True(at >= 0);
        string block = css[at..css.IndexOf('}', at)];
        Assert.Contains("width: 560px;", block, StringComparison.Ordinal);
        Assert.Contains("max-width: calc(100vw - 48px);", block, StringComparison.Ordinal);
        Assert.Contains("\nul.search-pop-hits {", css, StringComparison.Ordinal);
    }

    // 585 AC-1..AC-3: the calendar grid has its own width rules, so the global table rule (width: 100%, fixed layout)
    // no longer stretches the max-content popover; no other rule brings them back, in the top bar or the sidebar.
    [Fact]
    public void AppCss_DayPickGrid_IsAutoWidth()
    {
        string desktop = Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder);
        string css = File.ReadAllText(Path.Combine(desktop, "wwwroot", "app.css"));
        List<(string Selector, string Body)> rules = [];
        int at = 0;
        while (at < css.Length)
        {
            int open = css.IndexOf('{', at);
            if (open < 0)
            {
                break;
            }

            string selector = css[at..open];
            int comment = selector.LastIndexOf("*/", StringComparison.Ordinal);
            selector = (comment >= 0 ? selector[(comment + 2)..] : selector).Trim();
            // An at-rule block (@media) holds rules of its own: step inside it, and skip its closing brace later.
            int ends = selector.LastIndexOf('}');
            selector = (ends >= 0 ? selector[(ends + 1)..] : selector).Trim();
            if (selector.StartsWith('@'))
            {
                at = open + 1;
                continue;
            }

            int close = css.IndexOf('}', open);
            rules.Add((selector, css[(open + 1)..close]));
            at = close + 1;
        }

        Assert.Contains(rules, r => r.Selector.StartsWith(":root:not(", StringComparison.Ordinal));
        string grid = Assert.Single(rules, r => r.Selector == ".day-pick .day-pick-grid").Body;
        Assert.Contains("width: auto;", grid, StringComparison.Ordinal);
        Assert.Contains("table-layout: auto;", grid, StringComparison.Ordinal);
        Assert.Contains(rules, r => r.Selector == "table" && r.Body.Contains("table-layout: fixed;", StringComparison.Ordinal));
        const string WidthRule = @"(^|[;\s])(width|table-layout)\s*:";
        IEnumerable<(string Selector, string Body)> others = rules.Where(r =>
            (r.Selector.Contains(".day-pick-grid", StringComparison.Ordinal) && r.Selector != ".day-pick .day-pick-grid")
            || r.Selector.Contains(":root", StringComparison.Ordinal));
        foreach ((string Selector, string Body) rule in others)
        {
            Assert.False(Regex.IsMatch(rule.Body, WidthRule), rule.Selector);
        }

        string picker = File.ReadAllText(Path.Combine(desktop, "DayPicker.razor"));
        int popover = picker.IndexOf("<div class=\"day-pick\"", StringComparison.Ordinal);
        Assert.True(popover >= 0);
        Assert.True(picker.IndexOf("<table class=\"day-pick-grid\"", StringComparison.Ordinal) > popover);
        Assert.Contains("<DayPicker ", File.ReadAllText(Path.Combine(desktop, "TopBar.razor")), StringComparison.Ordinal);
        Assert.Contains("<DayPicker ", File.ReadAllText(Path.Combine(desktop, "DayAppointmentsPanel.razor")), StringComparison.Ordinal);
    }

    // 492 AC-2: every input event cancels the pending pause and starts one; only the elapsed pause searches, once, with
    // the current text.
    [Fact]
    public async Task Live_EachInputRestartsPause_OneCallWithCurrentText()
    {
        IRenderedComponent<TopBar> cut = RenderLive();
        OpenSearch(cut);
        Assert.Equal(0, pause.Started);

        Type(cut, "b");
        Type(cut, "bu");
        Type(cut, "bud");

        Assert.Equal(3, pause.Started);
        Assert.Equal(1, pause.Pending);
        Assert.Empty(liveSearch.Texts);

        pause.Elapse();
        await liveSearch.WaitForCalls(1, Wait);

        Assert.Equal(["bud"], liveSearch.Texts);
        Assert.Equal(0, pause.Pending);
    }

    // 492 AC-3: too short, too long, a tag filter or a work item query is not searched, and the shown list goes.
    [Theory]
    [InlineData("  ab  ")]
    [InlineData("#work")]
    [InlineData("#[my tag]")]
    [InlineData("#123")]
    [InlineData("long")]
    public async Task Live_UnsearchableText_NoCall_ListRemoved(string text)
    {
        if (text == "long")
        {
            text = new string('x', SearchView.MaxQueryLength + 1);
        }

        IRenderedComponent<TopBar> cut = RenderLive();
        OpenSearch(cut);
        await TypeAndSearch(cut, "budget", 0);
        liveSearch.Complete(0, Found("Plan"));
        WaitForRows(cut, "Plan");

        Type(cut, text);
        pause.Elapse();

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".search-pop p, ul.search-pop-hits")), Wait);
        Assert.Equal(["budget"], liveSearch.Texts);
    }

    // 492 AC-4: a Found result lists at most 8 rows in its order, each a button with the name (title too) and the grey
    // line with the match marked; the count line comes first, the overflow hint after the list.
    [Fact]
    public async Task Live_Found_NineHits_EightRows_CountAndOverflow()
    {
        IRenderedComponent<TopBar> cut = RenderLive();
        OpenSearch(cut);
        await TypeAndSearch(cut, "budget", 0);
        string[] names = ["A1", "B2", "C3", "D4", "E5", "F6", "G7", "H8", "I9"];
        liveSearch.Complete(0, Found(names));

        WaitForRows(cut, names[..TopBar.MaxLiveHits]);
        IElement pop = cut.Find(".search-pop");
        IElement list = pop.QuerySelector("ul.search-pop-hits")!;
        Assert.Equal("Search results", list.GetAttribute("aria-label"));
        IElement count = Assert.Single(cut.FindAll(".search-pop p.search-pop-count"));
        Assert.Equal("9 notes found", count.TextContent);
        Assert.Equal("status", count.GetAttribute("role"));
        Assert.True(count.ClassList.Contains("grey"));
        Assert.Same(list, count.NextElementSibling);
        IElement more = list.NextElementSibling!;
        Assert.Equal("Press Return to see all 9.", more.TextContent);
        Assert.True(more.ClassList.Contains("grey"));

        IElement row = cut.FindAll("ul.search-pop-hits li > button")[1];
        Assert.Equal("button", row.GetAttribute("type"));
        Assert.Equal("B2", row.GetAttribute("title"));
        IElement line = row.QuerySelector("span.line")!;
        Assert.True(line.ClassList.Contains("grey"));
        Assert.Equal("The budget for B2", line.TextContent);
        Assert.Equal("budget", line.QuerySelector("mark")!.TextContent);
    }

    // 492 AC-4: one hit says "1 note found" and has no overflow hint; outside text renders as text, never markup.
    [Fact]
    public async Task Live_Found_OneHit_SingularCount_NoOverflow_TextNotMarkup()
    {
        IRenderedComponent<TopBar> cut = RenderLive();
        OpenSearch(cut);
        await TypeAndSearch(cut, "budget", 0);
        liveSearch.Complete(0, new SearchView(
            SearchViewKind.Found, "budget", [new SearchHit("<b>Plan</b>", 1, "<i>budget</i>", 3, [], null)]));

        WaitForRows(cut, "<b>Plan</b>");
        Assert.Equal("1 note found", cut.Find(".search-pop-count").TextContent);
        Assert.Empty(cut.FindAll(".search-pop-more"));
        Assert.Empty(cut.FindAll(".search-pop b, .search-pop i"));
        Assert.Equal("budget", cut.Find("ul.search-pop-hits mark").TextContent);
    }

    // 492 AC-5: no matches and an unreadable index show their message and no list.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Live_NoMatchesOrUnreadable_MessageNoList(bool unreadable)
    {
        IRenderedComponent<TopBar> cut = RenderLive();
        OpenSearch(cut);
        await TypeAndSearch(cut, "bud\nget", 0);
        liveSearch.Complete(0, new SearchView(
            unreadable ? SearchViewKind.IndexUnreadable : SearchViewKind.NoMatches, "bud\nget", []));

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".search-pop p")), Wait);
        IElement message = cut.Find(".search-pop p");
        Assert.Equal(unreadable ? "Can't read the search index." : "No notes contain bud get.", message.TextContent);
        Assert.True(message.ClassList.Contains(unreadable ? "red" : "grey"));
        Assert.Empty(cut.FindAll("ul.search-pop-hits"));
    }

    // 492 AC-6: a call overtaken by a later pause is never rendered, even when it finishes last; the previous list stays
    // while the next call runs.
    [Fact]
    public async Task Live_StaleResult_Dropped_PreviousListStaysWhileNextRuns()
    {
        IRenderedComponent<TopBar> cut = RenderLive();
        OpenSearch(cut);
        await TypeAndSearch(cut, "budget", 0);
        liveSearch.Complete(0, Found("First"));
        WaitForRows(cut, "First");

        await TypeAndSearch(cut, "budgets", 1);
        Assert.Equal(["First"], LiveNames(cut));

        Type(cut, "budgets 2027");
        pause.Elapse();
        await liveSearch.WaitForCalls(3, Wait);
        liveSearch.Complete(2, Found("Third"));
        WaitForRows(cut, "Third");

        liveSearch.Complete(1, Found("Second"));
        await cut.InvokeAsync(() => { });

        Assert.Equal(["Third"], LiveNames(cut));
        Assert.Equal(["budget", "budgets", "budgets 2027"], liveSearch.Texts);
    }

    // 492 AC-6, AC-9: a call still running when the popover closes is never rendered; reopening shows no list.
    [Fact]
    public async Task Live_ClosedBeforeResult_Dropped()
    {
        IRenderedComponent<TopBar> cut = RenderLive();
        OpenSearch(cut);
        await TypeAndSearch(cut, "budget", 0);
        OpenSearch(cut);

        liveSearch.Complete(0, Found("Plan"));
        await cut.InvokeAsync(() => { });
        OpenSearch(cut);
        await cut.InvokeAsync(() => { });

        Assert.Empty(cut.FindAll(".search-pop p, ul.search-pop-hits"));
        Assert.Equal(string.Empty, SearchField(cut).GetAttribute("value") ?? string.Empty);
    }

    // 492 AC-7: clicking a row hands the note and the shown query over once and closes the popover.
    [Fact]
    public async Task Live_ClickRow_OpensHitOnce_Closes()
    {
        IRenderedComponent<TopBar> cut = RenderLive();
        OpenSearch(cut);
        await TypeAndSearch(cut, "budget", 0);
        liveSearch.Complete(0, Found("Anna", "Plan"));
        WaitForRows(cut, "Anna", "Plan");

        await StaleClick.FireAsync(cut, () => cut.FindAll("ul.search-pop-hits button")[1], e => e.ClickAsync(new MouseEventArgs()));

        Assert.Equal([("Plan", "budget")], openedHits);
        Assert.Empty(cut.FindAll(".search-pop"));
        Assert.Empty(searched);
    }

    // 492 AC-8: ArrowDown in the input focuses the first row; arrows move and stop at the last; ArrowUp on the first
    // focuses the input; Enter on a row opens it once and closes.
    [Fact]
    public async Task Live_Keys_MoveThroughRows_EnterOpens()
    {
        IRenderedComponent<TopBar> cut = RenderLive();
        OpenSearch(cut);
        await TypeAndSearch(cut, "budget", 0);
        liveSearch.Complete(0, Found("Anna", "Carl", "Plan"));
        WaitForRows(cut, "Anna", "Carl", "Plan");

        SearchKey(cut, "ArrowDown");
        Assert.Equal(Ref(cut, "liveRows[0]"), LastFocusId());
        RowKey(cut, 0, "ArrowDown");
        Assert.Equal(Ref(cut, "liveRows[1]"), LastFocusId());
        RowKey(cut, 1, "ArrowDown");
        Assert.Equal(Ref(cut, "liveRows[2]"), LastFocusId());
        RowKey(cut, 2, "ArrowDown");
        Assert.Equal(Ref(cut, "liveRows[2]"), LastFocusId());
        RowKey(cut, 2, "ArrowUp");
        Assert.Equal(Ref(cut, "liveRows[1]"), LastFocusId());
        RowKey(cut, 1, "ArrowUp");
        RowKey(cut, 0, "ArrowUp");
        Assert.Equal(Ref(cut, "searchField"), LastFocusId());
        Assert.Empty(openedHits);

        RowKey(cut, 1, "Enter");

        Assert.Equal([("Carl", "budget")], openedHits);
        Assert.Empty(cut.FindAll(".search-pop"));
        Assert.Empty(searched);
    }

    // 492 AC-8: Enter opens the row, and the click the browser sends right after it does nothing more.
    [Fact]
    public async Task Live_EnterThenClick_OpensOnce()
    {
        IRenderedComponent<TopBar> cut = RenderLive();
        OpenSearch(cut);
        await TypeAndSearch(cut, "budget", 0);
        liveSearch.Complete(0, Found("Anna"));
        WaitForRows(cut, "Anna");

        RowKey(cut, 0, "Enter");

        // The browser's click after Return reaches the row's old handler (a browser keeps it until it has the render
        // that removed the row); bUnit drops it at once, so the handler is called directly, as that click would.
        MethodInfo handler = typeof(TopBar).GetMethod("OpenLive", BindingFlags.Instance | BindingFlags.NonPublic)!;
        await cut.InvokeAsync(() => (Task)handler.Invoke(cut.Instance, ["Anna"])!);

        Assert.Equal([("Anna", "budget")], openedHits);
        Assert.Empty(cut.FindAll(".search-pop"));
    }

    // 492 AC-8: Esc on a row closes the popover and focuses the Search icon.
    [Fact]
    public async Task Live_EscapeOnRow_ClosesAndFocusesSearchButton()
    {
        IRenderedComponent<TopBar> cut = RenderLive();
        string button = Ref(cut, "searchButton");
        OpenSearch(cut);
        await TypeAndSearch(cut, "budget", 0);
        liveSearch.Complete(0, Found("Anna"));
        WaitForRows(cut, "Anna");

        RowKey(cut, 0, "Escape");

        Assert.Empty(cut.FindAll(".search-pop"));
        Assert.Equal(button, LastFocusId());
        Assert.Empty(openedHits);
    }

    // 492 AC-8: Return in the input still hands the text over once and closes, and the pending pause is cancelled.
    [Fact]
    public void Live_Return_SearchesPage_CancelsPause()
    {
        IRenderedComponent<TopBar> cut = RenderLive();
        OpenSearch(cut);
        Type(cut, "budget");
        Assert.Equal(1, pause.Pending);

        SearchKey(cut, "Enter");

        Assert.Equal(["budget"], searched);
        Assert.Equal(0, pause.Pending);
        Assert.Empty(cut.FindAll(".search-pop"));
        pause.Elapse();
        Assert.Empty(liveSearch.Texts);
    }

    // 492 AC-9: a pause pending at close never searches; reopening starts empty with no list, and a new search works.
    [Fact]
    public async Task Live_CloseCancelsPause_ReopenEmpty()
    {
        IRenderedComponent<TopBar> cut = RenderLive();
        OpenSearch(cut);
        await TypeAndSearch(cut, "budget", 0);
        liveSearch.Complete(0, Found("Plan"));
        WaitForRows(cut, "Plan");
        Type(cut, "budgets");
        Assert.Equal(1, pause.Pending);

        StaleClick.Fire(() => cut.Find(".search-pop-backdrop"), e => e.ClickAsync(new MouseEventArgs()));
        Assert.Equal(0, pause.Pending);
        pause.Elapse();
        OpenSearch(cut);

        Assert.Equal(string.Empty, SearchField(cut).GetAttribute("value") ?? string.Empty);
        Assert.Empty(cut.FindAll(".search-pop p, ul.search-pop-hits"));

        await TypeAndSearch(cut, "plans", 1);
        Assert.Equal(["budget", "plans"], liveSearch.Texts);
    }

    // 492 AC-9: without OnLiveSearch the popover starts no pause and shows no list.
    [Fact]
    public void Live_NoLiveSearch_NoPause()
    {
        IRenderedComponent<TopBar> cut = RenderLive(live: false);
        OpenSearch(cut);
        Type(cut, "budget");

        Assert.Equal(0, pause.Started);
        SearchKey(cut, "Enter");
        Assert.Equal(["budget"], searched);
    }

    private static string[] Open(IRenderedComponent<TopBar> cut)
    {
        List<string> open = [];
        if (cut.FindAll(".capture-pop").Count > 0)
        {
            open.Add("capture");
        }

        if (cut.FindAll(".search-pop").Count > 0)
        {
            open.Add("search");
        }

        if (cut.FindAll(".day-pick").Count > 0)
        {
            open.Add("day");
        }

        if (cut.FindAll(".page-menu").Count > 0)
        {
            open.Add("menu");
        }

        return open.ToArray();
    }
}
