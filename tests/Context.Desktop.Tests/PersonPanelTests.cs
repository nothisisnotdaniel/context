using System.Reflection;
using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace Context.Tests;

// 156 AC-11: the person page's panel: the notes that mention the person and their appointments.
public sealed class PersonPanelTests : IDisposable
{
    private const string NotADatabase = "this is not a database, just some text that fills the header....";

    // The load runs DesktopState.Person on Task.Run; every wait passes this bounded timeout.
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private readonly DesktopFixture data = new();

    private IRenderedComponent<StatusBarView>? bar;

    // 455: feedback goes to the status bar, which Main renders; tests render the bar next to the panel.
    private IRenderedComponent<StatusBarView> Bar => bar ??= data.Bunit.Render<StatusBarView>();

    public void Dispose() => data.Dispose();

    // AC-11: the mentioning notes are typed buttons that report the note; appointments show date, time text, one-line
    // title and location, latest first; nothing is written but context.db.
    [Fact]
    public async Task Render_NotesAndAppointments()
    {
        WriteAnna();
        await data.RefreshAsync();
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName);
        List<string> opened = [];

        IRenderedComponent<PersonPanel> cut = data.Bunit.Render<PersonPanel>(p => p
            .Add(c => c.Person, "Anna")
            .Add(c => c.OnOpen, (string name) => opened.Add(name)));

        cut.WaitForAssertion(() => Assert.Equal(["Plan", "Review"], NoteNames(cut)), Wait);
        Assert.Equal(["Mentioned in", "Appointments"], cut.FindAll("h2").Select(h => h.TextContent).ToArray());
        Assert.Equal("Person", cut.Find("section.person-panel").GetAttribute("aria-label"));
        Assert.All(cut.FindAll("button"), b => Assert.Equal("button", b.GetAttribute("type")));
        Assert.Equal(
            ["2026-10-30|all day|Offsite with @[Anna]|", "2026-10-29|11:00-12:00|Sync|Room 1 east"],
            cut.FindAll(".person-appointment").Select(Row).ToArray());
        Assert.Equal("Sync", cut.Find(".person-appointment:nth-child(2) .title").GetAttribute("title"));
        Assert.Empty(cut.FindAll("p[role=status]"));

        await StaleClick.FireAsync(cut, () => cut.FindAll(".person-notes button")[1], e => e.ClickAsync(new MouseEventArgs()));

