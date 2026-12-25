using System.Net;

namespace Context.Tests;

public sealed class CurrentViewTests : IDisposable
{
    private static readonly DateOnly Today = new(2026, 10, 29);
    private static readonly DateTime Now = new(2026, 10, 29, 9, 0, 0, DateTimeKind.Utc);
    private static readonly TimeZoneInfo Zone = IcsParserTests.Zone;

    private readonly string parent;
    private readonly string root;
    private DateTime clock = new(2026, 10, 20, 9, 0, 0, DateTimeKind.Utc);

    public CurrentViewTests()
    {
        parent = Path.Combine(Path.GetTempPath(), "context-currentview-" + Guid.NewGuid().ToString("N"));
        root = Path.Combine(parent, "Context");
        Directory.CreateDirectory(parent);
    }

    public void Dispose()
    {
        if (Directory.Exists(parent))
        {
            Directory.Delete(parent, recursive: true);
        }
    }

    private string DbPath => Path.Combine(root, TagIndex.FileName);

    private TodoStore Todos() => new(root, () => clock = clock.AddMinutes(1));

    private CurrentView Build(CalendarFeed? feed = null) =>
        CurrentView.Build(Todos(), new TagIndex(root), new NoteStore(root), new CalendarStore(root, Zone), feed, Today);

