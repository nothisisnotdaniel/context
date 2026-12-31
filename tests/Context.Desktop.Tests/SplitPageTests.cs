using System.Globalization;
using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;

namespace Context.Tests;

// Job 1144: pages in the split view's panes. A page opens in the active pane, a click with Cmd (Ctrl outside macOS)
// opens in the other pane, nothing is ever shown in both, and no unsaved text is lost on the way.
public sealed class SplitPageTests : IDisposable
{
    // Notes and pages load on Task.Run, and the settings are written there too; every wait passes this timeout.
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private const string Question = "Question 9";

    private readonly DesktopFixture data = new();

    public void Dispose() => data.Dispose();

    private SplitLayout? Saved() => new SettingsStore(data.Root).ReadSplit();

    // Every page of the terms: how it opens (a palette line, or a button's selector), its panel and its pane's label.
    public static TheoryData<string, string, string> Pages => new()
    {
        { "button.triage-open", ".triage-panel", "Inbox triage" },
        { "button.people-open", ".people-panel", "People" },
        { "button.tags-open", ".tags-panel", "Tags" },
        { "button.settings-open", ".settings-panel", "Settings" },
        { "button.appointment-item", ".appointment-page", "Sync" },
        { "/board work", ".board-panel", "Board #work" },
        { "/search question", ".search-panel", "Search: question" },
        { "/digest", ".mail-digest-panel", "Mail digest" },
        { "button.journal-page-open", ".journal-panel", "Journal" },
        { "/donelog", ".done-panel", "Done log" },
        { "button.todos-open", ".all-todos-panel", "Todos" },
        { "/glossary", ".glossary-panel", "Glossary" },
        { "button.decisions-open", ".decisions-panel", "Decisions" },
        { "question", ".decision-panel", Question },
        { "button.on-this-day-more", ".on-this-day-panel", "On this day" },
        { "/review", ".review-panel", "Week review" },
        { "/tags work", ".tag-panel", "Notes with #work" },
        { "/find role writer", ".find-panel", "role:: writer" },
        { "/similar", ".similar-panel", "Similar notes" },
    };

    // AC-1, AC-2, AC-6, AC-16: the page shows in the active pane under its title, the other pane keeps its note; the
    // page's × brings the note back. Notes, divider and unsaved text stay as they were and no editor mounts again.
    [Theory]
    [MemberData(nameof(Pages))]
    public async Task Page_OpensInActivePane_CloseBringsNoteBack(string open, string panel, string label)
    {
        WriteEverything();
        (IRenderedComponent<Main> cut, EditorJs js) = await SplitAlphaBetaAsync();
        await js.Change(cut, "# Beta\n\nTyped\n");
        await OpenPageAsync(cut, open);

        await WaitForPanes(cut, 1, "Alpha", label);

        IReadOnlyList<IElement> panes = Panes(cut);
        Assert.Empty(panes[0].QuerySelectorAll(panel));
        Assert.Single(panes[1].QuerySelectorAll(panel));
        Assert.Single(panes[0].QuerySelectorAll(".note-title"));
        Assert.Null(panes[0].QuerySelector(".pane-note")!.GetAttribute("hidden"));
        bool page = panes[1].QuerySelector(".pane-note")!.HasAttribute("hidden");
        Assert.Equal(!IsPanel(panel), page);
        // AC-14: a page hides the note, so there are no outline and no More actions; a panel above the note keeps both.
        Assert.Equal(page ? 0 : 1, cut.FindAll(".todos-region .outline-panel").Count);
        Assert.Equal(page ? 0 : 1, cut.FindAll(".pane-note:not([hidden]) button.page-menu-open").Count);
        int mounts = js.Calls("ContextEditor.mount").Count;

        await ClickAsync(cut, $"{panel} button.close");

        await WaitForPanes(cut, 1, "Alpha", open == "question" ? "Decisions" : "Beta");
        if (open == "question")
        {
            await ClickAsync(cut, ".decisions-panel button.close");
            await WaitForPanes(cut, 1, "Alpha", "Beta");
        }

        Assert.Empty(cut.FindAll(panel));
        Assert.Equal(mounts, js.Calls("ContextEditor.mount").Count);
        Assert.Equal(2, mounts);
        Assert.Equal(2, cut.FindAll(".note-title").Count);
        Assert.Equal("50", cut.Find(".pane-divider").GetAttribute("aria-valuenow"));
        Assert.Contains("Typed", js.Dirty ? js.Markdown : File.ReadAllText(PathOf("Beta")), StringComparison.Ordinal);
    }

    // AC-3, AC-7: asked for from the other pane, plain or with the modifier, a page that is open there is focused, not
    // opened twice.
    [Theory]
    [MemberData(nameof(Pages))]
    public async Task Page_OpenInOtherPane_FocusedThere(string open, string panel, string label)
    {
        WriteEverything();
        (IRenderedComponent<Main> cut, EditorJs js) = await SplitAlphaBetaAsync();
        await OpenPageAsync(cut, open);
        await WaitForPanes(cut, 1, "Alpha", label);
        await ActivateAsync(cut, 0);

        if (open == "question")
        {
            // Reached again from the Decisions view in the left pane.
            await ClickAsync(cut, "button.decisions-open");
            await WaitForPanes(cut, 0, "Decisions", label);
            await ClickAsync(cut, ".question-rows .decision-number button");
            await WaitForPanes(cut, 1, "Decisions", label);
        }
        else
        {
            await OpenPageAsync(cut, open);
            await WaitForPanes(cut, 1, "Alpha", label);
        }

        Assert.Single(cut.FindAll(panel));
        Assert.Equal(2, js.Calls("ContextEditor.mount").Count);
    }

    // AC-6: Close pane closes the pane with its page; the other becomes the single page with what it showed.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ClosePane_ClosesItsPage_OtherStays(bool closePagePane)
    {
        (IRenderedComponent<Main> cut, EditorJs js) = await SplitAlphaBetaAsync();
        await ClickAsync(cut, "button.settings-open");
        await WaitForPanes(cut, 1, "Alpha", "Settings");

        await ClickAsync(cut, () => cut.FindAll(".pane-close")[closePagePane ? 1 : 0]);

        await WaitForSingle(cut);
        Assert.Equal(closePagePane ? 0 : 1, cut.FindAll(".settings-panel").Count);
        Assert.Equal(closePagePane ? "Alpha" : "Beta", cut.Find(".note-title").GetAttribute("title"));
        Assert.Equal(!closePagePane, cut.Find(".note-area").HasAttribute("hidden"));
        Assert.Equal(2, js.Calls("ContextEditor.mount").Count);
    }

    // AC-7: Search, Glossary, Decisions and Tags exist once; asked with another text or tag from the other pane, the
    // pane that has the view becomes active and shows the new content.
    [Theory]
    [InlineData("/search question", "/search budget", ".search-panel", "Search: budget")]
    [InlineData("/glossary KPI", "/glossary OKR", ".glossary-panel", "Glossary")]
    [InlineData("/decisions", "/decisions #work", ".decisions-panel", "Decisions: #work")]
    public async Task View_OtherText_ShowsInItsPane(string first, string second, string panel, string label)
    {
        WriteEverything();
        (IRenderedComponent<Main> cut, _) = await SplitAlphaBetaAsync();
        await OpenPageAsync(cut, first);
        cut.WaitForAssertion(() => Assert.Single(Panes(cut)[1].QuerySelectorAll(panel)), Wait);
        await ActivateAsync(cut, 0);

        await OpenPageAsync(cut, second);

        await WaitForPanes(cut, 1, "Alpha", label);
        Assert.Single(cut.FindAll(panel));
        if (panel == ".glossary-panel")
        {
            cut.WaitForAssertion(() => Assert.Equal("OKR", cut.Find(".glossary-panel input").GetAttribute("value")), Wait);
        }
    }

    // AC-7: boards, tags, find results and appointments with another subject are other pages, so both may show.
    [Theory]
    [InlineData("/board work", "/board home", ".board-panel", "Board #work", "Board #home")]
    [InlineData("/tags work", "/tags home", ".tag-panel", "Notes with #work", "Notes with #home")]
    [InlineData("/find role writer", "/find role editor", ".find-panel", "role:: writer", "role:: editor")]
    [InlineData("button.appointment-item[title*='Sync']", "button.appointment-item[title*='Lunch']", ".appointment-page", "Sync", "Lunch")]
    public async Task Page_OtherSubject_ShowsInBoth(string first, string second, string panel, string firstLabel, string secondLabel)
    {
        WriteEverything();
        (IRenderedComponent<Main> cut, _) = await SplitAlphaBetaAsync();
        await OpenPageAsync(cut, first);
        await WaitForPanes(cut, 1, "Alpha", firstLabel);
        await ActivateAsync(cut, 0);

        await OpenPageAsync(cut, second);

        await WaitForPanes(cut, 0, secondLabel, firstLabel);
        Assert.Equal(2, cut.FindAll(panel).Count);
    }

    // AC-7: a note that the other pane holds, also behind a page there, makes that pane active and shows the note.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Note_HeldByOtherPane_ShownThere(bool mod)
    {
        (IRenderedComponent<Main> cut, EditorJs js) = await SplitAlphaBetaAsync();
        await ClickAsync(cut, "button.settings-open");
        await WaitForPanes(cut, 1, "Alpha", "Settings");
        await ActivateAsync(cut, 0);

        await ClickAsync(cut, ".notes-region button.name[title='Beta']", mod);

        await WaitForPanes(cut, 1, "Alpha", "Beta");
        Assert.Empty(cut.FindAll(".settings-panel"));
        Assert.Equal(2, js.Calls("ContextEditor.mount").Count);
    }

