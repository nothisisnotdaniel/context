namespace Context.Tests;

// 998: the vacation handover note in Core: the data step, the composed text, the range check and Ensure.
public sealed class HandoverTests : IDisposable
{
    private const string SealedFixture = "{\"v\":1,\"text\":\"c2VhbGVk\"}";

    private static readonly DateOnly From = new(2027, 1, 4);
    private static readonly DateOnly To = new(2027, 1, 15);

    // The fixed local clock; note ages are set relative to it.
    private static readonly DateTime LocalNow = new(2027, 1, 4, 9, 0, 0);

    private readonly string parent;
    private readonly string root;
    private DateTime clock = new(2027, 1, 1, 9, 0, 0, DateTimeKind.Utc);

    public HandoverTests()
    {
        parent = Path.Combine(Path.GetTempPath(), "context-handover-" + Guid.NewGuid().ToString("N"));
        root = Path.Combine(parent, "Context");
        Directory.CreateDirectory(root);
    }

    public void Dispose()
    {
        if (Directory.Exists(parent))
        {
            Directory.Delete(parent, recursive: true);
        }
    }

    private NoteStore Notes() => new(root);

    private TodoStore Todos() => new(root, () => clock = clock.AddMinutes(1));

    private CalendarStore Calendar() => new(root, IcsParserTests.Zone);

    // A note changed daysAgo days before LocalNow (every note gets an age, so the real clock never counts).
    private void WriteNote(string name, string text, double daysAgo = 30)
    {
        string path = Path.Combine([root, .. name.Split('/')]) + ".md";
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        File.SetLastWriteTime(path, LocalNow.AddDays(-daysAgo));
    }

    private void WriteIcs(params string[] events)
    {
        string folder = Path.Combine(root, CalendarStore.FolderName);
        Directory.CreateDirectory(folder);
        File.WriteAllText(
            Path.Combine(folder, "work.ics"), "BEGIN:VCALENDAR\r\n" + string.Concat(events) + "END:VCALENDAR\r\n");
    }

    private static string Event(string title, string startUtc, string endUtc) =>
        $"BEGIN:VEVENT\r\nSUMMARY:{title}\r\nDTSTART:{startUtc}\r\nDTEND:{endUtc}\r\nEND:VEVENT\r\n";

    private static string AllDay(string title, string day) =>
        $"BEGIN:VEVENT\r\nSUMMARY:{title}\r\nDTSTART;VALUE=DATE:{day}\r\nEND:VEVENT\r\n";

    private HandoverData Read(Func<DateOnly, IReadOnlyList<Appointment>>? day = null)
    {
        CalendarStore calendar = Calendar();
        return Handover.Read(
            new TagIndex(root), Notes(), Todos(), day ?? (d => calendar.Day(d).Appointments), From, To, LocalNow);
    }

    private string Compose(Func<DateOnly, IReadOnlyList<Appointment>>? day = null) =>
        Handover.Compose(Read(day), From, To);

    // AC-1, AC-6: the whole note for a fixed range: open todos (todos.json and note todos, waiting-for apart), the
    // timed meetings in the range only, each once, and the work items of the notes changed in the last 14 days.
    [Fact]
    public void Compose_FixedRange_ExactText()
    {
        TodoStore todos = Todos();
        todos.Add("call Anna about [[Plan]]", new DateOnly(2027, 1, 5));
        todos.Add("waiting: @[Bob  Meyer] the contract\u0007", new DateOnly(2027, 1, 8));
        WriteNote("Plan", "# Plan\n");
        WriteNote("Project", "# Project\n- GLATER fix the build due:2027-01-06\n- GLATER tidy up\n");
        WriteNote("Alpha", "# Alpha\nworking on #123\n", daysAgo: 3);
        WriteNote("Beta", "# Beta\nold #456\n", daysAgo: 20);
        WriteIcs(
            Event("Kickoff", "20270105T090000Z", "20270105T100000Z"),
            Event("Late", "20270110T210000Z", "20270111T000000Z"),
            Event("", "20270114T130000Z", "20270114T140000Z"),
            Event("Before", "20270103T090000Z", "20270103T100000Z"),
            Event("After", "20270116T090000Z", "20270116T100000Z"));

        string text = Compose();

        Assert.Equal(
            "# 2027-01-04-2027-01-15\n"
            + "Handover for 2027-01-04 to 2027-01-15.\n"
            + "\n## Open todos\n"
            + "- call Anna about [[Plan]] (due 2027-01-05)\n"
            + "- fix the build (due 2027-01-06, in [[Project]])\n"
            + "- tidy up (in [[Project]])\n"
            + "\n## Waiting for\n"
            + "- Bob Meyer: the contract\uFFFD (follow up 2027-01-08)\n"
            + "\n## Meetings\n"
            + "- 2027-01-05 10:00\u201311:00 Kickoff\n"
            + "- 2027-01-10 22:00\u201301:00 Late\n"
            + "- 2027-01-14 14:00\u201315:00 (no title)\n"
            + "\n## Work items\n"
            + "- [[items/123]]\n",
            text);
    }