    private void WriteNote(string name, string text)
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, name + ".md"), text);
    }

    private void WriteCalendar(string name, string text)
    {
        string folder = Path.Combine(root, CalendarStore.FolderName);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, name), text);
    }

    private void WriteSealed(string name)
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, name + NoteStore.SensitiveExtension), "{}");
    }

    private static string Calendar(params string[] events) =>
        "BEGIN:VCALENDAR\r\n" + string.Concat(events) + "END:VCALENDAR\r\n";

    private static string Event(string title, string start, string end) =>
        $"BEGIN:VEVENT\r\nSUMMARY:{title}\r\nDTSTART{start}\r\nDTEND{end}\r\nEND:VEVENT\r\n";

    private static string EventAt(string? title, string start, string end, string? location = null)
    {
        string titleLine = title is null ? string.Empty : $"SUMMARY:{title}\r\n";
        string whereLine = location is null ? string.Empty : $"LOCATION:{location}\r\n";
        return $"BEGIN:VEVENT\r\n{titleLine}DTSTART{start}\r\nDTEND{end}\r\n{whereLine}END:VEVENT\r\n";
    }

    private static DateTime At(int day, int hour, int minute = 0) => new(2026, 10, day, hour, minute, 0);

    // AC-4: every appointment comes back; the 15-row cap is the renderer's.
    // 198 AC-11: dueOnDayOnly keeps only the todos due exactly on the day (none overdue); the default is unchanged.
    [Fact]
    public void Build_DueOnDayOnly_KeepsOnlyTheDay_DefaultUnchanged()
    {
        TodoStore todos = Todos();
        todos.Add("today", Today);
        todos.Add("old", Today.AddDays(-2));
        todos.Add("next", Today.AddDays(1));
        CalendarStore calendar = new(root, Zone);

        CurrentView only = CurrentView.Build(todos, new TagIndex(root), new NoteStore(root), calendar, null, Today, dueOnDayOnly: true);
        CurrentView next = CurrentView.Build(todos, new TagIndex(root), new NoteStore(root), calendar, null, Today.AddDays(1), dueOnDayOnly: true);
        CurrentView normal = Build();

        Assert.Equal(["today"], only.Due.Select(t => t.Text).ToArray());
        Assert.All(only.Due, t => Assert.False(t.Overdue));
        Assert.Equal(["next"], next.Due.Select(t => t.Text).ToArray());
        Assert.Equal(["old", "today"], normal.Due.Select(t => t.Text).OrderBy(t => t, StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void Build_TwentyAppointments_Untruncated()
    {
        string[] events = Enumerable.Range(0, 20)
            .Select(i => Event(
                $"M{i:00}",
                $":20261029T{8 + (i / 4):00}{i % 4 * 15:00}00",
                $":20261029T{8 + (i / 4):00}{i % 4 * 15 + 10:00}00"))
            .ToArray();
        WriteCalendar("a.ics", Calendar(events));

        CurrentView view = Build();

        Assert.Equal(20, view.Appointments.Count);
        Assert.Equal("M00", view.Appointments[0].Title);
        Assert.Equal("M19", view.Appointments[^1].Title);
        Assert.Equal("08:00-08:10", view.TimeText(view.Appointments[0]));
        Assert.Equal(Path.Combine(root, CalendarStore.FolderName), view.Folder);
        Assert.Empty(view.UnreadableCalendarFiles);
        Assert.Equal(CalendarFeedStatus.NotConfigured, view.Status);
    }

    // AC-4
    [Fact]
    public void Build_UnreadableCalendarFile_Named()
    {
        WriteCalendar("bad [x].ics", "nope");

        CurrentView view = Build();

        Assert.Empty(view.Appointments);
        Assert.Equal(["bad [x].ics"], view.UnreadableCalendarFiles);
    }

    // AC-4: the time text of an appointment within a day.
    [Fact]
    public void Time_AllDay_OutsideSides_MidnightEnd()
    {
        DateTime from = At(29, 0);
        DateTime to = At(30, 0);

        Assert.Equal("all day", CurrentView.Time(new Appointment("x", null, from, to, true), from, to));
        Assert.Equal("…-06:00", CurrentView.Time(new Appointment("x", null, At(28, 22), At(29, 6), false), from, to));
        Assert.Equal("23:00-…", CurrentView.Time(new Appointment("x", null, At(29, 23), At(30, 1), false), from, to));
        Assert.Equal(
            "22:00-…", CurrentView.Time(new Appointment("x", null, At(29, 22), At(30, 0), false), from, to));
        Assert.Equal("…-…", CurrentView.Time(new Appointment("x", null, At(28, 9), At(30, 9), false), from, to));
    }

    // 942 AC-6: an event that ends exactly at the next midnight runs past the day, so its end is shown as "…".
    [Fact]
    public void Time_EndAtNextMidnight_ShowsEllipsis()
    {
        DateTime from = At(29, 0);
        DateTime to = At(30, 0);

        Assert.Equal("23:00-…", CurrentView.Time(new Appointment("x", null, At(29, 23), At(30, 0), false), from, to));
        Assert.Equal(
            "23:00-23:59", CurrentView.Time(new Appointment("x", null, At(29, 23), At(29, 23, 59), false), from, to));
    }

    // 144 AC-7: the due todos come in sidebar order (TodoStore.List()) and carry no number.
    [Fact]
    public void Build_Due_InSidebarOrder_WithoutNumbers()
    {
        TodoStore todos = Todos();
        todos.Add("today", Today);
        todos.Add("two days ago", Today.AddDays(-2));
        todos.Add("tomorrow", Today.AddDays(1));
        todos.Add("yesterday", Today.AddDays(-1));

        CurrentView view = Build();

        Assert.False(view.TodosUnreadable);
        Assert.Equal(
            [("two days ago", true), ("yesterday", true), ("today", false)],
            view.Due.Select(d => (d.Text, d.Overdue)).ToArray());
        Assert.Equal(Today.AddDays(-2), view.Due[0].Due);
        Assert.Equal(
            ["Due", "Overdue", "Text"],
            typeof(DueTodo).GetProperties(
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance
                    | System.Reflection.BindingFlags.DeclaredOnly)
                .Select(p => p.Name)
                .Order(StringComparer.Ordinal));
    }

    // AC-4
    [Fact]
    public void Build_LinkedNotes_SortedIgnoringCase_DistinctTags()
    {
        Todos().Add("a #work #[Big Plan]", Today);
        Todos().Add("b #WORK #home", Today.AddDays(-1));
        WriteNote("beta", "#work #home");
        WriteNote("Alpha", "#[big plan] #work");
        WriteNote("alpha2", "#home");
        WriteNote("gamma", "#other");

        CurrentView view = Build();

        Assert.False(view.IndexUnreadable);
        Assert.Equal(["Alpha", "alpha2", "beta"], view.LinkedNotes.Select(n => n.Name).ToArray());
        Assert.Equal(["big plan", "work"], view.LinkedNotes[0].Tags);
        Assert.Equal(["home"], view.LinkedNotes[1].Tags);
        Assert.Equal(["home", "work"], view.LinkedNotes[2].Tags);
    }

    // AC-4
    [Fact]
    public void Build_NoLinkedNotes_Empty()
    {
        Todos().Add("call #nobody", Today);
        WriteNote("A", "#work");

        CurrentView view = Build();

        Assert.Single(view.Due);
        Assert.Empty(view.LinkedNotes);
        Assert.False(view.IndexUnreadable);
    }

    // AC-4: a bad todos.json still gives the appointments, and the index is left alone.
    [Fact]
    public void Build_TodosUnreadable_AppointmentsStillPresent()
    {
        WriteCalendar("a.ics", Calendar(Event("Standup", ":20261029T090000", ":20261029T091500")));
        File.WriteAllText(Path.Combine(root, TodoStore.FileName), "{ not json");

        CurrentView view = Build();

        Assert.True(view.TodosUnreadable);
        Assert.Equal("Standup", Assert.Single(view.Appointments).Title);
        Assert.Empty(view.Due);
        Assert.Empty(view.LinkedNotes);
        // 160: the appointment still gets its related notes, so the index is synced.
        Assert.Empty(Assert.Single(view.Related));
        Assert.False(view.IndexUnreadable);
        Assert.True(File.Exists(DbPath));
    }

    // AC-4
    [Fact]
    public void Build_IndexUnreadable_DueStillPresent()
    {
        Todos().Add("due #work", Today.AddDays(-1));
        byte[] garbage = new byte[2048];
        new Random(9).NextBytes(garbage);
        File.WriteAllBytes(DbPath, garbage);

        CurrentView view = Build();

        Assert.True(view.IndexUnreadable);
        Assert.Equal("due #work", Assert.Single(view.Due).Text);
        Assert.Empty(view.LinkedNotes);
        Assert.Equal(garbage, File.ReadAllBytes(DbPath));
    }

    // AC-4: nothing due, so the index isn't synced (no context.db is created).
    [Fact]
    public void Build_NothingDue_IndexNotTouched()
    {
        Todos().Add("later #work", Today.AddDays(1));
        WriteNote("A", "#work");

        CurrentView view = Build();

        Assert.Empty(view.Due);
        Assert.Empty(view.LinkedNotes);
        Assert.False(File.Exists(DbPath));
    }

    // 046 AC-4: without a feed the view still carries the calendar store's zone instance.
    [Fact]
    public void Build_NoFeed_KeepsCalendarZone()
    {
        CurrentView view = Build();

        Assert.Equal(CalendarFeedStatus.NotConfigured, view.Status);
        Assert.Same(Zone, view.Zone);
    }

    // AC-4 (also 044 AC-4): a stale feed's events are merged, with its status, a non-null time and a reason.
    [Fact]
    public void Build_StaleFeed_MergesCache()
    {
        CalendarLink link = new CalendarLink(root);
        link.Set(FakeHttpHandler.Link);
        string cache = Path.Combine(root, CalendarFeed.CacheFileName);
        File.WriteAllText(cache, Calendar(Event("Cached", ":20261029T140000Z", ":20261029T150000Z")));
        DateTime cachedAt = new(2026, 10, 28, 17, 5, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(cache, cachedAt);
        CalendarFeed feed = new CalendarFeed(
            root, link, FakeHttpHandler.Status(HttpStatusCode.InternalServerError), () => Now);

        CurrentView view = Build(feed);

        Assert.Equal(CalendarFeedStatus.Stale, view.Status);
        Assert.NotNull(view.CachedAtUtc);
        Assert.Equal(cachedAt, view.CachedAtUtc);
        Assert.NotNull(view.Reason);
        Assert.Equal("HTTP 500", view.Reason);
        Assert.Equal("Cached", Assert.Single(view.Appointments).Title);
        Assert.Same(Zone, view.Zone);
    }

    // AC-4 (also 044 AC-4): a failed feed has no time but a reason.
    [Fact]
    public void Build_FailedFeed_ReasonOnly()
    {
        CalendarLink link = new CalendarLink(root);
        link.Set(FakeHttpHandler.Link);
        CalendarFeed feed = new CalendarFeed(root, link, FakeHttpHandler.Status(HttpStatusCode.NotFound), () => Now);

        CurrentView view = Build(feed);

        Assert.Equal(CalendarFeedStatus.Failed, view.Status);
        Assert.Null(view.CachedAtUtc);
        Assert.NotNull(view.Reason);
        Assert.Equal("HTTP 404", view.Reason);
        Assert.Empty(view.Appointments);
    }

    // AC-6 (145): the stale day that the console's golden output covered, now checked field by field.
    [Fact]
    public void Build_StaleFeedNothingDue_EveryField()
    {
        CalendarLink link = new CalendarLink(root);
        link.Set(FakeHttpHandler.Link);
        string cache = Path.Combine(root, CalendarFeed.CacheFileName);
        File.WriteAllText(cache, Calendar(Event("Cached [meeting]", ":20261029T140000Z", ":20261029T150000Z")));
        DateTime cachedAt = new(2026, 10, 28, 17, 5, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(cache, cachedAt);
        Todos().Add("Later", Today.AddDays(1));
        CalendarFeed feed = new CalendarFeed(
            root, link, FakeHttpHandler.Status(HttpStatusCode.InternalServerError), () => Now);

        CurrentView view = Build(feed);

        Assert.Equal(Today, view.Today);
        Assert.Same(Zone, view.Zone);
        Assert.Equal([new Appointment("Cached [meeting]", null, At(29, 15), At(29, 16), false)], view.Appointments);
        Assert.Equal("15:00-16:00", view.TimeText(view.Appointments[0]));
        Assert.Equal(Path.Combine(root, CalendarStore.FolderName), view.Folder);
        Assert.Empty(view.UnreadableCalendarFiles);
        Assert.Equal(CalendarFeedStatus.Stale, view.Status);
        Assert.Equal(cachedAt, view.CachedAtUtc);
        Assert.Equal("HTTP 500", view.Reason);
        Assert.False(view.TodosUnreadable);
        Assert.Empty(view.Due);
        Assert.Empty(view.LinkedNotes);
        Assert.False(view.IndexUnreadable);
    }

    // AC-6 (145): a full day (all-day, spans over midnight, no title, line breaks and markup-like text, more
    // than 15 appointments, an unreadable file, due todos and linked notes) as raw view data.
    [Fact]
    public void Build_FullDay_EveryField()
    {
        List<string> events =
        [
            EventAt("Holiday", ";VALUE=DATE:20261029", ";VALUE=DATE:20261030"),
            EventAt("Night shift", ":20261028T220000", ":20261029T060000", "Ward [3]"),
            EventAt("Late call", ":20261029T230000", ":20261030T010000"),
            EventAt(null, ":20261029T073000", ":20261029T080000"),
            EventAt("Ends at midnight", ":20261029T220000", ":20261030T000000"),
            EventAt("Multi\\nline [b]x[/b]", ":20261029T081500", ":20261029T090000", "Room 1\\nfloor 2"),
        ];
        for (int i = 0; i < 16; i++)
        {
            events.Add(
                EventAt($"Meeting {i:00}", $":20261029T1{i % 10}{i / 10}000", $":20261029T1{i % 10}{i / 10}500"));
        }

        WriteCalendar("work.ics", Calendar([.. events]));
        WriteCalendar("broken [x].ics", "not a calendar");
        Todos().Add("Pay rent #home", Today.AddDays(-3));
        Todos().Add("Plan #Work and #[big plan]", Today);
        Todos().Add("Later #home", Today.AddDays(2));
        WriteNote("beta", "#work #home");
        WriteNote("Alpha [x]", "#[big plan] #work");
        WriteNote("gamma", "#other");

        CurrentView view = Build();

        List<Appointment> expected =
        [
            new Appointment("Holiday", null, At(29, 0), At(30, 0), true),
            new Appointment("Night shift", "Ward [3]", At(28, 22), At(29, 6), false),
            new Appointment(string.Empty, null, At(29, 7, 30), At(29, 8), false),
            new Appointment("Multi\nline [b]x[/b]", "Room 1\nfloor 2", At(29, 8, 15), At(29, 9), false),
        ];
        expected.AddRange(Enumerable.Range(0, 16)
            .Select(i => new Appointment(
                $"Meeting {i:00}", null, At(29, 10 + (i % 10), i / 10 * 10), At(29, 10 + (i % 10), (i / 10 * 10) + 5), false))
            .OrderBy(a => a.Start));
        expected.Add(new Appointment("Ends at midnight", null, At(29, 22), At(30, 0), false));
        expected.Add(new Appointment("Late call", null, At(29, 23), At(30, 1), false));
        Assert.Equal(Today, view.Today);
        Assert.Same(Zone, view.Zone);
        Assert.Equal(expected, view.Appointments);
        Assert.Equal(
            ["all day", "…-06:00", "07:30-08:00", "08:15-09:00"],
            view.Appointments.Take(4).Select(view.TimeText));
        Assert.Equal(["22:00-…", "23:00-…"], view.Appointments.Skip(20).Select(view.TimeText));
        Assert.Equal(Path.Combine(root, CalendarStore.FolderName), view.Folder);
        Assert.Equal(["broken [x].ics"], view.UnreadableCalendarFiles);
        Assert.Equal(CalendarFeedStatus.NotConfigured, view.Status);
        Assert.Null(view.CachedAtUtc);
        Assert.Null(view.Reason);
        Assert.False(view.TodosUnreadable);
        Assert.Equal(
            [
                new DueTodo(Today.AddDays(-3), "Pay rent #home", true),
                new DueTodo(Today, "Plan #Work and #[big plan]", false),
            ],
            view.Due);
        Assert.Equal(["Alpha [x]", "beta"], view.LinkedNotes.Select(n => n.Name));
        Assert.Equal(["big plan", "work"], view.LinkedNotes[0].Tags);
        Assert.Equal(["home", "work"], view.LinkedNotes[1].Tags);
        Assert.False(view.IndexUnreadable);
    }

    // AC-6 (145): a bad context.db and a bad todos.json each leave every other field as it would be.
    [Fact]
    public void Build_BadDbThenBadTodos_EveryField()
    {
        Todos().Add("Due #work", Today.AddDays(-1));
        byte[] garbage = new byte[2048];
        new Random(9).NextBytes(garbage);
        File.WriteAllBytes(DbPath, garbage);

        CurrentView badDb = Build();

        Assert.Empty(badDb.Appointments);
        Assert.Equal(Path.Combine(root, CalendarStore.FolderName), badDb.Folder);
        Assert.Empty(badDb.UnreadableCalendarFiles);
        Assert.Equal(CalendarFeedStatus.NotConfigured, badDb.Status);
        Assert.Null(badDb.CachedAtUtc);
        Assert.Null(badDb.Reason);
        Assert.False(badDb.TodosUnreadable);
        Assert.Equal([new DueTodo(Today.AddDays(-1), "Due #work", true)], badDb.Due);
        Assert.Empty(badDb.LinkedNotes);
        Assert.True(badDb.IndexUnreadable);

        WriteCalendar("a.ics", Calendar(Event("Standup", ":20261029T090000", ":20261029T091500")));
        File.WriteAllText(Path.Combine(root, TodoStore.FileName), "{ not json");

        CurrentView badTodos = Build();

        Assert.Equal([new Appointment("Standup", null, At(29, 9), At(29, 9, 15), false)], badTodos.Appointments);
        Assert.Empty(badTodos.UnreadableCalendarFiles);
        Assert.Equal(CalendarFeedStatus.NotConfigured, badTodos.Status);
        Assert.True(badTodos.TodosUnreadable);
        Assert.Empty(badTodos.Due);
        Assert.Empty(badTodos.LinkedNotes);
        // 160: the appointment makes the view read the index, so the bad file shows here too.
        Assert.True(badTodos.IndexUnreadable);
        Assert.Empty(Assert.Single(badTodos.Related));
        Assert.Equal(garbage, File.ReadAllBytes(DbPath));
    }

    // 160 AC-5: Related runs parallel to Appointments, field by field.
    [Fact]
    public void Build_Related_ParallelToAppointments()
    {
        WriteCalendar("a.ics", Calendar(
            Event("Lunch", ":20261029T120000", ":20261029T130000"),
            Event("ACME kickoff", ":20261029T090000", ":20261029T100000")));
        WriteNote("Clients", "#acme");
        WriteNote("ACME Rollout", "text");
        WriteNote("gamma", "#other");
        WriteSealed("ACME secret");

        CurrentView view = Build();

        Assert.Equal(["ACME kickoff", "Lunch"], view.Appointments.Select(a => a.Title));
        Assert.Equal(2, view.Related.Count);
        Assert.Equal(["ACME Rollout", "Clients"], view.Related[0].Select(r => r.Name));
        Assert.Equal((string[])[], view.Related[0][0].Tags);
        Assert.Equal(["acme"], view.Related[0][0].Words);
        Assert.Equal(["acme"], view.Related[0][1].Tags);
        Assert.Equal((string[])[], view.Related[0][1].Words);
        Assert.Empty(view.Related[1]);
        Assert.False(view.IndexUnreadable);
        Assert.Empty(view.Due);
        Assert.Empty(view.LinkedNotes);
    }

    // 160 AC-5: one sync and one NoteTags read, whatever the number of appointments.
    [Fact]
    public void Build_Related_ReadsIndexTheSameFor1And10Appointments()
    {
        WriteNote("Plan alpha", "#beta #gamma");
        WriteCalendar("a.ics", Calendar(Event("Alpha beta gamma", ":20261029T090000", ":20261029T091000")));
        TagIndex one = new TagIndex(root);
        CurrentView first = CurrentView.Build(Todos(), one, new NoteStore(root), new CalendarStore(root, Zone), null, Today);

        string[] events = Enumerable.Range(0, 10)
            .Select(i => Event($"Alpha beta gamma delta{i}", $":20261029T1{i}0000", $":20261029T1{i}1000"))
            .ToArray();
        WriteCalendar("a.ics", Calendar(events));
        TagIndex ten = new TagIndex(root);
        CurrentView second = CurrentView.Build(Todos(), ten, new NoteStore(root), new CalendarStore(root, Zone), null, Today);

        Assert.Single(first.Appointments);
        Assert.Equal(10, second.Appointments.Count);
        Assert.All(second.Related, r => Assert.Equal("Plan alpha", Assert.Single(r).Name));
        Assert.Equal(2, one.Reads);
        Assert.Equal(one.Reads, ten.Reads);
    }

    // 160 AC-5: a bad context.db: IndexUnreadable, every Related list empty, appointments and due unchanged.
    [Fact]
    public void Build_Related_BadDb_EveryListEmpty()
    {
        WriteCalendar("a.ics", Calendar(
            Event("Plan", ":20261029T090000", ":20261029T100000"),
            Event("Plan two", ":20261029T110000", ":20261029T120000")));
        WriteNote("Plan", "#plan");
        Todos().Add("Due #plan", Today);
        byte[] garbage = new byte[2048];
        new Random(5).NextBytes(garbage);
        File.WriteAllBytes(DbPath, garbage);

        CurrentView view = Build();

        Assert.True(view.IndexUnreadable);
        Assert.Equal(["Plan", "Plan two"], view.Appointments.Select(a => a.Title));
        Assert.Equal(2, view.Related.Count);
        Assert.All(view.Related, Assert.Empty);
        Assert.Equal([new DueTodo(Today, "Due #plan", false)], view.Due);
        Assert.Empty(view.LinkedNotes);
        Assert.Equal(garbage, File.ReadAllBytes(DbPath));
    }

    // 160 AC-5: no appointments and nothing due: no context.db is created, Related is empty.
    [Fact]
    public void Build_EmptyDay_NoDbAndNoRelated()
    {
        WriteNote("Plan", "#plan");

        CurrentView view = Build();

        Assert.Empty(view.Appointments);
        Assert.Empty(view.Related);
        Assert.False(view.IndexUnreadable);
        Assert.False(File.Exists(DbPath));
    }

    // 160: a hand-built view without related lists gets one empty list per appointment.
    [Fact]
    public void Constructor_WithoutRelated_OneEmptyListPerAppointment()
    {
        DateTime start = Today.ToDateTime(new TimeOnly(9, 0));
        Appointment appointment = new Appointment("x", null, start, start.AddHours(1), false);
        CurrentView view = new CurrentView(
            Today, Zone, [appointment, appointment], "f", [], CalendarFeedStatus.NotConfigured, null, null, false, [], [], false);

        Assert.Equal(2, view.Related.Count);
        Assert.All(view.Related, Assert.Empty);
    }

    // AC-1 (042)
    [Fact]
    public void ToString_HidesRawText()
    {
        const string Marker = "SECRET-042\u001b[31m";
        DateTime start = Today.ToDateTime(new TimeOnly(9, 0));
        Appointment appointment = new Appointment(Marker, Marker, start, start.AddHours(1), false);
        DueTodo todo = new DueTodo(Today, Marker + " #" + Marker, false);
        LinkedNote note = new LinkedNote(Marker, [Marker]);
        CurrentView view = new CurrentView(
            Today,
            Zone,
            [appointment],
            Marker,
            [Marker],
            CalendarFeedStatus.Failed,
            null,
            Marker,
            false,
            [todo],
            [note],
            false);

        string text = view.ToString();

        Assert.Equal("CurrentView", text);
        Assert.Equal(text, $"{view}");
        Assert.DoesNotContain("SECRET-042", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\u001b", text, StringComparison.Ordinal);
    }

    // AC-2 (042)
    [Fact]
    public void ToString_DueTodoAndLinkedNote_HideRawText()
    {
        const string Marker = "SECRET-042\u001b[31m";
        DueTodo todo = new DueTodo(Today, Marker, true);
        LinkedNote note = new LinkedNote(Marker, [Marker, "work"]);

        string todoText = todo.ToString();
        string noteText = note.ToString();

        Assert.Equal("DueTodo", todoText);
        Assert.Equal("LinkedNote", noteText);
        Assert.Equal(todoText, $"{todo}");
        Assert.Equal(noteText, $"{note}");
        foreach (string text in new[] { todoText, noteText })
        {
            Assert.DoesNotContain("SECRET-042", text, StringComparison.Ordinal);
            Assert.DoesNotContain("\u001b", text, StringComparison.Ordinal);
        }
    }

    // 162 AC-10: a weekly series in a calendar file and one in the Exchange feed both show today.
    [Fact]
    public void Build_RecurringFileAndFeedEvents_ShowToday()
    {
        WriteCalendar("work.ics", Calendar(
            "BEGIN:VEVENT\r\nSUMMARY:Weekly file\r\nDTSTART:20261001T090000\r\nDTEND:20261001T093000\r\n"
            + "RRULE:FREQ=WEEKLY\r\nEND:VEVENT\r\n"));
        CalendarLink link = new CalendarLink(root);
        link.Set(FakeHttpHandler.Link);
        string feedText = Calendar(
            "BEGIN:VEVENT\r\nUID:feed-1\r\nSUMMARY:Weekly feed\r\nDTSTART;TZID=Europe/Berlin:20261008T140000\r\n"
            + "DTEND;TZID=Europe/Berlin:20261008T150000\r\nRRULE:FREQ=WEEKLY;BYDAY=TH\r\nEND:VEVENT\r\n");
        CalendarFeed feed = new CalendarFeed(root, link, FakeHttpHandler.Ok(feedText), () => Now);

        CurrentView view = Build(feed);

        Assert.Equal(CalendarFeedStatus.Fresh, view.Status);
        Assert.Equal(
            [
                new Appointment("Weekly file", null, At(29, 9), At(29, 9, 30), false),
                new Appointment("Weekly feed", null, At(29, 14), At(29, 15), false),
            ],
            view.Appointments);
        Assert.Equal("14:00-15:00", view.TimeText(view.Appointments[1]));
        Assert.Equal(2, view.Related.Count);
    }

    // Job 944 AC-5: a cancelled series in the calendar link feed shows only its confirmed override, at its moved time.
    [Fact]
    public void Build_CancelledFeedSeries_ShowsConfirmedOverride()
    {
        CalendarLink link = new CalendarLink(root);
        link.Set(FakeHttpHandler.Link);
        string feedText = Calendar(
            "BEGIN:VEVENT\r\nUID:abc@example.com\r\nSUMMARY:Weekly\r\nSTATUS:CANCELLED\r\n"
            + "DTSTART;TZID=Europe/Berlin:20261006T100000\r\nDTEND;TZID=Europe/Berlin:20261006T110000\r\n"
            + "RRULE:FREQ=WEEKLY\r\nEND:VEVENT\r\n"
            + "BEGIN:VEVENT\r\nUID:abc@example.com\r\nRECURRENCE-ID;TZID=Europe/Berlin:20261027T100000\r\n"
            + "SUMMARY:Weekly (moved)\r\nDTSTART;TZID=Europe/Berlin:20261029T150000\r\n"
            + "DTEND;TZID=Europe/Berlin:20261029T153000\r\nEND:VEVENT\r\n");
        CalendarFeed feed = new CalendarFeed(root, link, FakeHttpHandler.Ok(feedText), () => Now);

        CurrentView view = Build(feed);

        Assert.Equal(CalendarFeedStatus.Fresh, view.Status);
        Assert.Equal([new Appointment("Weekly (moved)", null, At(29, 15), At(29, 15, 30), false)], view.Appointments);
        Assert.Single(view.Related);
    }

    // 162 AC-10: a recurring event in the cached copy shows today too.
    [Fact]
    public void Build_RecurringCachedFeedEvent_ShowsToday()
    {
        CalendarLink link = new CalendarLink(root);
        link.Set(FakeHttpHandler.Link);
        string cache = Path.Combine(root, CalendarFeed.CacheFileName);
        File.WriteAllText(cache, Calendar(
            "BEGIN:VEVENT\r\nSUMMARY:Daily cached\r\nDTSTART:20260101T070000Z\r\nDTEND:20260101T073000Z\r\n"
            + "RRULE:FREQ=DAILY\r\nEXDATE:20261028T070000Z\r\nEND:VEVENT\r\n"));
        File.SetLastWriteTimeUtc(cache, new DateTime(2026, 10, 28, 17, 5, 0, DateTimeKind.Utc));
        CalendarFeed feed = new CalendarFeed(
            root, link, FakeHttpHandler.Status(HttpStatusCode.InternalServerError), () => Now);

        CurrentView view = Build(feed);

        Assert.Equal(CalendarFeedStatus.Stale, view.Status);
        Assert.Equal([new Appointment("Daily cached", null, At(29, 8), At(29, 8, 30), false)], view.Appointments);
    }

    // Job 227 AC-4: context current lists only the non-private appointments of the files and the feed, and
    // Related has one list per shown appointment.
    [Fact]
    public void Build_PrivateAppointments_LeftOut_RelatedMatches()
    {
        WriteCalendar("work.ics", Calendar(
            Event("Standup", ":20261029T080000Z", ":20261029T081500Z"),
            "BEGIN:VEVENT\r\nSUMMARY:Doctor\r\nCLASS:PRIVATE\r\nDTSTART:20261029T090000Z\r\nDTEND:20261029T100000Z\r\nEND:VEVENT\r\n"));
        string feedText = Calendar(
            Event("Review", ":20261029T130000Z", ":20261029T140000Z"),
            "BEGIN:VEVENT\r\nSUMMARY:Interview\r\nCLASS:CONFIDENTIAL\r\nDTSTART:20261029T110000Z\r\nDTEND:20261029T120000Z\r\nEND:VEVENT\r\n");
        CalendarLink link = new CalendarLink(root);
        link.Set(FakeHttpHandler.Link);
        FakeHttpHandler handler = FakeHttpHandler.Ok(feedText);
        CalendarFeed feed = new CalendarFeed(root, link, handler, () => Now, CalendarFeedTests.TimeoutFor(handler));

        CurrentView view = Build(feed);

        Assert.Equal(CalendarFeedStatus.Fresh, view.Status);
        Assert.Equal(["Standup", "Review"], view.Appointments.Select(a => a.Title).ToArray());
        Assert.Equal(view.Appointments.Count, view.Related.Count);
    }
}
