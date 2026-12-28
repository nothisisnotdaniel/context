using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace Context.Tests;

// Job 331: the Todos page, every open global todo grouped by due date.
public sealed class AllTodosPanelTests : IDisposable
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);

    private readonly DesktopFixture data = new();

    private readonly List<string> opened = [];

    private readonly List<(string Title, DateOnly Day)> meetings = [];

    private readonly List<string> people = [];

    private int closed;

    private IRenderedComponent<StatusBarView>? bar;

    // 455: feedback goes to the status bar, which Main renders; tests render the bar next to the panel.
    private IRenderedComponent<StatusBarView> Bar => bar ??= data.Bunit.Render<StatusBarView>();

    public void Dispose() => data.Dispose();

    // AC-2: the page's root, heading and close button.
    [Fact]
    public async Task Render_PageBar_HeadingAndClose()
    {
        IRenderedComponent<AllTodosPanel> cut = await Render();

        IElement page = cut.Find("section.page.all-todos-panel");
        Assert.Equal("Todos", page.GetAttribute("aria-label"));
        Assert.Equal("Todos", cut.Find(".panel-bar h2").TextContent);
        Assert.Equal("close", cut.Find(".panel-bar").LastElementChild!.ClassName);

        await StaleClick.ClickAsync(cut, ".panel-bar button.close");

        Assert.Equal(1, closed);
    }

    // AC-3, AC-4: groups in order, rows in Merge order with date classes, time and repeat; note checkboxes, carried
    // lines and done todos never show.
    [Fact]
    public async Task Render_GroupsRowsAndDateClasses()
    {
        data.AddTodo("Old", DesktopFixture.Today.AddDays(-2));
        data.AddTodo("Now", DesktopFixture.Today);
        data.AddTodo("Soon", DesktopFixture.Today.AddDays(5));
        data.AddTodo("Stretch", DesktopFixture.Today, TodoRepeat.Daily, new TimeOnly(8, 30));
        data.AddTodo("waiting: @[Anna] slides", DesktopFixture.Today.AddDays(1));
        WriteNoteInPast("Meeting", "- GLATER a due:2026-10-28\n- GLATER b\n- LATER local\n- [>] carry\n- GDONE done\n");

        IRenderedComponent<AllTodosPanel> cut = await Render();

        Assert.Equal(
            ["Overdue", "Today", "Upcoming", "No due date"],
            cut.FindAll(".all-todos-panel section h3").Select(h => h.TextContent).ToArray());
        Assert.Equal(
            [
                ["2026-10-27 Old", "2026-10-28 a"],
                ["2026-10-29 Now", "2026-10-29 08:30 Stretch"],
                ["2026-10-30 waiting: @[Anna] slides", "2026-11-03 Soon"],
                ["b"],
            ],
            cut.FindAll(".all-todos-panel section").Select(s => s.QuerySelectorAll("ul.all-todos-list li.todo").Select(Line).ToArray()).ToArray());
        IReadOnlyList<IElement> rows = cut.FindAll("li.todo");
        Assert.Equal(
            ["overdue", "overdue", "today", "today", "later", "later", "none"],
            rows.Select(r => r.QuerySelector(".date")?.ClassList.Single(c => c != "date") ?? "none").ToArray());
        Assert.All(rows, r => Assert.Single(r.QuerySelectorAll("input[type=checkbox].done")));
        Assert.Equal("every day", rows[3].QuerySelector("span.repeat")!.TextContent);
        Assert.Equal("Old", rows[0].QuerySelector(".text")!.GetAttribute("title"));
        string markup = cut.Markup;
        Assert.DoesNotContain("local", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("carry", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("done", cut.Find(".all-todos-panel").TextContent, StringComparison.Ordinal);
        Assert.Empty(cut.FindAll("p.grey"));
    }

    // AC-3: a group without rows is not rendered.
    [Fact]
    public async Task Render_OnlyToday_OneGroup()
    {
        data.AddTodo("Now", DesktopFixture.Today);

        IRenderedComponent<AllTodosPanel> cut = await Render();

        Assert.Equal(["Today"], cut.FindAll("section h3").Select(h => h.TextContent).ToArray());
        Assert.Single(cut.FindAll("ul.all-todos-list"));
    }

    // AC-4: a mention is a button that calls OnPerson and leaves the box unticked; hostile text stays text.
    [Fact]
    public async Task Mention_RaisesOnPerson_BoxStaysUnticked()
    {
        WriteNoteInPast("Meeting", "- GLATER call @[Anna]  <img src=x> today\n");
        IRenderedComponent<AllTodosPanel> cut = await Render();

        IElement mention = cut.Find("li.todo button.mention");
        Assert.Equal("button", mention.GetAttribute("type"));
        await StaleClick.FireAsync(cut, () => cut.Find("li.todo button.mention"), e => e.ClickAsync(new MouseEventArgs()));

        Assert.Equal(["Anna"], people);
        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.False(cut.Find("li.todo input.done").HasAttribute("checked"));
        Assert.Empty(cut.FindAll("img"));
    }

    // AC-5: a note todo's note button calls OnOpen with the note's full name; no box ticks.
    [Fact]
    public async Task NoteButton_RaisesOnOpen()
    {
        WriteNoteInPast("Meeting", "- GLATER call Anna\n");
        data.AddTodo("Stored", DesktopFixture.Today);
        IRenderedComponent<AllTodosPanel> cut = await Render();

        IElement button = cut.Find("button.todo-note");
        Assert.Equal("Meeting", button.TextContent);
        Assert.Equal("Meeting", button.GetAttribute("title"));
        Assert.Equal("button", button.GetAttribute("type"));
        Assert.Single(cut.FindAll("button.todo-note"));
        Assert.Empty(cut.FindAll("button.todo-meeting"));
        await StaleClick.FireAsync(cut, () => cut.Find("button.todo-note"), e => e.ClickAsync(new MouseEventArgs()));

        Assert.Equal(["Meeting"], opened);
        Assert.Empty(cut.FindAll("[role=dialog]"));
    }

    // AC-5: a tied todo's meeting button calls OnMeeting with its title and day; a removed occurrence adds the hint.
    [Fact]
    public async Task MeetingButton_RaisesOnMeeting_HintForMovedMeeting()
    {
        data.WriteCalendar("meetings.ics", DesktopFixture.Calendar(MeetingCalendar.Sync("EXDATE:20261105T110000")));
        TodoStore store = MeetingCalendar.Store(data);
        store.Add("Untied", DesktopFixture.Today);
        store.Add("Bring budget", DesktopFixture.Today, null, null, MeetingCalendar.SyncLink());
        store.Add("Ask about Q4", DesktopFixture.Today.AddDays(2), null, null, MeetingCalendar.SyncLink(1));

        IRenderedComponent<AllTodosPanel> cut = await Render();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".meeting-hint")), Wait);

        IReadOnlyList<IElement> rows = cut.FindAll("li.todo");
        Assert.Null(rows[0].QuerySelector(".todo-meeting"));
        IElement meeting = rows[1].QuerySelector("button.todo-meeting")!;
        Assert.Equal("Sync", meeting.TextContent);
        Assert.Equal("Sync", meeting.GetAttribute("title"));
        Assert.Null(rows[1].QuerySelector(".meeting-hint"));
        IElement hint = rows[2].QuerySelector(".meeting-hint")!;
        Assert.Equal("Meeting cancelled or moved", hint.TextContent);
        Assert.Contains("grey", hint.ClassList);

        await StaleClick.FireAsync(cut, () => cut.FindAll("li.todo")[2].QuerySelector("button.todo-meeting")!, e => e.ClickAsync(new MouseEventArgs()));

        Assert.Equal([("Sync", new DateOnly(2026, 11, 5))], meetings);
        Assert.Empty(cut.FindAll("[role=dialog]"));
    }

    // AC-6, 1077 AC-6: one tick on a stored todo marks it done and the row leaves the list.
    [Fact]
    public async Task Tick_Stored_DoneAndRowGone()
    {
        data.AddTodo("Stored", DesktopFixture.Today);
        data.AddTodo("Other", DesktopFixture.Today.AddDays(1));
        IRenderedComponent<AllTodosPanel> cut = await Render();

        await StaleClick.FireAsync(cut, () => Box(cut, 0), e => e.ChangeAsync(new ChangeEventArgs { Value = true }));

        Bar.WaitForAssertion(() =>
        {
            IElement result = Bar.Find(".main-status");
            Assert.Equal("Done: Stored", result.TextContent);
            Assert.Contains("accent", result.ClassList);
            Assert.Equal("status", result.GetAttribute("role"));
        }, Wait);
        cut.WaitForAssertion(() =>
        {
            Assert.Equal(["Other"], cut.FindAll("li.todo .text").Select(t => t.TextContent).ToArray());
        }, Wait);
        Assert.Equal(["Other"], data.Todos!.List().Select(t => t.Text).ToArray());
        Assert.Equal(["Stored"], data.Todos.ListDone().Select(t => t.Text).ToArray());
    }

    // AC-6, 1077 AC-6: one tick on a note todo turns its line into GDONE.
    [Fact]
    public async Task Tick_NoteTodo_WritesX()
    {
        WriteNoteInPast("Meeting", "- GLATER call Anna\n");
        IRenderedComponent<AllTodosPanel> cut = await Render();

        await StaleClick.FireAsync(cut, () => Box(cut, 0), e => e.ChangeAsync(new ChangeEventArgs { Value = true }));

        Bar.WaitForAssertion(() =>
        {
            Assert.Equal("Done: call Anna", data.StatusBar.Text);
        }, Wait);
        cut.WaitForAssertion(() =>
        {
            Assert.Empty(cut.FindAll("li.todo"));
        }, Wait);
        Assert.Equal("- GDONE call Anna\n", File.ReadAllText(Path.Combine(data.Root, "Meeting.md")));
    }

    // AC-6: a recurring todo names its next due date.
    [Fact]
    public async Task Tick_Recurring_NextDue()
    {
        data.AddTodo("Stretch", DesktopFixture.Today.AddDays(-3), TodoRepeat.Daily);
        IRenderedComponent<AllTodosPanel> cut = await Render();

        await StaleClick.FireAsync(cut, () => Box(cut, 0), e => e.ChangeAsync(new ChangeEventArgs { Value = true }));

        Bar.WaitForAssertion(() =>
        {
            Assert.Equal("Done: Stretch. Next due 2026-10-30.", data.StatusBar.Text);
        }, Wait);
        cut.WaitForAssertion(() =>
        {
            Assert.Equal(["2026-10-30 Stretch"], cut.FindAll("li.todo").Select(Line).ToArray());
        }, Wait);
    }

    // AC-6: a gone note shows the red refusal text and writes nothing.
    [Fact]
    public async Task Tick_NoteGone_RedText()
    {
        WriteNoteInPast("Meeting", "- GLATER call Anna\n");
        IRenderedComponent<AllTodosPanel> cut = await Render();
        File.Delete(Path.Combine(data.Root, "Meeting.md"));

        await StaleClick.FireAsync(cut, () => Box(cut, 0), e => e.ChangeAsync(new ChangeEventArgs { Value = true }));

        Bar.WaitForAssertion(() =>
        {
            IElement result = Bar.Find(".main-status");
            Assert.Equal("Meeting no longer exists. Nothing was done.", result.TextContent);
            Assert.Contains("red", result.ClassList);
        }, Wait);
    }

    // AC-6: a done log that can't be written shows the red DoneLogLeftText.
    [Fact]
    public async Task Tick_DoneLogLeft_RedText()
    {
        data.AddTodo("Send report", DesktopFixture.Today);
        data.WriteNote("done", "# done\n");
        IRenderedComponent<AllTodosPanel> cut = await Render();
        int calls = 0;
        data.Actions!.BeforeDoneLogSave = () =>
        {
            calls++;
            File.AppendAllText(Path.Combine(data.Root, "done.md"), $"- theirs {calls}\n");
        };

        await StaleClick.FireAsync(cut, () => Box(cut, 0), e => e.ChangeAsync(new ChangeEventArgs { Value = true }));

        Bar.WaitForAssertion(() =>
        {
            IElement result = Bar.Find(".main-status");
            Assert.Equal(DesktopActions.DoneLogLeftText, result.TextContent);
            Assert.Contains("red", result.ClassList);
        }, Wait);
    }

    // AC-7: empty and readable: only the grey line, no list.
    [Fact]
    public async Task Render_Empty_GreyLine()
    {
        IRenderedComponent<AllTodosPanel> cut = await Render();

        IElement line = cut.Find("p.grey");
        Assert.Equal("No open todos. Add one in the todo list or type - GLATER in a note.", line.TextContent);
        Assert.Equal("status", line.GetAttribute("role"));
        Assert.Empty(cut.FindAll("ul"));
        Assert.Empty(cut.FindAll("p.red"));
    }

    // AC-7: a bad todos.json shows its red line next to the note rows.
    [Fact]
    public async Task Render_BadTodosJson_RedLine_NoteRowsStay()
    {
        WriteNoteInPast("Meeting", "- GLATER call Anna\n");
        data.WriteFile(TodoStore.FileName, "[ {");

        IRenderedComponent<AllTodosPanel> cut = await Render();

        Assert.Equal("Can't read todos.json", cut.Find("p.red").TextContent);
        Assert.Equal(["call Anna"], cut.FindAll("li.todo .text").Select(t => t.TextContent).ToArray());
        Assert.DoesNotContain("No open todos", cut.Markup, StringComparison.Ordinal);
    }

    // AC-7: a bad context.db shows the red note-todos line; stored rows stay; with nothing else no empty line.
    [Fact]
    public async Task Render_BadDb_RedLine_StoredRowsStay()
    {
        WriteNoteInPast("Meeting", "- GLATER call Anna\n");
        data.AddTodo("Stored", DesktopFixture.Today);
        data.WriteFile(TagIndex.FileName, "not a database at all, not at all, really not");

        IRenderedComponent<AllTodosPanel> cut = await Render();

        Assert.Equal("Can't read the note todos.", cut.Find("p.red").TextContent);
        Assert.Equal(["Stored"], cut.FindAll("li.todo .text").Select(t => t.TextContent).ToArray());
        Assert.DoesNotContain("No open todos", cut.Markup, StringComparison.Ordinal);
    }

    // AC-8: a todo added elsewhere appears without reopening the page.
    [Fact]
    public async Task StateChanged_AddedTodoAppears()
    {
        data.AddTodo("First", DesktopFixture.Today);
        IRenderedComponent<AllTodosPanel> cut = await Render();

        ActionResult added = await data.Actions!.AddTodo("Added later", DesktopFixture.Today.AddDays(1), null, null);
        Assert.Equal(ActionKind.Done, added.Kind);

        cut.WaitForAssertion(
            () => Assert.Contains("Added later", cut.Find(".all-todos-panel").TextContent, StringComparison.Ordinal), Wait);
        Assert.Equal(["Today", "Upcoming"], cut.FindAll("section h3").Select(h => h.TextContent).ToArray());
    }

    private async Task<IRenderedComponent<AllTodosPanel>> Render()
    {
        await data.RefreshAsync();
        IRenderedComponent<AllTodosPanel> cut = data.Bunit.Render<AllTodosPanel>(p => p
            .Add(c => c.OnOpen, (string name) => opened.Add(name))
            .Add(c => c.OnMeeting, ((string Title, DateOnly Day) m) => meetings.Add(m))
            .Add(c => c.OnPerson, (string name) => people.Add(name))
            .Add(c => c.OnClose, () => closed++));
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup, StringComparison.Ordinal), Wait);
        return cut;
    }

    private void WriteNoteInPast(string name, string text)
    {
        data.WriteNote(name, text);
        File.SetLastWriteTimeUtc(Path.Combine(data.Root, name + ".md"), new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc));
    }

    private SortedDictionary<string, string> Files() => FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName);

    private static IElement Box(IRenderedComponent<AllTodosPanel> cut, int index) =>
        cut.FindAll("li.todo input[type=checkbox]")[index];

    // 590: a row as "<date> [<time>] <text>"; the row draws the text first, so the parts are picked in this order.
    private static string Line(IElement item) =>
        string.Join(" ", new[] { ".date", ".time", ".text" }.Select(item.QuerySelector).OfType<IElement>().Select(e => e.TextContent));

    // 590 ----------------------------------------------------------------------------------------

    // An overdue timed todo, a today todo, a later recurring todo, a tied todo whose occurrence is gone, an overdue
    // note todo and an undated note todo.
    private void TwoLineRows()
    {
        data.WriteCalendar("meetings.ics", DesktopFixture.Calendar(MeetingCalendar.Sync("EXDATE:20261105T110000")));
        TodoStore store = MeetingCalendar.Store(data);
        store.Add("Late call", DesktopFixture.Today.AddDays(-2), null, new TimeOnly(9, 30));
        store.Add("Today plain", DesktopFixture.Today);
        store.Add("Stretch", DesktopFixture.Today.AddDays(3), TodoRepeat.Daily);
        store.Add("Ask about Q4", DesktopFixture.Today.AddDays(7), null, null, MeetingCalendar.SyncLink(1));
        WriteNoteInPast("Meeting", "- GLATER late note due:2026-10-01\n- GLATER undated @[Anna]\n");
    }

    // The tag and first class of each child, for example "span.date".
    private static string[] Parts(IElement parent) =>
        parent.Children.Select(c => c.LocalName + "." + c.ClassList.First()).ToArray();

    private static IElement RowOf(IRenderedComponent<AllTodosPanel> cut, string text) =>
        Assert.Single(cut.FindAll("li.todo"), r => r.QuerySelector(".text")!.TextContent == text);

    // 590 AC-1, AC-2: every row is the checkbox, the hidden tick and a two-line body: the text, then the grey line with
    // Overdue (overdue rows only), the date, time, repeat, meeting button and hint, or the note.
    [Fact]
    public async Task Render_TwoLineRows_ChildOrderAndOverdue()
    {
        TwoLineRows();

        IRenderedComponent<AllTodosPanel> cut = await Render();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("li.todo .meeting-hint")), Wait);

        IReadOnlyList<IElement> rows = cut.FindAll("li.todo");
        Assert.Equal(6, rows.Count);
        foreach (IElement row in rows)
        {
            IElement line = Assert.Single(row.Children);
            Assert.Equal("div.todo-line", line.LocalName + "." + line.ClassName);
            Assert.Equal(["input.done", "span.tick", "span.todo-body"], Parts(line));
            Assert.Equal("checkbox", line.Children[0].GetAttribute("type"));
            Assert.Equal("true", line.Children[1].GetAttribute("aria-hidden"));
            Assert.Equal(string.Empty, line.Children[1].InnerHtml);
            Assert.Equal(["span.text", "span.todo-meta"], Parts(line.Children[2]));
            Assert.Contains("cut", line.Children[2].Children[0].ClassList);
        }

        Dictionary<string, string[]> meta = new()
        {
            ["Late call"] = ["span.overdue-label", "span.date", "span.time"],
            ["Today plain"] = ["span.date"],
            ["Stretch"] = ["span.date", "span.repeat"],
            ["Ask about Q4"] = ["span.date", "button.todo-meeting", "span.meeting-hint"],
            ["late note"] = ["span.overdue-label", "span.date", "button.todo-note"],
            ["undated @[Anna]"] = ["button.todo-note"],
        };
        foreach ((string text, string[] parts) in meta)
        {
            Assert.Equal(parts, Parts(RowOf(cut, text).QuerySelector(".todo-meta")!));
        }

        Assert.Equal(["Overdue", "Overdue"], cut.FindAll(".todo-meta > .overdue-label").Select(l => l.TextContent).ToArray());
        Assert.Equal(2, cut.Find(".all-todos-group").QuerySelectorAll(".overdue-label").Length);
        Assert.Contains("overdue", RowOf(cut, "Late call").QuerySelector(".date")!.ClassList);
        Assert.Contains("later", RowOf(cut, "Stretch").QuerySelector(".date")!.ClassList);
        Assert.Equal("09:30", RowOf(cut, "Late call").QuerySelector(".todo-meta .time")!.TextContent);
        Assert.Equal("every day", RowOf(cut, "Stretch").QuerySelector(".todo-meta .repeat")!.TextContent);
        Assert.Equal("Sync", RowOf(cut, "Ask about Q4").QuerySelector(".todo-meta button.todo-meeting")!.GetAttribute("title"));
        Assert.Equal(
            "Late call Overdue 2026-10-27 09:30",
            System.Text.RegularExpressions.Regex.Replace(RowOf(cut, "Late call").TextContent, "\\s+", " ").Trim());
    }

    // 590 AC-6, 1089 AC-1: the row has no label, so only the checkbox ticks; ticking the box removes the todo from
    // todos.json at once (1077); the meeting, note and mention buttons on the row open their targets and never tick it.
    [Fact]
    public async Task TwoLineRow_CheckboxStillWorks_ButtonsNeverTick()
    {
        TwoLineRows();
        IRenderedComponent<AllTodosPanel> cut = await Render();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("li.todo .meeting-hint")), Wait);

        Assert.Empty(cut.FindAll("label"));
        Assert.Equal("Today plain", RowOf(cut, "Today plain").QuerySelector("input.done")!.GetAttribute("aria-label"));

        await StaleClick.FireAsync(cut, () => RowOf(cut, "undated @[Anna]").QuerySelector(".todo-meta button.todo-note")!, e => e.ClickAsync(new MouseEventArgs()));
        await StaleClick.FireAsync(cut, () => RowOf(cut, "undated @[Anna]").QuerySelector(".text button.mention")!, e => e.ClickAsync(new MouseEventArgs()));
        await StaleClick.FireAsync(cut, () => RowOf(cut, "Ask about Q4").QuerySelector(".todo-meta button.todo-meeting")!, e => e.ClickAsync(new MouseEventArgs()));
        Assert.Equal(["Meeting"], opened);
        Assert.Equal(["Anna"], people);
        Assert.Equal([("Sync", new DateOnly(2026, 11, 5))], meetings);
        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Empty(cut.FindAll("li.todo input.done[checked]"));

        IElement TodayBox() => RowOf(cut, "Today plain").QuerySelector("input.done")!;
        await StaleClick.FireAsync(cut, TodayBox, e => e.ChangeAsync(new ChangeEventArgs { Value = true }));
        cut.WaitForAssertion(() =>
        {
            Assert.Empty(cut.FindAll("[role=dialog]"));
            Assert.Equal(5, cut.FindAll("li.todo").Count);
        }, Wait);
        Assert.DoesNotContain("Today plain", data.Todos!.List().Select(t => t.Text));
    }

    // 675 AC-7: on the All todos page a note todo's sub-bullets show as the nested tree, outside the row's line; a
    // todo without children has none.
    [Fact]
    public async Task Render_NoteTodoChildren_NestedTreeOutsideLine()
    {
        WriteNoteInPast("Meeting", TodoChildrenAssert.Note);
        WriteNoteInPast("Other", "- GLATER plain\n");

        IRenderedComponent<AllTodosPanel> cut = await Render();
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("li.note-todo").Count), Wait);

        TodoChildrenAssert.Tree(cut.FindAll("li.note-todo").Single(r => r.QuerySelector(".text")!.TextContent == "a"));
        IElement plain = cut.FindAll("li.note-todo").Single(r => r.QuerySelector(".text")!.TextContent == "plain");
        Assert.Empty(plain.QuerySelectorAll("ul.todo-children"));
    }

    // 675 AC-9: a child's control character shows as U+FFFD and markup as literal text; a click on a child opens no
    // done dialog and writes nothing.
    [Fact]
    public async Task NoteTodoChild_HostileText_Encoded_ClickNoDialog()
    {
        WriteNoteInPast("Meeting", "- GLATER a\n  - bell \u0007 <b>bold</b>\n");

        IRenderedComponent<AllTodosPanel> cut = await Render();
        cut.WaitForElement("li.note-todo li.todo-child", Wait);

        Assert.Empty(cut.FindAll("li.todo-child b"));
        Assert.Equal("bell \uFFFD <b>bold</b>", cut.Find(".todo-child-text").TextContent);
        SortedDictionary<string, string> files = Files();

        // No click handler sits on a child or above it, so the click reaches nothing.
        await Assert.ThrowsAsync<MissingEventHandlerException>(
            () => StaleClick.ClickAsync(cut, "li.todo-child"));

        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Equal(files, Files());
    }

    // 1089 ---------------------------------------------------------------------------------------

    private static Task ClickText(IRenderedComponent<AllTodosPanel> cut, string text) =>
        StaleClick.FireAsync(cut, () => RowOf(cut, text).QuerySelector(".text")!, e => e.ClickAsync(new MouseEventArgs()));

    // AC-1, AC-8, AC-9: a click on a row's text, or Enter on its checkbox, opens the details of that todo and ticks and
    // writes nothing; a plain todo, a waiting-for one and a note's one alike.
    [Theory]
    [InlineData("Stored", false)]
    [InlineData("Stored", true)]
    [InlineData("waiting: @[Bob] contract", false)]
    [InlineData("undated", false)]
    [InlineData("undated", true)]
    public async Task Row_OpensDetails_TicksNothing(string text, bool enter)
    {
        data.AddTodo("Stored", DesktopFixture.Today);
        data.AddTodo("waiting: @[Bob] contract", DesktopFixture.Today.AddDays(2));
        WriteNoteInPast("Meeting", "- GLATER undated\n");
        IRenderedComponent<AllTodosPanel> cut = await Render();
        cut.WaitForAssertion(() => Assert.Equal(3, cut.FindAll("li.todo").Count), Wait);
        SortedDictionary<string, string> files = Files();

        if (enter)
        {
            await StaleClick.FireAsync(cut, () => RowOf(cut, text).QuerySelector("input.done")!, e => e.KeyDownAsync(new KeyboardEventArgs { Key = "Enter" }));
        }
        else
        {
            await ClickText(cut, text);
        }

        Assert.Equal(text, cut.Find("[role=dialog] .todo-dialog-text").TextContent);
        Assert.All(cut.FindAll("li.todo input.done"), b => Assert.False(b.HasAttribute("checked"), b.OuterHtml));
        await data.State!.ReloadsSettled().WaitAsync(Wait);
        Assert.Equal(files, Files());
    }

    // Review 1 of 1089: Shift+Tab reaches the rows behind the open details. Enter or a click there opens nothing: the
    // fields, the draft and the save stay with the first todo.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SecondRow_WhileDetailsOpen_Ignored(bool enter)
    {
        data.AddTodo("First", DesktopFixture.Today);
        data.AddTodo("Second", DesktopFixture.Today.AddDays(1));
        IRenderedComponent<AllTodosPanel> cut = await Render();
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("li.todo").Count), Wait);
        await ClickText(cut, "First");
        await StaleClick.InputAsync(cut, "input.todo-dialog-edit", new ChangeEventArgs { Value = "Draft" });

        if (enter)
        {
            await StaleClick.FireAsync(cut, () => RowOf(cut, "Second").QuerySelector("input.done")!, e => e.KeyDownAsync(new KeyboardEventArgs { Key = "Enter" }));
        }
        else
        {
            await ClickText(cut, "Second");
        }

        Assert.Equal("Draft", cut.Find("input.todo-dialog-edit").GetAttribute("value"));

        await StaleClick.ClickAsync(cut, ".todo-dialog button.confirm");

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[role=dialog]")), Wait);
        Assert.Equal(
            [("Draft", DesktopFixture.Today), ("Second", DesktopFixture.Today.AddDays(1))],
            new TodoStore(data.Root).List().Select(t => (t.Text, t.Due)).Order().ToArray());
    }

    // AC-8: Space on the checkbox is left to the browser, which ticks it; it opens nothing.
    [Fact]
    public async Task Space_OnCheckbox_OpensNothing()
    {
        data.AddTodo("Stored", DesktopFixture.Today);
        IRenderedComponent<AllTodosPanel> cut = await Render();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("li.todo")), Wait);

        Assert.Equal("Enter", cut.Find("li.todo input.done").GetAttribute("aria-keyshortcuts"));
        await StaleClick.KeyDownAsync(cut, "li.todo input.done", new KeyboardEventArgs { Key = " " });

        Assert.Empty(cut.FindAll("[role=dialog]"));
    }

    // AC-2, AC-12: a save updates the row at once and closes the details, and the window is told to take the focus.
    [Fact]
    public async Task SaveDetails_UpdatesTheRow()
    {
        data.AddTodo("Stored", DesktopFixture.Today);
        IRenderedComponent<AllTodosPanel> cut = await Render();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("li.todo")), Wait);
        int closed = 0;
        cut.Render(p => p.Add(c => c.OnTicked, () => closed++));
        await ClickText(cut, "Stored");
        await StaleClick.InputAsync(cut, "input.todo-dialog-edit", new ChangeEventArgs { Value = "Changed" });
        await StaleClick.InputAsync(cut, "input.todo-dialog-due", new ChangeEventArgs { Value = "2026-11-05" });

        await StaleClick.ClickAsync(cut, ".todo-dialog button.confirm");

        cut.WaitForAssertion(() =>
        {
            Assert.Empty(cut.FindAll("[role=dialog]"));
            IElement row = Assert.Single(cut.FindAll("li.todo"));
            Assert.Equal(("Changed", "2026-11-05"), (row.QuerySelector(".text")!.TextContent, row.QuerySelector(".date")!.TextContent));
        }, Wait);
        cut.WaitForAssertion(() => Assert.Equal(1, closed), Wait);
    }

    // AC-7: a reload behind the open details keeps what is typed, also when the todo is gone from the list.
    [Fact]
    public async Task Reload_KeepsWhatIsTyped()
    {
        data.AddTodo("Stored", DesktopFixture.Today);
        IRenderedComponent<AllTodosPanel> cut = await Render();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("li.todo")), Wait);
        await ClickText(cut, "Stored");
        await StaleClick.InputAsync(cut, "input.todo-dialog-edit", new ChangeEventArgs { Value = "Draft" });
        TodoStore other = new TodoStore(data.Root);
        other.Complete(other.List().Single());

        await data.State!.Refresh();

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("li.todo")), Wait);
        Assert.Equal("Draft", cut.Find("input.todo-dialog-edit").GetAttribute("value"));
    }

    // AC-5, AC-11: Show in note closes the details and hands over the note and line, not the focus.
    [Fact]
    public async Task ShowInNote_HandsOverNoteAndLine()
    {
        WriteNoteInPast("Meeting", "# Meeting\n\n- GLATER undated\n");
        IRenderedComponent<AllTodosPanel> cut = await Render();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("li.note-todo")), Wait);
        List<(string Note, int Line)> shown = [];
        int closed = 0;
        cut.Render(p => p
            .Add(c => c.OnTicked, () => closed++)
            .Add(c => c.OnShowLine, ((string Note, int Line) target) => shown.Add(target)));
        await ClickText(cut, "undated");

        await StaleClick.ClickAsync(cut, "button.show-in-note");

        Assert.Equal([("Meeting", 3)], shown);
        Assert.Equal(0, closed);
        Assert.Empty(cut.FindAll("[role=dialog]"));
    }
}
