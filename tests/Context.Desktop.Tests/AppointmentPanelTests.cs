using System.Globalization;
using AngleSharp.Dom;
using Bunit;
using Bunit.Web.AngleSharp;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace Context.Tests;

// 214 AC-5 to AC-9: the appointment page in the main region, opened from the sidebar, through Main.
public sealed class AppointmentPanelTests : IDisposable
{
    // The sidebar list, the page's related notes and an opened note load on Task.Run; every wait passes this timeout.
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private const string CloseButton = "section.appointment-page.page > .panel-bar button.close";

    // The parts of the page whose order Before checks.
    private const string PanelBar = ".appointment-page .panel-bar";

    private const string Topics = ".appointment-page section.topics";

    private const string MeetingTodos = ".appointment-page > section.meeting-todos";

    private const string NotesHeading = ".appointment-page > h3";

    private const string NotesList = ".appointment-page ul.appointment-notes";

    private const string CreateLink = ".appointment-page button.create-note-link";

    private const string NotADatabase = "this is not a database, just some text that fills the header....";

    private const string ThreeHeadings =
        """[{"level":1,"text":"Top"},{"level":2,"text":"Goals"},{"level":2,"text":"Risks"}]""";

    private readonly DesktopFixture data = new();

    private IRenderedComponent<StatusBarView>? bar;

    public void Dispose() => data.Dispose();

    // 455: feedback goes to the status bar, which Main renders; tests render the bar next to the panel.
    private IRenderedComponent<StatusBarView> Bar => bar ??= data.Bunit.Render<StatusBarView>();

    private static string Event(string title, string start, string end, params string[] attendees) =>
        DesktopFixture.Event(title, start, end).Replace(
            "END:VEVENT",
            string.Concat(attendees.Select(a => $"ATTENDEE;CN={a}:mailto:x@example.org\r\n")) + "END:VEVENT",
            StringComparison.Ordinal);

    // Two "Budget" appointments with different attendees, and a "Retro" one, all after the fixture's 10:00 local time.
    private void WriteDay() =>
        data.WriteCalendar("work.ics", DesktopFixture.Calendar(
            Event("Budget", "20261029T110000", "20261029T120000", "Anna"),
            Event("Retro", "20261029T130000", "20261029T140000"),
            Event("Budget", "20261029T150000", "20261029T160000", "Bob")));

    private void WriteNotes()
    {
        data.WriteNote("Anna notes", "# Anna\n");
        data.WriteNote("Bob stuff", "# Bob\n");
        data.WriteNote("Budget 2027", "# Budget\n");
        data.WriteNote("Zeta", "#budget\n");
        data.WriteNote("Retro ideas", "# Retro\n");
        data.WriteNote("Other", "# Other\n");
    }

    // AC-5, 219 AC-1/AC-2/AC-5: a click shows the page in the main region with the title and the icon-only ×; the ×
    // hides it again.
    [Fact]
    public async Task Click_ShowsPage_CloseHidesIt()
    {
        WriteDay();
        WriteNotes();
        IRenderedComponent<Main> cut = await RenderMain();

        await ClickItem(cut, 0);
        WaitForPage(cut);

        IElement page = cut.Find(".current-region section.appointment-page");
        Assert.Contains("page", page.ClassList);
        Assert.Equal("Appointment", page.GetAttribute("aria-label"));
        Assert.Equal("Budget", page.QuerySelector("h2")!.TextContent);
        Assert.True(cut.Find(".note-area").HasAttribute("hidden"));
        Assert.DoesNotContain(page.QuerySelectorAll("button"), b => b.TextContent.Trim() == "Close");
        IElement close = Assert.Single(cut.FindAll(CloseButton));
        Assert.Equal("button", close.GetAttribute("type"));
        Assert.Equal("Close", close.GetAttribute("aria-label"));
        Assert.Equal("Close", close.GetAttribute("title"));
        Assert.Equal(string.Empty, close.TextContent);
        IElement svg = close.QuerySelector("svg")!;
        Assert.Equal("true", svg.GetAttribute("aria-hidden"));
        Assert.Equal("false", svg.GetAttribute("focusable"));
        // Both found in one dispatcher call, as in Before: the window may render again when it has saved the layout.
        await cut.InvokeAsync(() => Assert.Same(
            Raw(cut.Find(CloseButton)),
            cut.Find(".current-region section.appointment-page .panel-bar").LastElementChild));

        await Click(cut, () => cut.Find(CloseButton));

        Assert.Empty(cut.FindAll(".appointment-page"));
        Assert.False(cut.Find(".note-area").HasAttribute("hidden"));
        Assert.Single(cut.FindAll(".current-region p.no-note"));
    }

    // 219 AC-3: one h3 Notes sits between the panel bar and the list, and labels the list.
    [Fact]
    public async Task Related_NotesHeading_LabelsTheList()
    {
        WriteDay();
        WriteNotes();
        IRenderedComponent<Main> cut = await RenderMain();

        await ClickItem(cut, 0);
        WaitForPage(cut);

        IElement heading = Assert.Single(cut.FindAll(".appointment-page > h3"));
        Assert.Equal("Notes", heading.TextContent);
        IElement list = cut.Find(".appointment-page ul.appointment-notes");
        Assert.True(await Before(cut, PanelBar, NotesHeading));
        Assert.True(await Before(cut, NotesHeading, NotesList));
        Assert.True(await Before(cut, PanelBar, MeetingTodos));
        Assert.True(await Before(cut, MeetingTodos, NotesHeading));
        Assert.False(string.IsNullOrEmpty(heading.Id));
        Assert.Equal(heading.Id, list.GetAttribute("aria-labelledby"));
    }

    // 219 AC-4: with no related note, the heading shows before the create link.
    [Fact]
    public async Task NoRelated_NotesHeading_BeforeCreateLink()
    {
        WriteDay();
        IRenderedComponent<Main> cut = await RenderMain();

        await ClickItem(cut, 0);
        WaitForPage(cut);

        IElement heading = Assert.Single(cut.FindAll(".appointment-page > h3"));
        Assert.Equal("Notes", heading.TextContent);
        Assert.True(await Before(cut, NotesHeading, CreateLink));
    }

    // 219 AC-4: with no related note and nothing to create from (no appointment of the day has the title), the heading
    // shows before the grey line.
    [Fact]
    public async Task NoRelated_NothingToCreateFrom_NotesHeading_BeforeGreyLine()
    {
        WriteDay();
        await data.RefreshAsync();

        IRenderedComponent<AppointmentPanel> cut = data.Bunit.Render<AppointmentPanel>(p => p
            .Add(c => c.Title, "Nothing")
            .Add(c => c.Day, new DateOnly(2026, 10, 29)));
        cut.WaitForAssertion(() =>
            Assert.DoesNotContain("Loading…", cut.Find(".appointment-page").TextContent, StringComparison.Ordinal), Wait);

        IElement line = cut.Find(".appointment-page p.grey");
        Assert.Equal("No related notes.", line.TextContent);
        IElement heading = Assert.Single(cut.FindAll(".appointment-page > h3"));
        Assert.Equal("Notes", heading.TextContent);
        Assert.True(await Before(cut, NotesHeading, ".appointment-page p.grey"));
    }

    // 697 AC-6: the page shows the day as one grey subtitle right after its bar; the subtitle has no grey class, so
    // the page's own grey lines stay what they were.
    [Fact]
    public async Task Subtitle_ShowsTheDayAfterTheBar()
    {
        WriteDay();
        await data.RefreshAsync();

        IRenderedComponent<AppointmentPanel> cut = data.Bunit.Render<AppointmentPanel>(p => p
            .Add(c => c.Title, "Nothing")
            .Add(c => c.Day, new DateOnly(2026, 10, 29)));
        cut.WaitForAssertion(() =>
            Assert.DoesNotContain("Loading…", cut.Find(".appointment-page").TextContent, StringComparison.Ordinal), Wait);

        IElement subtitle = Assert.Single(cut.FindAll("p.page-subtitle"));
        Assert.Equal(MonthGrid.DayLabel(new DateOnly(2026, 10, 29)), subtitle.TextContent);
        Assert.Equal("Thursday, 29 October 2026", subtitle.TextContent);
        Assert.Equal(["page-subtitle"], subtitle.ClassList.ToArray());
        Assert.Equal("panel-bar", subtitle.PreviousElementSibling!.ClassName);
        Assert.Equal("appointment-page", subtitle.ParentElement!.ClassList[1]);
        Assert.DoesNotContain(cut.FindAll(".appointment-page > p.grey"), p => p.ClassList.Contains("page-subtitle"));
    }

    // 219 AC-4: with an unreadable index, the heading shows before the red line.
    [Fact]
    public async Task CorruptIndex_NotesHeading_BeforeRedLine()
    {
        WriteDay();
        data.WriteFile(TagIndex.FileName, NotADatabase);
        IRenderedComponent<Main> cut = await RenderMain();

        await ClickItem(cut, 0);
        WaitForPage(cut);

        IElement line = cut.Find(".appointment-page p.red");
        Assert.Equal("Can't read the related notes.", line.TextContent);
        IElement heading = Assert.Single(cut.FindAll(".appointment-page > h3"));
        Assert.Equal("Notes", heading.TextContent);
        Assert.True(await Before(cut, NotesHeading, ".appointment-page p.red"));
    }

    // 219 AC-6: the heading rule exists and uses no colour literal.
    [Fact]
    public void AppCss_HeadingRule_ExistsWithoutColourLiterals()
    {
        string css = File.ReadAllText(Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "wwwroot", "app.css"));