    // AC-6: empty sections say None.; an unreadable todos.json and an unreadable index are fixed lines.
    [Fact]
    public void Compose_EmptyAndUnreadable_FixedLines()
    {
        Assert.Equal(
            "# 2027-01-04-2027-01-15\nHandover for 2027-01-04 to 2027-01-15.\n\n## Open todos\n- None.\n"
            + "\n## Waiting for\n- None.\n\n## Meetings\n- None.\n\n## Work items\n- None.\n",
            Compose());

        File.WriteAllText(Path.Combine(root, TodoStore.FileName), "{ broken");
        string text = Compose();
        Assert.Contains("\n## Open todos\n- Can't read todos.json.\n\n## Waiting for\n- Can't read todos.json.\n\n", text, StringComparison.Ordinal);

        File.WriteAllText(Path.Combine(root, TagIndex.FileName), "not a database at all, not at all, really not");
        text = Compose(_ => throw new IOException("calendar"));
        Assert.EndsWith(
            "\n## Open todos\n- Can't read todos.json.\n- Can't read the notes.\n"
            + "\n## Waiting for\n- Can't read todos.json.\n- Can't read the notes.\n"
            + "\n## Meetings\n- Can't read the calendar.\n\n## Work items\n- Can't read the notes.\n",
            text);
    }

    // AC-7: with an unreadable index every link is replaced, and todos.json todos still count.
    [Fact]
    public void Compose_IndexUnreadable_ReplacesEveryLink()
    {
        WriteNote("Plan", "# Plan\n");
        Todos().Add("read [[Plan]]", new DateOnly(2027, 1, 5));
        File.WriteAllText(Path.Combine(root, TagIndex.FileName), "not a database at all, not at all, really not");

        Assert.Contains(
            "\n## Open todos\n- Can't read the notes.\n- read [[private note]] (due 2027-01-05)\n",
            Compose(),
            StringComparison.Ordinal);
    }

    // AC-2, AC-7: #private notes (and their subpages), private lines, #private todos, links to private notes, a
    // private items/<n> page and all-day appointments are left out.
    [Fact]
    public void Compose_LeavesOutPrivate_AndAllDay()
    {
        TodoStore todos = Todos();
        todos.Add("#private salary talk", new DateOnly(2027, 1, 5));
        todos.Add("read [[Secret]] and [[Plan]]", new DateOnly(2027, 1, 6));
        todos.Add("waiting: @[Cleo] notes from [[Secret/Child]]", new DateOnly(2027, 1, 7));
        WriteNote("Plan", "# Plan\n");
        WriteNote("Secret", "# Secret\n#private\n#789 secret work\n- GLATER secret todo\n", daysAgo: 1);
        WriteNote("Secret/Child", "# Child\n#790 child work\n- GLATER child todo\n", daysAgo: 1);
        // One #private outside a code block makes the whole note private, so the private lines sit in a fence.
        WriteNote("Public", "# Public\nline ok #555\n```\nmy #321 #private\n- GLATER hidden line #private\n```\n", daysAgo: 1);
        WriteNote("Alpha", "# Alpha\n#123 and #124\n", daysAgo: 2);
        WriteNote("items", "# items\n", daysAgo: 40);
        WriteNote("items/123", "# 123\n#private\n", daysAgo: 40);
        WriteNote("items/600", "# 600\nown page\n", daysAgo: 5);
        WriteIcs(
            AllDay("Holiday", "20270107"),
            Event("Sync", "20270108T090000Z", "20270108T100000Z"));

        string text = Compose();

        Assert.Contains(
            "\n## Open todos\n- read [[private note]] and [[Plan]] (due 2027-01-06)\n"
            + "\n## Waiting for\n- Cleo: notes from [[private note]] (follow up 2027-01-07)\n"
            + "\n## Meetings\n- 2027-01-08 10:00\u201311:00 Sync\n"
            + "\n## Work items\n- [[items/124]]\n- [[items/555]]\n- [[items/600]]\n",
            text,
            StringComparison.Ordinal);
        foreach (string hidden in new[] { "salary", "secret", "child", "hidden", "Holiday", "789", "790", "321", "items/123" })
        {
            Assert.DoesNotContain(hidden, text, StringComparison.Ordinal);
        }
    }

