using System.Net;

namespace Context.Tests;

// 265: the standup text in Core (AC-1 to AC-6), todos.json only read (AC-11), and the section write (AC-8, AC-9);
// 632 AC-8: Yesterday lists only the done todos.
public sealed class StandupTests : IDisposable
{
    // A Monday; the Friday before is 2026-11-13.
    private static readonly DateOnly Today = new(2026, 11, 16);

    // A fixed non-UTC zone (UTC+1, no DST), so local midnight is 23:00 UTC the day before.
    private static readonly TimeZoneInfo Zone = IcsParserTests.Zone;

    private static readonly DateTime Now = new(2026, 11, 16, 8, 0, 0, DateTimeKind.Utc);

    private readonly string parent;
    private readonly string root;
    private DateTime clock = new(2026, 11, 1, 9, 0, 0, DateTimeKind.Utc);

    public StandupTests()
    {
        parent = Path.Combine(Path.GetTempPath(), "context-standup-" + Guid.NewGuid().ToString("N"));
        root = Path.Combine(parent, "Context");
    }

    public void Dispose()
    {
        if (Directory.Exists(parent))
        {
            Directory.Delete(parent, recursive: true);
        }
    }

    private TodoStore Todos() => new(root, () => clock);

    private CalendarStore Calendar() => new(root, Zone);

    private string Compose(CalendarFeed? feed = null) =>
        Standup.Compose(Todos(), Calendar(), feed, Today, Zone);

    private void WriteFile(string relative, string text)
    {
        string path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    // Adds a todo and marks it done at the given UTC instant.
    private void Done(string text, DateTime utc)
    {
        TodoStore todos = Todos();
        TodoItem item = todos.Add(text, Today.AddDays(-10));
        clock = utc;
        todos.Complete(item);
        clock = new DateTime(2026, 11, 1, 9, 0, 0, DateTimeKind.Utc);
    }

    // AC-1: three blocks in order, \n line ends, ending in \n; nothing anywhere gives the empty lines.
    [Fact]
    public void Compose_Empty_ThreeBlocks()
    {
        string text = Compose();

        Assert.Equal(
            "Yesterday (2026-11-13)\n- Nothing logged.\n\nToday\n- Nothing planned.\n\nBlocked\n- Nothing blocked.\n",
            text);
        Assert.DoesNotContain('\r', text);
        Assert.False(Directory.Exists(root));
    }

    // 632 AC-8: the last workday is the latest Monday to Friday before today (a Monday and a Sunday fall back to
    // Friday).
    [Fact]
    public void LastWorkday_WeekendFallback()
    {
        Assert.Equal(new DateOnly(2026, 11, 13), Standup.LastWorkday(Today));
        Assert.Equal(new DateOnly(2026, 11, 13), Standup.LastWorkday(new DateOnly(2026, 11, 15)));
        Assert.Equal(new DateOnly(2026, 11, 13), Standup.LastWorkday(new DateOnly(2026, 11, 14)));
        Assert.Equal(new DateOnly(2026, 11, 16), Standup.LastWorkday(new DateOnly(2026, 11, 17)));
    }

    // AC-3: done todos from local midnight of the last workday up to just before local midnight of today, oldest
    // first, in a non-UTC zone.
    [Fact]
    public void Compose_DoneTodos_LocalMidnightBoundaries()
    {
        // Friday 00:00 local is Thursday 23:00 UTC.
        Done("before friday", new DateTime(2026, 11, 12, 22, 59, 59, DateTimeKind.Utc));
        Done("friday start", new DateTime(2026, 11, 12, 23, 0, 0, DateTimeKind.Utc));
        Done("sunday late", new DateTime(2026, 11, 15, 22, 59, 59, DateTimeKind.Utc));
        Done("monday start", new DateTime(2026, 11, 15, 23, 0, 0, DateTimeKind.Utc));
        Done("saturday", new DateTime(2026, 11, 14, 10, 0, 0, DateTimeKind.Utc));

        Assert.StartsWith(
            "Yesterday (2026-11-13)\n- Done: friday start\n- Done: saturday\n- Done: sunday late\n\nToday\n",
            Compose(),
            StringComparison.Ordinal);
    }

    // AC-3: a done text is cleaned to one line, and only Done lines are listed.
    [Fact]
    public void Compose_DoneOnly_OneLine()
    {
        Done("a\nb", new DateTime(2026, 11, 13, 9, 0, 0, DateTimeKind.Utc));

        Assert.StartsWith(
            "Yesterday (2026-11-13)\n- Done: a b\n\nToday\n",
            Compose(),
            StringComparison.Ordinal);
    }

    // 632 AC-8: no done todos since the last workday: nothing logged.
    [Fact]
    public void Compose_NoDoneTodos_NothingLogged()
    {
        Done("too old", new DateTime(2026, 11, 10, 9, 0, 0, DateTimeKind.Utc));

        Assert.StartsWith("Yesterday (2026-11-13)\n- Nothing logged.\n\nToday\n", Compose(), StringComparison.Ordinal);
    }

    // AC-4: appointment lines exactly as the daily note writes them (unreadable file and failed feed too), then the
    // open due todos that aren't waiting-for todos; AC-5: a future waiting-for todo is in Blocked only.
    [Fact]
    public void Compose_TodayAndBlocked()
    {
        TodoStore todos = Todos();
        todos.Add("overdue", new DateOnly(2026, 11, 1));
        todos.Add("due today", Today);
        todos.Add("tomorrow", Today.AddDays(1));
        todos.Add("waiting: @[Anna] the report", Today.AddDays(5));
        todos.Add("waiting: @[Ben]", Today.AddDays(-1));
        WriteFile(Path.Combine(CalendarStore.FolderName, "work.ics"),
            "BEGIN:VCALENDAR\r\nBEGIN:VEVENT\r\nSUMMARY:Standup\r\nLOCATION:Room\r\nDTSTART:20261116T093000\r\n"
            + "DTEND:20261116T094500\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n");
        WriteFile(Path.Combine(CalendarStore.FolderName, "bad.ics"), "not a calendar");
        CalendarLink link = new CalendarLink(root);
        link.Set(FakeHttpHandler.Link);
        CalendarFeed feed = new CalendarFeed(root, link, FakeHttpHandler.Status(HttpStatusCode.NotFound), () => Now);

        string text = Compose(feed);

        string daily = DailyNote.Compose(Todos(), Calendar(), feed, Today);
        // Job 584: the daily note is bullet form; its appointment lines are children two spaces in.
        string appointments = string.Concat(daily.Split("- ## Appointments\n")[1].Split("- ## Todos\n")[0]
            .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line[2..] + "\n"));
        Assert.Equal(
            "- 09:30-09:45 Standup (Room)\n- Can't read calendar/bad.ics.\n- Can't download the Exchange calendar (HTTP 404).\n",
            appointments);
        Assert.Equal(
            "Yesterday (2026-11-13)\n- Nothing logged.\n\nToday\n"
            + appointments
            + "- overdue (due 2026-11-01)\n- due today\n\nBlocked\n"
            + "- Ben (follow up 2026-11-15)\n- Anna: the report (follow up 2026-11-21)\n",
            text);
    }