    // AC-7, AC-8: a note clicked in the Journal that the other pane shows gets that pane, and the Journal stays; one
    // that is new opens over the Journal, or with the modifier in the other pane while the Journal stays.
    [Fact]
    public async Task JournalNote_HeldOrNew()
    {
        data.WriteNote("2026-10-28", "# 2026-10-28\n\nWednesday\n");
        data.WriteNote("2026-10-27", "# 2026-10-27\n\nTuesday\n");
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenAsync("Alpha", "2026-10-28");
        await SplitAsync(cut, js, "2026-10-28");
        await ActivateAsync(cut, 0);
        await ClickAsync(cut, "button.journal-page-open");
        await WaitForPanes(cut, 0, "Journal", "2026-10-28");
        cut.WaitForAssertion(() => Assert.True(cut.FindAll("button.journal-open").Count >= 2), Wait);

        await ClickAsync(cut, () => JournalEntry(cut, "2026-10-28"));
        await WaitForPanes(cut, 1, "Journal", "2026-10-28");

        await ClickAsync(cut, () => JournalEntry(cut, "2026-10-27"), mod: true);
        await WaitForPanes(cut, 1, "Journal", "2026-10-27");

        await ClickAsync(cut, () => JournalEntry(cut, "2026-10-28"));
        await WaitForPanes(cut, 0, "2026-10-28", "2026-10-27");
        Assert.Empty(cut.FindAll(".journal-panel"));
    }