    // AC-2, AC-7: a meeting title's links to private notes become [[private note]], and a title with a private line
    // is left out.
    [Fact]
    public void Compose_MeetingTitles_LeaveOutPrivate()
    {
        WriteNote("Plan", "# Plan\n");
        WriteNote("Secret", "# Secret\n#private\n");
        WriteIcs(
            Event("Review [[Secret]] with [[Plan]]", "20270108T090000Z", "20270108T100000Z"),
            Event("salary talk #private", "20270109T090000Z", "20270109T100000Z"));

        string text = Compose();

        Assert.Contains(
            "\n## Meetings\n- 2027-01-08 10:00\u201311:00 Review [[private note]] with [[Plan]]\n\n",
            text,
            StringComparison.Ordinal);
        Assert.DoesNotContain("Secret", text, StringComparison.Ordinal);
        Assert.DoesNotContain("salary", text, StringComparison.Ordinal);
    }

    // Job 1115 AC-2, AC-3, AC-10: a link to a missing note under a private one is replaced in an open todo, a
    // waiting-for todo and a meeting title; one under a public note stays, and no file changes.
    [Fact]
    public void Compose_MissingNoteUnderPrivate_Replaced()
    {
        TodoStore todos = Todos();
        todos.Add("read [[Hidden/Missing]] and [[Open/Missing]]", new DateOnly(2027, 1, 6));
        todos.Add("waiting: @[Cleo] notes from [[Hidden/Missing]] and [[Open/Missing]]", new DateOnly(2027, 1, 7));
        WriteNote("Hidden", "# Hidden\n#private\n");
        WriteNote("Open", "# Open\n");
        WriteIcs(Event("Review [[Hidden/Missing]] with [[Open/Missing]]", "20270108T090000Z", "20270108T100000Z"));
        IReadOnlyList<string> before = NoteAndCalendarFiles.Snapshot(root);

        string text = Compose();

        Assert.Contains(
            "\n## Open todos\n- read [[private note]] and [[Open/Missing]] (due 2027-01-06)\n"
            + "\n## Waiting for\n- Cleo: notes from [[private note]] and [[Open/Missing]] (follow up 2027-01-07)\n"
            + "\n## Meetings\n- 2027-01-08 10:00\u201311:00 Review [[private note]] with [[Open/Missing]]\n",
            text,
            StringComparison.Ordinal);
        Assert.DoesNotContain("Hidden", text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, NoteAndCalendarFiles.Snapshot(root));
    }

    // AC-7: with an unreadable index every link in a meeting title is replaced.
    [Fact]
    public void Compose_IndexUnreadable_ReplacesEveryMeetingLink()
    {
        WriteNote("Plan", "# Plan\n");
        WriteIcs(Event("Go over [[Plan]]", "20270108T090000Z", "20270108T100000Z"));
        File.WriteAllText(Path.Combine(root, TagIndex.FileName), "not a database at all, not at all, really not");

        Assert.Contains(
            "\n## Meetings\n- 2027-01-08 10:00\u201311:00 Go over [[private note]]\n\n",
            Compose(),
            StringComparison.Ordinal);
    }

    // AC-6: the data step's record shows only its type name.
    [Fact]
    public void Read_Record_ToStringIsTypeName()
    {
        Todos().Add("secret text", new DateOnly(2027, 1, 5));

        HandoverData data = Read();

        Assert.Equal(nameof(HandoverData), data.ToString());
        Assert.Equal(nameof(HandoverTodo), Assert.Single(data.Todos).ToString());
    }

