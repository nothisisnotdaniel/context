namespace Context.Tests;

public sealed class WorkItemViewTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 11, 10, 9, 0, 0, DateTimeKind.Utc);
    private static readonly TimeZoneInfo Zone = IcsParserTests.Zone;

    private readonly string parent;
    private readonly string root;
    private readonly FakeHttpHandler http = FakeHttpHandler.Ok("BEGIN:VCALENDAR\r\nEND:VCALENDAR\r\n");
    private readonly FakeCommitLog log = new FakeCommitLog();

    public WorkItemViewTests()
    {
        parent = Path.Combine(Path.GetTempPath(), "context-workitemview-" + Guid.NewGuid().ToString("N"));
        root = Path.Combine(parent, "Context");
        Directory.CreateDirectory(root);
    }

    public void Dispose()
    {
        http.Dispose();
        if (Directory.Exists(parent))
        {
            Directory.Delete(parent, recursive: true);
        }
    }

    private WorkItemView Build(int item = 1234, IReadOnlyList<string>? repositories = null)
    {
        CalendarLink link = new CalendarLink(root);
        link.Set(FakeHttpHandler.Link);
        CalendarFeed feed = new CalendarFeed(root, link, http, () => Now);
        return WorkItemView.Build(
            new TagIndex(root), new NoteStore(root), new TodoStore(root), new CalendarStore(root, Zone), feed,
            repositories ?? [], log, item);
    }

    private void WriteNote(string name, string text)
    {
        string path = Path.Combine([root, .. name.Split('/')]) + ".md";
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private TodoItem AddTodo(string text, int dueDay, int? doneHours = null)
    {
        TodoItem todo = new TodoStore(root, () => Now).Add(text, new DateOnly(2026, 11, dueDay));
        return doneHours is { } hours ? new TodoStore(root, () => Now.AddHours(hours)).Complete(todo)! : todo;
    }

    private void WriteCalendar(string name, string text)
    {
        string folder = Path.Combine(root, CalendarStore.FolderName);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, name), text);
    }

    private static string Calendar(params string[] events) =>
        "BEGIN:VCALENDAR\r\n" + string.Concat(events) + "END:VCALENDAR\r\n";

    private static string Event(string title, string start, string? location = null) =>
        $"BEGIN:VEVENT\r\nSUMMARY:{title}\r\nDTSTART{start}\r\n"
        + (location is null ? string.Empty : "LOCATION:" + location + "\r\n") + "END:VEVENT\r\n";

    // 280 AC-3: every list, in its order.
    [Fact]
    public void Build_NotesTodosPeopleMeetings_InOrder()
    {
        WriteNote("people", "# people");
        WriteNote("people/Anna Schmidt", "# Anna Schmidt\naliases:: AS");
        WriteNote("beta", "#1234 with @[AS]");
        WriteNote("Alpha", "#1234 with @[Anna Schmidt] and @[Bob]");
        WriteNote("gamma", "#12345 @[Carl]");
        WriteNote("items", "# items");
        WriteNote("items/1234", "# 1234\n@[Dora] #1234");
        AddTodo("later #1234 @[Bob]", 20);
        AddTodo("first #1234", 12);
        AddTodo("other #99", 11);
        AddTodo("done #1234 @[as]", 5, doneHours: 1);
        AddTodo("done later #1234", 6, doneHours: 5);
        WriteCalendar("a.ics", Calendar(
            Event("Plan #1234", ":20261105T090000"),
            Event("Review", ":20261108T100000", "Room #1234"),
            Event("Other #12345", ":20261109T100000")));
        File.WriteAllText(
            Path.Combine(root, CalendarFeed.CacheFileName), Calendar(Event("Feed #1234", ":20261101T080000")));

        WorkItemView view = Build();

        Assert.Equal(1234, view.Item);
        Assert.Equal(["Alpha", "beta"], view.Notes);
        Assert.Equal(["first #1234", "later #1234 @[Bob]"], view.OpenTodos.Select(t => t.Text));
        Assert.Equal(["done later #1234", "done #1234 @[as]"], view.DoneTodos.Select(t => t.Text));
        Assert.Equal(new DateOnly(2026, 11, 10), view.DoneDate(view.DoneTodos[0]));
        // Anna: Alpha, beta (alias) and the done todo (alias); Bob: Alpha and a todo.
        Assert.Equal(["Anna Schmidt|3", "Bob|2"], view.People.Select(p => p.Name + "|" + p.Count));
        Assert.Equal(["Review", "Plan #1234", "Feed #1234"], view.Meetings.Select(a => a.Title));
        Assert.Equal(0, http.Requests);
        Assert.False(view.IndexUnreadable);
        Assert.False(view.TodosUnreadable);
        Assert.Equal(nameof(WorkItemView), view.ToString());
    }

    // Job 1115 AC-1, AC-4, AC-10: the moved date of a private series has no CLASS of its own and is no meeting, from a
    // file and from the feed's cache, in either order; public events stay and no file changes.
    [Theory]
    [InlineData("CLASS:PRIVATE", false)]
    [InlineData("CLASS:PRIVATE", true)]
    [InlineData("CLASS:CONFIDENTIAL", false)]
    [InlineData("CLASS:CONFIDENTIAL", true)]
    public void Build_MovedDateOfPrivateSeries_NoMeeting(string classLine, bool movedFirst)
    {
        string series =
            "BEGIN:VEVENT\r\nUID:s\r\nSUMMARY:Secret #1234\r\nDTSTART:20261103T090000\r\nRRULE:FREQ=WEEKLY\r\n"
            + classLine + "\r\nEND:VEVENT\r\n";
        string moved =
            "BEGIN:VEVENT\r\nUID:s\r\nRECURRENCE-ID:20261110T090000\r\nSUMMARY:Moved secret #1234\r\n"
            + "DTSTART:20261110T150000\r\nEND:VEVENT\r\n";
        string both = movedFirst ? moved + series : series + moved;
        WriteCalendar("a.ics", Calendar(both, Event("File #1234", ":20261105T090000")));
        File.WriteAllText(
            Path.Combine(root, CalendarFeed.CacheFileName), Calendar(both, Event("Feed #1234", ":20261106T090000")));
        IReadOnlyList<string> before = NoteAndCalendarFiles.Snapshot(root);

        WorkItemView view = Build();

        Assert.Equal(["Feed #1234", "File #1234"], view.Meetings.Select(a => a.Title));
        Assert.Equal(0, http.Requests);
        Assert.Equal(before, NoteAndCalendarFiles.Snapshot(root));
    }

    // 280 AC-3: a bad context.db sets the flag and still fills todos and meetings.
    [Fact]
    public void Build_BadIndex_StillTodosAndMeetings()
    {
        WriteNote("A", "#1234");
        AddTodo("call @[Bob] about #1234", 12);
        WriteCalendar("a.ics", Calendar(Event("Plan #1234", ":20261105T090000")));
        File.WriteAllText(Path.Combine(root, TagIndex.FileName), "not a database at all, not at all, really not");

        WorkItemView view = Build();

        Assert.True(view.IndexUnreadable);
        Assert.Empty(view.Notes);
        Assert.Equal(["call @[Bob] about #1234"], view.OpenTodos.Select(t => t.Text));
        Assert.Equal(["Bob|1"], view.People.Select(p => p.Name + "|" + p.Count));
        Assert.Equal(["Plan #1234"], view.Meetings.Select(a => a.Title));
    }

    // 280 AC-3: a bad todos.json sets the flag and still fills the rest.
    [Fact]
    public void Build_BadTodos_StillTheRest()
    {
        WriteNote("A", "#1234 @[Anna]");
        File.WriteAllText(Path.Combine(root, "todos.json"), "{ not json");
        WriteCalendar("a.ics", Calendar(Event("Plan #1234", ":20261105T090000")));

        WorkItemView view = Build();

        Assert.True(view.TodosUnreadable);
        Assert.False(view.IndexUnreadable);
        Assert.Empty(view.OpenTodos);
        Assert.Empty(view.DoneTodos);
        Assert.Equal(["A"], view.Notes);
        Assert.Equal(["Anna|1"], view.People.Select(p => p.Name + "|" + p.Count));
        Assert.Equal(["Plan #1234"], view.Meetings.Select(a => a.Title));
    }

    // 280 AC-5: no repositories: NotSetUp, and the log is never called.
    [Fact]
    public void Commits_NoRepositories_NotSetUp_NoCall()
    {
        WorkItemView view = Build();

        Assert.Equal(WorkItemCommitsKind.NotSetUp, view.CommitsKind);
        Assert.Empty(view.Commits);
        Assert.Empty(log.Calls);
    }

    // 280 AC-5: newest first across repositories; a failing repo is listed while the others show.
    [Fact]
    public void Commits_NewestFirst_FailedRepoListed()
    {
        string one = Path.Combine(parent, "one");
        string two = Path.Combine(parent, "two") + Path.DirectorySeparatorChar;
        string bad = Path.Combine(parent, "bad");
        log.Set(one, new LoggedCommit("a1", new DateOnly(2026, 11, 1), "Fix #1234"), new LoggedCommit("a0", new DateOnly(2026, 10, 1), "Start #1234"));
        log.Set(two, new LoggedCommit("b1", new DateOnly(2026, 11, 5), "More #1234"));
        log.Fail(bad);

        WorkItemView view = Build(repositories: [one, bad, two]);

        Assert.Equal(WorkItemCommitsKind.Read, view.CommitsKind);
        Assert.Equal(
            ["two|b1|2026-11-05|More #1234", "one|a1|2026-11-01|Fix #1234", "one|a0|2026-10-01|Start #1234"],
            view.Commits.Select(c => $"{c.Repo}|{c.Hash}|{c.Date:yyyy-MM-dd}|{c.Subject}"));
        Assert.Equal(["bad"], view.FailedRepos);
        Assert.Equal([(one, 1234), (bad, 1234), (two, 1234)], log.Calls);
    }

    // 280 AC-5: a missing git gives GitMissing and no commits.
    [Fact]
    public void Commits_GitMissing()
    {
        log.GitMissing = true;

        WorkItemView view = Build(repositories: [Path.Combine(parent, "one")]);

        Assert.Equal(WorkItemCommitsKind.GitMissing, view.CommitsKind);
        Assert.Empty(view.Commits);
        Assert.Empty(view.FailedRepos);
    }

    // 361 AC-7: archived done todos that mention the item are in DoneTodos after the todos.json ones done later; a bad
    // archive sets ArchiveUnreadable and DoneTodos still lists the todos.json matches.
    [Fact]
    public void Build_ArchivedTodos_InDoneTodos_BadArchiveFlagged()
    {
        TodoItem open = AddTodo("open #1234", 12);
        TodoItem done = AddTodo("done #1234", 5, doneHours: 1);
        Guid archivedId = Guid.NewGuid();
        string archive = Path.Combine(root, TodoStore.ArchiveFileName);
        TodoArchiveFile.Write(
            archive,
            TodoArchiveFile.Entry(archivedId, "old #1234 with @[Anna]", new DateOnly(2026, 8, 1), Now.AddDays(-90), Now.AddDays(-60)),
            TodoArchiveFile.Entry(Guid.NewGuid(), "old #99", new DateOnly(2026, 8, 1), Now.AddDays(-90), Now.AddDays(-60)));

        WorkItemView view = Build();

        Assert.Equal([open.Id], view.OpenTodos.Select(t => t.Id));
        Assert.Equal([done.Id, archivedId], view.DoneTodos.Select(t => t.Id));
        Assert.Equal(["Anna"], view.People.Select(p => p.Name));
        Assert.False(view.ArchiveUnreadable);
        Assert.False(view.TodosUnreadable);

        File.WriteAllText(archive, "[{");

        WorkItemView bad = Build();

        Assert.True(bad.ArchiveUnreadable);
        Assert.False(bad.TodosUnreadable);
        Assert.Equal([open.Id], bad.OpenTodos.Select(t => t.Id));
        Assert.Equal([done.Id], bad.DoneTodos.Select(t => t.Id));
    }

    // The MCP server's build (job 668): the feed as its cached text, no feed cache here.
    private WorkItemView BuildPrivate(int item, bool leaveOutPrivate) =>
        WorkItemView.Build(
            new TagIndex(root), new NoteStore(root), new TodoStore(root), new CalendarStore(root, Zone), null, [], log,
            item, leaveOutPrivate);

    // Job 933 AC-5: with leaveOutPrivate a subpage of a private note at any depth is no listed note and its mentions
    // don't count; Hiddenness and a subpage of a public note stay.
    [Fact]
    public void LeaveOutPrivate_SubpagesOfPrivateNotes_LeftOut()
    {
        WriteNote("Hidden", "# Hidden\n#private\n");
        WriteNote("Hidden/Child", "# Child\nzebra #42 @[Anna]\n");
        WriteNote("Hidden/Child/Grand", "# Grand\nzebra #42 @[Bea]\n");
        WriteNote("Hiddenness", "# Hiddenness\nzebra #42 @[Carl]\n");
        WriteNote("Open", "# Open\n");
        WriteNote("Open/Child", "# Child\nzebra #42 @[Dora]\n");

        WorkItemView view = BuildPrivate(42, true);

        Assert.Equal(["Hiddenness", "Open/Child"], view.Notes);
        Assert.Equal(["Carl", "Dora"], view.People.Select(p => p.Name));
    }

    // Job 933 AC-9: a person page under a private note gives no name: its mention stays as written.
    [Fact]
    public void LeaveOutPrivate_PersonPageUnderPrivateNote_KeepsTheSpelling()
    {
        WriteNote("people", "# people\n#private\n");
        WriteNote("people/Anna Schmidt", "# Anna Schmidt\naliases:: AS\n");
        WriteNote("people/Bob Meier", "# Bob Meier\naliases:: BM\n");
        WriteNote("Alpha", "#1234 with @[AS] and @[BM]");

        WorkItemView hidden = BuildPrivate(1234, true);
        WorkItemView shown = BuildPrivate(1234, false);

        Assert.Equal(["AS", "BM"], hidden.People.Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Contains("Anna Schmidt", shown.People.Select(p => p.Name));
    }

    // Job 933 AC-7: open and done todo texts have each private link replaced, the rest kept.
    [Fact]
    public void LeaveOutPrivate_TodoLinksToPrivateNotes_Replaced()
    {
        WriteNote("Hidden", "# Hidden\n#private\n");
        WriteNote("Hidden/Child", "# Child\n");
        WriteNote("Open", "# Open\n");
        AddTodo("call [[Hidden]] about #1234 and [[Open]]", 10);
        AddTodo("done [[Hidden/Child]] #1234", 9, doneHours: 1);

        WorkItemView view = BuildPrivate(1234, true);

        Assert.Equal(["call [[private note]] about #1234 and [[Open]]"], view.OpenTodos.Select(t => t.Text));
        Assert.Equal(["done [[private note]] #1234"], view.DoneTodos.Select(t => t.Text));
    }

    // Job 933 AC-10: without leaveOutPrivate (CLI, desktop) the link stays as written and the subpage is listed.
    [Fact]
    public void WithoutLeaveOutPrivate_KeepsLinksAndSubpages()
    {
        WriteNote("Hidden", "# Hidden\n#private\n");
        WriteNote("Hidden/Child", "# Child\nzebra #42\n");
        AddTodo("call [[Hidden]] #42", 10);

        WorkItemView view = BuildPrivate(42, false);

        Assert.Equal(["Hidden/Child"], view.Notes);
        Assert.Equal(["call [[Hidden]] #42"], view.OpenTodos.Select(t => t.Text));
    }
}