        Assert.Equal(["Review"], opened);
        Assert.Equal(before, FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName));
    }

    // AC-11: nothing found shows the grey line.
    [Fact]
    public async Task Render_NothingFound_GreyLine()
    {
        data.WriteNote("Plan", "@[Bob]\n");
        await data.RefreshAsync();

        IRenderedComponent<PersonPanel> cut = Render("Anna");

        cut.WaitForAssertion(() => Assert.Equal(
            "No notes, appointments or todos mention Anna.", cut.Find("p[role=status]").TextContent), Wait);
        Assert.True(cut.Find("p[role=status]").ClassList.Contains("grey"));
        Assert.Empty(cut.FindAll("ul"));
    }

    // AC-11: a context.db that is not a database shows the red line (the appointments still show) and is left alone.
    [Fact]
    public async Task Render_BadIndex_RedLine_AppointmentsStill()
    {
        WriteAnna();
        data.WriteFile(TagIndex.FileName, NotADatabase);
        await data.RefreshAsync();
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root);

        IRenderedComponent<PersonPanel> cut = Render("Anna");

        cut.WaitForAssertion(() => Assert.Equal("Can't read the mentions.", cut.Find("p[role=status]").TextContent), Wait);
        Assert.True(cut.Find("p[role=status]").ClassList.Contains("red"));
        Assert.Empty(cut.FindAll(".person-notes"));
        Assert.Equal(2, cut.FindAll(".person-appointment").Count);
        Assert.Equal(before, FileSnapshot.Take(data.Root));
    }

    // AC-11: a bad index with no appointments shows only the red line.
    [Fact]
    public async Task Render_BadIndex_NoAppointments_OnlyRedLine()
    {
        data.WriteNote("Plan", "@[Anna]\n");
        data.WriteFile(TagIndex.FileName, NotADatabase);
        await data.RefreshAsync();

        IRenderedComponent<PersonPanel> cut = Render("Anna");

        cut.WaitForAssertion(() => Assert.Equal("Can't read the mentions.", cut.Find("p[role=status]").TextContent), Wait);
        Assert.Single(cut.FindAll("p"));
        Assert.Empty(cut.FindAll("ul"));
    }

    // AC-11: after the state changed the panel shows the new mention without reopening.
    [Fact]
    public async Task StateChanged_ShowsNewMentions()
    {
        data.WriteNote("Plan", "plain\n");
        await data.RefreshAsync();
        IRenderedComponent<PersonPanel> cut = Render("Anna");
        cut.WaitForAssertion(() => Assert.Equal(
            "No notes, appointments or todos mention Anna.", cut.Find("p[role=status]").TextContent), Wait);

        data.WriteNote("Plan", "now @[anna]\n");
        File.SetLastWriteTimeUtc(Path.Combine(data.Root, "Plan.md"), DateTime.UtcNow.AddSeconds(5));
        await data.State!.Refresh();

        cut.WaitForAssertion(() => Assert.Equal(["Plan"], NoteNames(cut)), Wait);
    }

    // AC-11: Loading… before the first result; a result for a person who is no longer shown is dropped; the load
    // runs under indexGate.
    [Fact]
    public async Task PersonChanges_StaleResultDropped_UnderIndexGate()
    {
        data.WriteNote("Plan", "@[Anna]\n");
        data.WriteNote("Review", "@[Bob]\n");
        await data.RefreshAsync();
        object gate = DesktopFixture.IndexGate(data.State!);
        IRenderedComponent<PersonPanel> cut;

        Monitor.Enter(gate);
        try
        {
            cut = Render("Anna");
            cut.Render(p => p.Add(c => c.Person, "Bob"));
            Assert.Equal("Loading…", cut.Find("p[role=status]").TextContent);
            Assert.True(cut.Find("p[role=status]").ClassList.Contains("grey"));
        }
        finally
        {
            Monitor.Exit(gate);
        }

        cut.WaitForAssertion(() => Assert.Equal(["Review"], NoteNames(cut)), Wait);
        typeof(DesktopState).GetMethod("RaiseChanged", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(data.State, null);
        cut.WaitForAssertion(() => Assert.Equal(["Review"], NoteNames(cut)), Wait);
    }

    // AC-11: titles and locations from disk are text, never markup; controls become U+FFFD; the full text is in the
    // title attribute.
    [Fact]
    public async Task Render_HostileText_AsText()
    {
        data.WriteNote("Plan", "@[Anna]\n");
        data.WriteCalendar("a.ics", DesktopFixture.Calendar(
            DesktopFixture.Event("<b>x</b> \u0007 @[Anna]", "20261029T100000Z", "20261029T110000Z", "<img src=x>")));
        await data.RefreshAsync();

        IRenderedComponent<PersonPanel> cut = Render("Anna");

        cut.WaitForAssertion(() => Assert.Equal(["Plan"], NoteNames(cut)), Wait);
        Assert.Empty(cut.FindAll("b, img"));
        Assert.Equal("<b>x</b> \uFFFD @[Anna]", cut.Find(".person-appointment .title").TextContent);
        Assert.Equal("<b>x</b> \uFFFD @[Anna]", cut.Find(".person-appointment .title").GetAttribute("title"));
        Assert.Equal("<img src=x>", cut.Find(".person-appointment .location").GetAttribute("title"));
        Assert.DoesNotContain("\u0007", cut.Markup, StringComparison.Ordinal);
    }

    // 158 AC-9: one red line per clash above the other rows, even when nothing mentions the person, cleaned to one line.
    [Fact]
    public async Task Render_AliasClashes_RedLinesAboveRows()
    {
        data.WriteNote("people", "# people\n");
        data.WriteFile(Path.Combine("people", "Anna Schmidt.md"), "# Anna Schmidt\naliases:: Anna, AS, Anna Berg\n");
        data.WriteFile(Path.Combine("people", "Anna Berg.md"), "# Anna Berg\naliases:: Anna\n");
        await data.RefreshAsync();

        IRenderedComponent<PersonPanel> cut = Render("Anna Schmidt");

        cut.WaitForAssertion(() => Assert.Equal(
            [
                "Alias Anna is also used by Anna Berg, so @[Anna] links to no one.",
                "Alias Anna Berg is another person's name, so @[Anna Berg] links to them.",
            ],
            cut.FindAll("p.alias-clash").Select(p => p.TextContent).ToArray()), Wait);
        Assert.All(cut.FindAll("p.alias-clash"), p => Assert.True(p.ClassList.Contains("red")));
        Assert.All(cut.FindAll("p.alias-clash"), p => Assert.Equal("status", p.GetAttribute("role")));
        IElement section = cut.Find("section.person-panel");
        Assert.Equal(
            ["alias-clash", "alias-clash", "grey"],
            section.Children.Select(c => c.ClassList.Contains("alias-clash") ? "alias-clash" : c.ClassName ?? c.TagName).ToArray());
        Assert.Equal("No notes, appointments or todos mention Anna Schmidt.", cut.Find("p.grey[role=status]").TextContent);

        // With mentions the lines stay above the headings.
        data.WriteNote("Plan", "@[AS]\n");
        await data.RefreshAsync();
        IRenderedComponent<PersonPanel> again = Render("Anna Schmidt");

        again.WaitForAssertion(() => Assert.Equal(["Plan"], NoteNames(again)), Wait);
        Assert.Equal(
            ["P", "P", "H2", "UL"],
            again.Find("section.person-panel").Children.Select(c => c.TagName).ToArray());
    }

    // 158 AC-9: no clashes, no line.
    [Fact]
    public async Task Render_NoClashes_NoLine()
    {
        data.WriteNote("people", "# people\n");
        data.WriteFile(Path.Combine("people", "Anna Schmidt.md"), "# Anna Schmidt\naliases:: AS\n");
        data.WriteNote("Plan", "@[AS]\n");
        await data.RefreshAsync();

        IRenderedComponent<PersonPanel> cut = Render("Anna Schmidt");

        cut.WaitForAssertion(() => Assert.Equal(["Plan"], NoteNames(cut)), Wait);
        Assert.Empty(cut.FindAll("p.alias-clash"));
    }

    // 159: marks the todo with this text done at noon UTC on the given day.
    private void CompleteTodo(string text, int day)
    {
        TodoItem todo = data.Todos!.List().Single(t => t.Text == text);
        new TodoStore(data.Root, () => new DateTime(2026, 10, day, 12, 0, 0, DateTimeKind.Utc)).Complete(todo);
    }

    private static string[] TodoRows(IRenderedComponent<PersonPanel> cut, string list) =>
        cut.FindAll($"ul.{list} .person-todo")
            .Select(r => r.QuerySelector(".date")!.TextContent + "|" + r.QuerySelector(".text")!.TextContent)
            .ToArray();

    // 159 AC-9: Open todos (due date, text), then Done todos (done date, text), after the notes and appointments; no
    // checkboxes; todo text is one-line text, never markup.
    [Fact]
    public async Task Render_Todos_OpenThenDone_AfterAppointments()
    {
        WriteAnna();
        data.AddTodo("Call @[anna] <b>now</b>\nplease", DesktopFixture.Today.AddDays(3));
        data.AddTodo("Ask @[Anna]", DesktopFixture.Today);
        data.AddTodo("Only @[Bob]", DesktopFixture.Today);
        data.AddTodo("Book room for @[Anna]", DesktopFixture.Today.AddDays(-5));
        data.AddTodo("Thank @[ANNA]", DesktopFixture.Today.AddDays(-4));
        await data.RefreshAsync();
        CompleteTodo("Book room for @[Anna]", 20);
        CompleteTodo("Thank @[ANNA]", 22);

        IRenderedComponent<PersonPanel> cut = Render("Anna");

        cut.WaitForAssertion(() => Assert.Equal(
            ["Mentioned in", "Appointments", "Open todos", "Done todos"],
            cut.FindAll("h2").Select(h => h.TextContent).ToArray()), Wait);
        Assert.Equal(
            ["2026-10-29|Ask @[Anna]", "2026-11-01|Call @[anna] <b>now</b> please"],
            TodoRows(cut, "open-todos"));
        Assert.Equal(["2026-10-22|Thank @[ANNA]", "2026-10-20|Book room for @[Anna]"], TodoRows(cut, "done-todos"));
        Assert.Equal("Call @[anna] <b>now</b> please", cut.Find("ul.open-todos li:nth-child(2) .text").GetAttribute("title"));
        Assert.Empty(cut.FindAll("b"));
        Assert.Empty(cut.FindAll("input"));
        Assert.Empty(cut.FindAll("p[role=status]"));
        Assert.Equal(
            ["H2", "UL", "H2", "UL", "H2", "UL", "H2", "UL"],
            cut.Find("section.person-panel").Children.Select(c => c.TagName).ToArray());
    }

    // 243 AC-4: Waiting for (due date, the text after the mention through OneLine) before Open todos, only when
    // non-empty; an alias matches; a todo waiting on Anna that mentions Bob stays under Bob's Open todos.
    [Fact]
    public async Task Render_Waiting_BeforeOpenTodos()
    {
        data.WriteNote("people", "# people\n");
        data.WriteFile(Path.Combine("people", "Anna Schmidt.md"), "# Anna Schmidt\naliases:: AS\n");
        data.AddTodo("waiting: @[AS] <b>slides</b>\u0007 for @[Bob]", DesktopFixture.Today.AddDays(2));
        data.AddTodo("waiting: @[Anna Schmidt] contract", DesktopFixture.Today);
        data.AddTodo("Call @[Anna Schmidt]", DesktopFixture.Today);
        await data.RefreshAsync();

        IRenderedComponent<PersonPanel> cut = Render("Anna Schmidt");

        cut.WaitForAssertion(() => Assert.Equal(
            ["Waiting for", "Open todos"],
            cut.FindAll("h2").Select(h => h.TextContent).ToArray()), Wait);
        Assert.Equal(
            ["2026-10-29|contract", "2026-10-31|<b>slides</b>\uFFFD for @[Bob]"],
            TodoRows(cut, "waiting-todos"));
        Assert.Equal(["2026-10-29|Call @[Anna Schmidt]"], TodoRows(cut, "open-todos"));
        Assert.Empty(cut.FindAll("b"));
        Assert.Empty(cut.FindAll("input"));

        IRenderedComponent<PersonPanel> bob = Render("Bob");
        bob.WaitForAssertion(() => Assert.Equal(
            ["Open todos"], bob.FindAll("h2").Select(h => h.TextContent).ToArray()), Wait);
        Assert.Equal(["2026-10-31|waiting: @[AS] <b>slides</b>\uFFFD for @[Bob]"], TodoRows(bob, "open-todos"));
        Assert.Empty(bob.FindAll("ul.waiting-todos"));
    }

    // 159 AC-9: each todo section only when non-empty; a person mentioned only in a done todo is found.
    [Fact]
    public async Task Render_OnlyDoneTodo_OnlyDoneSection()
    {
        data.AddTodo("Thank @[Carl]", DesktopFixture.Today);
        await data.RefreshAsync();
        CompleteTodo("Thank @[Carl]", 28);

        IRenderedComponent<PersonPanel> cut = Render("Carl");

        cut.WaitForAssertion(() => Assert.Equal(["Done todos"], cut.FindAll("h2").Select(h => h.TextContent).ToArray()), Wait);
        Assert.Equal(["2026-10-28|Thank @[Carl]"], TodoRows(cut, "done-todos"));
        Assert.Empty(cut.FindAll("ul.open-todos"));
    }

    // 159 AC-9: an unreadable todos.json shows the red line; the notes and appointments still render.
    [Fact]
    public async Task Render_BadTodos_RedLine_NotesAndAppointmentsStill()
    {
        WriteAnna();
        data.WriteFile(TodoStore.FileName, "[{\"text\":\"@[Anna]\",\"due\":\"2026-11-03\",\"done\":\"nope\"}]");
        await data.RefreshAsync();

        IRenderedComponent<PersonPanel> cut = Render("Anna");

        cut.WaitForAssertion(() => Assert.Equal(["Plan", "Review"], NoteNames(cut)), Wait);
        IElement line = cut.Find("p[role=status]");
        Assert.Equal("Can't read the todos.", line.TextContent);
        Assert.True(line.ClassList.Contains("red"));
        Assert.Equal(2, cut.FindAll(".person-appointment").Count);
        Assert.Empty(cut.FindAll(".person-todos"));

        // With nothing else found, only the red line shows (no claim that no todo mentions the person).
        IRenderedComponent<PersonPanel> nobody = Render("Dora");
        nobody.WaitForAssertion(() => Assert.Equal("Can't read the todos.", nobody.Find("p[role=status]").TextContent), Wait);
        Assert.Single(nobody.FindAll("p"));
    }

    // 159 AC-9: an unreadable context.db shows its red line and still renders the todo sections.
    [Fact]
    public async Task Render_BadIndex_TodoSectionsStill()
    {
        data.WriteNote("Plan", "@[Anna]\n");
        data.AddTodo("Ask @[Anna]", DesktopFixture.Today);
        data.AddTodo("Thank @[Anna]", DesktopFixture.Today);
        data.WriteFile(TagIndex.FileName, NotADatabase);
        await data.RefreshAsync();
        CompleteTodo("Thank @[Anna]", 28);

        IRenderedComponent<PersonPanel> cut = Render("Anna");

        cut.WaitForAssertion(() => Assert.Equal("Can't read the mentions.", cut.Find("p[role=status]").TextContent), Wait);
        Assert.Empty(cut.FindAll(".person-notes"));
        Assert.Equal(["2026-10-29|Ask @[Anna]"], TodoRows(cut, "open-todos"));
        Assert.Equal(["2026-10-28|Thank @[Anna]"], TodoRows(cut, "done-todos"));
    }

    private static string[] TopicRows(IRenderedComponent<PersonPanel> cut) =>
        cut.FindAll("ul.topics-list li.topic")
            .Select(li => li.QuerySelector(".text")!.TextContent + "|" + li.QuerySelector(".topic-note")!.TextContent)
            .ToArray();

    // 253 AC-7: Topics (before Waiting for, alias resolved) on Ann Lee's page; ticking one asks, marks it done in its
    // note and it is gone after the reload.
    [Fact]
    public async Task Render_Topics_BeforeWaiting_TickMarksDone()
    {
        data.WriteNote("people", "# people\n");
        data.WriteFile(Path.Combine("people", "Ann Lee.md"), "# Ann Lee\naliases:: Ann\n");
        data.WriteNote("Plan", "# Plan\r\n- LATER next: @[Ann Lee] budget\r\nnext: @[Ann] hiring\r\n");
        data.WriteNote("Other", "next: @[Bob] travel\n");
        data.AddTodo("waiting: @[Ann Lee] contract", DesktopFixture.Today);
        await data.RefreshAsync();
        List<string> opened = [];

        IRenderedComponent<PersonPanel> cut = data.Bunit.Render<PersonPanel>(p => p
            .Add(c => c.Person, "Ann Lee")
            .Add(c => c.OnOpen, (string name) => opened.Add(name)));

        cut.WaitForAssertion(() => Assert.Equal(
            ["Mentioned in", "Topics", "Waiting for"],
            cut.FindAll("h2").Select(h => h.TextContent).ToArray()), Wait);
        Assert.Equal(["budget|Plan", "hiring|Plan"], TopicRows(cut));

        await StaleClick.ClickAsync(cut, "li.topic .topic-note");
        Assert.Equal(["Plan"], opened);

        StaleClick.Fire(() => cut.FindAll("li.topic input.done")[0], e => e.ChangeAsync(new ChangeEventArgs { Value = true }));
        Assert.Contains("budget", cut.Find("[role=dialog]").TextContent, StringComparison.Ordinal);
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");

        cut.WaitForAssertion(() => Assert.Equal(["hiring|Plan"], TopicRows(cut)), Wait);
        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Empty(cut.FindAll("p.topic-result"));
        Assert.Equal(string.Empty, data.StatusBar.Text);
        Assert.Equal(
            "# Plan\r\n- DONE next: @[Ann Lee] budget\r\nnext: @[Ann] hiring\r\n",
            File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
    }

    // 253 AC-7: a person without topics has no Topics section.
    [Fact]
    public async Task Render_NoTopics_NoSection()
    {
        data.WriteNote("Plan", "@[Ann Lee] and next: @[Bob] travel\n- DONE next: @[Ann Lee] done\n");
        await data.RefreshAsync();

        IRenderedComponent<PersonPanel> cut = Render("Ann Lee");

        cut.WaitForAssertion(() => Assert.Equal(["Plan"], NoteNames(cut)), Wait);
        Assert.Equal(["Mentioned in"], cut.FindAll("h2").Select(h => h.TextContent).ToArray());
        Assert.Empty(cut.FindAll(".topics-list"));
    }

    // 253 AC-7: a topic whose line changed since the render shows the red line in the status bar and writes nothing.
    [Fact]
    public async Task Tick_TopicChanged_RedLine()
    {
        data.WriteNote("Plan", "next: @[Ann Lee] budget\n");
        await data.RefreshAsync();
        IRenderedComponent<PersonPanel> cut = Render("Ann Lee");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("li.topic")), Wait);
        data.WriteNote("Plan", "next: @[Ann Lee] budget later\n");

        StaleClick.Fire(() => cut.Find("li.topic input.done"), e => e.ChangeAsync(new ChangeEventArgs { Value = true }));
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");

        Bar.WaitForAssertion(() => Assert.Equal("red", data.StatusBar.Css), Wait);
        Assert.Empty(cut.FindAll("p.topic-result"));
        Assert.Equal("next: @[Ann Lee] budget later\n", File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
    }

    private IRenderedComponent<PersonPanel> Render(string person) =>
        data.Bunit.Render<PersonPanel>(p => p.Add(c => c.Person, person));

    private static string[] NoteNames(IRenderedComponent<PersonPanel> cut) =>
        cut.FindAll(".person-notes button").Select(b => b.TextContent).ToArray();

    private static string Row(IElement row) =>
        string.Join("|", new[] { ".date", ".time", ".title", ".location" }
            .Select(s => row.QuerySelector(s)?.TextContent ?? string.Empty));

    // Two notes and the person page mention Anna; a calendar file holds an all-day event mentioning her, a timed
    // event listing her as an attendee (with an address) and one that does not concern her.
    private void WriteAnna()
    {
        data.WriteNote("Plan", "Ask @[Anna]\n");
        data.WriteNote("Review", "With @[ANNA]\n");
        data.WriteFile(Path.Combine("people", "Anna.md"), "# Anna\n\n@[Anna] herself\n");
        data.WriteNote("people", "# people\n");
        data.WriteCalendar("a.ics", DesktopFixture.Calendar(
            "BEGIN:VEVENT\r\nSUMMARY:Offsite with @[Anna]\r\nDTSTART;VALUE=DATE:20261030\r\nEND:VEVENT\r\n",
            "BEGIN:VEVENT\r\nSUMMARY:Sync\r\nLOCATION:Room 1\\neast\r\nATTENDEE;CN=\"anna\":mailto:anna@example.com\r\n"
                + "DTSTART:20261029T100000Z\r\nDTEND:20261029T110000Z\r\nEND:VEVENT\r\n",
            DesktopFixture.Event("Other", "20261029T120000Z", "20261029T130000Z")));
    }

    // 361 AC-7: an archived done todo shows under Done todos like any other; a bad archive shows the red line
    // `Can't read the todo archive.` and the todos.json done todos still show.
    [Fact]
    public async Task Render_ArchivedTodos_AndBadArchiveRedLine()
    {
        WriteAnna();
        data.AddTodo("Thank @[Anna]", DesktopFixture.Today.AddDays(-4));
        await data.RefreshAsync();
        CompleteTodo("Thank @[Anna]", 22);
        TodoArchiveFile.Archive(data.Root, Guid.NewGuid(), "Old lunch with @[Anna]", new DateTime(2026, 8, 10, 12, 0, 0, DateTimeKind.Utc));

        IRenderedComponent<PersonPanel> cut = Render("Anna");

        cut.WaitForAssertion(
            () =>
            {
                Assert.DoesNotContain("Loading…", cut.Markup, StringComparison.Ordinal);
                Assert.Equal(["2026-10-22|Thank @[Anna]", "2026-08-10|Old lunch with @[Anna]"], TodoRows(cut, "done-todos"));
            },
            Wait);
        Assert.Empty(cut.FindAll("p.todo-archive-unreadable"));

        data.WriteFile(TodoStore.ArchiveFileName, "not json");
        IRenderedComponent<PersonPanel> bad = Render("Anna");

        bad.WaitForAssertion(
            () =>
            {
                Assert.DoesNotContain("Loading…", bad.Markup, StringComparison.Ordinal);
                Assert.Equal(["2026-10-22|Thank @[Anna]"], TodoRows(bad, "done-todos"));
            },
            Wait);
        IElement line = bad.Find("p.todo-archive-unreadable");
        Assert.Equal("Can't read the todo archive.", line.TextContent);
        Assert.True(line.ClassList.Contains("red"));
    }

    // 487 AC-7: Todos in notes (date only when dated, text, note) after Open todos and before Done todos, no checkbox.
    [Fact]
    public async Task Render_NoteTodos_BetweenOpenAndDone()
    {
        WriteAnna();
        data.WriteNote("Meet", "# Meet\n- GLATER plan @[Anna] with @[Bob]\n- GLATER call @[Anna] due:2026-11-02\n- GLATER only @[Bob]\n");
        data.AddTodo("Ask @[Anna]", DesktopFixture.Today);
        data.AddTodo("Thank @[Anna]", DesktopFixture.Today.AddDays(-4));
        await data.RefreshAsync();
        CompleteTodo("Thank @[Anna]", 22);

        IRenderedComponent<PersonPanel> cut = Render("Anna");

        cut.WaitForAssertion(
            () =>
            {
                Assert.DoesNotContain("Loading…", cut.Markup, StringComparison.Ordinal);
                Assert.Equal(
                    ["Mentioned in", "Appointments", "Open todos", "Todos in notes", "Done todos"],
                    cut.FindAll("h2").Select(h => h.TextContent).ToArray());
            },
            Wait);
        Assert.Equal(["2026-11-02|call @[Anna]|Meet", "|plan @[Anna] with @[Bob]|Meet"], NoteTodoRows(cut));
        Assert.Empty(cut.FindAll("ul.note-todos li:nth-child(2) .date"));
        Assert.True(cut.Find("ul.note-todos li .date").ClassList.Contains("grey"));
        Assert.Equal("Meet", cut.Find("ul.note-todos li .todo-note").GetAttribute("title"));
        Assert.All(cut.FindAll("ul.note-todos li"), li => Assert.True(li.ClassList.Contains("person-todo")));
        Assert.All(cut.FindAll("ul.note-todos button"), b => Assert.Equal("button", b.GetAttribute("type")));
        Assert.True(cut.Find("ul.note-todos").ClassList.Contains("person-todos"));
        Assert.Empty(cut.FindAll("input"));
    }

    // 487 AC-7: no matching note todo, no section.
    [Fact]
    public async Task Render_NoNoteTodos_NoSection()
    {
        WriteAnna();
        data.WriteNote("Meet", "- GLATER only @[Bob]\n- GDONE done @[Anna]\n");
        await data.RefreshAsync();

        IRenderedComponent<PersonPanel> cut = Render("Anna");

        cut.WaitForAssertion(
            () =>
            {
                Assert.DoesNotContain("Loading…", cut.Markup, StringComparison.Ordinal);
                Assert.Equal(["Mentioned in", "Appointments"], cut.FindAll("h2").Select(h => h.TextContent).ToArray());
            },
            Wait);
        Assert.Empty(cut.FindAll("ul.note-todos"));
    }

    // 487 AC-8: the note button reports the full note name; a mention reports the normalized name, not OnOpen.
    [Fact]
    public async Task Click_NoteTodo_NoteOpens_MentionOpensPerson()
    {
        data.WriteNote("Plans", "# Plans\n");
        data.WriteFile(Path.Combine("Plans", "Q4 meeting.md"), "- GLATER ask @[ Bob  Berg ] about @[Anna]\n");
        await data.RefreshAsync();
        List<string> opened = [];
        List<string> people = [];

        IRenderedComponent<PersonPanel> cut = data.Bunit.Render<PersonPanel>(p => p
            .Add(c => c.Person, "Anna")
            .Add(c => c.OnOpen, (string name) => opened.Add(name))
            .Add(c => c.OnPerson, (string name) => people.Add(name)));

        cut.WaitForAssertion(
            () =>
            {
                Assert.DoesNotContain("Loading…", cut.Markup, StringComparison.Ordinal);
                Assert.Equal(["Mentioned in", "Todos in notes"], cut.FindAll("h2").Select(h => h.TextContent).ToArray());
            },
            Wait);
        Assert.Equal(
            ["@[ Bob Berg ]", "@[Anna]"],
            cut.FindAll("ul.note-todos button.mention").Select(b => b.GetAttribute("title")!).ToArray());

        await StaleClick.ClickAsync(cut, "ul.note-todos button.mention");

        Assert.Equal(["Bob Berg"], people);
        Assert.Empty(opened);

        await StaleClick.ClickAsync(cut, "ul.note-todos button.todo-note");

        Assert.Equal(["Plans/Q4 meeting"], opened);
        Assert.Equal(["Bob Berg"], people);
    }

    // 487 AC-10: a person mentioned only by a note todo on their own page gets the row, not the grey line; the text
    // goes through OneLine (no raw control characters) and is never markup.
    [Fact]
    public async Task Render_OwnPageNoteTodo_RowNotGreyLine_OneLine()
    {
        data.WriteNote("people", "# people\n");
        data.WriteFile(Path.Combine("people", "Carl.md"), "# Carl\n- GLATER call @[Carl] <b>soon</b>\u0007\tnow\n");
        await data.RefreshAsync();

        IRenderedComponent<PersonPanel> cut = Render("Carl");

        cut.WaitForAssertion(
            () =>
            {
                Assert.DoesNotContain("Loading…", cut.Markup, StringComparison.Ordinal);
                Assert.Equal(["Todos in notes"], cut.FindAll("h2").Select(h => h.TextContent).ToArray());
            },
            Wait);
        Assert.Empty(cut.FindAll("p[role=status]"));
        Assert.Equal(["|call @[Carl] <b>soon</b>\uFFFD now|people/Carl"], NoteTodoRows(cut));
        Assert.Equal("call @[Carl] <b>soon</b>\uFFFD now", cut.Find("ul.note-todos .text").GetAttribute("title"));
        Assert.Empty(cut.FindAll("b"));
        Assert.DoesNotContain(cut.Find("ul.note-todos").TextContent, c => char.IsControl(c) && c != '\n' && c != ' ');
    }

    private static string[] NoteTodoRows(IRenderedComponent<PersonPanel> cut) =>
        cut.FindAll("ul.note-todos li.note-todo")
            .Select(r => (r.QuerySelector(".date")?.TextContent ?? string.Empty) + "|" + r.QuerySelector(".text")!.TextContent
                + "|" + r.QuerySelector(".todo-note")!.TextContent)
            .ToArray();

    // 675 AC-8: the person page's "Todos in notes" row shows the todo's sub-bullets as the nested tree; a todo without
    // children has none.
    [Fact]
    public async Task Render_NoteTodoChildren_NestedTree()
    {
        WriteAnna();
        data.WriteNote("Meet", TodoChildrenAssert.Note.Replace("GLATER a", "GLATER a @[Anna]", StringComparison.Ordinal));
        data.WriteNote("Other", "- GLATER plain @[Anna]\n");
        await data.RefreshAsync();

        IRenderedComponent<PersonPanel> cut = Render("Anna");

        cut.WaitForAssertion(
            () =>
            {
                Assert.DoesNotContain("Loading…", cut.Markup, StringComparison.Ordinal);
                Assert.Equal(2, cut.FindAll("ul.note-todos li.note-todo").Count);
            },
            Wait);
        IElement row = cut.FindAll("ul.note-todos li.note-todo").Single(r => r.QuerySelector(".todo-note")!.TextContent == "Meet");
        TodoChildrenAssert.Tree(row);
        IElement plain = cut.FindAll("ul.note-todos li.note-todo").Single(r => r.QuerySelector(".todo-note")!.TextContent == "Other");
        Assert.Empty(plain.QuerySelectorAll("ul.todo-children"));
    }

    // 694 AC-2: a plain Surname, Firstname page with no Anna Schmidt page shows the accent line and the rename button
    // above the other rows.
    [Fact]
    public async Task Move_SurnameFirstPage_ShowsRenameOffer()
    {
        WriteSurnamePage();
        data.WriteNote("Plan", "@[Anna Schmidt]\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await OpenPersonAsync(cut, js, SurnamePage);

        IElement line = cut.Find(".person-panel p.surname-move");
        Assert.Equal("Mentions of @[Schmidt, Anna] now go to Anna Schmidt.", line.TextContent);
        Assert.Equal(line.TextContent, line.GetAttribute("title"));
        Assert.True(line.ClassList.Contains("accent"));
        IElement button = cut.Find(".person-panel button.surname-rename");
        Assert.Equal("button", button.GetAttribute("type"));
        Assert.Equal("Rename to Anna Schmidt", button.TextContent);
        Assert.Empty(cut.FindAll(".person-panel button.surname-merge"));
        IElement[] children = cut.Find(".person-panel").Children.ToArray();
        Assert.True(children[0].ClassList.Contains("surname-move"));
        Assert.True(children[1].ClassList.Contains("surname-rename"));
        Assert.Contains(cut.FindAll(".person-panel h2"), h => h.TextContent == "Mentioned in");
    }

    // 694 AC-2: no offer on people/Anna Schmidt or on people/A, B, C.
    [Theory]
    [InlineData("people/Anna Schmidt")]
    [InlineData("people/A, B, C")]
    public async Task Move_OtherTitles_NoOffer(string page)
    {
        data.WriteNote("people", "# people\n");
        data.WriteFile(Path.Combine("people", page["people/".Length..] + ".md"), "text\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await OpenPersonAsync(cut, js, page);

        Assert.Empty(cut.FindAll(".person-panel .surname-move"));
        Assert.Empty(cut.FindAll(".person-panel .surname-rename"));
        Assert.Empty(cut.FindAll(".person-panel .surname-merge"));
    }

    // 694 AC-2: a sensitive people/Schmidt, Anna gets no offer; the same page not sensitive does.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Move_Sensitive_NoOffer(bool sensitive)
    {
        WriteSurnamePage();
        await data.RefreshAsync();

        IRenderedComponent<PersonPanel> cut = data.Bunit.Render<PersonPanel>(p => p
            .Add(c => c.Person, "Schmidt, Anna")
            .Add(c => c.Note, SurnamePage)
            .Add(c => c.Sensitive, sensitive));

        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup, StringComparison.Ordinal), Wait);
        Assert.Equal(sensitive ? 0 : 1, cut.FindAll("p.surname-move").Count);
        Assert.Equal(sensitive ? 0 : 1, cut.FindAll("button.surname-rename").Count);
    }

    // 694 AC-3: Rename asks first with the rename question; Cancel writes nothing.
    [Fact]
    public async Task Move_Rename_AsksFirst_CancelWritesNothing()
    {
        WriteSurnamePage();
        data.WriteNote("Plan", "see [[people/Schmidt, Anna]]\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await OpenPersonAsync(cut, js, SurnamePage);
        int count = await data.State!.LinkUpdateCount(NoteReference.Stored(SurnamePage), "Anna Schmidt");
        Assert.Equal(1, count);
        SortedDictionary<string, string> before = Files();

        await StaleClick.ClickAsync(cut, ".person-panel button.surname-rename");

        cut.WaitForAssertion(() => Assert.Equal(
            DesktopActions.RenameQuestion(SurnamePage, "people/Anna Schmidt", count),
            cut.Find(".person-panel [role=dialog] .question").TextContent), Wait);
        Assert.Equal("Rename", cut.Find(".person-panel [role=dialog] button.confirm").TextContent);

        await StaleClick.ClickAsync(cut, ".person-panel [role=dialog] button.cancel");

        Assert.Empty(cut.FindAll(".person-panel [role=dialog]"));
        Assert.Single(cut.FindAll(".person-panel p.surname-move"));
        Assert.Equal(before, Files());
    }

    // 694 AC-3: Confirm renames the page, updates the link, shows the accent result and opens the renamed page, which
    // has no offer.
    [Fact]
    public async Task Move_Rename_Confirm_RenamesAndOpens()
    {
        WriteSurnamePage();
        data.WriteNote("Plan", "see [[people/Schmidt, Anna]]\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await OpenPersonAsync(cut, js, SurnamePage);

        await StaleClick.ClickAsync(cut, ".person-panel button.surname-rename");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".person-panel [role=dialog]")), Wait);
        await StaleClick.ClickAsync(cut, ".person-panel [role=dialog] button.confirm");

        cut.WaitForAssertion(() => Assert.Equal("people/Anna Schmidt", cut.Find("h2.note-title").GetAttribute("title")), Wait);
        await data.State!.ReloadsSettled().WaitAsync(Wait);
        cut.WaitForAssertion(
            () => Assert.DoesNotContain("Loading…", cut.Find(".person-panel").TextContent, StringComparison.Ordinal), Wait);
        Assert.Equal("old text\n", File.ReadAllText(Path.Combine(data.Root, "people", "Anna Schmidt.md")));
        Assert.False(File.Exists(Path.Combine(data.Root, "people", "Schmidt, Anna.md")));
        Assert.Equal("see [[people/Anna Schmidt]]\n", File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
        IElement status = cut.Find(".main-status");
        Assert.StartsWith("Renamed to ", status.TextContent, StringComparison.Ordinal);
        Assert.True(status.ClassList.Contains("accent"));
        Assert.Empty(cut.FindAll(".person-panel p.surname-move"));
        Assert.Empty(cut.FindAll(".person-panel [role=dialog]"));
    }

    // Job 947 AC-3, AC-8: a note gains a link to the page between the rename question and Confirm: nothing is renamed,
    // the red status line says why, a new question with the new count has the focus on Cancel and Main hears of no
    // move; with again a second change asks once more, and confirming the latest question renames and updates every
    // link.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Move_Rename_LinksChangedBeforeConfirm_AsksAgainThenRenames(bool again)
    {
        WriteSurnamePage();
        data.WriteNote("Plan", "see [[people/Schmidt, Anna]]\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await OpenPersonAsync(cut, js, SurnamePage);
        await StaleClick.ClickAsync(cut, ".person-panel button.surname-rename");
        cut.WaitForAssertion(
            () => Assert.Equal(
                "Rename people/Schmidt, Anna to people/Anna Schmidt? Links in 1 note will be updated.",
                cut.Find(".person-panel [role=dialog] .question").TextContent),
            Wait);
        string firstCancel = ElementRefs.Id<ConfirmDialog, Main>(cut, "cancelButton");

        data.WriteNote("Other", "and [[people/Schmidt, Anna]]\n");
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName);
        await StaleClick.ClickAsync(cut, ".person-panel [role=dialog] button.confirm");

        cut.WaitForAssertion(
            () => Assert.Equal(DesktopActions.LinksChangedText, cut.Find(".main-status").TextContent), Wait);
        cut.WaitForAssertion(
            () => Assert.Equal(
                "Rename people/Schmidt, Anna to people/Anna Schmidt? Links in 2 notes will be updated.",
                cut.Find(".person-panel [role=dialog] .question").TextContent),
            Wait);
        Assert.Equal("The links changed since the question. Nothing was renamed.", cut.Find(".main-status").TextContent);
        Assert.True(cut.Find(".main-status").ClassList.Contains("red"));
        string secondCancel = ElementRefs.Id<ConfirmDialog, Main>(cut, "cancelButton");
        Assert.NotEqual(firstCancel, secondCancel);
        AssertCancelFocused(cut, secondCancel);
        Assert.Equal(before, FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName));
        Assert.Equal(SurnamePage, cut.Find("h2.note-title").GetAttribute("title"));

        int links = 2;
        if (again)
        {
            data.WriteNote("Third", "also [[people/Schmidt, Anna]]\n");
            await StaleClick.ClickAsync(cut, ".person-panel [role=dialog] button.confirm");
            cut.WaitForAssertion(
                () => Assert.Equal(
                    "Rename people/Schmidt, Anna to people/Anna Schmidt? Links in 3 notes will be updated.",
                    cut.Find(".person-panel [role=dialog] .question").TextContent),
                Wait);
            string thirdCancel = ElementRefs.Id<ConfirmDialog, Main>(cut, "cancelButton");
            Assert.NotEqual(secondCancel, thirdCancel);
            AssertCancelFocused(cut, thirdCancel);
            Assert.True(File.Exists(Path.Combine(data.Root, "people", "Schmidt, Anna.md")));
            links = 3;
        }

        await StaleClick.ClickAsync(cut, ".person-panel [role=dialog] button.confirm");

        cut.WaitForAssertion(() => Assert.Equal("people/Anna Schmidt", cut.Find("h2.note-title").GetAttribute("title")), Wait);
        await data.State!.ReloadsSettled().WaitAsync(Wait);
        Assert.Equal($"Renamed to people/Anna Schmidt. Updated links in {links} notes.", cut.Find(".main-status").TextContent);
        Assert.Equal("see [[people/Anna Schmidt]]\n", File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
        Assert.Equal("and [[people/Anna Schmidt]]\n", File.ReadAllText(Path.Combine(data.Root, "Other.md")));
        Assert.False(File.Exists(Path.Combine(data.Root, "people", "Schmidt, Anna.md")));
        Assert.Empty(cut.FindAll(".person-panel [role=dialog]"));
    }

    // Job 947 AC-8: Cancel on a rename question asked again writes nothing and keeps the page.
    [Fact]
    public async Task Move_Rename_LinksChanged_CancelReAsk_WritesNothing()
    {
        WriteSurnamePage();
        data.WriteNote("Plan", "see [[people/Schmidt, Anna]]\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await OpenPersonAsync(cut, js, SurnamePage);
        await StaleClick.ClickAsync(cut, ".person-panel button.surname-rename");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".person-panel [role=dialog]")), Wait);
        data.WriteNote("Other", "and [[people/Schmidt, Anna]]\n");
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName);
        await StaleClick.ClickAsync(cut, ".person-panel [role=dialog] button.confirm");
        cut.WaitForAssertion(
            () => Assert.Contains("Links in 2 notes", cut.Find(".person-panel [role=dialog] .question").TextContent, StringComparison.Ordinal),
            Wait);

        await StaleClick.ClickAsync(cut, ".person-panel [role=dialog] button.cancel");

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".person-panel [role=dialog]")), Wait);
        Assert.Equal(SurnamePage, cut.Find("h2.note-title").GetAttribute("title"));
        Assert.Equal(before, FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName));
    }

    // Waits until the element with the given ElementReference id was given the focus.
    private void AssertCancelFocused(IRenderedComponent<Main> cut, string id) =>
        cut.WaitForAssertion(
            () => Assert.Contains(
                data.JsCalls().Where(i => i.Identifier == "Blazor._internal.domWrapper.focus"),
                i => i.Arguments[0] is ElementReference r && r.Id == id),
            Wait);

    // 694 AC-4: with people/anna schmidt there the button merges into it: the merge question, then the merged text,
    // the source gone and the target shown.
    [Fact]
    public async Task Move_Merge_AsksAndMergesIntoExistingPage()
    {
        WriteSurnamePage();
        data.WriteFile(Path.Combine("people", "anna schmidt.md"), "target\n");
        data.WriteNote("Plan", "see [[people/Schmidt, Anna]]\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await OpenPersonAsync(cut, js, SurnamePage);
        int count = await data.State!.MergeLinkCount("people/anna schmidt", SurnamePage);
        Assert.Equal(1, count);

        IElement button = cut.Find(".person-panel button.surname-merge");
        Assert.Equal("button", button.GetAttribute("type"));
        Assert.Equal("Merge into anna schmidt", button.TextContent);
        Assert.Empty(cut.FindAll(".person-panel button.surname-rename"));

        await StaleClick.ClickAsync(cut, ".person-panel button.surname-merge");
        cut.WaitForAssertion(() => Assert.Equal(
            DesktopActions.MergeQuestion(SurnamePage, "people/anna schmidt", count),
            cut.Find(".person-panel [role=dialog] .question").TextContent), Wait);
        Assert.Equal("Merge", cut.Find(".person-panel [role=dialog] button.confirm").TextContent);
        await StaleClick.ClickAsync(cut, ".person-panel [role=dialog] button.confirm");

        cut.WaitForAssertion(() => Assert.Equal("people/anna schmidt", cut.Find("h2.note-title").GetAttribute("title")), Wait);
        await data.State.ReloadsSettled().WaitAsync(Wait);
        Assert.Equal("target\n\nold text\n", File.ReadAllText(Path.Combine(data.Root, "people", "anna schmidt.md")));
        Assert.False(File.Exists(Path.Combine(data.Root, "people", "Schmidt, Anna.md")));
        Assert.True(cut.Find(".main-status").ClassList.Contains("accent"));
    }

    // 694 AC-5: unsaved changes on the open page show the red "Save … first." and no dialog; nothing is written.
    [Fact]
    public async Task Move_Unsaved_SaveFirst()
    {
        WriteSurnamePage();
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await OpenPersonAsync(cut, js, SurnamePage);
        js.Edit("changed\n");
        SortedDictionary<string, string> before = Files();

        await StaleClick.ClickAsync(cut, ".person-panel button.surname-rename");

        cut.WaitForAssertion(() => Assert.Equal("Save people/Schmidt, Anna first.", cut.Find(".main-status").TextContent), Wait);
        Assert.True(cut.Find(".main-status").ClassList.Contains("red"));
        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Equal(before, Files());
    }

    // 694 AC-6: a refused merge (the source has a subpage) shows the red refusal, closes the dialog and changes nothing;
    // the offer stays.
    [Fact]
    public async Task Move_MergeRefused_RedAndUnchanged()
    {
        WriteSurnamePage();
        data.WriteFile(Path.Combine("people", "Anna Schmidt.md"), "target\n");
        data.WriteFile(Path.Combine("people", "Schmidt, Anna", "old.md"), "sub\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await OpenPersonAsync(cut, js, SurnamePage);
        SortedDictionary<string, string> before = Files();

        await StaleClick.ClickAsync(cut, ".person-panel button.surname-merge");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".person-panel [role=dialog]")), Wait);
        await StaleClick.ClickAsync(cut, ".person-panel [role=dialog] button.confirm");

        cut.WaitForAssertion(() => Assert.True(cut.Find(".main-status").ClassList.Contains("red")), Wait);
        await data.State!.ReloadsSettled().WaitAsync(Wait);
        Assert.Equal("people/Schmidt, Anna has subpages, so it can't be merged. Nothing was merged.", cut.Find(".main-status").TextContent);
        Assert.Empty(cut.FindAll(".person-panel [role=dialog]"));
        Assert.Equal(SurnamePage, cut.Find("h2.note-title").GetAttribute("title"));
        Assert.Single(cut.FindAll(".person-panel p.surname-move"));
        Assert.Equal(before, Files());
    }

    // 1073 AC-1, AC-2, AC-3, AC-6: in Waiting for, only the row dated before today says Overdue before its date.
    [Fact]
    public async Task Overdue_Waiting_OnlyRowBeforeToday()
    {
        AddYesterdayTodayTomorrow("waiting: @[Anna] ");

        IRenderedComponent<PersonPanel> cut = await RenderSections("Waiting for");

        Assert.Equal(["2026-10-28|late", "2026-10-29|now", "2026-10-30|next"], TodoRows(cut, "waiting-todos"));
        AssertOnlyFirstRowOverdue(cut, "waiting-todos", 3);
    }

    // 1073 AC-1, AC-2, AC-3, AC-6: the same in Open todos.
    [Fact]
    public async Task Overdue_OpenTodos_OnlyRowBeforeToday()
    {
        AddYesterdayTodayTomorrow("@[Anna] ");

        IRenderedComponent<PersonPanel> cut = await RenderSections("Open todos");

        Assert.Equal(
            ["2026-10-28|@[Anna] late", "2026-10-29|@[Anna] now", "2026-10-30|@[Anna] next"],
            TodoRows(cut, "open-todos"));
        AssertOnlyFirstRowOverdue(cut, "open-todos", 3);
    }

    // 1073 AC-1, AC-2, AC-3, AC-6: the same in Todos in notes, where an undated row has no mark either.
    [Fact]
    public async Task Overdue_NoteTodos_OnlyRowBeforeToday()
    {
        data.WriteNote(
            "Meet",
            "- GLATER undated @[Anna]\n- GLATER next @[Anna] due:2026-10-30\n- GLATER now @[Anna] due:2026-10-29\n"
                + "- GLATER late @[Anna] due:2026-10-28\n");

        IRenderedComponent<PersonPanel> cut = await RenderSections("Mentioned in", "Todos in notes");

        Assert.Equal(
            [
                "2026-10-28|late @[Anna]|Meet",
                "2026-10-29|now @[Anna]|Meet",
                "2026-10-30|next @[Anna]|Meet",
                "|undated @[Anna]|Meet",
            ],
            NoteTodoRows(cut));
        AssertOnlyFirstRowOverdue(cut, "note-todos", 4);
    }

    // 1073 AC-4: a done todo never says Overdue, though its due and done dates are before today.
    [Fact]
    public async Task Overdue_DoneTodo_NoMark()
    {
        data.AddTodo("Thank @[Anna]", DesktopFixture.Today.AddDays(-4));
        await data.RefreshAsync();
        CompleteTodo("Thank @[Anna]", 26);

        IRenderedComponent<PersonPanel> cut = await RenderSections("Done todos");

        Assert.Equal(["2026-10-26|Thank @[Anna]"], TodoRows(cut, "done-todos"));
        Assert.Empty(cut.FindAll(".overdue-label"));
    }

    // 1073 AC-5: a row due today gets the mark when the day changes while the page is open.
    [Fact]
    public async Task Overdue_DayChanges_RowGetsMark()
    {
        data.AddTodo("Ask @[Anna]", DesktopFixture.Today);
        IRenderedComponent<PersonPanel> cut = await RenderSections("Open todos");
        Assert.Empty(cut.FindAll(".overdue-label"));

        data.Day = DesktopFixture.Today.AddDays(1);
        await data.State!.Refresh();

        cut.WaitForAssertion(() => AssertOnlyFirstRowOverdue(cut, "open-todos", 1), Wait);
        Assert.Equal(["2026-10-29|Ask @[Anna]"], TodoRows(cut, "open-todos"));
    }

    // 1073: three todos due tomorrow, yesterday and today, added out of due order.
    private void AddYesterdayTodayTomorrow(string start)
    {
        data.AddTodo(start + "next", DesktopFixture.Today.AddDays(1));
        data.AddTodo(start + "late", DesktopFixture.Today.AddDays(-1));
        data.AddTodo(start + "now", DesktopFixture.Today);
    }

    // 1073: Anna's page once it has loaded and shows exactly these sections.
    private async Task<IRenderedComponent<PersonPanel>> RenderSections(params string[] headings)
    {
        await data.RefreshAsync();
        IRenderedComponent<PersonPanel> cut = Render("Anna");
        cut.WaitForAssertion(
            () =>
            {
                Assert.DoesNotContain("Loading…", cut.Markup, StringComparison.Ordinal);
                Assert.Equal(headings, cut.FindAll("h2").Select(h => h.TextContent).ToArray());
            },
            Wait);
        return cut;
    }

    // 1073: the list's first row has one label, plain text for screen readers with a space between it and the date;
    // the other rows have none.
    private static void AssertOnlyFirstRowOverdue(IRenderedComponent<PersonPanel> cut, string list, int count)
    {
        IElement[] rows = cut.FindAll($"ul.{list} > li").ToArray();
        Assert.Equal(count, rows.Length);
        IElement label = Assert.Single(rows[0].QuerySelectorAll(".overdue-label"));
        Assert.Equal("Overdue", label.TextContent);
        Assert.Equal(["class"], label.Attributes.Select(a => a.Name).ToArray());
        Assert.True(label.NextElementSibling!.ClassList.Contains("date"));
        Assert.True(label.NextElementSibling.ClassList.Contains("grey"));
        Assert.Matches(@"^\s*Overdue\s+\d{4}-\d{2}-\d{2}", rows[0].TextContent);
        Assert.All(rows.Skip(1), r => Assert.Empty(r.QuerySelectorAll(".overdue-label")));
    }

    private const string SurnamePage = "people/Schmidt, Anna";

    private void WriteSurnamePage()
    {
        data.WriteNote("people", "# people\n");
        data.WriteFile(Path.Combine("people", "Schmidt, Anna.md"), "old text\n");
    }

    // Opens a person page in Main and waits until the editor is ready and the person and links panels have loaded.
    private static async Task OpenPersonAsync(IRenderedComponent<Main> cut, EditorJs js, string name)
    {
        int mounts = js.Calls("ContextEditor.mount").Count;
        await NoteOpener.OpenAsync(cut, name);
        cut.WaitForAssertion(() => Assert.Equal(mounts + 1, js.Calls("ContextEditor.mount").Count), Wait);
        cut.WaitForAssertion(() => Assert.True(cut.FindComponent<NoteEditor>().Instance.IsReady), Wait);
        cut.WaitForAssertion(() =>
        {
            Assert.Equal(name, cut.Find("h2.note-title").GetAttribute("title"));
            Assert.DoesNotContain("Loading…", cut.Find(".person-panel").TextContent, StringComparison.Ordinal);
            Assert.DoesNotContain("Loading…", cut.Find(".links-panel").TextContent, StringComparison.Ordinal);
        }, Wait);
    }

    private SortedDictionary<string, string> Files() => FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName);
}