    // AC-4, AC-8: From after To and a range over 42 days are refused with fixed texts; a valid range passes.
    [Theory]
    [InlineData("2027-01-15", "2027-01-04", "From must be on or before To.")]
    [InlineData("2027-01-01", "2027-02-12", "Pick at most 42 days.")]
    [InlineData("2027-01-01", "2027-02-11", null)]
    [InlineData("2027-01-04", "2027-01-04", null)]
    public void Check_Rules(string from, string to, string? expected)
    {
        DateOnly start = DateOnly.Parse(from, System.Globalization.CultureInfo.InvariantCulture);
        DateOnly end = DateOnly.Parse(to, System.Globalization.CultureInfo.InvariantCulture);

        Assert.Equal(expected, Handover.Check(start, end));
    }

    // A refused range reads no calendar day.
    [Fact]
    public void Read_RefusedRange_ReadsNoDay()
    {
        int days = 0;
        Handover.Read(
            new TagIndex(root), Notes(), Todos(), d => { days++; return []; }, To, From, LocalNow);

        Assert.Equal(0, days);
    }

    [Fact]
    public void NameFor_InvariantDates()
    {
        Assert.Equal("handover/2027-01-04-2027-01-15", Handover.NameFor(From, To));
    }

    // AC-9: a missing handover note and page are created with the composed text.
    [Fact]
    public void Ensure_CreatesFolderAndPage()
    {
        HandoverResult result = Handover.Ensure(Notes(), From, To, () => Compose());

        Assert.Equal((HandoverKind.Created, "handover/2027-01-04-2027-01-15"), (result.Kind, result.Name));
        Assert.Equal("# handover\n", File.ReadAllText(Path.Combine(root, "handover.md")));
        Assert.Equal(Compose(), File.ReadAllText(Path.Combine(root, "handover", "2027-01-04-2027-01-15.md")));
    }

    // AC-3, AC-9: an existing page is Existing without composing; its bytes and last-write time stay.
    [Fact]
    public void Ensure_Existing_OpensUnchanged()
    {
        WriteNote("handover", "# mine\n");
        WriteNote("handover/2027-01-04-2027-01-15", "# 2027-01-04-2027-01-15\nedited by hand\n", daysAgo: 2);
        string page = Path.Combine(root, "handover", "2027-01-04-2027-01-15.md");
        byte[] bytes = File.ReadAllBytes(page);
        DateTime written = File.GetLastWriteTimeUtc(page);
        int composed = 0;

        HandoverResult result = Handover.Ensure(Notes(), From, To, () => { composed++; return "other"; });

        Assert.Equal((HandoverKind.Existing, "handover/2027-01-04-2027-01-15"), (result.Kind, result.Name));
        Assert.Equal(0, composed);
        Assert.Equal(bytes, File.ReadAllBytes(page));
        Assert.Equal(written, File.GetLastWriteTimeUtc(page));
        Assert.Equal("# mine\n", File.ReadAllText(Path.Combine(root, "handover.md")));
    }

    // AC-10: a sensitive handover note gives Sensitive; nothing is composed or written.
    [Fact]
    public void Ensure_SensitiveFolder_WritesNothing()
    {
        File.WriteAllText(Path.Combine(root, "handover" + NoteStore.SensitiveExtension), SealedFixture);
        SortedDictionary<string, string> before = FileSnapshot.Take(root);
        int composed = 0;

        HandoverResult result = Handover.Ensure(Notes(), From, To, () => { composed++; return "x"; });

        Assert.Equal(HandoverKind.Sensitive, result.Kind);
        Assert.Equal(0, composed);
        Assert.Equal(before, FileSnapshot.Take(root));
    }

    // AC-10: a folder that can't be written throws an IO error (the desktop turns it into a fixed text).
    [Fact]
    public void Ensure_ReadOnlyFolder_Throws()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        UnixFileMode mode = File.GetUnixFileMode(root);
        File.SetUnixFileMode(root, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            Exception error = Assert.ThrowsAny<Exception>(() => Handover.Ensure(Notes(), From, To, () => "x"));
            Assert.True(error is IOException or UnauthorizedAccessException);
        }
        finally
        {
            File.SetUnixFileMode(root, mode);
        }
    }
}