    // AC-4: the ok feed's events are listed, and with appointments only there is no "Nothing planned.".
    [Fact]
    public void Compose_FeedOk_Listed()
    {
        CalendarLink link = new CalendarLink(root);
        link.Set(FakeHttpHandler.Link);
        CalendarFeed feed = new CalendarFeed(
            root,
            link,
            FakeHttpHandler.Ok("BEGIN:VCALENDAR\r\nBEGIN:VEVENT\r\nSUMMARY:Sync\r\nDTSTART:20261116T100000\r\n"
                + "DTEND:20261116T103000\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n"),
            () => Now);

        Assert.Contains("\n\nToday\n- 10:00-10:30 Sync\n\nBlocked\n", Compose(feed), StringComparison.Ordinal);
    }

    // AC-6: a bad todos.json: its line in all three blocks; the appointment lines still show.
    [Fact]
    public void Compose_TodosUnreadable()
    {
        WriteFile(TodoStore.FileName, "{ broken");
        WriteFile(Path.Combine(CalendarStore.FolderName, "bad.ics"), "not a calendar");

        string text = Standup.Compose(Todos(), Calendar(), null, Today, Zone, out bool unreadable);

        Assert.True(unreadable);
        Assert.Equal(
            "Yesterday (2026-11-13)\n- Can't read todos.json.\n\nToday\n- Can't read calendar/bad.ics.\n"
            + "- Can't read todos.json.\n\nBlocked\n- Can't read todos.json.\n",
            text);
        Assert.Equal("{ broken", File.ReadAllText(Path.Combine(root, TodoStore.FileName)));
    }

    // AC-11: composing writes nothing: todos.json and the data folder stay as they were, and
    // neither context.db nor settings.json appears.
    [Fact]
    public void Compose_WritesNothing()
    {
        Todos().Add("waiting: @[Anna] x", Today);
        Done("done", new DateTime(2026, 11, 13, 9, 0, 0, DateTimeKind.Utc));
        SortedDictionary<string, string> before = FileSnapshot.Take(root);

        Compose();

        Assert.Equal(before, FileSnapshot.Take(root));
        Assert.False(File.Exists(Path.Combine(root, TagIndex.FileName)));
        Assert.False(File.Exists(Path.Combine(root, SettingsStore.FileName)));
    }