    // AC-7: Mod+click on what the clicked pane already shows changes nothing and opens no split.
    [Theory]
    [InlineData("button.settings-open", true)]
    [InlineData(".notes-region button.name[title='Alpha']", false)]
    public async Task ModClick_OnShown_NoSplit(string selector, bool page)
    {
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenAsync("Alpha", "Beta");
        if (page)
        {
            await ClickAsync(cut, selector);
            cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".settings-panel")), Wait);
        }

        await ClickAsync(cut, selector, mod: true);
        await SettledAsync(cut);

        Assert.Empty(cut.FindAll(".note-pane"));
        Assert.Equal(page ? 1 : 0, cut.FindAll(".settings-panel").Count);
        Assert.Single(js.Calls("ContextEditor.mount"));
    }

    // AC-4: each click source in the sidebars and the top bar: a plain click opens in the active pane (the right one), a
    // click with the platform's key in the other.
    public static TheoryData<string, string, bool, bool> Sources
    {
        get
        {
            TheoryData<string, string, bool, bool> cases = [];
            foreach ((string selector, string label) in new[]
            {
                ("button.triage-open", "Inbox triage"),
                ("button.people-open", "People"),
                ("button.tags-open", "Tags"),
                ("button.todos-open", "Todos"),
                ("button.decisions-open", "Decisions"),
                ("button.settings-open", "Settings"),
                ("button.strip-pin", "Gamma"),
                (".notes-region button.name[title='Gamma']", "Gamma"),
                ("button.saved-search", "Search: #work"),
                ("button.appointment-item", "Sync"),
                (".todos-region button.todo-note", "Tasks"),
                (".todos-region button.mention", "people/Anna"),
                ("button.closed-open", "Tasks"),
                ("button.review-note", "Gamma"),
                ("button.today-open", "2026-10-29"),
                ("button.journal-page-open", "Journal"),
                (".on-this-day-row[title='2026-09-29']", "2026-09-29"),
                ("button.on-this-day-more", "On this day"),
                (".day-pick button.day[aria-label='Wednesday, 28 October 2026']", "2026-10-28"),
                (".search-pop button.note-button[title='Budget']", "Budget"),
            })
            {
                foreach (bool mac in new[] { true, false })
                {
                    cases.Add(selector, label, mac, false);
                    cases.Add(selector, label, mac, true);
                }
            }

            return cases;
        }
    }

    [Theory]
    [MemberData(nameof(Sources))]
    public async Task Source_PlainActive_ModOther(string selector, string label, bool mac, bool mod)
    {
        data.IsMac = mac;
        WriteEverything();
        WriteSources(collapsed: selector == "button.strip-pin");
        (IRenderedComponent<Main> cut, _) = await SplitAlphaBetaAsync();
        if (selector.Contains("on-this-day", StringComparison.Ordinal))
        {
            await StaleClick.ClickAsync(cut, "button.on-this-day-open");
        }
        else if (selector == "button.closed-open")
        {
            cut.WaitForAssertion(() => Assert.Single(cut.FindAll("li.note-todo")), Wait);
            await StaleClick.ChangeAsync(cut, "li.note-todo input[type=checkbox]", new ChangeEventArgs { Value = true });
        }
        else if (label == "2026-10-28")
        {
            await StaleClick.ClickAsync(cut, "button.day-pick-open");
        }
        else if (label == "Budget")
        {
            await StaleClick.ClickAsync(cut, "button.search-open");
            await StaleClick.InputAsync(cut, ".search-pop input", new ChangeEventArgs { Value = "forecast" });
            data.SearchPause.Elapse();
        }

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(selector)), Wait);

        await ClickAsync(cut, selector, mod);

        await (mod ? WaitForPanes(cut, 0, label, "Beta") : WaitForPanes(cut, 1, "Alpha", label));
    }

    // AC-4: the other platform's key is no modifier: Ctrl on macOS and Cmd elsewhere open as a plain click.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OtherPlatformsKey_IsPlain(bool mac)
    {
        data.IsMac = mac;
        (IRenderedComponent<Main> cut, _) = await SplitAlphaBetaAsync();

        await StaleClick.ClickAsync(cut, "button.settings-open", new MouseEventArgs { CtrlKey = mac, MetaKey = !mac });

        await WaitForPanes(cut, 1, "Alpha", "Settings");
    }

    // AC-4, AC-8: a button inside a page opens in the page's pane, or with the modifier in the other pane while the page
    // stays. The page is on the left, the note Beta on the right.
    [Theory]
    [InlineData("button.people-open", "button.person-open[title='Anna']", "people/Anna")]
    [InlineData("button.tags-open", ".tags-panel button.tag-button[title*='home']", "Tags")]
    [InlineData("button.appointment-item", ".appointment-page button.person-link", "people/Anna")]
    [InlineData("/board work", ".board-panel button.note-button[title='Card']", "Card")]
    [InlineData("/search question", ".search-panel button.note-button[title='Ask']", "Ask")]
    [InlineData("button.todos-open", ".all-todos-panel button.todo-note", "Tasks")]
    [InlineData("button.todos-open", ".all-todos-panel button.mention", "people/Anna")]
    [InlineData("/glossary", ".glossary-panel button.note-button", "Terms")]
    [InlineData("button.decisions-open", ".decisions-panel button.note-button[title='Ask']", "Ask")]
    [InlineData("button.decisions-open", ".question-rows .decision-number button", Question)]
    [InlineData("button.on-this-day-more", ".on-this-day-panel button.on-this-day-row[title='2026-09-29']", "2026-09-29")]
    [InlineData("/review", ".review-panel button.note-button[title='Gamma']", "Gamma")]
    [InlineData("/tags work", ".tag-panel button.note-button[title='Ask']", "Ask")]
    [InlineData("/tags work", ".tag-panel button.board-open", "Board #work")]
    [InlineData("/find role writer", ".find-panel button.note-button", "Gamma")]
    [InlineData("/similar", ".similar-panel button.note-button", "Twin one")]
    public async Task PageButton_PlainOwnPane_ModOther(string open, string selector, string label)
    {
        WriteEverything();
        WriteSources(collapsed: false);
        (IRenderedComponent<Main> cut, _) = await SplitAlphaBetaAsync();
        await ActivateAsync(cut, 0);
        await OpenPageAsync(cut, open);
        cut.WaitForAssertion(() => Assert.NotEmpty(Panes(cut)[0].QuerySelectorAll(selector)), Wait);
        string shown = Label(cut, 0);

        await ClickAsync(cut, () => Panes(cut)[0].QuerySelector(selector)!, mod: true);

        await WaitForPanes(cut, 1, shown, label == "Tags" ? "Notes with #home" : label);

        await ClickAsync(cut, () => cut.FindAll(".pane-close")[1]);
        await WaitForSingle(cut);
        await ClickAsync(cut, selector);
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".note-pane")), Wait);
        await SettledAsync(cut);
        if (label is "Tags")
        {
            Assert.Single(cut.FindAll(".tag-panel"));
        }
        else if (label == Question)
        {
            cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".decision-panel")), Wait);
            Assert.Empty(cut.FindAll(".decisions-panel"));
        }
        else if (label.StartsWith("Board", StringComparison.Ordinal))
        {
            cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".board-panel")), Wait);
            Assert.Empty(cut.FindAll(".tag-panel"));
        }
        else
        {
            cut.WaitForAssertion(() => Assert.Equal(label, cut.Find(".note-title").GetAttribute("title")), Wait);
            Assert.False(cut.Find(".note-area").HasAttribute("hidden"));
        }
    }

    // AC-4, AC-7: the buttons in the panels around a note: Mod+click opens beside the note, a plain click over it.
    [Theory]
    [InlineData("Alpha/Part", "button.crumb", "Alpha")]
    [InlineData("Alpha", "button.subpage-link", "Alpha/Part")]
    [InlineData("Alpha", ".links-panel button.note-button[title='Gamma']", "Gamma")]
    [InlineData("Alpha", ".links-panel button.tag-button", "Notes with #linked")]
    [InlineData("Alpha", "button.source-open", "items/12")]
    [InlineData("people/Anna", ".person-panel button.note-button[title='Tasks']", "Tasks")]
    [InlineData("items/12", ".item-panel button.note-button[title='Alpha']", "Alpha")]
    public async Task NotePanelButton_PlainOver_ModBeside(string note, string selector, string label)
    {
        WriteEverything();
        WriteSources(collapsed: false);
        data.WriteNote("Gamma", "# Gamma\n#linked\n");
        data.WriteNote("items", "# items\n");
        data.WriteNote("Alpha", "# Alpha\n\n[[Gamma]] #linked\n\nsource:: AB#12\n");
        WriteSubpage("Alpha/Part", "# Part\n");
        WriteSubpage("items/12", "# 12\n");
        WriteSubpage("people/Anna", "# Anna\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await OpenNote(cut, js, note);
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(selector)), Wait);

        await ClickAsync(cut, selector, mod: true);

        await WaitForPanes(cut, 1, note, label);
        await ClickAsync(cut, () => cut.FindAll(".pane-close")[1]);
        await WaitForSingle(cut);
        WaitForReady(cut);
        // A panel that loads again (Sources) is hidden meanwhile and says no "Loading…".
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(selector)), Wait);

        await ClickAsync(cut, selector);

        if (label.StartsWith("Notes", StringComparison.Ordinal))
        {
            cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".tag-panel")), Wait);
        }
        else
        {
            cut.WaitForAssertion(() => Assert.Equal(label, cut.Find(".note-title").GetAttribute("title")), Wait);
        }

        Assert.Empty(cut.FindAll(".note-pane"));
    }

    // AC-4: links, mentions, tags and decision references in the text; the callback says whether the key was held.
    [Theory]
    [InlineData("[[Gamma]]", "Gamma")]
    [InlineData("[[Gamma#Part]]", "Gamma")]
    [InlineData("[[Brand new]]", "Brand new")]
    [InlineData("@[Anna]", "people/Anna")]
    [InlineData("#work", "Notes with #work")]
    [InlineData("!d ab12-7", "Anna")]
    public async Task EditorLink_PlainOwnPane_ModOther(string raw, string label)
    {
        WriteEverything();
        (IRenderedComponent<Main> cut, EditorJs js) = await SplitAlphaBetaAsync();
        EditorInterop beta = PageOf(js, "Beta");

        await cut.InvokeAsync(() => Follow(beta, raw, other: true));
        await WaitForPanes(cut, 0, label, "Beta");

        await ClickAsync(cut, () => cut.FindAll(".pane-close")[0]);
        await WaitForSingle(cut);
        await cut.InvokeAsync(() => Follow(beta, raw, other: false));

        if (raw[0] == '#')
        {
            cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".tag-panel")), Wait);
        }
        else
        {
            cut.WaitForAssertion(() => Assert.Equal(label, cut.Find(".note-title").GetAttribute("title")), Wait);
        }

        Assert.Empty(cut.FindAll(".note-pane"));
    }

    // AC-4: the modifier belongs to its own click: an open by keyboard right after a Mod+click stays in the active pane.
    [Fact]
    public async Task ModClick_ThenKeyboard_StaysInActivePane()
    {
        data.WriteNote("Gamma", "# Gamma\n");
        (IRenderedComponent<Main> cut, EditorJs js) = await SplitAlphaBetaAsync();
        await ClickAsync(cut, "button.settings-open", mod: true);
        await WaitForPanes(cut, 0, "Settings", "Beta");

        await NoteOpener.OpenAsync(cut, "Gamma");

        await WaitForPanes(cut, 0, "Gamma", "Beta");
        Assert.Equal("Gamma", js.MountedName());
    }

    // AC-5, AC-9: with one pane a Mod+click opens a split, 50/50, with the note or page it had on the left, and the new
    // one on the right, active.
    [Theory]
    [InlineData(null, "button.settings-open", "Alpha", "Settings")]
    [InlineData(null, ".notes-region button.name[title='Beta']", "Alpha", "Beta")]
    [InlineData("button.settings-open", ".notes-region button.name[title='Beta']", "Settings", "Beta")]
    [InlineData("button.settings-open", "button.journal-page-open", "Settings", "Journal")]
    [InlineData("button.settings-open", "button.today-open", "Settings", "2026-10-29")]
    public async Task OnePane_ModClick_Splits(string? first, string selector, string left, string right)
    {
        (IRenderedComponent<Main> cut, _) = await OpenAsync("Alpha", "Beta");
        await OpenNoteOnce(cut, "Beta");
        await OpenNoteOnce(cut, "Alpha");
        if (first is not null)
        {
            await ClickAsync(cut, first);
            await SettledAsync(cut);
        }

        await ClickAsync(cut, selector, mod: true);

        await WaitForPanes(cut, 1, left, right);
        Assert.Equal("50", cut.Find(".pane-divider").GetAttribute("aria-valuenow"));
    }

    // AC-9: with neither a note nor a page open, a Mod+click acts as a plain one.
    [Theory]
    [InlineData("button.settings-open")]
    [InlineData("button.today-open")]
    public async Task NothingOpen_ModClick_IsPlain(string selector)
    {
        _ = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await SettledAsync(cut);
        Assert.Single(cut.FindAll(".no-note"));

        await ClickAsync(cut, selector, mod: true);

        cut.WaitForAssertion(
            () => Assert.Single(cut.FindAll(selector == "button.settings-open" ? ".settings-panel" : ".note-title")), Wait);
        await SettledAsync(cut);
        Assert.Empty(cut.FindAll(".note-pane"));
    }

    // AC-9: a note that can't be created or read opens no split.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CantOpen_NoSplit(bool create)
    {
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenAsync("Alpha", "Beta");
        await OpenNoteOnce(cut, "Beta");
        await OpenNoteOnce(cut, "Alpha");
        if (create)
        {
            // A folder with the note's file name: the note can't be written.
            Directory.CreateDirectory(PathOf("Blocked"));
            await cut.InvokeAsync(() => PageOf(js, "Alpha").OnLink("[[Blocked]]", true));
        }
        else
        {
            File.Delete(PathOf("Beta"));
            await ClickAsync(cut, ".notes-region button.name[title='Beta']", mod: true);
        }

        await SettledAsync(cut);

        Assert.Empty(cut.FindAll(".note-pane"));
        Assert.Equal("Alpha", cut.Find(".note-title").GetAttribute("title"));
        Assert.Null(Saved());
    }

    // AC-10, AC-15: a pane with a page and no note closes with its page; the split was never saved.
    [Fact]
    public async Task PaneWithoutNote_ClosesWithItsPage()
    {
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenAsync("Alpha", "Beta");
        await ClickAsync(cut, "button.settings-open", mod: true);
        await WaitForPanes(cut, 1, "Alpha", "Settings");
        await SettledAsync(cut);
        Assert.Null(Saved());

        await ClickAsync(cut, ".settings-panel button.close");

        await WaitForSingle(cut);
        Assert.Equal("Alpha", cut.Find(".note-title").GetAttribute("title"));
        Assert.False(cut.Find(".note-area").HasAttribute("hidden"));
        Assert.Single(js.Calls("ContextEditor.mount"));
    }

    // AC-10: a note deleted or locked behind a page leaves the page open in its pane; closing the page closes the pane.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NoteGoneBehindPage_PageStays(bool locked)
    {
        if (locked)
        {
            data.Keys = FakeKeyStore.Ready();
            data.WriteSensitive("Beta", "# Beta\n");
            data.WriteNote("Alpha", "# Alpha\n");
        }

        (IRenderedComponent<Main> cut, EditorJs js) = locked ? await OpenShownAsync("Alpha") : await OpenAsync("Alpha", "Beta");
        await SplitAsync(cut, js, "Beta");
        await ClickAsync(cut, "button.settings-open");
        await WaitForPanes(cut, 1, "Alpha", "Settings");

        if (locked)
        {
            await cut.InvokeAsync(() => cut.FindComponents<NoteEditor>().Single(e => e.Instance.Name == "Beta").Instance.OnLocked.InvokeAsync());
        }
        else
        {
            File.Delete(PathOf("Beta"));
            await data.State!.Refresh();
        }

        cut.WaitForAssertion(() => Assert.Empty(Panes(cut)[1].QuerySelectorAll(".note-title")), Wait);
        await WaitForPanes(cut, 1, "Alpha", "Settings");
        cut.WaitForAssertion(() => Assert.Null(Saved()), Wait);

        await ClickAsync(cut, ".settings-panel button.close");
        await WaitForSingle(cut);
        Assert.Equal("Alpha", cut.Find(".note-title").GetAttribute("title"));
    }

    // AC-11: a note that can't be saved and would be replaced asks first; Cancel leaves both panes as they were.
    [Fact]
    public async Task ReplaceUnsavable_Asks_CancelKeepsBoth()
    {
        data.WriteNote("Gamma", "# Gamma\n");
        (IRenderedComponent<Main> cut, EditorJs js) = await SplitAlphaBetaAsync();
        await ActivateAsync(cut, 0);
        await ClickAsync(cut, "button.settings-open");
        await WaitForPanes(cut, 0, "Settings", "Beta");
        js.EditUnsavable("# Beta\n\nUnsaved\n");
        await cut.InvokeAsync(() => PageOf(js, "Beta").OnDirty(true));
        await cut.InvokeAsync(() => PageOf(js, "Alpha").OnDirty(false));

        await ClickAsync(cut, () => cut.Find("button.today-open"), mod: true);

        cut.WaitForAssertion(
            () => Assert.Equal("Discard changes to Beta?", cut.Find("[role=dialog] .question").TextContent), Wait);
        await StaleClick.ClickAsync(cut, "[role=dialog] button.cancel");
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[role=dialog]")), Wait);
        Assert.Equal(["Settings", "Beta"], Panes(cut).Select(p => p.GetAttribute("aria-label")));
        Assert.Equal(2, js.Calls("ContextEditor.mount").Count);
        Assert.Equal("# Beta\n", File.ReadAllText(PathOf("Beta")));
    }

    // AC-11: when the open note can't be saved no split opens, and a red line says so, also with a page over the note.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SplitCantSave_RedLine_NoSplit(bool covered)
    {
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenAsync("Alpha", "Beta");
        await OpenNoteOnce(cut, "Beta");
        await OpenNoteOnce(cut, "Alpha");
        if (covered)
        {
            await ClickAsync(cut, "button.settings-open");
            cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".settings-panel")), Wait);
        }

        js.EditUnsavable("# Alpha\n\nUnsaved\n");
        int mounts = js.Calls("ContextEditor.mount").Count;

        await ClickAsync(cut, ".notes-region button.name[title='Beta']", mod: true);

        cut.WaitForAssertion(() => Assert.Contains("Alpha", data.StatusBar.Text, StringComparison.Ordinal), Wait);
        Assert.Equal("red", data.StatusBar.Css);
        Assert.Empty(cut.FindAll(".note-pane"));
        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Equal(covered ? 1 : 0, cut.FindAll(".settings-panel").Count);
        Assert.True(js.Dirty);
        Assert.Equal(mounts, js.Calls("ContextEditor.mount").Count);
    }

    // AC-11: text typed into a page stays while a split opens and closes around it and while the other pane is active:
    // the page's component is the same one throughout.
    [Fact]
    public async Task TypedIntoPages_SurvivesSplit()
    {
        WriteEverything();
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenAsync("Alpha", "Beta");
        await OpenNoteOnce(cut, "Beta");
        await OpenNoteOnce(cut, "Alpha");
        await ClickAsync(cut, "button.decisions-open");
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".question-rows .decision-number button")), Wait);
        await ClickAsync(cut, ".question-rows .decision-number button");
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".decision-panel .option-card").Count), Wait);
        await ClickAsync(cut, "button.suggest-add-option");
        await StaleClick.ChangeAsync(cut, "input.suggest-text", new ChangeEventArgs { Value = "DuckDB" });
        DecisionPanel question = cut.FindComponent<DecisionPanel>().Instance;

        await ClickAsync(cut, "button.settings-open", mod: true);
        await WaitForPanes(cut, 1, Question, "Settings");
        await StaleClick.ClickAsync(cut, "button.theme-new");
        await StaleClick.InputAsync(cut, "input.theme-name-field", new ChangeEventArgs { Value = "Dusk" });
        SettingsPanel settings = cut.FindComponent<SettingsPanel>().Instance;
        await ActivateAsync(cut, 0);
        Assert.Equal("DuckDB", cut.Find("input.suggest-text").GetAttribute("value"));
        Assert.Equal("Dusk", cut.Find("input.theme-name-field").GetAttribute("value"));
        await ActivateAsync(cut, 1);

        await ClickAsync(cut, () => cut.FindAll(".pane-close")[1]);
        await WaitForSingle(cut);
        Assert.Same(question, cut.FindComponent<DecisionPanel>().Instance);
        Assert.Equal("DuckDB", cut.Find("input.suggest-text").GetAttribute("value"));

        await ClickAsync(cut, "button.settings-open", mod: true);
        await WaitForPanes(cut, 1, Question, "Settings");
        Assert.NotSame(settings, cut.FindComponent<SettingsPanel>().Instance);
        await StaleClick.ClickAsync(cut, "button.theme-new");
        await StaleClick.InputAsync(cut, "input.theme-name-field", new ChangeEventArgs { Value = "Dawn" });
        await ClickAsync(cut, () => cut.FindAll(".pane-close")[0]);
        await WaitForSingle(cut);
        Assert.Equal("Dawn", cut.Find("input.theme-name-field").GetAttribute("value"));
        Assert.Equal("Alpha", js.MountedName());
    }

    // AC-13: Cmd+click on a web link opens the browser and no split.
    [Fact]
    public async Task WebLink_ModClick_Browser_NoSplit()
    {
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenAsync("Alpha", "Beta");

        await cut.InvokeAsync(() => PageOf(js, "Alpha").OnWebLink("https://example.com/a"));

        cut.WaitForAssertion(() => Assert.Single(data.UrlLauncher.Opened), Wait);
        Assert.Empty(cut.FindAll(".note-pane"));
    }

    // AC-14: unsplit, a panel above the note keeps the outline, More actions and the Split view button; a page has none.
    [Theory]
    [InlineData("/review", ".review-panel", true)]
    [InlineData("/tags work", ".tag-panel", true)]
    [InlineData("/find role writer", ".find-panel", true)]
    [InlineData("/similar", ".similar-panel", true)]
    [InlineData("button.settings-open", ".settings-panel", false)]
    public async Task NotSplit_PanelKeepsNoteTools(string open, string panel, bool kept)
    {
        WriteEverything();
        (IRenderedComponent<Main> cut, _) = await OpenAsync("Alpha", "Beta");

        await OpenPageAsync(cut, open);

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(panel)), Wait);
        await SettledAsync(cut);
        Assert.Equal(kept ? 1 : 0, cut.FindAll(".todos-region .outline-panel").Count);
        Assert.Equal(kept ? 1 : 0, cut.FindAll("button.split-open").Count);
        Assert.Equal(kept, !cut.Find(".note-area").HasAttribute("hidden"));
    }

    // AC-14: Back and Forward follow the active pane; the outline goes with a page and comes back with the note's pane.
    [Fact]
    public async Task ActivePane_DecidesTools()
    {
        (IRenderedComponent<Main> cut, _) = await SplitAlphaBetaAsync();
        await ClickAsync(cut, "button.settings-open");
        await WaitForPanes(cut, 1, "Alpha", "Settings");
        Assert.Empty(cut.FindAll(".todos-region .outline-panel"));

        await ActivateAsync(cut, 0);

        Assert.Single(cut.FindAll(".todos-region .outline-panel"));
        Assert.Single(Panes(cut)[0].QuerySelectorAll("button.page-menu-open"));
        Assert.Single(cut.FindAll(".settings-panel"));
    }

    // AC-15: the saved split holds both notes while a page covers one, and a restart shows the two notes.
    [Fact]
    public async Task Restart_ShowsBothNotes_PageCovered()
    {
        (IRenderedComponent<Main> cut, _) = await SplitAlphaBetaAsync();
        await ClickAsync(cut, "button.settings-open");
        await WaitForPanes(cut, 1, "Alpha", "Settings");
        cut.WaitForAssertion(() => Assert.Equal(new SplitLayout("Alpha", "Beta", 50), Saved()), Wait);

        using DesktopFixture again = new DesktopFixture(data);
        _ = new EditorJs(again.Bunit);
        IRenderedComponent<Main> second = await again.RenderAsync<Main>();

        second.WaitForAssertion(
            () => Assert.Equal(["Alpha", "Beta"], second.FindAll(".note-pane .note-title").Select(t => t.GetAttribute("title"))), Wait);
        Assert.Empty(second.FindAll(".settings-panel"));
    }

    // AC-17 and the spec review's nit: leaving a question's page with Decisions in the other pane closes the page there;
    // its pane shows its note, or closes when it has none, and the Decisions pane keeps its own tag. Job 1150: Back stays
    // in the question's pane, and has nowhere to go when the pane began with the question.
    [Theory]
    [InlineData("close", true)]
    [InlineData("back", true)]
    [InlineData("decide", true)]
    [InlineData("close", false)]
    [InlineData("back", false)]
    [InlineData("decide", false)]
    public async Task QuestionStep_DecisionsInOtherPane_ShownOnce(string step, bool note)
    {
        WriteEverything();
        IRenderedComponent<Main> cut;
        if (note)
        {
            (cut, _) = await SplitAlphaBetaAsync();
            await ActivateAsync(cut, 0);
        }
        else
        {
            (cut, _) = await OpenAsync("Alpha", "Beta");
        }

        await OpenPageAsync(cut, "/decisions #work");
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".question-rows .decision-number button")), Wait);
        await ClickAsync(cut, ".question-rows .decision-number button", mod: true);
        await WaitForPanes(cut, 1, "Decisions: #work", Question);
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".decision-panel .option-card").Count), Wait);

        if (step == "back" && !note)
        {
            Assert.True(cut.Find("button.note-back").HasAttribute("disabled"));
            return;
        }

        await QuestionStepAsync(cut, step);

        if (note)
        {
            await WaitForPanes(cut, step == "back" ? 1 : 0, "Decisions: #work", "Beta");
        }
        else
        {
            await WaitForSingle(cut);
        }

        cut.WaitForAssertion(() => Assert.Equal("Decisions: #work", cut.Find(".decisions-panel h2").TextContent), Wait);
        Assert.Single(cut.FindAll(".decisions-panel"));
        Assert.Empty(cut.FindAll(".decision-panel"));
    }

    // AC-17: with the view closed in the other pane meanwhile, the step opens it in the question's own pane.
    [Theory]
    [InlineData("close")]
    [InlineData("back")]
    [InlineData("decide")]
    public async Task QuestionStep_NoDecisionsElsewhere_OwnPane(string step)
    {
        WriteEverything();
        (IRenderedComponent<Main> cut, _) = await SplitAlphaBetaAsync();
        await OpenPageAsync(cut, "question");
        await WaitForPanes(cut, 1, "Alpha", Question);
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".decision-panel .option-card").Count), Wait);

        await QuestionStepAsync(cut, step);

        await WaitForPanes(cut, 1, "Alpha", "Decisions");
        Assert.Single(cut.FindAll(".decisions-panel"));
    }

    // AC-17: Back to search with that view in the other pane: the note stays in its pane and the view's pane becomes
    // active; without it, the view opens in the note's own pane. Job 1150: Back steps in the note's own pane only.
    [Theory]
    [InlineData("/search question", ".search-panel", "button.search-back", true)]
    [InlineData("/search question", ".search-panel", "button.search-back", false)]
    [InlineData("/decisions", ".decisions-panel", "button.note-back", true)]
    [InlineData("/decisions", ".decisions-panel", "button.note-back", false)]
    public async Task NoteStepBack_ViewOnce(string open, string panel, string back, bool kept)
    {
        WriteEverything();
        (IRenderedComponent<Main> cut, _) = await SplitAlphaBetaAsync();
        await ActivateAsync(cut, 0);
        await OpenPageAsync(cut, open);
        string row = $"{panel} button.note-button[title='Ask']";
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(row)), Wait);
        string view = Label(cut, 0);
        await ClickAsync(cut, row, mod: true);
        await WaitForPanes(cut, 1, view, "Ask");
        if (!kept)
        {
            await ClickAsync(cut, $"{panel} button.close");
            await WaitForPanes(cut, 0, "Alpha", "Ask");
            await ActivateAsync(cut, 1);
        }

        await ClickAsync(cut, back);

        if (panel == ".decisions-panel")
        {
            await WaitForPanes(cut, 1, kept ? view : "Alpha", "Beta");
            return;
        }

        await (kept ? WaitForPanes(cut, 0, view, "Ask") : WaitForPanes(cut, 1, "Alpha", view));
        Assert.Single(cut.FindAll(panel));
        if (panel == ".search-panel")
        {
            cut.WaitForAssertion(() => Assert.Equal("0", cut.Find(row).GetAttribute("tabindex")), Wait);
            Assert.Equal("Ask", cut.FindComponent<SearchPanel>().Instance.Focus);
        }
    }

    // AC-17: closing the Journal over a page that the other pane now shows: the Journal's pane shows its note, or
    // closes when it has none; otherwise the page comes back in the Journal's pane.
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task JournalClosed_OverPageInOtherPane(bool note, bool elsewhere)
    {
        WriteEverything();
        IRenderedComponent<Main> cut;
        if (note)
        {
            (cut, _) = await SplitAlphaBetaAsync();
            await ClickAsync(cut, "button.decisions-open");
        }
        else
        {
            (cut, _) = await OpenAsync("Alpha", "Beta");
            await ClickAsync(cut, "button.decisions-open", mod: true);
        }

        await WaitForPanes(cut, 1, "Alpha", "Decisions");
        await ClickAsync(cut, "button.journal-page-open");
        await WaitForPanes(cut, 1, "Alpha", "Journal");
        if (elsewhere)
        {
            await ClickAsync(cut, "button.decisions-open", mod: true);
            await WaitForPanes(cut, 0, "Decisions", "Journal");
        }

        await ClickAsync(cut, ".journal-panel button.close");

        if (!elsewhere)
        {
            await WaitForPanes(cut, 1, "Alpha", "Decisions");
        }
        else if (note)
        {
            cut.WaitForAssertion(() => Assert.Equal(["Decisions", "Beta"], Panes(cut).Select(p => p.GetAttribute("aria-label"))), Wait);
        }
        else
        {
            await WaitForSingle(cut);
        }

        Assert.Single(cut.FindAll(".decisions-panel"));
        Assert.Empty(cut.FindAll(".journal-panel"));
    }

    private static bool IsPanel(string panel) => panel is ".review-panel" or ".tag-panel" or ".find-panel" or ".similar-panel";

    private static Task Follow(EditorInterop page, string raw, bool other) => raw[0] switch
    {
        '@' => page.OnPerson(raw, other),
        '#' => page.OnTag(raw, other),
        '!' => page.OnDecision(raw[3..], other),
        _ => page.OnLink(raw, other),
    };

    private static IElement JournalEntry(IRenderedComponent<Main> cut, string name) =>
        cut.FindAll("button.journal-open").Single(b => b.TextContent.Contains(name, StringComparison.Ordinal));

    private async Task QuestionStepAsync(IRenderedComponent<Main> cut, string step)
    {
        if (step == "decide")
        {
            await StaleClick.ChangeAsync(cut, "input.option-radio[value='0']", new ChangeEventArgs { Value = "on" });
        }

        await ClickAsync(cut, step switch
        {
            "close" => ".decision-panel button.close",
            "back" => "button.note-back",
            _ => "button.give-verdict",
        });
    }

    private void WriteSubpage(string name, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(PathOf(name))!);
        data.WriteNote(name, text);
    }

    private string PathOf(string name) => Path.Combine(data.Root, name + ".md");

    // Content for every page: a decision and an open question, a tag, an attribute, a glossary term, today's
    // appointments and seven notes of this day.
    private void WriteEverything()
    {
        data.WriteDecisionFolder();
        data.WriteNote("Anna", $"# Anna\n#work\n{DesktopFixture.DecisionFolderLine}\n\n!d ab12-7 ship it\n");
        data.WriteNote("Ask", $"# Ask\n#work\n{DesktopFixture.DecisionFolderLine}\n\n?d ab12-9 Which question?\n\n- SQLite\n- Postgres\n");
        data.WriteNote("Gamma", "# Gamma\n\nrole:: writer\nreview:2026-10-01\n\n## Part\n");
        data.WriteNote("Budget", "# Budget\n\nthe forecast\n");
        data.WriteNote("Terms", "# Terms\n\nKPI:: a number\nOKR:: a goal\n");
        foreach (string day in new[] { "2026-09-29", "2026-07-29", "2026-04-29", "2025-10-29", "2024-10-29", "2023-10-29", "2022-10-29" })
        {
            data.WriteNote(day, $"# {day}\n");
        }

        data.WriteCalendar("work.ics", DesktopFixture.Calendar(
            DesktopFixture.Event("Sync", "20261029T110000", "20261029T113000").Replace(
                "END:VEVENT", "ATTENDEE;CN=Anna:mailto:anna@x.org\r\nEND:VEVENT", StringComparison.Ordinal),
            DesktopFixture.Event("Lunch", "20261029T120000", "20261029T123000")));
    }

    // Rows for the sidebars and the pages' own buttons.
    private void WriteSources(bool collapsed)
    {
        data.WriteNote("Tasks", "# Tasks\n\n- GLATER call @[Anna]\n");
        data.WriteNote("people", "# people\n");
        WriteSubpage("people/Anna", "# Anna\n");
        File.SetLastWriteTimeUtc(PathOf("Gamma"), new DateTime(2026, 10, 28, 9, 0, 0, DateTimeKind.Utc));
        data.WriteNote("Card", "# Card\n#work\nstatus:: open\n");
        data.WriteNote("Home", "# Home\n#home\n");
        string twin = string.Join(' ', Enumerable.Range(0, 20).Select(i => "w" + i.ToString(CultureInfo.InvariantCulture)));
        data.WriteNote("Twin one", twin);
        data.WriteNote("Twin two", twin);
        data.WriteNote("Meetings", "# Meetings\n");
        WriteSubpage("Meetings/Sync", "# Sync\n");
        WriteSubpage("Meetings/Sync/2026-10-29", "# Sync 2026-10-29\n\n#meeting @[Anna]\n");
        data.WriteFile(
            SettingsStore.FileName,
            "{\"boards\":[{\"tag\":\"work\",\"columns\":[\"todo\"]}],\"savedSearches\":[{\"name\":\"Work\",\"query\":\"#work\"}],\"sidebars\":{\"left\":{\"width\":240,\"collapsed\":"
            + (collapsed ? "true" : "false") + "},\"right\":{\"width\":280,\"collapsed\":false}}}");
        data.WritePinned("Gamma");
        data.WriteRecent("Gamma");
    }

    private async Task<(IRenderedComponent<Main> Cut, EditorJs Js)> OpenAsync(params string[] names)
    {
        foreach (string name in names.Where(n => !File.Exists(PathOf(n))))
        {
            data.WriteNote(name, $"# {name}\n");
        }

        return await OpenShownAsync(names[0]);
    }

    private async Task<(IRenderedComponent<Main> Cut, EditorJs Js)> OpenShownAsync(string name)
    {
        EditorJs js = new EditorJs(data.Bunit);
        js.SetHeadings("""[{"level":1,"text":"Top"},{"level":2,"text":"Goals"},{"level":2,"text":"Risks"}]""");
        data.Bunit.JSInterop.SetupVoid("ContextJournal.watch", _ => true).SetVoidResult();
        data.Bunit.JSInterop.SetupVoid("ContextJournal.stop", _ => true).SetVoidResult();
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await OpenNote(cut, js, name);
        return (cut, js);
    }

    private async Task<(IRenderedComponent<Main> Cut, EditorJs Js)> SplitAlphaBetaAsync()
    {
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenAsync("Alpha", "Beta");
        await SplitAsync(cut, js, "Beta");
        return (cut, js);
    }

    private async Task OpenNote(IRenderedComponent<Main> cut, EditorJs js, string name)
    {
        await SettledAsync(cut);
        await NoteOpener.OpenAsync(cut, name);
        cut.WaitForAssertion(() => Assert.Equal(name, js.MountedName()), Wait);
        WaitForReady(cut);
        await SettledAsync(cut);
    }

    // Opens the note in the single page, so the sidebar's recent notes list it.
    private async Task OpenNoteOnce(IRenderedComponent<Main> cut, string name)
    {
        await NoteOpener.OpenAsync(cut, name);
        cut.WaitForAssertion(() => Assert.Equal(name, cut.Find(".note-title").GetAttribute("title")), Wait);
        WaitForReady(cut);
        await SettledAsync(cut);
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll($".notes-region button.name[title='{name}']")), Wait);
    }

    private async Task SplitAsync(IRenderedComponent<Main> cut, EditorJs js, string name)
    {
        await SettledAsync(cut);
        await StaleClick.ClickAsync(cut, ".top-bar button.split-open");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".switcher-input")), Wait);
        await StaleClick.InputAsync(cut, ".switcher-input", new ChangeEventArgs { Value = name });
        await StaleClick.KeyDownAsync(cut, ".switcher-input", new KeyboardEventArgs { Key = "Enter" });
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".note-pane").Count), Wait);
        cut.WaitForAssertion(() => Assert.Equal(name, js.MountedName()), Wait);
        WaitForReady(cut);
        await SettledAsync(cut);
    }

    // Opens a page by a palette line, by a button, or (question) by its row in the Decisions view.
    private async Task OpenPageAsync(IRenderedComponent<Main> cut, string open)
    {
        if (open == "question")
        {
            await ClickAsync(cut, "button.decisions-open");
            cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".question-rows .decision-number button")), Wait);
            await SettledAsync(cut);
            await ClickAsync(cut, ".question-rows .decision-number button");
        }
        else if (open[0] == '/')
        {
            await StaleClick.KeyDownAsync(cut, ".layout", new KeyboardEventArgs { Key = "K", CtrlKey = true });
            await StaleClick.InputAsync(cut, ".palette-input", new ChangeEventArgs { Value = open });
            await StaleClick.KeyDownAsync(cut, ".palette-input", new KeyboardEventArgs { Key = "Enter" });
        }
        else
        {
            if (open.StartsWith("button.on-this-day", StringComparison.Ordinal) && cut.FindAll(open).Count == 0)
            {
                await StaleClick.ClickAsync(cut, "button.on-this-day-open");
            }

            cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(open)), Wait);
            await ClickAsync(cut, open);
        }
    }

    // As the web view sends a click: pointerdown (it activates a pane), then click, with the same modifier keys.
    private Task ClickAsync(IRenderedComponent<Main> cut, string selector, bool mod = false) =>
        ClickAsync(cut, () => cut.Find(selector), mod);

    private async Task ClickAsync(IRenderedComponent<Main> cut, Func<IElement> find, bool mod = false)
    {
        await data.State!.ReloadsSettled().WaitAsync(Wait);
        bool meta = mod && data.IsMac;
        bool ctrl = mod && !data.IsMac;
        if (find().Closest(".note-pane") is not null)
        {
            await StaleClick.FireAsync(cut, find, e => e.PointerDownAsync(new PointerEventArgs { CtrlKey = ctrl, MetaKey = meta }));
        }

        await StaleClick.FireAsync(cut, find, e => e.ClickAsync(new MouseEventArgs { CtrlKey = ctrl, MetaKey = meta }));
    }

    // AC-12: a page on the left (for review the sidebar) writes into the note on the right: a clean note shows the
    // written text; unsaved text is saved first, or holds the write back (a review date, a merge).
    [Theory]
    [InlineData("triage", "Beta", false, "- call Anna")]
    [InlineData("triage", "Beta", true, "- call Anna")]
    [InlineData("capture", "inbox", false, "ring Bob")]
    [InlineData("capture", "inbox", true, "ring Bob")]
    [InlineData("review", "Beta", false, "review:2027-01-29")]
    [InlineData("review", "Beta", true, null)]
    [InlineData("merge", "Project plan", false, "two")]
    [InlineData("merge", "Project plan", true, null)]
    [InlineData("question", "Ask", false, "!d ab12-9 Which question?")]
    [InlineData("question", "Ask", true, "!d ab12-9 Which question?")]
    [InlineData("option", "Ask", false, "- DuckDB")]
    [InlineData("option", "Ask", true, "- DuckDB")]
    public async Task PageWrite_NoteInOtherPane_FollowsOpenNoteRules(string write, string note, bool dirty, string? written)
    {
        WriteEverything();
        data.WriteNote("Alpha", "# Alpha\n");
        data.WriteNote("Beta", "# Beta\nreview:2026-10-01\n");
        data.WriteNote("inbox", "# inbox\n- call Anna\n");
        data.WriteNote("Project plan", "one\n");
        data.WriteNote("Project plans", "two\n");
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenShownAsync("Alpha");
        await SplitAsync(cut, js, note);
        await ActivateAsync(cut, 0);
        await ClickAsync(cut, "button.settings-open");
        string page = write switch
        {
            "triage" => "/triage",
            "merge" => "/similar",
            "question" or "option" => "question",
            _ => "button.settings-open",
        };
        await OpenPageAsync(cut, page);
        await SettledAsync(cut);
        cut.WaitForAssertion(() => Assert.All(Panes(cut), AssertLoaded), Wait);
        string typed = File.ReadAllText(PathOf(note)) + "\nTyped\n";
        if (dirty)
        {
            js.Edit(typed);
            await cut.InvokeAsync(() => PageOf(js, note).OnDirty(true));
        }

        await WriteAsync(cut, write);

        if (written is null)
        {
            cut.WaitForAssertion(() => Assert.Contains($"Save {note} first.", cut.Markup + data.StatusBar.Text, StringComparison.Ordinal), Wait);
            await SettledAsync(cut);
            Assert.DoesNotContain("Typed", File.ReadAllText(PathOf(note)), StringComparison.Ordinal);
            Assert.Equal(typed, File.ReadAllText(PathOf(note)) + "\nTyped\n");
            Assert.True(js.Dirty);
            return;
        }

        cut.WaitForAssertion(() => Assert.Contains(written, File.ReadAllText(PathOf(note)), StringComparison.Ordinal), Wait);
        await SettledAsync(cut);
        string text = File.ReadAllText(PathOf(note));
        Assert.Equal(dirty, text.Contains("Typed", StringComparison.Ordinal));
        cut.WaitForAssertion(() => Assert.Equal(
            text, js.Calls("ContextEditor.mount").Last(c => (string?)c.Arguments[4] == note).Arguments[1]), Wait);
        Assert.Equal(note, Panes(cut)[1].QuerySelector(".note-title")!.GetAttribute("title"));
    }

    // AC-12: when the note's unsaved text can't be saved, a question's page writes nothing and says so.
    [Theory]
    [InlineData("question")]
    [InlineData("option")]
    public async Task QuestionWrite_SaveFails_HeldBack(string write)
    {
        WriteEverything();
        data.WriteNote("Alpha", "# Alpha\n");
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenShownAsync("Alpha");
        await SplitAsync(cut, js, "Ask");
        await ActivateAsync(cut, 0);
        await OpenPageAsync(cut, "question");
        await WaitForPanes(cut, 0, Question, "Ask");
        string before = File.ReadAllText(PathOf("Ask"));
        js.EditUnsavable("# Ask\n\nUnsaved\n");
        await cut.InvokeAsync(() => PageOf(js, "Ask").OnDirty(true));

        await WriteAsync(cut, write);

        cut.WaitForAssertion(() => Assert.Contains("Save Ask first.", cut.Find(".decision-panel").TextContent, StringComparison.Ordinal), Wait);
        await SettledAsync(cut);
        Assert.Equal(before, File.ReadAllText(PathOf("Ask")));
        Assert.True(js.Dirty);
    }

    // AC-6: when a pane closes, the focus goes to the note left, or to the window when a page is left, so the keyboard
    // still works: by Close pane, by closing the page of a pane without a note, and when the page is the other pane's.
    [Theory]
    [InlineData("pane", false)]
    [InlineData("pane", true)]
    [InlineData("page", false)]
    [InlineData("back", true)]
    public async Task PaneCloses_SurvivorGetsFocus(string close, bool page)
    {
        WriteEverything();
        IRenderedComponent<Main> cut;
        EditorJs js;
        string button;
        if (close == "back")
        {
            // The question's page stands beside Decisions, with no note in either pane.
            js = new EditorJs(data.Bunit);
            cut = await data.RenderAsync<Main>();
            await ClickAsync(cut, "button.decisions-open");
            cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".question-rows .decision-number button")), Wait);
            await ClickAsync(cut, ".question-rows .decision-number button", mod: true);
            await WaitForPanes(cut, 1, "Decisions", Question);
            button = ".decision-panel button.close";
        }
        else if (close == "page")
        {
            (cut, js) = await OpenAsync("Alpha", "Beta");
            await ClickAsync(cut, "button.settings-open", mod: true);
            await WaitForPanes(cut, 1, "Alpha", "Settings");
            button = ".settings-panel button.close";
        }
        else
        {
            (cut, js) = await SplitAlphaBetaAsync();
            if (page)
            {
                await ActivateAsync(cut, 0);
                await ClickAsync(cut, "button.settings-open");
                await WaitForPanes(cut, 0, "Settings", "Beta");
            }

            button = ".note-pane.active .pane-close";
            await ActivateAsync(cut, 1);
        }

        int layout = LayoutFocusCount(cut);
        int editor = EditorFocusCount(js, "Alpha");

        await ClickAsync(cut, button);

        await WaitForSingle(cut);
        cut.WaitForAssertion(() => Assert.True(page ? LayoutFocusCount(cut) > layout : EditorFocusCount(js, "Alpha") > editor), Wait);
        Assert.Equal(page, cut.Find(".note-area").HasAttribute("hidden"));
    }

    // AC-10: closing the pane that is not active leaves the focus where it is.
    [Fact]
    public async Task InactivePaneCloses_FocusStays()
    {
        (IRenderedComponent<Main> cut, EditorJs js) = await SplitAlphaBetaAsync();
        int layout = LayoutFocusCount(cut);
        int editor = EditorFocusCount(js, "Beta");

        File.Delete(PathOf("Alpha"));
        await data.State!.Refresh();

        await WaitForSingle(cut);
        Assert.Equal("Beta", cut.Find(".note-title").GetAttribute("title"));
        Assert.Equal(layout, LayoutFocusCount(cut));
        Assert.Equal(editor, EditorFocusCount(js, "Beta"));
    }

    // AC-10: a close nobody asked for (the active pane's note deleted outside the app, or locked) leaves the focus
    // where the user has it, and gives it to the other pane only when it went with the closed one.
    [Theory]
    [InlineData("deleted", false)]
    [InlineData("deleted", true)]
    [InlineData("locked", false)]
    [InlineData("locked", true)]
    public async Task UnaskedClose_FocusMovesOnlyWhenLost(string how, bool lost)
    {
        data.Keys = FakeKeyStore.Ready();
        data.WriteNote("Alpha", "# Alpha\n");
        if (how == "locked")
        {
            data.WriteSensitive("Beta", "# Beta\n");
        }
        else
        {
            data.WriteNote("Beta", "# Beta\n");
        }

        (IRenderedComponent<Main> cut, EditorJs js) = await OpenShownAsync("Alpha");
        await SplitAsync(cut, js, "Beta");
        js.FocusLost = lost;
        int editor = EditorFocusCount(js, "Alpha");

        if (how == "locked")
        {
            await cut.InvokeAsync(() => cut.FindComponents<NoteEditor>().Single(e => e.Instance.Name == "Beta").Instance.OnLocked.InvokeAsync());
        }
        else
        {
            File.Delete(PathOf("Beta"));
            await data.State!.Refresh();
        }

        await WaitForSingle(cut);
        cut.WaitForAssertion(() => Assert.NotEmpty(js.Calls("ContextEditor.focusLost")), Wait);
        await SettledAsync(cut);
        Assert.Equal(lost ? editor + 1 : editor, EditorFocusCount(js, "Alpha"));
    }

    // AC-11: a discard question about the active pane's note stays, with its request, when the other pane's note goes.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OtherNoteGoes_QuestionStays(bool covered)
    {
        data.WriteNote("Alpha", "# Alpha\n");
        data.WriteNote("Beta", "# Beta\n");
        data.WriteNote("Gamma", "# Gamma\n");
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenShownAsync("Alpha");
        await SplitAsync(cut, js, "Beta");
        if (covered)
        {
            await ActivateAsync(cut, 0);
            await ClickAsync(cut, "button.settings-open");
            await WaitForPanes(cut, 0, "Settings", "Beta");
            await ActivateAsync(cut, 1);
        }

        js.EditUnsavable("# Beta\n\nUnsaved\n");
        await cut.InvokeAsync(() => PageOf(js, "Beta").OnDirty(true));
        await cut.InvokeAsync(() => PageOf(js, "Beta").OnLink("[[Gamma]]", false));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[role=dialog] .question")), Wait);

        File.Delete(PathOf("Alpha"));
        await data.State!.Refresh();

        if (covered)
        {
            cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".note-title")), Wait);
        }
        else
        {
            await WaitForSingle(cut);
        }

        Assert.Equal("Discard changes to Beta?", cut.Find("[role=dialog] .question").TextContent);

        await ClickAsync(cut, "[role=dialog] button.confirm");

        cut.WaitForAssertion(() => Assert.Equal("Gamma", Assert.Single(cut.FindComponents<NoteEditor>()).Instance.Name), Wait);
        Assert.Empty(cut.FindAll("[role=dialog]"));
    }

    // AC-10: a page or a Mod+click while a rename or move still writes: the note opens under its new name in the pane
    // that holds it, and no other note is replaced.
    [Theory]
    [InlineData("rename", "beside")]
    [InlineData("rename", "other")]
    [InlineData("rename", "replaced")]
    [InlineData("move", "beside")]
    [InlineData("move", "other")]
    [InlineData("move", "replaced")]
    public async Task OpenedWhileNoteMoves_NewNameInItsPane(string action, string during)
    {
        data.WriteNote("Gamma", "# Gamma\n");
        data.WriteNote("Parent", "# Parent\n");
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenAsync("Gamma", "Beta", "Alpha");
        await OpenNoteOnce(cut, "Beta");
        if (during != "beside")
        {
            await ClickAsync(cut, "button.settings-open", mod: true);
            await WaitForPanes(cut, 1, "Beta", "Settings");
            await NoteOpener.OpenAsync(cut, "Alpha");
            await WaitForPanes(cut, 1, "Beta", "Alpha");
            await ActivateAsync(cut, 0);
        }

        string field = action == "rename" ? "input.rename-title" : "input.move-parent";
        string moved = action == "rename" ? "Delta" : "Parent/Beta";
        using ManualResetEventSlim entered = new ManualResetEventSlim();
        using ManualResetEventSlim release = new ManualResetEventSlim();
        await MainTests.ChooseAsync(cut, action);
        await StaleClick.InputAsync(cut, field, new ChangeEventArgs { Value = action == "rename" ? "Delta" : "Parent" });
        await SettledAsync(cut);
        data.Actions!.BeforeWrite = () =>
        {
            entered.Set();
            release.Wait(Wait);
        };
        Task confirmed = StaleClick.KeyDownAsync(cut, field, new KeyboardEventArgs { Key = "Enter" });
        try
        {
            Assert.True(entered.Wait(Wait), "waited for the write to start");
            if (during == "replaced")
            {
                await ClickAsync(cut, ".notes-region button.name[title='Gamma']");
                cut.WaitForAssertion(() => Assert.Equal("Gamma", Panes(cut)[0].GetAttribute("aria-label")), Wait);
            }
            else
            {
                await ClickAsync(cut, "button.settings-open", mod: true);
                cut.WaitForAssertion(() => Assert.Equal("Settings", Panes(cut)[1].GetAttribute("aria-label")), Wait);
            }
        }
        finally
        {
            release.Set();
        }

        await confirmed.WaitAsync(Wait);

        if (during == "replaced")
        {
            await WaitForPanes(cut, 0, "Gamma", "Alpha");
        }
        else
        {
            await WaitForPanes(cut, 1, moved, "Settings");
        }

        string[] shown = cut.FindComponents<NoteEditor>().Select(e => e.Instance.Name).Order(StringComparer.Ordinal).ToArray();
        string[] expected = during switch { "beside" => [moved], "other" => ["Alpha", moved], _ => ["Alpha", "Gamma"] };
        Assert.Equal(expected.Order(StringComparer.Ordinal), shown);
        Assert.False(File.Exists(PathOf("Beta")));
    }

    // AC-10: a page or a note opened while a delete or Mark sensitive still writes: only the deleted or sealed note's
    // editor goes, from whichever pane has it by then.
    [Theory]
    [InlineData("delete", "beside")]
    [InlineData("delete", "other")]
    [InlineData("delete", "replaced")]
    [InlineData("mark-sensitive", "beside")]
    [InlineData("mark-sensitive", "other")]
    [InlineData("mark-sensitive", "replaced")]
    public async Task OpenedWhileNoteGoes_OnlyItsEditorCloses(string action, string during)
    {
        data.Keys = FakeKeyStore.Ready();
        data.WriteNote("Gamma", "# Gamma\n");
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenAsync("Gamma", "Beta", "Alpha");
        await OpenNoteOnce(cut, "Beta");
        if (during != "beside")
        {
            await ClickAsync(cut, "button.settings-open", mod: true);
            await WaitForPanes(cut, 1, "Beta", "Settings");
            await NoteOpener.OpenAsync(cut, "Alpha");
            await WaitForPanes(cut, 1, "Beta", "Alpha");
            await ActivateAsync(cut, 0);
        }

        using ManualResetEventSlim entered = new ManualResetEventSlim();
        using ManualResetEventSlim release = new ManualResetEventSlim();
        await MainTests.ChooseAsync(cut, action);
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[role=dialog] button.confirm")), Wait);
        await SettledAsync(cut);
        data.Actions!.BeforeWrite = () =>
        {
            entered.Set();
            release.Wait(Wait);
        };
        Task confirmed = StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");
        try
        {
            Assert.True(entered.Wait(Wait), "waited for the write to start");
            if (during == "replaced")
            {
                await ClickAsync(cut, ".notes-region button.name[title='Gamma']");
                cut.WaitForAssertion(() => Assert.Equal("Gamma", Panes(cut)[0].GetAttribute("aria-label")), Wait);
            }
            else
            {
                await ClickAsync(cut, "button.settings-open", mod: true);
                cut.WaitForAssertion(() => Assert.Equal("Settings", Panes(cut)[1].GetAttribute("aria-label")), Wait);
            }
        }
        finally
        {
            release.Set();
        }

        await confirmed.WaitAsync(Wait);

        if (during == "replaced")
        {
            await WaitForPanes(cut, 0, "Gamma", "Alpha");
        }
        else
        {
            await WaitForSingle(cut);
            Assert.Single(cut.FindAll(".settings-panel"));
        }

        string[] shown = cut.FindComponents<NoteEditor>().Select(e => e.Instance.Name).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(during switch { "beside" => [], "other" => ["Alpha"], _ => new[] { "Alpha", "Gamma" } }, shown);
        Assert.False(File.Exists(PathOf("Beta")));
    }

    // AC-10: a lock behind a page takes the waiting discard question with it, heading and all; the other note stays.
    [Fact]
    public async Task LockBehindPage_DropsWaitingRequest()
    {
        data.Keys = FakeKeyStore.Ready();
        data.WriteSensitive("Beta", "# Beta\n");
        data.WriteNote("Alpha", "# Alpha\n");
        data.WriteNote("Gamma", "# Gamma\n\n## Part\n");
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenShownAsync("Alpha");
        await SplitAsync(cut, js, "Beta");
        await ClickAsync(cut, "button.settings-open");
        await WaitForPanes(cut, 1, "Alpha", "Settings");
        js.EditUnsavable("# Alpha\n\nUnsaved\n");
        await cut.InvokeAsync(() => PageOf(js, "Alpha").OnDirty(true));
        await cut.InvokeAsync(() => PageOf(js, "Beta").OnLink("[[Gamma#Part]]", true));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[role=dialog] .question")), Wait);
        Assert.Equal("Part", Pending(cut));

        await cut.InvokeAsync(() => cut.FindComponents<NoteEditor>().Single(e => e.Instance.Name == "Beta").Instance.OnLocked.InvokeAsync());

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[role=dialog]")), Wait);
        Assert.Null(Pending(cut));
        Assert.Equal("Alpha", Assert.Single(cut.FindComponents<NoteEditor>()).Instance.Name);
        Assert.Single(cut.FindAll(".settings-panel"));

        static object? Pending(IRenderedComponent<Main> main) =>
            typeof(Main).GetField("pendingHeading", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                .GetValue(main.Instance);
    }

    // AC-11: a mention or a new link to a note that the other pane shows replaces nothing, so it asks nothing about
    // unsaved text and makes that pane active.
    [Theory]
    [InlineData("people/Anna", true)]
    [InlineData("Beta", false)]
    public async Task HeldTarget_UnsavableNote_AsksNothing(string target, bool person)
    {
        data.WriteNote("Alpha", "# Alpha\n");
        data.WriteNote("Beta", "# Beta\n");
        data.WriteNote("people", "# people\n");
        WriteSubpage("people/Anna", "# Anna\n");
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenShownAsync("Alpha");
        await SplitAsync(cut, js, target);
        await ActivateAsync(cut, 0);
        js.EditUnsavable("# Alpha\n\nUnsaved\n");
        await cut.InvokeAsync(() => PageOf(js, "Alpha").OnDirty(true));
        NoteEditor alpha = cut.FindComponents<NoteEditor>().Single(e => e.Instance.Name == "Alpha").Instance;

        await cut.InvokeAsync(() => person ? alpha.OnPerson.InvokeAsync("Anna") : alpha.OnCreateNote.InvokeAsync(target));

        await WaitForPanes(cut, 1, "Alpha", target);
        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.True(js.Dirty);
        Assert.Equal(2, js.Calls("ContextEditor.mount").Count);
    }

    // AC-1: a pane that shows a panel over no note has no "No note open" line under it.
    [Fact]
    public async Task PanelWithoutNote_NoEmptyLine()
    {
        WriteEverything();
        data.WriteNote("Alpha", "# Alpha\n");
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenShownAsync("Alpha");

        await cut.InvokeAsync(() => PageOf(js, "Alpha").OnTag("#work", true));

        await WaitForPanes(cut, 1, "Alpha", "Notes with #work");
        Assert.Single(Panes(cut)[1].QuerySelectorAll(".tag-panel"));
        Assert.Empty(cut.FindAll(".no-note"));
    }

    // How often the layout, or the named note's editor, was given the focus so far.
    private int LayoutFocusCount(IRenderedComponent<Main> cut)
    {
        string id = ElementRefs.Id<Main, Main>(cut, "layout");
        return data.JsCalls().Count(i => i.Identifier == "Blazor._internal.domWrapper.focus" && i.Arguments[0] is ElementReference r && r.Id == id);
    }

    private static int EditorFocusCount(EditorJs js, string name)
    {
        string[] ids = js.Calls("ContextEditor.mount").Where(c => (string?)c.Arguments[4] == name)
            .Select(c => ((ElementReference)c.Arguments[0]!).Id).ToArray();
        return js.Calls("ContextEditor.focus").Count(c => ids.Contains(((ElementReference)c.Arguments[0]!).Id));
    }

    private async Task WriteAsync(IRenderedComponent<Main> cut, string write)
    {
        switch (write)
        {
            case "triage":
                await ClickAsync(cut, "button.triage-append");
                await StaleClick.InputAsync(cut, "input.triage-target", new ChangeEventArgs { Value = "Beta" });
                await StaleClick.KeyDownAsync(cut, "input.triage-target", new KeyboardEventArgs { Key = "Enter" });
                break;
            case "capture":
                await StaleClick.KeyDownAsync(cut, ".layout", new KeyboardEventArgs { Key = "K", CtrlKey = true });
                await StaleClick.InputAsync(cut, ".palette-input", new ChangeEventArgs { Value = "/capture ring Bob" });
                await StaleClick.KeyDownAsync(cut, ".palette-input", new KeyboardEventArgs { Key = "Enter" });
                break;
            case "review":
                await ClickAsync(cut, () => cut.FindAll("button.review-3m").Single(b => b.Closest("li")!.TextContent.Contains("Beta", StringComparison.Ordinal)));
                break;
            case "merge":
                await ClickAsync(cut, ".similar-rows button.keep-first");
                if (await cut.InvokeAsync(() => cut.FindAll(".similar-panel [role=dialog] button.confirm").Count > 0))
                {
                    await ClickAsync(cut, ".similar-panel [role=dialog] button.confirm");
                }

                break;
            case "question":
                await StaleClick.ChangeAsync(cut, "input.option-radio[value='0']", new ChangeEventArgs { Value = "0" });
                await ClickAsync(cut, "button.give-verdict");
                break;
            default:
                await ClickAsync(cut, "button.suggest-add-option");
                await StaleClick.ChangeAsync(cut, "input.suggest-text", new ChangeEventArgs { Value = "DuckDB" });
                await ClickAsync(cut, "button.send-suggestion");
                break;
        }
    }

    // AC-4: the call offer's button opens the meeting note in the active pane, with the modifier in the other one.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CallOffer_PlainActive_ModOther(bool mod)
    {
        const string Meeting = "Meetings/Sync/2026-10-29";
        data.WriteCalendar("work.ics", DesktopFixture.Calendar(DesktopFixture.Event(
            "Sync", "20261029T100000", "20261029T103000", "https://teams.microsoft.com/l/meetup-join/19%3ameeting_abc%40thread.v2/0")));
        new SettingsStore(data.Root).SaveCallNotify(true);
        data.LocalNow = new DateTime(2026, 10, 29, 10, 0, 0, DateTimeKind.Local);
        (IRenderedComponent<Main> cut, _) = await SplitAlphaBetaAsync();
        await data.Actions!.AutoReminders();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("button.call-offer-open")), Wait);

        await ClickAsync(cut, "button.call-offer-open", mod);

        await WaitForPanes(cut, mod ? 0 : 1, mod ? Meeting : "Alpha", mod ? "Beta" : Meeting);
    }

    // AC-14: the colours tried out in Settings stay while the other pane is active and end when Settings closes.
    [Fact]
    public async Task ThemePreview_LastsInTheOtherPane()
    {
        (IRenderedComponent<Main> cut, _) = await SplitAlphaBetaAsync();
        await ClickAsync(cut, "button.settings-open");
        await WaitForPanes(cut, 1, "Alpha", "Settings");
        await ClickAsync(cut, "button.theme-new");
        await StaleClick.InputAsync(cut, "input.theme-name-field", new ChangeEventArgs { Value = "Dusk" });
        await ClickAsync(cut, "button.theme-new-next");
        await StaleClick.InputAsync(cut, "input.theme-colour-field[data-key='text']", new ChangeEventArgs { Value = "#ABCDEF" });
        await WaitForTheme(preview: true);

        await ActivateAsync(cut, 0);
        await data.State!.Refresh();
        await SettledAsync(cut);

        Assert.Contains("#abcdef", Theme(), StringComparison.Ordinal);

        await ClickAsync(cut, ".settings-panel button.close");
        await WaitForTheme(preview: false);

        string Theme() => System.Text.Json.JsonSerializer.Serialize(data.JsCalls("ContextEditor.setTheme")[^1].Arguments);

        // Each setTheme call releases ThemeSet once; no render follows it.
        async Task WaitForTheme(bool preview)
        {
            while (Theme().Contains("#abcdef", StringComparison.Ordinal) != preview)
            {
                Assert.True(await data.ThemeSet.WaitAsync(Wait), "waited for the theme; the latest was " + Theme());
            }
        }
    }

    private static async Task ActivateAsync(IRenderedComponent<Main> cut, int pane)
    {
        await StaleClick.FireAsync(cut, () => cut.FindAll(".note-pane")[pane], e => e.PointerDownAsync(new PointerEventArgs()));
        cut.WaitForAssertion(() => Assert.Equal("true", Panes(cut)[pane].GetAttribute("aria-current")), Wait);
    }

    private static IReadOnlyList<IElement> Panes(IRenderedComponent<Main> cut) => cut.FindAll(".note-area.split > .note-pane");

    private static string Label(IRenderedComponent<Main> cut, int pane) => Panes(cut)[pane].GetAttribute("aria-label")!;

    // Waits until the two panes have the labels, the given one is active, and nothing in them loads any more.
    private async Task WaitForPanes(IRenderedComponent<Main> cut, int active, string left, string right)
    {
        cut.WaitForAssertion(
            () =>
            {
                IReadOnlyList<IElement> panes = Panes(cut);
                Assert.Equal([left, right], panes.Select(p => p.GetAttribute("aria-label")));
                Assert.Equal([active == 0, active == 1], panes.Select(p => p.ClassList.Contains("active")));
                Assert.Equal([active == 0 ? "true" : null, active == 1 ? "true" : null], panes.Select(p => p.GetAttribute("aria-current")));
                Assert.All(panes, AssertLoaded);
            },
            Wait);
        await SettledAsync(cut);
        cut.WaitForAssertion(() => Assert.Equal([left, right], Panes(cut).Select(p => p.GetAttribute("aria-label"))), Wait);
    }

    // Nothing in it loads. The Journal's last line stays "Loading…" while more days may come, so it doesn't count.
    private static void AssertLoaded(IElement root) =>
        Assert.DoesNotContain(
            root.QuerySelectorAll("*"),
            e => e.ChildElementCount == 0 && e.TextContent.Contains("Loading…", StringComparison.Ordinal) && e.Closest(".journal-panel") is null);

    private async Task WaitForSingle(IRenderedComponent<Main> cut)
    {
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".note-pane")), Wait);
        // The window then saves that there is no split; an action a click starts meanwhile would be refused as busy.
        cut.WaitForAssertion(() => Assert.True(cut.Instance.SplitSaved), Wait);
        await SettledAsync(cut);
        cut.WaitForAssertion(() => AssertLoaded(cut.Find("main")), Wait);
    }

    private async Task SettledAsync(IRenderedComponent<Main> cut)
    {
        await data.State!.ReloadsSettled().WaitAsync(Wait);
        await cut.InvokeAsync(() => { });
    }

    private static void WaitForReady(IRenderedComponent<Main> cut)
    {
        cut.WaitForAssertion(() => Assert.All(cut.FindComponents<NoteEditor>(), e => Assert.True(e.Instance.IsReady)), Wait);
        cut.WaitForAssertion(() => AssertLoaded(cut.Find("main")), Wait);
    }

    private static EditorInterop PageOf(EditorJs js, string name) =>
        ((DotNetObjectReference<EditorInterop>)js.Calls("ContextEditor.mount").Last(c => (string?)c.Arguments[4] == name).Arguments[2]!).Value;
}