        int at = css.IndexOf("\n.appointment-page h3 {", StringComparison.Ordinal);
        Assert.True(at >= 0);
        string block = css[at..css.IndexOf('}', at)];
        Assert.Contains("margin: 12px 0 4px;", block, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"#[0-9a-fA-F]{3,8}\b|\b(rgb|rgba|hsl|hsla)\(|\b(white|black|red|green|blue|gray|grey|transparent|orange|yellow|purple|silver)\b", block);
    }

    // AC-5: the outline is hidden while the page is shown, and opening a note from the page closes it.
    [Fact]
    public async Task Page_HidesOutline_OpeningANoteClosesIt()
    {
        WriteDay();
        WriteNotes();
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        js.SetHeadings(ThreeHeadings);
        IRenderedComponent<Main> cut = await RenderMain();
        await OpenFromList(cut, js, "Plan");
        cut.WaitForAssertion(() => Assert.Equal(3, cut.FindAll("aside.todos-region nav.outline-panel button").Count), Wait);

        await ClickItem(cut, 0);
        WaitForPage(cut);
        Assert.Empty(cut.FindAll("nav.outline-panel"));

        int mounts = js.Calls("ContextEditor.mount").Count;
        await Click(cut, () => cut.FindAll(".appointment-page .note-button").Single(b => b.TextContent == "Anna notes"));

        cut.WaitForAssertion(() => Assert.Equal("Anna notes", cut.Find(".note-title").TextContent), Wait);
        cut.WaitForAssertion(() => Assert.Equal(mounts + 1, js.Calls("ContextEditor.mount").Count), Wait);
        Assert.Empty(cut.FindAll(".appointment-page"));
    }

    // AC-5: a dirty note is saved first, and the page opens with no question.
    [Fact]
    public async Task DirtyNote_SavedFirst_ThenPage()
    {
        WriteDay();
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await RenderMain();
        await OpenFromList(cut, js, "Plan");
        js.Edit("# Plan\n\nSaved first\n");

        await ClickItem(cut, 0);

        WaitForPage(cut);
        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Equal("# Plan\n\nSaved first\n", File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
    }

    // 279 AC-5: a state reload after the edit re-renders the sidebar; the click still reaches the current row, the
    // dirty note is saved first and the page opens with no question.
    [Fact]
    public async Task DirtyNote_ReloadBeforeClick_SavedFirst()
    {
        WriteDay();
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await RenderMain();
        await OpenFromList(cut, js, "Plan");
        js.Edit("# Plan\n\nSaved first\n");

        // "Refresh() completed": the sidebar rows are rendered again with new handler IDs.
        await data.State!.Refresh().WaitAsync(Wait);
        await ClickItem(cut, 0);

        WaitForPage(cut);
        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Equal("# Plan\n\nSaved first\n", File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
    }

    // AC-5: when that save fails, Discard changes to <name>? is asked; Keep editing stays, Discard shows the page.
    [Fact]
    public async Task DirtyNote_SaveFails_AsksThenShowsPage()
    {
        WriteDay();
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await RenderMain();
        await OpenFromList(cut, js, "Plan");
        js.EditUnsavable("# Plan\n\nUnsaved\n");

        await ClickItem(cut, 0);
        cut.WaitForAssertion(() => Assert.Equal("Discard changes to Plan?", cut.Find("[role=dialog] .question").TextContent), Wait);
        await Click(cut, () => cut.Find("[role=dialog] button.cancel"));
        Assert.Empty(cut.FindAll(".appointment-page"));
        Assert.Equal("Plan", cut.Find(".note-title").TextContent);

        await ClickItem(cut, 0);
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[role=dialog]")), Wait);
        await Click(cut, () => cut.Find("[role=dialog] button.confirm"));

        WaitForPage(cut);
        Assert.Empty(cut.FindAll(".note-editor"));
        Assert.Equal("# Plan\n", File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
    }

    // AC-6, AC-7: same-titled appointments share one page over the union of their attendees, with no cap; the second
    // keeps the page with no Loading…; another title gives another page.
    [Fact]
    public async Task SameTitle_OnePage_UnionOfAttendees_OtherTitleOtherPage()
    {
        WriteDay();
        WriteNotes();
        IRenderedComponent<Main> cut = await RenderMain();

        await ClickItem(cut, 0);
        WaitForPage(cut);
        Assert.Equal(
            [("Anna notes", "Anna notes", "anna"), ("Bob stuff", "Bob stuff", "bob"), ("Budget 2027", "Budget 2027", "budget"), ("Zeta", "Zeta", "#budget")],
            Notes(cut));
        Assert.All(cut.FindAll(".appointment-page .matches"), m => Assert.Contains("grey", m.ClassList));
        IElement heading = cut.Find(".appointment-page h2");

        await ClickItem(cut, 2);

        Assert.DoesNotContain("Loading…", cut.Find(".appointment-page").TextContent, StringComparison.Ordinal);
        Assert.Equal("Budget", cut.Find(".appointment-page h2").TextContent);
        Assert.Equal(4, Notes(cut).Length);

        await ClickItem(cut, 1);
        cut.WaitForAssertion(() => Assert.Equal("Retro", cut.Find(".appointment-page h2").TextContent), Wait);
        WaitForPage(cut);
        Assert.Equal([("Retro ideas", "Retro ideas", "retro")], Notes(cut));
    }

    // AC-6: a subpage shows its title, with the full name in title.
    [Fact]
    public async Task Subpage_TitleShown_FullNameInTitle()
    {
        WriteDay();
        data.WriteNote("projects", "# projects\n");
        data.WriteFile(Path.Combine("projects", "Retro board.md"), "# Retro board\n");
        IRenderedComponent<Main> cut = await RenderMain();

        await ClickItem(cut, 1);
        WaitForPage(cut);

        Assert.Equal([("Retro board", "projects/Retro board", "retro")], Notes(cut));
    }

    // AC-8, 220 AC-10: with no related note, the create link makes Meetings/Budget/2026-10-29 and opens it with an
    // accent Created line.
    [Fact]
    public async Task NoRelated_CreateLink_MakesAndOpensMeetingNote()
    {
        WriteDay();
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await RenderMain();

        await ClickItem(cut, 0);
        WaitForPage(cut);
        Assert.Empty(cut.FindAll(".appointment-page .appointment-notes .note-button"));
        IElement link = cut.Find(".appointment-page button.create-note-link");
        Assert.Equal("Create a new note", link.TextContent);
        Assert.Equal("button", link.GetAttribute("type"));

        await Click(cut, () => cut.Find(".appointment-page button.create-note-link"));

        const string Name = "Meetings/Budget/2026-10-29";
        cut.WaitForAssertion(() => Assert.Equal(Name, cut.Find(".note-title").GetAttribute("title")), Wait);
        cut.WaitForAssertion(() => Assert.Single(js.Calls("ContextEditor.mount")), Wait);
        Assert.Equal("Created Meetings/Budget/2026-10-29", cut.Find(".main-status").TextContent);
        Assert.Contains("accent", cut.Find(".main-status").ClassList);
        Assert.Contains(
            "11:00", File.ReadAllText(Path.Combine(data.Root, "Meetings", "Budget", "2026-10-29.md")), StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(data.Root, "2026-10-29 Budget.md")));
        Assert.Empty(cut.FindAll(".appointment-page"));
    }

    // AC-9: a bad context.db shows the red line and no create link; the sidebar still lists the appointments.
    [Fact]
    public async Task CorruptIndex_RedLine_NoCreateLink_SidebarStillLists()
    {
        WriteDay();
        data.WriteNote("Anna notes", "# Anna\n");
        data.WriteFile(TagIndex.FileName, NotADatabase);
        IRenderedComponent<Main> cut = await RenderMain();

        await ClickItem(cut, 0);
        WaitForPage(cut);

        IElement line = cut.Find(".appointment-page p.red");
        Assert.Equal("Can't read the related notes.", line.TextContent);
        Assert.Empty(cut.FindAll(".appointment-page .create-note-link"));
        Assert.Empty(cut.FindAll(".appointment-page .appointment-notes .note-button"));
        Assert.Equal(3, cut.FindAll(".day-appointments .appointment-item").Count);
    }

    private const string BudgetMeeting = "Meetings/Budget/2026-10-29";

    private const string TitleField = ".appointment-page .create-note-entry input.create-note-title";

    // The Budget meeting note of 2026-10-29 with its parents, as /meeting writes them.
    private void WriteBudgetMeeting()
    {
        data.WriteNote("Meetings", "# Meetings\n");
        data.WriteFile(Path.Combine("Meetings", "Budget.md"), "# Budget\n");
        data.WriteFile(Path.Combine("Meetings", "Budget", "2026-10-29.md"), "# 2026-10-29\n\n#meeting\n");
    }

    // Renders Main, opens the first Budget appointment's page and waits until it lists its related notes.
    private async Task<IRenderedComponent<Main>> BudgetPage()
    {
        IRenderedComponent<Main> cut = await RenderMain();
        await ClickItem(cut, 0);
        WaitForPage(cut);
        Assert.NotEmpty(cut.FindAll(".appointment-page .note-button"));
        return cut;
    }

    // "the title field shows", then one empty dispatcher call, so the render that showed it has run its after-render
    // focus call (that call renders nothing, so no wait could see it); the last focus call went to the field.
    private async Task WaitForTitleField(IRenderedComponent<Main> cut)
    {
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(TitleField)), Wait);
        await cut.InvokeAsync(() => { });
        Assert.Equal(TitleFieldId(cut), LastFocusId());
    }

    // "the field is gone", then as above: the last focus call went to the create link.
    private async Task WaitForLinkFocus(IRenderedComponent<Main> cut)
    {
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".appointment-page .create-note-entry")), Wait);
        await cut.InvokeAsync(() => { });
        Assert.Equal(cut.FindComponent<AppointmentPanel>().Instance.CreateLinkReference.Id, LastFocusId());
    }

    private static string TitleFieldId(IRenderedComponent<Main> cut)
    {
        string id = cut.FindComponent<AppointmentPanel>().Instance.TitleFieldReference.Id;
        Assert.False(string.IsNullOrEmpty(id));
        return id;
    }

    private string? LastFocusId() =>
        data.JsCalls().LastOrDefault(i => i.Identifier == "Blazor._internal.domWrapper.focus") is
            { Arguments: [ElementReference target, ..] }
            ? target.Id
            : null;

    private async Task TypeTitle(IRenderedComponent<Main> cut, string title, string? key)
    {
        await cut.InvokeAsync(() => cut.Find(TitleField).InputAsync(new ChangeEventArgs { Value = title }));
        if (key is not null)
        {
            await cut.InvokeAsync(() => cut.Find(TitleField).KeyDownAsync(new KeyboardEventArgs { Key = key }));
        }
    }

    // ".note-title is <name>, a new editor is mounted and .main-status is the accent Created <name>".
    private void WaitForCreated(IRenderedComponent<Main> cut, EditorJs js, int mounts, string name)
    {
        cut.WaitForAssertion(() => Assert.Equal(name, cut.Find(".note-title").GetAttribute("title")), Wait);
        cut.WaitForAssertion(() => Assert.Equal(mounts + 1, js.Calls("ContextEditor.mount").Count), Wait);
        cut.WaitForAssertion(() => Assert.Equal("Created " + name, cut.Find(".main-status").TextContent), Wait);
        Assert.Contains("accent", cut.Find(".main-status").ClassList);
    }

    // 395 AC-1: with related notes listed, the create link shows after the list.
    [Fact]
    public async Task Related_CreateLink_ShowsAfterTheList()
    {
        WriteDay();
        WriteNotes();
        IRenderedComponent<Main> cut = await BudgetPage();

        IElement link = Assert.Single(cut.FindAll(".appointment-page button.create-note-link"));
        Assert.Equal("Create a new note", link.TextContent);
        Assert.Equal("button", link.GetAttribute("type"));
        Assert.True(await Before(cut, NotesList, CreateLink));
        Assert.Empty(cut.FindAll(".appointment-page > p.grey"));
        Assert.Empty(cut.FindAll(".appointment-page .create-note-entry"));
    }

    // 395 AC-1: once the meeting note exists (its Meetings/Budget parent is related), the link still shows.
    [Fact]
    public async Task MeetingNoteExists_CreateLinkStillShows()
    {
        WriteDay();
        WriteBudgetMeeting();
        IRenderedComponent<Main> cut = await BudgetPage();

        Assert.Contains("Meetings/Budget", Notes(cut).Select(n => n.Title));
        Assert.Single(cut.FindAll(".appointment-page button.create-note-link"));
    }

    // 395 AC-1: with no matching appointment but related notes, the list shows with the link; with neither, the grey
    // line stays and there is no link.
    [Fact]
    public async Task NoAppointment_RelatedListedWithLink_NoneGreyLine()
    {
        WriteDay();
        data.WriteNote("Nothing much", "# Nothing\n");
        await data.RefreshAsync();

        IRenderedComponent<AppointmentPanel> cut = data.Bunit.Render<AppointmentPanel>(p => p
            .Add(c => c.Title, "Nothing")
            .Add(c => c.Day, new DateOnly(2026, 10, 29)));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".appointment-page .note-button")), Wait);
        Assert.Single(cut.FindAll(".appointment-page button.create-note-link"));

        IRenderedComponent<AppointmentPanel> none = data.Bunit.Render<AppointmentPanel>(p => p
            .Add(c => c.Title, "Zilch")
            .Add(c => c.Day, new DateOnly(2026, 10, 29)));
        none.WaitForAssertion(() =>
            Assert.DoesNotContain("Loading…", none.Find(".appointment-page").TextContent, StringComparison.Ordinal), Wait);
        Assert.Equal("No related notes.", none.Find(".appointment-page p.grey").TextContent);
        Assert.Empty(none.FindAll(".appointment-page .create-note-link"));
    }

    // 395 AC-2: related notes listed but no meeting note yet: the link runs the /meeting steps.
    [Fact]
    public async Task Related_NoMeetingNote_CreateLink_MakesAndOpensMeetingNote()
    {
        WriteDay();
        WriteNotes();
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await BudgetPage();

        await Click(cut, () => cut.Find(".appointment-page button.create-note-link"));

        WaitForCreated(cut, js, 0, BudgetMeeting);
        Assert.Contains(
            "11:00", File.ReadAllText(Path.Combine(data.Root, "Meetings", "Budget", "2026-10-29.md")), StringComparison.Ordinal);
        Assert.Empty(cut.FindAll(".appointment-page"));
    }

    // 395 AC-3: the meeting note exists: the link opens the title field (prefilled, focused) and writes nothing;
    // Create note makes the note, opens it and shows Created. 397 AC-1: the note goes under Meetings/Budget.
    [Fact]
    public async Task MeetingNoteExists_CreateLink_ShowsField_CreateMakesAndOpensNote()
    {
        WriteDay();
        WriteBudgetMeeting();
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await BudgetPage();
        // Opening the page saves the layout: only when that is done do two snapshots show what the steps between write.
        LayoutSnapshot.WaitSaved(cut);
        SortedDictionary<string, string> before = data.SnapshotUnderIndexGate(syncFirst: true, ".desktop");

        await Click(cut, () => cut.Find(".appointment-page button.create-note-link"));
        await WaitForTitleField(cut);

        IElement input = cut.Find(TitleField);
        Assert.Equal("text", input.GetAttribute("type"));
        Assert.Equal("Note title", input.GetAttribute("aria-label"));
        Assert.Equal("Note title", input.GetAttribute("placeholder"));
        Assert.Equal("200", input.GetAttribute("maxlength"));
        Assert.Equal("Budget", input.GetAttribute("value"));
        Assert.Equal(
            ["create-note-title", "create-note-confirm", "create-note-cancel"],
            cut.FindAll(".appointment-page .create-note-entry > *").Select(e => e.ClassName ?? string.Empty).ToArray());
        Assert.Equal("Create note", cut.Find(".create-note-entry button.create-note-confirm").TextContent);
        Assert.Equal("Cancel", cut.Find(".create-note-entry button.create-note-cancel").TextContent);
        Assert.True(await Before(cut, CreateLink, ".appointment-page .create-note-entry"));
        Assert.Equal(before, data.SnapshotUnderIndexGate(syncFirst: false, ".desktop"));

        await Click(cut, () => cut.Find(".create-note-entry button.create-note-confirm"));

        WaitForCreated(cut, js, 0, "Meetings/Budget/Budget");
        Assert.Equal("# Budget\n", File.ReadAllText(Path.Combine(data.Root, "Meetings", "Budget", "Budget.md")));
        Assert.False(File.Exists(Path.Combine(data.Root, "Budget.md")));
        Assert.Empty(cut.FindAll(".appointment-page"));
    }

    // 395 AC-3: Enter in the field creates the typed title; 397 AC-1: under Meetings/Budget, not at the top level.
    [Fact]
    public async Task MeetingNoteExists_EnterCreatesTypedTitle()
    {
        WriteDay();
        WriteBudgetMeeting();
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await BudgetPage();
        await Click(cut, () => cut.Find(".appointment-page button.create-note-link"));
        await WaitForTitleField(cut);

        await TypeTitle(cut, "Budget follow-up", "Enter");

        WaitForCreated(cut, js, 0, "Meetings/Budget/Budget follow-up");
        Assert.Equal(
            "# Budget follow-up\n",
            File.ReadAllText(Path.Combine(data.Root, "Meetings", "Budget", "Budget follow-up.md")));
        Assert.False(File.Exists(Path.Combine(data.Root, "Budget follow-up.md")));
    }

    // 397 AC-2: with only the legacy top-level meeting note, Meetings and Meetings/Budget are created first and the
    // note goes under them.
    [Fact]
    public async Task LegacyMeetingNoteOnly_CreatesParentsThenNote()
    {
        WriteDay();
        data.WriteNote("2026-10-29 Budget", "# 2026-10-29 Budget\n\n#meeting\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await BudgetPage();
        await Click(cut, () => cut.Find(".appointment-page button.create-note-link"));
        await WaitForTitleField(cut);

        await TypeTitle(cut, "Plan", "Enter");

        WaitForCreated(cut, js, 0, "Meetings/Budget/Plan");
        Assert.Equal("# Meetings\n", File.ReadAllText(Path.Combine(data.Root, "Meetings.md")));
        Assert.Equal("# Budget\n", File.ReadAllText(Path.Combine(data.Root, "Meetings", "Budget.md")));
        Assert.Equal("# Plan\n", File.ReadAllText(Path.Combine(data.Root, "Meetings", "Budget", "Plan.md")));
        Assert.False(File.Exists(Path.Combine(data.Root, "Plan.md")));
    }

    // 397 AC-2: with no appointment of the title on the day, the page title names the parent.
    [Fact]
    public async Task NoAppointment_CreatesUnderPageOfTheTitle()
    {
        WriteDay();
        data.WriteNote("Nothing much", "# Nothing\n");
        await data.RefreshAsync();
        IRenderedComponent<AppointmentPanel> cut = data.Bunit.Render<AppointmentPanel>(p => p
            .Add(c => c.Title, "Nothing")
            .Add(c => c.Day, new DateOnly(2026, 10, 29)));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".appointment-page .note-button")), Wait);

        await cut.InvokeAsync(() => cut.Find(".appointment-page button.create-note-link").ClickAsync(new MouseEventArgs()));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".appointment-page input.create-note-title")), Wait);
        await cut.InvokeAsync(() => cut.Find(".appointment-page input.create-note-title").KeyDownAsync(new KeyboardEventArgs { Key = "Enter" }));

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".appointment-page .create-note-entry")), Wait);
        Assert.Equal("# Nothing\n", File.ReadAllText(Path.Combine(data.Root, "Meetings", "Nothing", "Nothing.md")));
        Assert.False(File.Exists(Path.Combine(data.Root, "Nothing.md")));
    }

    // 397 AC-5: a top-level note with the same title doesn't block the note under the page.
    [Fact]
    public async Task MeetingNoteExists_TopLevelSameTitle_CreatedUnderPage()
    {
        WriteDay();
        WriteNotes();
        WriteBudgetMeeting();
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await BudgetPage();
        await Click(cut, () => cut.Find(".appointment-page button.create-note-link"));
        await WaitForTitleField(cut);

        await TypeTitle(cut, "Budget 2027", "Enter");

        WaitForCreated(cut, js, 0, "Meetings/Budget/Budget 2027");
        Assert.Equal("# Budget\n", File.ReadAllText(Path.Combine(data.Root, "Budget 2027.md")));
    }

    // 395 AC-3: Esc and Cancel close the field, write nothing and give the focus back to the link.
    [Theory]
    [InlineData("Escape")]
    [InlineData("Cancel")]
    public async Task MeetingNoteExists_EscOrCancel_ClosesNothingWritten(string how)
    {
        WriteDay();
        WriteBudgetMeeting();
        IRenderedComponent<Main> cut = await BudgetPage();
        // Opening the page saves the layout: only when that is done do two snapshots show what the steps between write.
        LayoutSnapshot.WaitSaved(cut);
        SortedDictionary<string, string> before = data.SnapshotUnderIndexGate(syncFirst: true, ".desktop");
        await Click(cut, () => cut.Find(".appointment-page button.create-note-link"));
        await WaitForTitleField(cut);
        await TypeTitle(cut, "Typed", how == "Escape" ? "Escape" : null);
        if (how == "Cancel")
        {
            await Click(cut, () => cut.Find(".create-note-entry button.create-note-cancel"));
        }

        await WaitForLinkFocus(cut);
        Assert.Single(cut.FindAll(".appointment-page"));
        Assert.Equal(before, data.SnapshotUnderIndexGate(syncFirst: false, ".desktop"));
    }

    // 395 AC-3, 397 AC-3: a sibling under Meetings/Budget (any case, the dated meeting note too), an invalid title or a
    // too-long full name shows the refusal in red and keeps the field and its text.
    [Theory]
    [InlineData("2026-10-29", "Note Meetings/Budget/2026-10-29 already exists.")]
    [InlineData("SIBLING", "Note Meetings/Budget/SIBLING already exists.")]
    [InlineData("a/b", null)]
    public async Task MeetingNoteExists_Refused_RedLineFieldKept(string title, string? text)
    {
        WriteDay();
        WriteNotes();
        WriteBudgetMeeting();
        data.WriteFile(Path.Combine("Meetings", "Budget", "Sibling.md"), "# Sibling\n");
        IRenderedComponent<Main> cut = await BudgetPage();
        await Click(cut, () => cut.Find(".appointment-page button.create-note-link"));
        await WaitForTitleField(cut);
        // Opening the page saves the layout: only when that is done do two snapshots show what the steps between write.
        LayoutSnapshot.WaitSaved(cut);
        SortedDictionary<string, string> before = data.SnapshotUnderIndexGate(syncFirst: true, ".desktop");

        await TypeTitle(cut, title, "Enter");

        cut.WaitForAssertion(() => Assert.True(cut.Find(".main-status").ClassList.Contains("red")), Wait);
        Assert.Empty(cut.FindAll(".appointment-page p.create-note-result"));
        IElement line = cut.Find(".main-status");
        Assert.Equal(text ?? NoteStore.ValidateTitle(title), line.TextContent);
        Assert.Equal(title, cut.Find(TitleField).GetAttribute("value"));
        Assert.Single(cut.FindAll(".appointment-page"));
        Assert.Equal(before, data.SnapshotUnderIndexGate(syncFirst: false, ".desktop"));
    }

    // 395 AC-3: with a dirty editor whose save fails, the note is made and the discard question asks, as for the notes
    // bar's entry row; Discard opens the new note.
    [Fact]
    public async Task MeetingNoteExists_DirtyEditor_CreatedThenDiscardAsked()
    {
        WriteDay();
        WriteBudgetMeeting();
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await RenderMain();
        await OpenFromList(cut, js, "Plan");
        await ClickItem(cut, 0);
        WaitForPage(cut);
        await Click(cut, () => cut.Find(".appointment-page button.create-note-link"));
        await WaitForTitleField(cut);
        js.EditUnsavable("# Plan\n\nUnsaved\n");

        await TypeTitle(cut, "Fresh", "Enter");

        cut.WaitForAssertion(() => Assert.Equal("Discard changes to Plan?", cut.Find("[role=dialog] .question").TextContent), Wait);
        Assert.True(File.Exists(Path.Combine(data.Root, "Meetings", "Budget", "Fresh.md")));
        int mounts = js.Calls("ContextEditor.mount").Count;
        await Click(cut, () => cut.Find("[role=dialog] button.confirm"));
        cut.WaitForAssertion(() => Assert.Equal("Meetings/Budget/Fresh", cut.Find(".note-title").GetAttribute("title")), Wait);
        cut.WaitForAssertion(() => Assert.Equal(mounts + 1, js.Calls("ContextEditor.mount").Count), Wait);
    }

    private static string[] TopicRows(IRenderedComponent<Main> cut) =>
        cut.FindAll(".appointment-page section.topics li.topic .text").Select(t => t.TextContent).ToArray();

    // 253 AC-8: the open topics of the attendees (both Budget occurrences: Anna, then Bob) show in section.topics above
    // Notes; ticking one removes it.
    [Fact]
    public async Task Topics_AboveNotes_TickRemoves()
    {
        WriteDay();
        data.WriteNote("Plan", "next: @[Anna] budget\n- next: @[anna] hiring\nnext: @[Bob] travel\n");
        IRenderedComponent<Main> cut = await RenderMain();

        await ClickItem(cut, 0);
        WaitForPage(cut);

        IElement section = cut.Find(".appointment-page section.topics");
        Assert.Equal("appointment-topics-heading", section.GetAttribute("aria-labelledby"));
        Assert.Equal("Topics", section.QuerySelector("h3")!.TextContent);
        Assert.Equal(["Anna: budget", "anna: hiring", "Bob: travel"], TopicRows(cut));
        Assert.True(await Before(cut, Topics, "#appointment-notes-heading"));

        await TickFirstTopic(cut);
        await ConfirmBudget(cut);
        AssertBudgetDone(cut);
    }

    // 276 AC-4: a state reload after the page has loaded re-renders the topic rows; the tick still opens the dialog.
    [Fact]
    public async Task Topics_ReloadBeforeTick_DialogStillOpens()
    {
        WriteDay();
        data.WriteNote("Plan", "next: @[Anna] budget\n- next: @[anna] hiring\nnext: @[Bob] travel\n");
        IRenderedComponent<Main> cut = await RenderMain();

        await ClickItem(cut, 0);
        WaitForPage(cut);
        Assert.Equal(["Anna: budget", "anna: hiring", "Bob: travel"], TopicRows(cut));

        // "Refresh() completed", then "the reload count is 0".
        await data.State!.Refresh().WaitAsync(Wait);
        await data.State.ReloadsSettled().WaitAsync(Wait);

        await TickFirstTopic(cut);
        await ConfirmBudget(cut);
        AssertBudgetDone(cut);
    }

    // 276: no reload may hold the renderer ("the reload count is 0", then a flush), and the checkbox is found again,
    // so the awaited change goes to the current element.
    private async Task TickFirstTopic(IRenderedComponent<Main> cut)
    {
        await data.State!.ReloadsSettled().WaitAsync(Wait);
        await cut.InvokeAsync(() => { });
        await StaleClick.FireAsync(cut, () => cut.FindAll(".appointment-page li.topic input.done")[0], e => e.ChangeAsync(new ChangeEventArgs { Value = true }));
    }

    // "the dialog question is Mark this topic done? budget", then the confirm click.
    private async Task ConfirmBudget(IRenderedComponent<Main> cut)
    {
        cut.WaitForAssertion(
            () => Assert.Equal("Mark this topic done? budget", cut.Find("[role=dialog] .question").TextContent), Wait);
        await Click(cut, () => cut.Find("[role=dialog] button.confirm"));
    }

    private void AssertBudgetDone(IRenderedComponent<Main> cut)
    {
        // "section.topics has no row with budget".
        cut.WaitForAssertion(() => Assert.Equal(["anna: hiring", "Bob: travel"], TopicRows(cut)), Wait);
        Assert.Equal(
            "- DONE next: @[Anna] budget\n- next: @[anna] hiring\nnext: @[Bob] travel\n",
            File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
        Assert.Empty(cut.FindAll(".appointment-page p.topic-result"));
        Assert.NotEqual("red", data.StatusBar.Css);
    }

    // 253 AC-8: an appointment without matching attendees has no section.topics.
    [Fact]
    public async Task Topics_NoMatchingAttendee_NoSection()
    {
        WriteDay();
        data.WriteNote("Plan", "next: @[Carl] budget\n");
        IRenderedComponent<Main> cut = await RenderMain();

        await ClickItem(cut, 1);
        WaitForPage(cut);
        Assert.Equal("Retro", cut.Find(".appointment-page h2").TextContent);
        Assert.Empty(cut.FindAll(".appointment-page section.topics"));

        await ClickItem(cut, 0);
        cut.WaitForAssertion(() => Assert.Equal("Budget", cut.Find(".appointment-page h2").TextContent), Wait);
        WaitForPage(cut);
        Assert.Empty(cut.FindAll(".appointment-page section.topics"));
    }

    // 253 AC-8: a bad context.db shows the existing red line and no topics.
    [Fact]
    public async Task Topics_CorruptIndex_RedLineNoTopics()
    {
        WriteDay();
        data.WriteNote("Plan", "next: @[Anna] budget\n");
        data.WriteFile(TagIndex.FileName, NotADatabase);
        IRenderedComponent<Main> cut = await RenderMain();

        await ClickItem(cut, 0);
        WaitForPage(cut);

        Assert.Equal("Can't read the related notes.", cut.Find(".appointment-page p.red").TextContent);
        Assert.Empty(cut.FindAll(".appointment-page section.topics"));
    }

    // 253 AC-9: "Create a new note" creates the meeting note with the Topics section.
    [Fact]
    public async Task Topics_CreateLink_NoteHasTopicsSection()
    {
        data.WriteCalendar("work.ics", DesktopFixture.Calendar(
            Event("Weekly", "20261029T110000", "20261029T120000", "Ann Lee"),
            Event("Retro", "20261029T130000", "20261029T140000"),
            Event("Other", "20261029T150000", "20261029T160000")));
        data.WriteNote("Plan", "next: @[Ann Lee] budget\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await RenderMain();

        await ClickItem(cut, 0);
        WaitForPage(cut);
        Assert.Equal(["Ann Lee: budget"], TopicRows(cut));

        await Click(cut, () => cut.Find(".appointment-page button.create-note-link"));

        const string Name = "Meetings/Weekly/2026-10-29";
        cut.WaitForAssertion(() => Assert.Equal(Name, cut.Find(".note-title").GetAttribute("title")), Wait);
        cut.WaitForAssertion(() => Assert.Single(js.Calls("ContextEditor.mount")), Wait);
        Assert.EndsWith(
            "\n## Topics\n\n- @[Ann Lee]: budget (from [[Plan]])\n",
            File.ReadAllText(Path.Combine(data.Root, "Meetings", "Weekly", "2026-10-29.md")),
            StringComparison.Ordinal);
    }

    private async Task<IRenderedComponent<Main>> RenderMain()
    {
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        WaitForSidebar(cut);
        return cut;
    }

    // True when the elements the selectors a and b find are children of the same element and a's comes first. Every
    // render parses the markup into new DOM nodes, so both are found and compared in one dispatcher call: no render
    // can come in between, and both are nodes of one tree. It takes selectors, as an element found earlier may be of
    // an older tree. a's parent is read once and b's parent must be that same node. Each index among the parent's
    // element children (no text nodes) is found by node identity, never by markup, so two siblings with the same
    // markup can't be mixed up.
    private static Task<bool> Before<T>(IRenderedComponent<T> cut, string a, string b)
        where T : IComponent =>
        cut.InvokeAsync(() =>
        {
            IElement first = Raw(cut.Find(a));
            IElement second = Raw(cut.Find(b));
            IElement parent = first.ParentElement!;
            Assert.Same(parent, second.ParentElement);
            IElement[] children = parent.Children.ToArray();
            int firstIndex = Array.FindIndex(children, c => ReferenceEquals(c, first));
            int secondIndex = Array.FindIndex(children, c => ReferenceEquals(c, second));
            return firstIndex >= 0 && secondIndex >= 0 && firstIndex < secondIndex;
        });

    // The DOM node a bUnit wrapper stands for right now (the element itself when it isn't wrapped).
    private static IElement Raw(IElement element) =>
        element is IElementWrapper<IElement> wrapper ? wrapper.WrappedElement : element;

    private static IElement Item(IRenderedComponent<Main> cut, int index) =>
        cut.FindAll(".day-appointments .appointment-item")[index];

    // 279: "the reload count is 0", then the element is found and clicked in one dispatcher call, so no render can
    // replace its handler ID between the find and the click.
    private async Task Click(IRenderedComponent<Main> cut, Func<IElement> find)
    {
        await data.State!.ReloadsSettled().WaitAsync(Wait);
        await cut.InvokeAsync(() => find().ClickAsync(new MouseEventArgs()));
    }

    private Task ClickItem(IRenderedComponent<Main> cut, int index) => Click(cut, () => Item(cut, index));

    private static (string Text, string? Title, string Matches)[] Notes(IRenderedComponent<Main> cut) =>
        cut.FindAll(".appointment-page ul.appointment-notes li")
            .Select(li => (li.QuerySelector(".note-button")!.TextContent, li.QuerySelector(".note-button")!.GetAttribute("title"), li.QuerySelector(".matches")!.TextContent))
            .ToArray();

    // ".day-appointments shows no Loading… and has 3 .appointment-item".
    private static void WaitForSidebar(IRenderedComponent<Main> cut) =>
        cut.WaitForAssertion(() =>
        {
            Assert.DoesNotContain("Loading…", cut.Find(".day-appointments").TextContent, StringComparison.Ordinal);
            Assert.Equal(3, cut.FindAll(".day-appointments .appointment-item").Count);
        }, Wait);

    // ".appointment-page shows no Loading… and contains section.meeting-todos with its h3 Todos": both of the page's own
    // Task.Run loads (the related notes and MeetingTodosPanel's appointments) have rendered, so no later one changes
    // the page's markup. The window may still render again and give the same markup new DOM nodes (see Before).
    private static void WaitForPage(IRenderedComponent<Main> cut) =>
        cut.WaitForAssertion(() =>
        {
            Assert.DoesNotContain("Loading…", cut.Find(".appointment-page").TextContent, StringComparison.Ordinal);
            Assert.Equal("Todos", cut.Find(".appointment-page > section.meeting-todos > h3").TextContent);
        }, Wait);

    // ".note-title is <name>, the editor is mounted and .links-panel shows no Loading…".
    private static async Task OpenFromList(IRenderedComponent<Main> cut, EditorJs js, string name)
    {
        int mounts = js.Calls("ContextEditor.mount").Count;
        await NoteOpener.OpenAsync(cut, name);
        cut.WaitForAssertion(() => Assert.Equal(mounts + 1, js.Calls("ContextEditor.mount").Count), Wait);
        cut.WaitForAssertion(() => Assert.True(cut.FindComponent<NoteEditor>().Instance.IsReady), Wait);
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Find(".links-panel").TextContent, StringComparison.Ordinal), Wait);
        cut.WaitForAssertion(() => Assert.Equal(name, cut.Find(".note-title").GetAttribute("title")), Wait);
    }

    // 287 AC-6: h3 Todos lists the open todos tied to today's Sync, in List() order; a done one and one tied to next
    // week's occurrence are left out. A typed todo and Add store a todo due today tied to the first Sync, and it shows.
    [Fact]
    public async Task MeetingTodos_ListsTiedTodos_AddTiesToFirst()
    {
        MeetingCalendar.WriteAll(data);
        TodoStore store = MeetingCalendar.Store(data);
        store.Add("Bring budget", DesktopFixture.Today, null, null, MeetingCalendar.SyncLink());
        store.Add("Untied", DesktopFixture.Today.AddDays(1));
        store.Add("Next week", DesktopFixture.Today.AddDays(7), null, null, MeetingCalendar.SyncLink(1));
        store.Complete(store.Add("Done one", DesktopFixture.Today, null, null, MeetingCalendar.SyncLink()));
        store.Add("Ask about Q4", DesktopFixture.Today, null, null, MeetingCalendar.SyncLink());
        IRenderedComponent<AppointmentPanel> cut = await RenderMeeting("Sync");

        Assert.Equal(["Bring budget", "Ask about Q4"], TiedRows(cut));
        IElement field = cut.Find(".meeting-todos input.meeting-todo-text");
        Assert.Equal("Todo for this meeting", field.GetAttribute("placeholder"));
        Assert.Equal("Todo for this meeting", field.GetAttribute("aria-label"));
        Assert.Equal("200", field.GetAttribute("maxlength"));

        await Act(cut, () => cut.Find("input.meeting-todo-text").InputAsync(new ChangeEventArgs { Value = "Numbers" }));
        await Act(cut, () => cut.Find("button.add-meeting-todo").ClickAsync(new MouseEventArgs()));

        cut.WaitForAssertion(() => Assert.Equal(["Bring budget", "Ask about Q4", "Numbers"], TiedRows(cut)), Wait);
        TodoItem added = store.List().Single(t => t.Text == "Numbers");
        Assert.Equal(DesktopFixture.Today, added.Due);
        Assert.True(added.Meeting!.Matches(MeetingCalendar.At("Sync", MeetingCalendar.SyncToday, MeetingCalendar.SyncUid)));
        Assert.Equal("Sync", added.Meeting.Title);
        Assert.Equal(string.Empty, cut.Find("input.meeting-todo-text").GetAttribute("value") ?? string.Empty);
    }

    // 287 keyboard order: the text field, Add, the tie select, then each row's checkbox and Push; every control is
    // labelled.
    [Fact]
    public async Task MeetingTodos_KeyboardOrder_InputAddSelectThenRows()
    {
        MeetingCalendar.WriteAll(data);
        TodoStore store = MeetingCalendar.Store(data);
        store.Add("One", DesktopFixture.Today, null, null, MeetingCalendar.SyncLink());
        store.Add("Two", DesktopFixture.Today, null, null, MeetingCalendar.SyncLink());
        IRenderedComponent<AppointmentPanel> cut = await RenderMeeting("Sync");

        IReadOnlyList<IElement> controls = cut.FindAll(".meeting-todos input, .meeting-todos button, .meeting-todos select");

        Assert.Equal(
            ["meeting-todo-text", "add-meeting-todo", "tie-todo", "done", "push-todo", "done", "push-todo"],
            controls.Select(c => c.ClassList[0]).ToArray());
        Assert.Equal("Add", controls[1].TextContent);
        Assert.Equal("Tie an open todo", controls[2].GetAttribute("aria-label"));
        Assert.All(cut.FindAll("button.push-todo"), b => Assert.Equal("Push to next meeting", b.TextContent));
        Assert.Equal(
            ["One", "Two"],
            cut.FindAll(".meeting-todo-list input.done").Select(c => c.GetAttribute("aria-label")!).ToArray());
    }

    // 287 AC-7: the select starts with "Tie an open todo…" and lists only the untied open todos; choosing one ties it to
    // today's Sync and makes it due today.
    [Fact]
    public async Task MeetingTodos_TieSelect_TiesUntiedTodoToFirst()
    {
        MeetingCalendar.WriteAll(data);
        TodoStore store = MeetingCalendar.Store(data);
        store.Add("Tied", DesktopFixture.Today, null, null, MeetingCalendar.SyncLink());
        TodoItem later = store.Add("Later", DesktopFixture.Today.AddDays(3), null, new TimeOnly(9, 30));
        store.Add("Elsewhere", DesktopFixture.Today, null, null, MeetingCalendar.OnceLink());
        IRenderedComponent<AppointmentPanel> cut = await RenderMeeting("Sync");

        IReadOnlyList<IElement> options = cut.FindAll("select.tie-todo option");
        Assert.Equal(["Tie an open todo…", "Later"], options.Select(o => o.TextContent).ToArray());
        Assert.Equal(string.Empty, options[0].GetAttribute("value"));

        await Act(cut, () => cut.Find("select.tie-todo").ChangeAsync(new ChangeEventArgs { Value = options[1].GetAttribute("value") }));

        cut.WaitForAssertion(() => Assert.Equal(["Tied", "Later"], TiedRows(cut)), Wait);
        TodoItem tied = store.List().Single(t => t.Id == later.Id);
        Assert.Equal(DesktopFixture.Today, tied.Due);
        Assert.Equal(new TimeOnly(9, 30), tied.Time);
        Assert.Equal(MeetingCalendar.SyncLink(), tied.Meeting);
        Assert.Equal(["Tie an open todo…"], cut.FindAll("select.tie-todo option").Select(o => o.TextContent).ToArray());
    }

    // 287 AC-8 and AC-4: an appointment without a UID shows the grey line, with no field, no select and no Push.
    [Fact]
    public async Task MeetingTodos_NoUid_GreyLineOnly()
    {
        MeetingCalendar.WriteAll(data);
        MeetingCalendar.Store(data).Add("Untied", DesktopFixture.Today);
        IRenderedComponent<AppointmentPanel> cut = await RenderMeeting("Plain");

        IElement line = cut.Find(".meeting-todos p");
        Assert.Equal("This appointment can't hold todos.", line.TextContent);
        Assert.Contains("grey", line.ClassList);
        Assert.Empty(cut.FindAll("input.meeting-todo-text"));
        Assert.Empty(cut.FindAll("select.tie-todo"));
        Assert.Empty(cut.FindAll("button.push-todo"));
    }

    // 287 AC-9: Push on a weekly meeting's todo re-ties it to next week's occurrence; it leaves the list and the accent
    // line shows the new date.
    [Fact]
    public async Task MeetingTodos_Push_MovesToNextOccurrence()
    {
        MeetingCalendar.WriteAll(data);
        TodoStore store = MeetingCalendar.Store(data);
        TodoItem todo = store.Add("Bring budget", DesktopFixture.Today, null, null, MeetingCalendar.SyncLink());
        IRenderedComponent<AppointmentPanel> cut = await RenderMeeting("Sync");

        await Act(cut, () => cut.Find("button.push-todo").ClickAsync(new MouseEventArgs()));

        Bar.WaitForAssertion(() => Assert.Equal("Moved to 2026-11-05.", data.StatusBar.Text), Wait);
        Assert.Equal("accent", data.StatusBar.Css);
        cut.WaitForAssertion(() => Assert.Empty(TiedRows(cut)), Wait);
        TodoItem moved = store.List().Single(t => t.Id == todo.Id);
        Assert.Equal(new DateOnly(2026, 11, 5), moved.Due);
        Assert.Equal(MeetingCalendar.SyncLink(1), moved.Meeting);
    }

    // 287 AC-10: with no next occurrence, Push lists the next 14 days' appointments with a UID (date, time, title), not
    // the current one; a click ties the todo to the chosen one.
    [Fact]
    public async Task MeetingTodos_PushWithoutNext_PicksAnotherAppointment()
    {
        MeetingCalendar.WriteAll(data);
        TodoStore store = MeetingCalendar.Store(data);
        TodoItem todo = store.Add("Follow up", DesktopFixture.Today, null, null, MeetingCalendar.OnceLink());
        IRenderedComponent<AppointmentPanel> cut = await RenderMeeting("Once");

        await Act(cut, () => cut.Find("button.push-todo").ClickAsync(new MouseEventArgs()));

        cut.WaitForAssertion(() => Assert.Equal(
            "No next meeting found. Pick another appointment:", cut.Find(".meeting-picker-heading").TextContent), Wait);
        Assert.Equal(
            ["2026-10-29 11:00 Sync", "2026-11-05 11:00 Sync"],
            cut.FindAll(".meeting-picker button.pick-meeting").Select(b => b.TextContent).ToArray());

        await Act(cut, () => cut.FindAll(".meeting-picker button.pick-meeting")[1].ClickAsync(new MouseEventArgs()));

        Bar.WaitForAssertion(() => Assert.Equal("Moved to 2026-11-05.", data.StatusBar.Text), Wait);
        Assert.Equal("accent", data.StatusBar.Css);
        cut.WaitForAssertion(() => Assert.Empty(TiedRows(cut)), Wait);
        Assert.Empty(cut.FindAll(".meeting-picker"));
        TodoItem moved = store.List().Single(t => t.Id == todo.Id);
        Assert.Equal(new DateOnly(2026, 11, 5), moved.Due);
        Assert.Equal(MeetingCalendar.SyncLink(1), moved.Meeting);
    }

    // 287 AC-10: with no other appointment in the next 14 days, Push shows the grey line and writes nothing.
    [Fact]
    public async Task MeetingTodos_PushWithoutNextOrOthers_GreyLine()
    {
        data.WriteCalendar("meetings.ics", DesktopFixture.Calendar(MeetingCalendar.Once(), MeetingCalendar.Plain()));
        MeetingCalendar.Store(data).Add("Follow up", DesktopFixture.Today, null, null, MeetingCalendar.OnceLink());
        IRenderedComponent<AppointmentPanel> cut = await RenderMeeting("Once");
        byte[] before = File.ReadAllBytes(TodosPath);

        await Act(cut, () => cut.Find("button.push-todo").ClickAsync(new MouseEventArgs()));

        cut.WaitForAssertion(() => Assert.Equal(
            "No other appointments in the next 14 days.", cut.Find(".meeting-todos p.meeting-picker-none").TextContent), Wait);
        Assert.Contains("grey", cut.Find("p.meeting-picker-none").ClassList);
        Assert.Empty(cut.FindAll(".meeting-picker"));
        Assert.Equal(before, File.ReadAllBytes(TodosPath));
    }

    // 287 AC-11: a todo done elsewhere after the page showed it: Push shows the red line and writes nothing.
    [Fact]
    public async Task MeetingTodos_PushAfterDoneElsewhere_RedLineNothingWritten()
    {
        MeetingCalendar.WriteAll(data);
        TodoStore store = MeetingCalendar.Store(data);
        TodoItem todo = store.Add("Bring budget", DesktopFixture.Today, null, null, MeetingCalendar.SyncLink());
        IRenderedComponent<AppointmentPanel> cut = await RenderMeeting("Sync");
        store.Complete(todo);
        byte[] before = File.ReadAllBytes(TodosPath);

        await Act(cut, () => cut.Find("button.push-todo").ClickAsync(new MouseEventArgs()));

        Bar.WaitForAssertion(() => Assert.Equal("The todo list changed. Nothing was moved.", data.StatusBar.Text), Wait);
        Assert.Equal("red", data.StatusBar.Css);
        Assert.Equal(before, File.ReadAllBytes(TodosPath));
    }

    // 287 AC-11: a todo removed elsewhere after the select listed it: tying it shows the red line and writes nothing.
    [Fact]
    public async Task MeetingTodos_TieAfterRemovedElsewhere_RedLineNothingWritten()
    {
        MeetingCalendar.WriteAll(data);
        TodoStore store = MeetingCalendar.Store(data);
        TodoItem todo = store.Add("Later", DesktopFixture.Today.AddDays(2));
        IRenderedComponent<AppointmentPanel> cut = await RenderMeeting("Sync");
        store.Complete(todo);
        byte[] before = File.ReadAllBytes(TodosPath);

        await Act(cut, () => cut.Find("select.tie-todo").ChangeAsync(new ChangeEventArgs { Value = todo.Id.ToString("D") }));

        Bar.WaitForAssertion(() => Assert.Equal("The todo list changed. Nothing was moved.", data.StatusBar.Text), Wait);
        Assert.Equal("red", data.StatusBar.Css);
        Assert.Equal(before, File.ReadAllBytes(TodosPath));
    }

    private string TodosPath => Path.Combine(data.Root, "todos.json");

    // Refreshes, renders the page for today's appointments named title and waits for its notes and its todo panel.
    private async Task<IRenderedComponent<AppointmentPanel>> RenderMeeting(string title)
    {
        await data.RefreshAsync();
        IRenderedComponent<AppointmentPanel> cut = data.Bunit.Render<AppointmentPanel>(p => p
            .Add(c => c.Title, title)
            .Add(c => c.Day, DesktopFixture.Today));
        WaitForMeetingTodos(cut);
        return cut;
    }

    // ".appointment-page shows no Loading… and its .meeting-todos has h3 Todos".
    private static void WaitForMeetingTodos(IRenderedComponent<AppointmentPanel> cut) =>
        cut.WaitForAssertion(() =>
        {
            Assert.DoesNotContain("Loading…", cut.Find(".appointment-page").TextContent, StringComparison.Ordinal);
            Assert.Equal("Todos", cut.Find(".meeting-todos h3").TextContent);
        }, Wait);

    private static string[] TiedRows(IRenderedComponent<AppointmentPanel> cut) =>
        cut.FindAll(".meeting-todo-list .text").Select(e => e.TextContent).ToArray();

    // "the reload count is 0", then the event runs in one dispatcher call.
    private async Task Act(IRenderedComponent<AppointmentPanel> cut, Func<Task> act)
    {
        await data.State!.ReloadsSettled().WaitAsync(Wait);
        await cut.InvokeAsync(act);
    }

    // Job 483: two Budget appointments with an organizer and required and optional attendees (Cy is optional in the
    // first and required in the second), and a Retro with nobody. Every value is an @x.org address.
    private void WritePeopleDay() =>
        data.WriteCalendar("work.ics", DesktopFixture.Calendar(
            DesktopFixture.Event("Budget", "20261029T110000", "20261029T120000").Replace(
                "END:VEVENT",
                "ORGANIZER;CN=\"Ann Lee\":mailto:ann@x.org\r\n"
                + "ATTENDEE;ROLE=REQ-PARTICIPANT;CN=Bob:mailto:bob@x.org\r\n"
                + "ATTENDEE;ROLE=OPT-PARTICIPANT;CN=Cy:mailto:cy@x.org\r\n"
                + "END:VEVENT",
                StringComparison.Ordinal),
            Event("Retro", "20261029T130000", "20261029T140000"),
            DesktopFixture.Event("Budget", "20261029T150000", "20261029T160000").Replace(
                "END:VEVENT",
                "ATTENDEE;CN=cy:mailto:cy2@x.org\r\n"
                + "ATTENDEE;ROLE=OPT-PARTICIPANT;CN=Dee:mailto:dee@x.org\r\n"
                + "END:VEVENT",
                StringComparison.Ordinal)));

    // (name, title, role) of each People row.
    private static (string Name, string? Title, string Role)[] PeopleRows(IRenderedComponent<AppointmentPanel> cut) =>
        cut.FindAll(".appointment-page section.appointment-people li.meeting-person")
            .Select(li => (
                li.QuerySelector("button")!.TextContent,
                li.QuerySelector("button")!.GetAttribute("title"),
                li.QuerySelector("span.role")!.TextContent))
            .ToArray();

    // ".appointment-page shows no Loading…, its .meeting-todos has h3 Todos and section.appointment-people is shown".
    private static void WaitForPeople(IRenderedComponent<AppointmentPanel> cut)
    {
        WaitForMeetingTodos(cut);
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".appointment-page section.appointment-people")), Wait);
    }

    // Job 483 AC-4, AC-7, AC-8: People sits between the panel bar and Topics, its h3 labels its list, and each row is
    // a person link (text and title through OneLine) with its grey role: organizer, required, then optional.
    [Fact]
    public async Task People_ByRole_BetweenBarAndTopics()
    {
        WritePeopleDay();
        data.WriteNote("Plan", "next: @[Bob] travel\n");
        IRenderedComponent<AppointmentPanel> cut = await RenderMeeting("Budget");
        WaitForPeople(cut);

        IElement section = cut.Find(".appointment-page section.appointment-people");
        IElement heading = section.QuerySelector("h3")!;
        Assert.Equal("People", heading.TextContent);
        Assert.False(string.IsNullOrEmpty(heading.Id));
        Assert.Equal(heading.Id, section.GetAttribute("aria-labelledby"));
        Assert.Equal(heading.Id, section.QuerySelector("ul")!.GetAttribute("aria-labelledby"));
        Assert.True(await Before(cut, PanelBar, ".appointment-page section.appointment-people"));
        Assert.True(await Before(cut, ".appointment-page section.appointment-people", Topics));
        Assert.Equal(
            [("Ann Lee", "Ann Lee", "Organizer"), ("Bob", "Bob", "Required"), ("Cy", "Cy", "Required"), ("Dee", "Dee", "Optional")],
            PeopleRows(cut));
        foreach (IElement li in cut.FindAll(".appointment-page li.meeting-person"))
        {
            IElement button = li.QuerySelector("button")!;
            Assert.Equal("button", button.GetAttribute("type"));
            Assert.Contains("person-link", button.ClassList);
            Assert.Contains("note-button", button.ClassList);
            Assert.Contains("cut", button.ClassList);
            Assert.Contains("grey", li.QuerySelector("span.role")!.ClassList);
        }
    }

    // Job 483 AC-8: an appointment with nobody shows no People section, and none shows while Loading… does.
    [Fact]
    public async Task People_None_NoSection()
    {
        WritePeopleDay();
        await data.RefreshAsync();
        IRenderedComponent<AppointmentPanel> cut = data.Bunit.Render<AppointmentPanel>(p => p
            .Add(c => c.Title, "Retro")
            .Add(c => c.Day, DesktopFixture.Today));
        if (cut.Find(".appointment-page").TextContent.Contains("Loading…", StringComparison.Ordinal))
        {
            Assert.Empty(cut.FindAll(".appointment-page section.appointment-people"));
        }

        WaitForMeetingTodos(cut);

        Assert.Empty(cut.FindAll(".appointment-page section.appointment-people"));
    }

    // Job 483 AC-7: People is read before the index, so a bad context.db still shows it next to the red line.
    [Fact]
    public async Task People_CorruptIndex_StillShown()
    {
        WritePeopleDay();
        data.WriteFile(TagIndex.FileName, NotADatabase);
        await data.RefreshAsync();
        IRenderedComponent<AppointmentPanel> cut = data.Bunit.Render<AppointmentPanel>(p => p
            .Add(c => c.Title, "Budget")
            .Add(c => c.Day, DesktopFixture.Today));

        cut.WaitForAssertion(
            () => Assert.Equal("Can't read the related notes.", cut.Find(".appointment-page p.red").TextContent), Wait);
        WaitForPeople(cut);

        Assert.Equal(["Ann Lee", "Bob", "Cy", "Dee"], PeopleRows(cut).Select(r => r.Name));
        AppointmentPageView view = await data.State!.AppointmentPage("Budget", DesktopFixture.Today).WaitAsync(Wait);
        Assert.True(view.IndexUnreadable);
        Assert.Equal(4, view.People.Count);
    }

    // Job 483 AC-7: with Outlook on, its appointments of the title join the files' people; Outlook's optional
    // attendees are optional.
    [Fact]
    public async Task People_OutlookOn_JoinsFilePeople()
    {
        WritePeopleDay();
        new SettingsStore(data.Root).SaveOutlook(true);
        data.Outlook.Days[DesktopFixture.Today] =
        [
            new Appointment(
                "Budget", null, new DateTime(2026, 10, 29, 17, 0, 0), new DateTime(2026, 10, 29, 18, 0, 0), false,
                ["Eve", "Fay"], "Olga", ["Fay"]),
        ];
        IRenderedComponent<AppointmentPanel> cut = await RenderMeeting("Budget");
        WaitForPeople(cut);

        Assert.Equal(
            [("Ann Lee", "Organizer"), ("Bob", "Required"), ("Cy", "Required"), ("Eve", "Required"), ("Dee", "Optional"), ("Fay", "Optional")],
            PeopleRows(cut).Select(r => (r.Name, r.Role)));
    }

    // Job 483 AC-9: a click on a person link calls OnPerson with the raw name.
    [Fact]
    public async Task People_Click_CallsOnPersonWithName()
    {
        WritePeopleDay();
        await data.RefreshAsync();
        List<string> asked = [];
        IRenderedComponent<AppointmentPanel> cut = data.Bunit.Render<AppointmentPanel>(p => p
            .Add(c => c.Title, "Budget")
            .Add(c => c.Day, DesktopFixture.Today)
            .Add(c => c.OnPerson, (string name) => asked.Add(name)));
        WaitForPeople(cut);

        await Act(cut, () => cut.FindAll(".appointment-page li.meeting-person button.person-link")[2].ClickAsync(new MouseEventArgs()));

        Assert.Equal(["Cy"], asked);
    }

    // Job 483 AC-9: in Main a person link goes to OpenMention: a dirty editor asks Discard changes to <name>? first,
    // then the person page opens.
    [Fact]
    public async Task People_Main_DirtyEditor_AsksThenOpensPerson()
    {
        WritePeopleDay();
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await RenderMain();
        await OpenFromList(cut, js, "Plan");
        await ClickItem(cut, 0);
        WaitForPage(cut);
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".appointment-page section.appointment-people")), Wait);
        js.EditUnsavable("# Plan\n\nUnsaved\n");

        await Click(cut, () => cut.FindAll(".appointment-page button.person-link")[0]);
        cut.WaitForAssertion(
            () => Assert.Equal("Discard changes to Plan?", cut.Find("[role=dialog] .question").TextContent),
            Wait);
        Assert.False(File.Exists(Path.Combine(data.Root, "people", "Ann Lee.md")));
        await Click(cut, () => cut.Find("[role=dialog] button.confirm"));

        cut.WaitForAssertion(() => Assert.Equal("Ann Lee", cut.Find(".note-title").TextContent), Wait);
        Assert.True(File.Exists(Path.Combine(data.Root, "people", "Ann Lee.md")));
    }

    // Job 483 AC-10: no address from an ORGANIZER/ATTENDEE value reaches the markup or the view's text.
    [Fact]
    public async Task People_NoAddressInMarkup()
    {
        WritePeopleDay();
        IRenderedComponent<AppointmentPanel> cut = await RenderMeeting("Budget");
        WaitForPeople(cut);

        Assert.DoesNotContain("@x.org", cut.Markup, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("mailto", cut.Markup, StringComparison.OrdinalIgnoreCase);
        AppointmentPageView view = await data.State!.AppointmentPage("Budget", DesktopFixture.Today).WaitAsync(Wait);
        Assert.Equal("AppointmentPageView", view.ToString());
        Assert.Equal("MeetingPerson", view.People[0].ToString());
        Assert.DoesNotContain(view.People, p => p.Name.Contains('@', StringComparison.Ordinal));
    }

    // Job 661: the meeting notes of a series titled title on the given days, with their parents, as /meeting writes
    // them (title part = title).
    private void WriteSeriesNotes(string part, IEnumerable<DateOnly> days)
    {
        data.WriteNote("Meetings", "# Meetings\n");
        data.WriteFile(Path.Combine("Meetings", part + ".md"), "# " + part + "\n");
        foreach (DateOnly day in days)
        {
            string date = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            data.WriteFile(Path.Combine("Meetings", part, date + ".md"), "# " + date + "\n\n#meeting\n");
        }
    }

    // Job 661: the Thursdays from today (2026-10-29) on, count of them.
    private static IEnumerable<DateOnly> Thursdays(int count) =>
        Enumerable.Range(0, count).Select(w => DesktopFixture.Today.AddDays(7 * w));

    // Job 661: renders the page of title on day, records OnOpen's names, and waits until it shows no Loading…; AC-6:
    // while the panel's own view still loads (its Loading… line under Notes, not the todos' line), there is no
    // Earlier meetings section. Both are read from one parse of the page, so a render in between can't split them.
    private async Task<IRenderedComponent<AppointmentPanel>> RenderSeries(string title, DateOnly day, List<string> opened)
    {
        await data.RefreshAsync();
        IRenderedComponent<AppointmentPanel> cut = data.Bunit.Render<AppointmentPanel>(p => p
            .Add(c => c.Title, title)
            .Add(c => c.Day, day)
            .Add(c => c.OnOpen, (string name) => opened.Add(name)));
        IElement page = cut.Find(".appointment-page");
        if (page.QuerySelector("#appointment-notes-heading + p[role=status]") is { } status
            && status.TextContent == "Loading…")
        {
            Assert.Null(page.QuerySelector("section.series-history"));
        }

        WaitForMeetingTodos(cut);
        await data.State!.ReloadsSettled().WaitAsync(Wait);
        return cut;
    }

    private static string[] SeriesRows(IRenderedComponent<AppointmentPanel> cut) =>
        cut.FindAll(".appointment-page section.series-history button.series-note").Select(b => b.TextContent).ToArray();

    // Job 661 AC-4: three earlier notes of the weekly Sync series show newest first as dates under Earlier meetings,
    // each titled with its full name; a click opens that note.
    [Fact]
    public async Task Series_EarlierNotes_NewestFirst_ClickOpens()
    {
        data.WriteCalendar("meetings.ics", DesktopFixture.Calendar(MeetingCalendar.Sync()));
        WriteSeriesNotes("Sync", Thursdays(3));
        List<string> opened = [];

        IRenderedComponent<AppointmentPanel> cut = await RenderSeries("Sync", DesktopFixture.Today.AddDays(21), opened);

        IElement section = cut.Find(".appointment-page > section.series-history");
        IElement heading = section.QuerySelector("h3")!;
        Assert.Equal("Earlier meetings", heading.TextContent);
        Assert.Equal(heading.Id, section.GetAttribute("aria-labelledby"));
        Assert.Equal(heading.Id, section.QuerySelector("ul.series-notes")!.GetAttribute("aria-labelledby"));
        Assert.Single(cut.FindAll(".appointment-page > h3"));
        Assert.True(await Before(cut, ".appointment-page > section.series-history", MeetingTodos));
        Assert.Equal(["2026-11-12", "2026-11-05", "2026-10-29"], SeriesRows(cut));
        foreach (IElement button in cut.FindAll(".appointment-page button.series-note"))
        {
            Assert.Equal("button", button.GetAttribute("type"));
            Assert.Equal("Meetings/Sync/" + button.TextContent, button.GetAttribute("title"));
            Assert.Equal("Open meeting note " + button.TextContent, button.GetAttribute("aria-label"));
            Assert.Contains("cut", button.ClassList);
            Assert.DoesNotContain("note-button", button.ClassList);
        }

        Assert.Empty(cut.FindAll(".appointment-page li.series-more"));
        await cut.InvokeAsync(() => cut.FindAll(".appointment-page button.series-note")[1].ClickAsync(new MouseEventArgs()));

        Assert.Equal(["Meetings/Sync/2026-11-05"], opened);
    }

    // Job 661 AC-5: 23 earlier notes show the newest 20 and a grey "… 3 more" line.
    [Fact]
    public async Task Series_MoreThanTwenty_ShowsNewestTwentyAndCount()
    {
        data.WriteCalendar("meetings.ics", DesktopFixture.Calendar(MeetingCalendar.Sync()));
        WriteSeriesNotes("Sync", Thursdays(23));

        IRenderedComponent<AppointmentPanel> cut = await RenderSeries("Sync", DesktopFixture.Today.AddDays(7 * 23), []);

        string[] expected = Enumerable.Range(0, 20)
            .Select(w => new DateOnly(2027, 4, 1).AddDays(-7 * w).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
            .ToArray();
        Assert.Equal(expected, SeriesRows(cut));
        Assert.Equal("2026-11-19", expected[^1]);
        IElement more = Assert.Single(cut.FindAll(".appointment-page section.series-history li.series-more"));
        Assert.Equal("… 3 more", more.TextContent);
        Assert.Contains("grey", more.ClassList);
        await cut.InvokeAsync(() => Assert.Same(
            Raw(cut.Find(".appointment-page section.series-history li.series-more")),
            cut.Find(".appointment-page ul.series-notes").LastElementChild));
    }

    // Job 661 AC-6: a series with no earlier note shows no Earlier meetings section.
    [Fact]
    public async Task Series_NoEarlierNote_NoSection()
    {
        data.WriteCalendar("meetings.ics", DesktopFixture.Calendar(MeetingCalendar.Sync()));

        IRenderedComponent<AppointmentPanel> cut = await RenderSeries("Sync", DesktopFixture.Today.AddDays(7), []);

        Assert.Empty(cut.FindAll(".appointment-page section.series-history"));
    }

    // Job 661 AC-6: a weekly appointment without a Uid shows no Earlier meetings section, even with an earlier note.
    [Fact]
    public async Task Series_NoUid_NoSection()
    {
        string plain = DesktopFixture.Event("Plain", "20261029T150000", "20261029T160000")
            .Replace("BEGIN:VEVENT\r\n", "BEGIN:VEVENT\r\nRRULE:FREQ=WEEKLY\r\n", StringComparison.Ordinal);
        data.WriteCalendar("meetings.ics", DesktopFixture.Calendar(plain));
        WriteSeriesNotes("Plain", Thursdays(1));

        IRenderedComponent<AppointmentPanel> cut = await RenderSeries("Plain", DesktopFixture.Today.AddDays(7), []);

        Assert.Empty(cut.FindAll(".appointment-page section.series-history"));
    }

    // Job 661 AC-7: each row's title is the note's name through DesktopText.OneLine; a series whose title has a control
    // character keeps none in the title (a meeting note's name never has one: its title part has U+FFFD there).
    [Fact]
    public async Task Series_ControlCharInTitle_TitleThroughOneLine()
    {
        data.WriteCalendar("meetings.ics", DesktopFixture.Calendar(
            MeetingCalendar.WithUid(DesktopFixture.Event("Sy\u0007nc", "20261029T110000", "20261029T113000"), "bell-1", "RRULE:FREQ=WEEKLY")));
        string part = MeetingNote.TitlePartFor(MeetingCalendar.At("Sy\u0007nc", MeetingCalendar.SyncToday, "bell-1"));
        Assert.Equal("Sy\uFFFDnc", part);
        WriteSeriesNotes(part, Thursdays(3));

        IRenderedComponent<AppointmentPanel> cut = await RenderSeries("Sy\u0007nc", DesktopFixture.Today.AddDays(21), []);

        Assert.Equal(["2026-11-12", "2026-11-05", "2026-10-29"], SeriesRows(cut));
        foreach (IElement button in cut.FindAll(".appointment-page button.series-note"))
        {
            string title = button.GetAttribute("title")!;
            Assert.Equal(DesktopText.OneLine("Meetings/" + part + "/" + button.TextContent), title);
            Assert.DoesNotContain(title, char.IsControl);
        }
    }

    // Job 661 AC-8: an unreadable context.db shows the red line and People as before, and no Earlier meetings.
    [Fact]
    public async Task Series_CorruptIndex_NoSection()
    {
        data.WriteCalendar("meetings.ics", DesktopFixture.Calendar(
            Event("Sync", "20261029T110000", "20261029T113000", "Anna").Replace(
                "BEGIN:VEVENT\r\n", "BEGIN:VEVENT\r\nUID:" + MeetingCalendar.SyncUid + "\r\nRRULE:FREQ=WEEKLY\r\n", StringComparison.Ordinal)));
        WriteSeriesNotes("Sync", Thursdays(3));
        data.WriteFile(TagIndex.FileName, NotADatabase);

        IRenderedComponent<AppointmentPanel> cut = await RenderSeries("Sync", DesktopFixture.Today.AddDays(21), []);

        Assert.Equal("Can't read the related notes.", cut.Find(".appointment-page p.red").TextContent);
        Assert.Single(cut.FindAll(".appointment-page section.appointment-people"));
        Assert.Empty(cut.FindAll(".appointment-page section.series-history"));
    }

    // Job 1061: one done todo as todos-archive.json text, tied to the Sync occurrence weeks after today's.
    private static string DoneEntry(string text, DateTime done, int weeks, Guid? id = null)
    {
        DateTime start = MeetingCalendar.SyncToday.AddDays(7 * weeks);
        string meeting = string.Create(
            CultureInfo.InvariantCulture,
            $"\"meeting\":{{\"uid\":\"{MeetingCalendar.SyncUid}\",\"start\":\"{start:yyyy-MM-ddTHH:mm}\",\"title\":\"Sync\"}}");
        return TodoArchiveFile.Entry(id ?? Guid.NewGuid(), text, DateOnly.FromDateTime(start), done.AddDays(-1), done, meeting);
    }

    private string ArchivePath => Path.Combine(data.Root, TodoStore.ArchiveFileName);

    // count archived done todos of last week's Sync, "Done 1" the latest done.
    private void WriteDone(int count)
    {
        DateTime last = new DateTime(2026, 9, 1, 12, 0, 0, DateTimeKind.Utc);
        TodoArchiveFile.Write(
            ArchivePath, Enumerable.Range(1, count).Select(i => DoneEntry($"Done {i}", last.AddHours(-i), -1)).ToArray());
    }

    private static string[] SeriesTexts(IRenderedComponent<AppointmentPanel> cut, string list) =>
        cut.FindAll($".meeting-todos ul.{list} .text").Select(e => e.TextContent).ToArray();

    private static string[] SeriesDates(IRenderedComponent<AppointmentPanel> cut, string list) =>
        cut.FindAll($".meeting-todos ul.{list} .date").Select(e => e.TextContent).ToArray();

    private static string[] Headings(IRenderedComponent<AppointmentPanel> cut) =>
        cut.FindAll(".meeting-todos h3").Select(e => e.TextContent).ToArray();

    private Task ClickSeries(IRenderedComponent<AppointmentPanel> cut, string selector) =>
        Act(cut, () => cut.Find(selector).ClickAsync(new MouseEventArgs()));

    // Unfolds the Done group and waits for its first rows.
    private async Task Unfold(IRenderedComponent<AppointmentPanel> cut)
    {
        await ClickSeries(cut, "button.series-done-fold");
        cut.WaitForAssertion(() => Assert.NotEmpty(SeriesTexts(cut, "series-done-todos")), Wait);
    }

    // 1061 AC-1, AC-5: below this occurrence's todos, the open ones of the series' other occurrences by date, then the
    // done ones, the archived included. Each has its occurrence's date, also when its due date is another day.
    [Fact]
    public async Task SeriesTodos_OtherOccurrences_OpenThenDone_WithDates()
    {
        MeetingCalendar.WriteAll(data);
        TodoStore store = MeetingCalendar.Store(data);
        store.Add("Here", DesktopFixture.Today, null, null, MeetingCalendar.SyncLink());
        store.Add("Next", DesktopFixture.Today.AddDays(1), null, null, MeetingCalendar.SyncLink(1));
        store.Add("Last", DesktopFixture.Today, null, null, MeetingCalendar.SyncLink(-1));
        store.Add("Once", DesktopFixture.Today, null, null, MeetingCalendar.OnceLink());
        store.Add(
            "Same title", DesktopFixture.Today, null, null,
            MeetingLink.For(MeetingCalendar.At("Sync", MeetingCalendar.SyncToday.AddDays(7), "other-1")));
        store.Add("Untied", DesktopFixture.Today);
        store.Complete(store.Add("Done lately", DesktopFixture.Today, null, null, MeetingCalendar.SyncLink(-2)));
        store.Complete(store.Add("Done here", DesktopFixture.Today, null, null, MeetingCalendar.SyncLink()));
        TodoArchiveFile.Write(ArchivePath, DoneEntry("Archived", new DateTime(2026, 8, 1, 9, 0, 0, DateTimeKind.Utc), -13));

        IRenderedComponent<AppointmentPanel> cut = await RenderMeeting("Sync");

        Assert.Equal(["Todos", "Other meetings in this series"], Headings(cut));
        Assert.Equal(["Here"], TiedRows(cut));
        Assert.Equal(["Last", "Next"], SeriesTexts(cut, "series-open-todos"));
        Assert.Equal(["2026-10-22", "2026-11-05"], SeriesDates(cut, "series-open-todos"));
        IElement fold = cut.Find("button.series-done-fold");
        Assert.Equal("Done (2)", fold.TextContent);
        Assert.Equal("false", fold.GetAttribute("aria-expanded"));
        Assert.Empty(cut.FindAll(".series-done-todos"));

        await Unfold(cut);

        Assert.Equal("true", cut.Find("button.series-done-fold").GetAttribute("aria-expanded"));
        Assert.Equal(["Done lately", "Archived"], SeriesTexts(cut, "series-done-todos"));
        Assert.Equal(["2026-10-15", "2026-07-30"], SeriesDates(cut, "series-done-todos"));
        Assert.DoesNotContain(MeetingCalendar.SyncUid, cut.Markup, StringComparison.Ordinal);
    }

    // 1061 AC-2, AC-6: 45 done todos, newest done first, 20 at a time; a reload keeps the rows shown, folding and
    // unfolding starts at 20 again. The files stay as they are and no file is created (AC-10).
    [Fact]
    public async Task SeriesTodos_Done_TwentyAtATime_WritesNothing()
    {
        MeetingCalendar.WriteAll(data);
        MeetingCalendar.Store(data).Add("Open", DesktopFixture.Today, null, null, MeetingCalendar.SyncLink(1));
        WriteDone(45);
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root, TagIndex.FileName);
        byte[] todos = File.ReadAllBytes(TodosPath);
        byte[] archive = File.ReadAllBytes(ArchivePath);
        IRenderedComponent<AppointmentPanel> cut = await RenderMeeting("Sync");

        Assert.Equal("Done (45)", cut.Find("button.series-done-fold").TextContent);
        await Unfold(cut);
        Assert.Equal(Enumerable.Range(1, 20).Select(i => $"Done {i}").ToArray(), SeriesTexts(cut, "series-done-todos"));
        Assert.Equal("… 25 more", cut.Find("button.series-done-more").TextContent);

        await ClickSeries(cut, "button.series-done-more");
        cut.WaitForAssertion(() => Assert.Equal(40, SeriesTexts(cut, "series-done-todos").Length), Wait);
        Assert.Equal("… 5 more", cut.Find("button.series-done-more").TextContent);

        await data.State!.Refresh();
        await data.State.ReloadsSettled().WaitAsync(Wait);
        cut.WaitForAssertion(() => Assert.Equal(40, SeriesTexts(cut, "series-done-todos").Length), Wait);

        await ClickSeries(cut, "button.series-done-more");
        cut.WaitForAssertion(() => Assert.Equal(45, SeriesTexts(cut, "series-done-todos").Length), Wait);
        Assert.Empty(cut.FindAll("button.series-done-more"));
        await cut.InvokeAsync(() => { });
        Assert.Equal(ElementRefs.Id<MeetingTodosPanel, AppointmentPanel>(cut, "doneFold"), LastFocusId());

        await ClickSeries(cut, "button.series-done-fold");
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".series-done-todos")), Wait);
        await Unfold(cut);
        Assert.Equal(20, SeriesTexts(cut, "series-done-todos").Length);

        Assert.Equal(todos, File.ReadAllBytes(TodosPath));
        Assert.Equal(archive, File.ReadAllBytes(ArchivePath));
        Assert.Equal(before, FileSnapshot.Take(data.Root, TagIndex.FileName));
    }

    // 1061 AC-6: another page opens with the Done group folded.
    [Fact]
    public async Task SeriesTodos_OtherPage_FoldsAgain()
    {
        MeetingCalendar.WriteAll(data);
        WriteDone(2);
        IRenderedComponent<AppointmentPanel> cut = await RenderMeeting("Sync");
        await Unfold(cut);

        cut.Render(p => p.Add(c => c.Title, "Sync").Add(c => c.Day, DesktopFixture.Today.AddDays(7)));

        cut.WaitForAssertion(
            () => Assert.Equal("false", cut.Find("button.series-done-fold").GetAttribute("aria-expanded")), Wait);
        Assert.Empty(cut.FindAll(".series-done-todos"));
    }

    // 1061 AC-3, 1077 AC-6: an open row's checkbox moves the row to Done at once and says so; Push ties the todo to the next
    // occurrence. Done rows have no control but their text (1089).
    [Fact]
    public async Task SeriesTodos_OpenRow_DoneAndPush()
    {
        MeetingCalendar.WriteAll(data);
        TodoStore store = MeetingCalendar.Store(data);
        store.Add("Finish", DesktopFixture.Today, null, null, MeetingCalendar.SyncLink(-1));
        TodoItem push = store.Add("Move on", DesktopFixture.Today, null, null, MeetingCalendar.SyncLink(1));
        IRenderedComponent<AppointmentPanel> cut = await RenderMeeting("Sync");
        Assert.Equal(
            ["Push to next meeting: Finish (2026-10-22)", "Push to next meeting: Move on (2026-11-05)"],
            cut.FindAll(".series-open-todos button.push-todo").Select(b => b.GetAttribute("aria-label")!).ToArray());

        await Act(cut, () => cut.Find(".series-open-todos input.done").ChangeAsync(new ChangeEventArgs { Value = true }));
        cut.WaitForAssertion(() => Assert.Equal(["Move on"], SeriesTexts(cut, "series-open-todos")), Wait);
        Assert.Equal("Done: Finish", data.StatusBar.Text);
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[role=dialog]")), Wait);
        Assert.Equal("Done (1)", cut.Find("button.series-done-fold").TextContent);
        await Unfold(cut);
        Assert.Equal(["Finish"], SeriesTexts(cut, "series-done-todos"));
        Assert.Empty(cut.FindAll(".series-done-todos input, .series-done-todos button"));

        await ClickSeries(cut, ".series-open-todos button.push-todo");

        Bar.WaitForAssertion(() => Assert.Equal("Moved to 2026-11-12.", data.StatusBar.Text), Wait);
        cut.WaitForAssertion(() => Assert.Equal(["2026-11-12"], SeriesDates(cut, "series-open-todos")), Wait);
        Assert.Equal(MeetingCalendar.SyncLink(2), store.List().Single(t => t.Id == push.Id).Meeting);
    }

    // 1061 AC-4: a todo of a removed or moved occurrence stays under its stored date, with the hint; one whose
    // occurrence exists has none.
    [Fact]
    public async Task SeriesTodos_CancelledOrMoved_StoredDateWithHint()
    {
        data.WriteCalendar("meetings.ics", DesktopFixture.Calendar(
            MeetingCalendar.Sync("EXDATE:20261105T110000"),
            MeetingCalendar.WithUid(
                DesktopFixture.Event("Sync", "20261113T140000", "20261113T143000"), MeetingCalendar.SyncUid,
                "RECURRENCE-ID:20261112T110000")));
        TodoStore store = MeetingCalendar.Store(data);
        store.Add("Removed", DesktopFixture.Today, null, null, MeetingCalendar.SyncLink(1));
        store.Add("Moved", DesktopFixture.Today, null, null, MeetingCalendar.SyncLink(2));
        store.Add("Exists", DesktopFixture.Today, null, null, MeetingCalendar.SyncLink(3));

        IRenderedComponent<AppointmentPanel> cut = await RenderMeeting("Sync");

        Assert.Equal(["2026-11-05", "2026-11-12", "2026-11-19"], SeriesDates(cut, "series-open-todos"));
        Assert.Equal(
            ["Meeting cancelled or moved", "Meeting cancelled or moved", string.Empty],
            cut.FindAll(".series-open-todos li").Select(r => r.QuerySelector(".meeting-hint")?.TextContent ?? string.Empty).ToArray());
    }

    // 1061 AC-5: a todo open in todos.json whose done copy is still in the archive shows once, open, and isn't counted.
    // Two appointments with the title: the todos of both series show.
    [Fact]
    public async Task SeriesTodos_BothFiles_AndTwoSeriesOfTheTitle()
    {
        data.WriteCalendar("meetings.ics", DesktopFixture.Calendar(
            MeetingCalendar.Sync(),
            MeetingCalendar.WithUid(DesktopFixture.Event("Sync", "20261029T160000", "20261029T163000"), "sync-2")));
        TodoStore store = MeetingCalendar.Store(data);
        TodoItem both = store.Add("Both", DesktopFixture.Today, null, null, MeetingCalendar.SyncLink(-1));
        store.Add(
            "Second", DesktopFixture.Today, null, null,
            MeetingLink.For(MeetingCalendar.At("Sync", new DateTime(2026, 10, 28, 16, 0, 0), "sync-2")));
        TodoArchiveFile.Write(ArchivePath, DoneEntry("Both", new DateTime(2026, 8, 1, 9, 0, 0, DateTimeKind.Utc), -1, both.Id));

        IRenderedComponent<AppointmentPanel> cut = await RenderMeeting("Sync");

        Assert.Equal(["Both", "Second"], SeriesTexts(cut, "series-open-todos"));
        Assert.Empty(cut.FindAll("button.series-done-fold"));
    }

    // 1061 AC-8: an unreadable archive is a red line in the block, with the todos.json rows or without any.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SeriesTodos_UnreadableArchive_RedLine(bool withRow)
    {
        MeetingCalendar.WriteAll(data);
        if (withRow)
        {
            MeetingCalendar.Store(data).Add("Last", DesktopFixture.Today, null, null, MeetingCalendar.SyncLink(-1));
        }

        data.WriteFile(TodoStore.ArchiveFileName, "not json");

        IRenderedComponent<AppointmentPanel> cut = await RenderMeeting("Sync");

        Assert.Equal(["Todos", "Other meetings in this series"], Headings(cut));
        Assert.Equal("Can't read the todo archive.", cut.Find(".meeting-todos p.red.todo-archive-unreadable").TextContent);
        Assert.Equal(withRow ? ["Last"] : [], SeriesTexts(cut, "series-open-todos"));
    }

    // 1061 AC-8: an unreadable todos.json is a red line in the block; the page still shows.
    [Fact]
    public async Task SeriesTodos_UnreadableTodos_RedLine()
    {
        MeetingCalendar.WriteAll(data);
        data.WriteFile("todos.json", "not json");

        IRenderedComponent<AppointmentPanel> cut = await RenderMeeting("Sync");

        Assert.Equal("Can't read the todos.", cut.Find(".meeting-todos p.red.series-todos-unreadable").TextContent);
        Assert.Single(cut.FindAll("#appointment-notes-heading"));
    }

    // 1061 AC-9: nothing of the block without a series todo, or for an appointment without a Uid (also with an
    // unreadable archive).
    [Theory]
    [InlineData("Sync", false)]
    [InlineData("Plain", true)]
    public async Task SeriesTodos_None_NoBlock(string title, bool badArchive)
    {
        MeetingCalendar.WriteAll(data);
        TodoStore store = MeetingCalendar.Store(data);
        store.Add("Here", DesktopFixture.Today, null, null, MeetingCalendar.SyncLink());
        store.Add("Once", DesktopFixture.Today, null, null, MeetingCalendar.OnceLink());
        if (badArchive)
        {
            data.WriteFile(TodoStore.ArchiveFileName, "not json");
        }

        IRenderedComponent<AppointmentPanel> cut = await RenderMeeting(title);

        Assert.Equal(["Todos"], Headings(cut));
        Assert.Empty(cut.FindAll(
            ".series-open-todos, .series-done-todos, .series-done-fold, .series-done-more, .todo-archive-unreadable"));
    }

    // 1061 AC-11: a control character in the text shows as one line, in the row and in its title, open and done.
    [Fact]
    public async Task SeriesTodos_ControlCharacters_OneLine()
    {
        MeetingCalendar.WriteAll(data);
        string meeting = "\"meeting\":{\"uid\":\"sync-1\",\"start\":\"2026-10-22T11:00\",\"title\":\"Sync\"}";
        DateTime created = new DateTime(2026, 8, 1, 9, 0, 0, DateTimeKind.Utc);
        TodoArchiveFile.Write(TodosPath, TodoArchiveFile.Entry(
            Guid.NewGuid(), "Open\\u0007one", DesktopFixture.Today, created, null, meeting));
        TodoArchiveFile.Write(ArchivePath, TodoArchiveFile.Entry(
            Guid.NewGuid(), "Done\\u0007one", DesktopFixture.Today, created, created.AddDays(1), meeting));

        IRenderedComponent<AppointmentPanel> cut = await RenderMeeting("Sync");
        await Unfold(cut);

        foreach ((string list, string raw) in new[] { ("series-open-todos", "Open\aone"), ("series-done-todos", "Done\aone") })
        {
            IElement text = cut.Find($"ul.{list} .text");
            Assert.Equal(DesktopText.OneLine(raw), text.TextContent);
            Assert.Equal(DesktopText.OneLine(raw), text.GetAttribute("title"));
            Assert.DoesNotContain(text.TextContent, char.IsControl);
        }
    }

    // 1061 keyboard order: this occurrence's controls, the open series rows, the Done button, then "… n more".
    [Fact]
    public async Task SeriesTodos_KeyboardOrder_AfterTheOccurrencesControls()
    {
        MeetingCalendar.WriteAll(data);
        TodoStore store = MeetingCalendar.Store(data);
        store.Add("Here", DesktopFixture.Today, null, null, MeetingCalendar.SyncLink());
        store.Add("Last", DesktopFixture.Today, null, null, MeetingCalendar.SyncLink(-1));
        WriteDone(21);
        IRenderedComponent<AppointmentPanel> cut = await RenderMeeting("Sync");
        await Unfold(cut);

        Assert.Equal(
            [
                "meeting-todo-text", "add-meeting-todo", "tie-todo", "done", "push-todo",
                "done", "push-todo", "series-done-fold", "series-done-more",
            ],
            cut.FindAll(".meeting-todos input, .meeting-todos button, .meeting-todos select").Select(c => c.ClassList[0]).ToArray());
    }

    // Job 1065 AC-11, AC-12: an appointment's related notes show title and date for old and new meeting notes, cleaned
    // and encoded, with the full name as tooltip.
    [Fact]
    public async Task RelatedNotes_MeetingNotes_ShowTitleAndDate()
    {
        WriteDay();
        data.WriteMeeting("Retro old", "2026-10-20", "# 2026-10-20\n\n#retro\n");
        data.WriteMeeting("Retro new", "2026-10-21", "# Retro new 2026-10-21\n\n#retro\n");
        data.WriteMeeting("Retro " + DesktopFixture.OddMeeting, "2026-10-22", "# 2026-10-22\n\n#retro\n");
        IRenderedComponent<Main> cut = await RenderMain();

        await ClickItem(cut, 1);
        WaitForPage(cut);

        (string Text, string? Title, string Matches)[] rows = Notes(cut);
        foreach ((string title, string date) in new[] { ("Retro old", "2026-10-20"), ("Retro new", "2026-10-21"), ("Retro " + DesktopFixture.OddMeetingShown, "2026-10-22") })
        {
            Assert.Contains((title + " " + date, $"Meetings/{title}/{date}"), rows.Select(r => (r.Text, r.Title ?? string.Empty)));
        }
    }

    // 1089 ---------------------------------------------------------------------------------------

    // 1089 AC-1, AC-8, AC-9: a tied todo's text and Enter on its checkbox open its details, here and in the series' open
    // rows; nothing is ticked.
    [Theory]
    [InlineData(".meeting-todo-list", "Here", "Sync, 2026-10-29 11:00", false)]
    [InlineData(".meeting-todo-list", "Here", "Sync, 2026-10-29 11:00", true)]
    [InlineData(".series-open-todos", "Next", "Sync, 2026-11-05 11:00", false)]
    [InlineData(".series-open-todos", "Next", "Sync, 2026-11-05 11:00", true)]
    public async Task MeetingTodo_OpensDetails(string list, string text, string meeting, bool enter)
    {
        MeetingCalendar.WriteAll(data);
        TodoStore store = MeetingCalendar.Store(data);
        store.Add("Here", DesktopFixture.Today, null, null, MeetingCalendar.SyncLink());
        store.Add("Next", DesktopFixture.Today, null, null, MeetingCalendar.SyncLink(1));
        byte[] todos = File.ReadAllBytes(TodosPath);
        IRenderedComponent<AppointmentPanel> cut = await RenderMeeting("Sync");

        await data.State!.ReloadsSettled().WaitAsync(Wait);
        if (enter)
        {
            await StaleClick.KeyDownAsync(cut, list + " input.done", new KeyboardEventArgs { Key = "Enter" });
        }
        else
        {
            await StaleClick.ClickAsync(cut, list + " .text");
        }

        Assert.Equal(text, cut.Find("[role=dialog] .todo-dialog-text").TextContent);
        Assert.Equal(meeting, cut.Find("dd.detail-meeting").TextContent);
        Assert.Equal(todos, File.ReadAllBytes(TodosPath));

        await StaleClick.InputAsync(cut, "input.todo-dialog-edit", new ChangeEventArgs { Value = "Changed" });
        await StaleClick.ClickAsync(cut, ".todo-dialog button.confirm");

        cut.WaitForAssertion(() =>
        {
            Assert.Empty(cut.FindAll("[role=dialog]"));
            Assert.Equal("Changed", Assert.Single(cut.FindAll(list + " .text")).TextContent);
        }, Wait);
    }

    // 1089 AC-8, AC-10: a done series row is a button for click, Enter and Space; its details are read-only.
    [Theory]
    [InlineData(null)]
    [InlineData("Enter")]
    [InlineData(" ")]
    public async Task DoneSeriesTodo_OpensReadOnlyDetails(string? key)
    {
        MeetingCalendar.WriteAll(data);
        TodoArchiveFile.Write(ArchivePath, DoneEntry("Archived", new DateTime(2026, 8, 1, 9, 0, 0, DateTimeKind.Utc), -13));
        IRenderedComponent<AppointmentPanel> cut = await RenderMeeting("Sync");
        await Unfold(cut);
        const string Row = ".series-done-todos .todo-body";
        Assert.Equal(("button", "0"), (cut.Find(Row).GetAttribute("role"), cut.Find(Row).GetAttribute("tabindex")));
        // Space must not scroll the page; Tab has no key press, so it still leaves the row.
        Assert.True(cut.Find(Row).HasAttribute("blazor:onkeypress:preventDefault"), cut.Find(Row).OuterHtml);

        await data.State!.ReloadsSettled().WaitAsync(Wait);
        if (key is null)
        {
            await StaleClick.ClickAsync(cut, Row);
        }
        else
        {
            await StaleClick.FireAsync(cut, Row, e => e.KeyPressAsync(new KeyboardEventArgs { Key = key }));
        }

        Assert.Equal("Archived", cut.Find("[role=dialog] .todo-dialog-text").TextContent);
        Assert.Equal("2026-08-01 10:00", cut.Find("dd.detail-done").TextContent);
        Assert.Empty(cut.FindAll("[role=dialog] input"));
        Assert.Equal(["Close"], cut.FindAll(".todo-dialog .dialog-buttons button").Select(b => b.TextContent).ToArray());

        await StaleClick.ClickAsync(cut, ".todo-dialog button.cancel");

        Assert.Empty(cut.FindAll("[role=dialog]"));
    }

    // Review 1 of 1089: with one todo's details open, Enter on another row's checkbox or on a done row opens nothing: the
    // draft and the save stay with the first todo.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SecondRow_WhileDetailsOpen_Ignored(bool doneRow)
    {
        MeetingCalendar.WriteAll(data);
        TodoStore store = MeetingCalendar.Store(data);
        store.Add("Here", DesktopFixture.Today, null, null, MeetingCalendar.SyncLink());
        store.Add("Next", DesktopFixture.Today.AddDays(1), null, null, MeetingCalendar.SyncLink(1));
        TodoArchiveFile.Write(ArchivePath, DoneEntry("Archived", new DateTime(2026, 8, 1, 9, 0, 0, DateTimeKind.Utc), -13));
        IRenderedComponent<AppointmentPanel> cut = await RenderMeeting("Sync");
        await Unfold(cut);
        await data.State!.ReloadsSettled().WaitAsync(Wait);
        await StaleClick.ClickAsync(cut, ".meeting-todo-list .text");
        await StaleClick.InputAsync(cut, "input.todo-dialog-edit", new ChangeEventArgs { Value = "Draft" });

        if (doneRow)
        {
            await StaleClick.FireAsync(cut, ".series-done-todos .todo-body", e => e.KeyPressAsync(new KeyboardEventArgs { Key = "Enter" }));
        }
        else
        {
            await StaleClick.KeyDownAsync(cut, ".series-open-todos input.done", new KeyboardEventArgs { Key = "Enter" });
        }

        Assert.Equal("Draft", cut.Find("input.todo-dialog-edit").GetAttribute("value"));

        await StaleClick.ClickAsync(cut, ".todo-dialog button.confirm");

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[role=dialog]")), Wait);
        Assert.Equal(
            [("Draft", DesktopFixture.Today), ("Next", DesktopFixture.Today.AddDays(1))],
            new TodoStore(data.Root).List().Select(t => (t.Text, t.Due)).Order().ToArray());
    }

    // 1089 AC-8: Push to next meeting opens no details.
    [Fact]
    public async Task Push_OpensNoDetails()
    {
        MeetingCalendar.WriteAll(data);
        MeetingCalendar.Store(data).Add("Here", DesktopFixture.Today, null, null, MeetingCalendar.SyncLink());
        IRenderedComponent<AppointmentPanel> cut = await RenderMeeting("Sync");

        await Act(cut, () => cut.Find(".meeting-todo-list button.push-todo").ClickAsync(new MouseEventArgs()));

        Assert.Empty(cut.FindAll(".todo-dialog"));
    }
}