    // AC-8: no note: it is created first, then the section appended after a blank line; twice gives the same bytes.
    [Fact]
    public void RefreshStandup_MissingNote_CreatesAndAppends_SameBytesTwice()
    {
        NoteStore notes = new NoteStore(root);
        DayEnd dayEnd = new DayEnd(notes, Todos(), Calendar(), null);

        DayEndResult first = dayEnd.RefreshStandup(Today, Zone);
        string path = Path.Combine(root, "2026-11-16.md");
        byte[] once = File.ReadAllBytes(path);
        DayEndResult second = dayEnd.RefreshStandup(Today, Zone);

        Assert.Equal(DayEndKind.Done, first.Kind);
        Assert.True(first.Changed);
        Assert.Equal(DayEndKind.Done, second.Kind);
        Assert.False(second.Changed);
        Assert.Equal(once, File.ReadAllBytes(path));
        // Job 584 AC-16: on the new (bullet-form) daily note the standup is one bullet, its labels children and their
        // lines grandchildren, blank lines dropped.
        string nested = string.Concat(Compose().Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => (line.StartsWith("- ", StringComparison.Ordinal) ? "    " : "  - ") + line + "\n"));
        Assert.Equal(
            DailyNote.Compose(Todos(), Calendar(), null, Today) + "- ## Standup\n" + nested,
            File.ReadAllText(path));
        Assert.StartsWith(
            "  - Yesterday (2026-11-13)\n    - Nothing logged.\n  - Today\n",
            nested,
            StringComparison.Ordinal);
    }

    // Job 584 AC-16: an existing standup bullet is replaced in place; the bullets around it keep their order.
    [Fact]
    public void RefreshStandup_BulletNote_ReplacesOnlyItsBullet()
    {
        WriteFile("2026-11-16.md", "# 2026-11-16\n- ## Standup\n  - old\n    - line\n- ## Notes\n  - keep\n");
        DayEnd dayEnd = new DayEnd(new NoteStore(root), Todos(), Calendar(), null);

        Assert.Equal(DayEndKind.Done, dayEnd.RefreshStandup(Today, Zone).Kind);

        string text = File.ReadAllText(Path.Combine(root, "2026-11-16.md"));
        Assert.StartsWith("# 2026-11-16\n- ## Standup\n  - Yesterday (2026-11-13)\n", text, StringComparison.Ordinal);
        Assert.EndsWith("    - Nothing blocked.\n- ## Notes\n  - keep\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain("old", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\n\n", text, StringComparison.Ordinal);
    }

    // AC-8: an existing section is replaced up to the next heading; the rest stays byte for byte, CRLF line ends kept.
    [Fact]
    public void RefreshStandup_ReplacesSection()
    {
        WriteFile("2026-11-16.md", "# 2026-11-16\r\n\r\nnotes\r\n\r\n## Standup\r\n\r\nold\r\nlines\r\n\r\n## Later\r\nkeep\r\n");
        DayEnd dayEnd = new DayEnd(new NoteStore(root), Todos(), Calendar(), null);

        Assert.Equal(DayEndKind.Done, dayEnd.RefreshStandup(Today, Zone).Kind);

        string text = File.ReadAllText(Path.Combine(root, "2026-11-16.md"));
        Assert.Equal(
            ("# 2026-11-16\n\nnotes\n\n## Standup\n\n" + Compose() + "\n## Later\nkeep\n").Replace("\n", "\r\n", StringComparison.Ordinal),
            text);
    }

    // AC-9: a sensitive daily note is neither read nor written, and nothing is created.
    [Fact]
    public void RefreshStandup_Sensitive_Untouched()
    {
        WriteFile("2026-11-16.ctxs", "{\"v\":1,\"text\":\"c2VhbGVk\"}");
        SortedDictionary<string, string> before = FileSnapshot.Take(root);
        DayEnd dayEnd = new DayEnd(new NoteStore(root), Todos(), Calendar(), null);

        DayEndResult result = dayEnd.RefreshStandup(Today, Zone);

        Assert.Equal(DayEndKind.Sensitive, result.Kind);
        Assert.Equal("2026-11-16", result.Name);
        Assert.Equal(before, FileSnapshot.Take(root));
    }

    // 361 AC-10: the standup reads todos.json only; a todo found only in the archive is not shown.
    [Fact]
    public void Compose_ArchivedTodo_NotShown()
    {
        TodoArchiveFile.Archive(root, Guid.NewGuid(), "archived friday", new DateTime(2026, 11, 13, 9, 0, 0, DateTimeKind.Utc));

        Assert.StartsWith(
            "Yesterday (2026-11-13)\n- Nothing logged.\n\nToday\n",
            Compose(),
            StringComparison.Ordinal);
    }

    // 958: the test exception's message, asserted absent from every output.
    private const string Marker = "SECRET-MARKER /x/y";

    private const string WorkIcs =
        "BEGIN:VCALENDAR\r\nBEGIN:VEVENT\r\nSUMMARY:Standup\r\nDTSTART:20261116T093000\r\n"
        + "DTEND:20261116T094500\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n";

    // A calendar store whose parse throws something other than a FormatException.
    private CalendarStore ThrowingCalendar() =>
        new(root, Zone) { BeforeParse = () => throw new InvalidOperationException(Marker) };

    // 958 AC-1, AC-10: a calendar parse that throws a non-FormatException gives the calendar line in place of the
    // appointment lines; the due todos and the other blocks are unchanged.
    [Fact]
    public void Compose_CalendarThrows_LineInPlace_TodosKept()
    {
        TodoStore todos = Todos();
        todos.Add("call Anna", Today);
        todos.Add("waiting: @[Ben]", Today.AddDays(2));
        Done("shipped", new DateTime(2026, 11, 13, 9, 0, 0, DateTimeKind.Utc));
        WriteFile(Path.Combine(CalendarStore.FolderName, "work.ics"), WorkIcs);

        string text = Standup.Compose(
            Todos(), ThrowingCalendar(), null, Today, Zone, out bool todosUnreadable, out bool calendarUnreadable);

        Assert.Equal(
            "Yesterday (2026-11-13)\n- Done: shipped\n\nToday\n- Can't read the calendar.\n- call Anna\n\nBlocked\n"
            + "- Ben (follow up 2026-11-18)\n",
            text);
        Assert.False(todosUnreadable);
        Assert.True(calendarUnreadable);
        Assert.DoesNotContain("SECRET", text, StringComparison.Ordinal);
        Assert.DoesNotContain("/x/y", text, StringComparison.Ordinal);
        Assert.DoesNotContain(nameof(InvalidOperationException), text, StringComparison.Ordinal);
        Assert.DoesNotContain("work.ics", text, StringComparison.Ordinal);
    }

    // 958: a readable calendar sets no calendar flag.
    [Fact]
    public void Compose_CalendarReadable_FlagFalse()
    {
        WriteFile(Path.Combine(CalendarStore.FolderName, "work.ics"), WorkIcs);

        string text = Standup.Compose(Todos(), Calendar(), null, Today, Zone, out _, out bool calendarUnreadable);

        Assert.False(calendarUnreadable);
        Assert.Contains("\nToday\n- 09:30-09:45 Standup\n", text, StringComparison.Ordinal);
    }

    // 958 AC-2: a callee that throws something unexpected gives a result kind, never an exception; the note stays.
    [Fact]
    public void RefreshStandup_ThrowingCallee_WriteFailed()
    {
        WriteFile("2026-11-16.md", "# 2026-11-16\n\nnotes\n");
        DayEnd dayEnd = new DayEnd(new NoteStore(root), Todos(), Calendar(), null)
        {
            BeforeNoteSave = () => throw new InvalidOperationException(Marker),
        };

        DayEndResult result = dayEnd.RefreshStandup(Today, Zone);

        Assert.Equal(DayEndKind.WriteFailed, result.Kind);
        Assert.Equal("2026-11-16", result.Name);
        Assert.False(result.Changed);
        Assert.Equal("# 2026-11-16\n\nnotes\n", File.ReadAllText(Path.Combine(root, "2026-11-16.md")));
    }

    // 958 AC-1, AC-2: with a throwing calendar the section is still written into the existing note, holding the line.
    [Fact]
    public void RefreshStandup_CalendarThrows_WritesLine()
    {
        WriteFile("2026-11-16.md", "# 2026-11-16\n\nnotes\n");
        WriteFile(Path.Combine(CalendarStore.FolderName, "work.ics"), WorkIcs);
        DayEnd dayEnd = new DayEnd(new NoteStore(root), Todos(), ThrowingCalendar(), null);

        DayEndResult result = dayEnd.RefreshStandup(Today, Zone);

        Assert.Equal(DayEndKind.Done, result.Kind);
        Assert.True(result.Changed);
        string text = File.ReadAllText(Path.Combine(root, "2026-11-16.md"));
        Assert.Contains("## Standup\n\nYesterday (2026-11-13)\n- Nothing logged.\n\nToday\n- Can't read the calendar.\n",
            text, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRET", text, StringComparison.Ordinal);
    }
}
