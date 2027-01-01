namespace Context.Tests;

public sealed class CalendarStoreTests : IDisposable
{
    private static readonly DateOnly Today = new(2026, 10, 29);

    private readonly string root;
    private readonly string folder;

    public CalendarStoreTests()
    {
        root = Path.Combine(Path.GetTempPath(), "context-calendar-" + Guid.NewGuid().ToString("N"));
        folder = Path.Combine(root, CalendarStore.FolderName);
    }

    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private CalendarDay Day() => new CalendarStore(root, IcsParserTests.Zone).Day(Today);

    private void Write(string name, params string[] events)
    {
        Directory.CreateDirectory(folder);
        string text = "BEGIN:VCALENDAR\r\n" + string.Concat(events) + "END:VCALENDAR\r\n";
        File.WriteAllText(Path.Combine(folder, name), text);
    }

    private static string Event(string title, string start, string? end = null, string extra = "")
    {
        string endLine = end is null ? string.Empty : $"DTEND{end}\r\n";
        return $"BEGIN:VEVENT\r\nSUMMARY:{title}\r\nDTSTART{start}\r\n{endLine}{extra}END:VEVENT\r\n";
    }

    private static string[] Titles(CalendarDay day) => day.Appointments.Select(a => a.Title).ToArray();

    // 132 AC-7: an .ics file that starts with the old magic bytes is just a file that is not a calendar.
    [Fact]
    public void Day_FileStartingWithTheOldMagicBytes_IsUnreadableLikeAnyBadFile_OthersStillRead()
    {
        Write("good.ics", Event("Standup", ":20261029T090000"));
        byte[] bytes = [0x00, 0x43, 0x54, 0x58, 0x45, 0x01, 0x02, 0x03];
        string old = Path.Combine(folder, "old.ics");
        File.WriteAllBytes(old, bytes);

        CalendarDay day = Day();

        Assert.Equal(["Standup"], Titles(day));
        Assert.Equal(["old.ics"], day.Unreadable);
        Assert.Equal(bytes, File.ReadAllBytes(old));
    }

    // 132 AC-7: with a calendar header after them, the old magic bytes are read as plain text like any others.
    [Fact]
    public void ReadText_ReturnsTheBytesAsText_WhateverTheyStartWith()
    {
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, "old.ics");
        File.WriteAllBytes(path, [0x00, 0x43, 0x54, 0x58, 0x45, .. "\nBEGIN:VCALENDAR\n"u8]);

        Assert.Equal("\0CTXE\nBEGIN:VCALENDAR\n", CalendarStore.ReadText(path));
    }

    // AC-4
    [Fact]
    public void Day_NoFolder_IsEmpty()
    {
        CalendarDay day = Day();

        Assert.Empty(day.Appointments);
        Assert.Empty(day.Unreadable);
        Assert.False(Directory.Exists(folder));
    }

    // AC-2
    [Fact]
    public void Day_KeepsOnlyEventsOverlappingToday()
    {
        Write(
            "a.ics",
            Event("yesterday", ":20261028T100000", ":20261028T110000"),
            Event("ends at midnight", ":20261028T230000", ":20261029T000000"),
            Event("over midnight", ":20261028T230000", ":20261029T010000"),
            Event("late", ":20261029T220000", ":20261030T020000"),
            Event("tomorrow", ":20261030T000000", ":20261030T010000"),
            Event("zero today", ":20261029T000000"),
            Event("zero tomorrow", ":20261030T000000"),
            Event("multi-day", ";VALUE=DATE:20261027", ";VALUE=DATE:20261031"),
            Event("all day yesterday", ";VALUE=DATE:20261028"),
            Event("all day today", ";VALUE=DATE:20261029"),
            Event("cancelled", ":20261029T100000", null, "STATUS:CANCELLED\r\n"),
            Event("utc late", ":20261029T233000Z"));

        CalendarDay day = Day();

        Assert.Equal(
            ["multi-day", "all day today", "over midnight", "zero today", "late"],
            Titles(day));
    }

    // AC-2: all-day first, then start, then title ignoring case; events from every file.
    [Fact]
    public void Day_SortsAcrossFiles()
    {
        Write("b.ics", Event("beta", ":20261029T100000"), Event("Alpha", ":20261029T100000"));
        Write("a.ICS", Event("early", ":20261029T080000"), Event("zz all", ";VALUE=DATE:20261029"));
        Write("c.ics", Event("aa all", ";VALUE=DATE:20261029"));

        CalendarDay day = Day();

        Assert.Equal(["aa all", "zz all", "early", "Alpha", "beta"], Titles(day));
        Assert.Empty(day.Unreadable);
    }

    // Scope: only top-level *.ics files.
    [Fact]
    public void Day_IgnoresSubfoldersAndOtherFiles()
    {
        Write("x.txt", Event("txt", ":20261029T100000"));
        Write("x.icsx", Event("icsx", ":20261029T100000"));
        Directory.CreateDirectory(Path.Combine(folder, "sub"));
        File.WriteAllText(
            Path.Combine(folder, "sub", "y.ics"),
            "BEGIN:VCALENDAR\r\n" + Event("sub", ":20261029T100000") + "END:VCALENDAR\r\n");
        Directory.CreateDirectory(Path.Combine(folder, "dir.ics"));

        CalendarDay day = Day();

        Assert.Empty(day.Appointments);
        Assert.Empty(day.Unreadable);
    }

    // AC-5
    [Fact]
    public void Day_BadAndLargeFiles_AreUnreadable_OthersStillRead()
    {
        Write("good.ics", Event("good", ":20261029T100000"));
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "notes.ics"), "just some text");
        string big = Path.Combine(folder, "big.ics");
        using (FileStream stream = new FileStream(big, FileMode.CreateNew))
        {
            stream.SetLength(CalendarStore.MaxFileBytes + 1);
        }

        CalendarDay day = Day();

        Assert.Equal(["good"], Titles(day));
        Assert.Equal(["big.ics", "notes.ics"], day.Unreadable);
        Assert.Equal(CalendarStore.MaxFileBytes + 1, new FileInfo(big).Length);
    }

    // AC-5: exactly at the cap is still read.
    [Fact]
    public void Day_FileAtCap_IsRead()
    {
        Directory.CreateDirectory(folder);
        string text = "BEGIN:VCALENDAR\r\n" + Event("cap", ":20261029T100000") + "END:VCALENDAR\r\n";
        string padded = text + new string(' ', (int)CalendarStore.MaxFileBytes - text.Length);
        File.WriteAllText(Path.Combine(folder, "cap.ics"), padded);

        Assert.Equal(["cap"], Titles(Day()));
    }

    // A UTF-8 BOM doesn't hide BEGIN:VCALENDAR.
    [Fact]
    public void Day_Utf8Bom_IsRead()
    {
        Directory.CreateDirectory(folder);
        string text = "BEGIN:VCALENDAR\r\n" + Event("Café", ":20261029T100000") + "END:VCALENDAR\r\n";
        File.WriteAllText(Path.Combine(folder, "bom.ics"), text, new System.Text.UTF8Encoding(true));

        Assert.Equal(["Café"], Titles(Day()));
    }

    // 162 AC-7: an occurrence over midnight shows on both days; yesterday's and today's both touch today.
    [Fact]
    public void Day_RecurringOverMidnight_ShowsOnBothDays()
    {
        Write("late.ics", Event("Night shift", ":20261001T230000", ":20261002T010000", "RRULE:FREQ=DAILY\r\n"));

        CalendarDay day = Day();

        Assert.Equal(
            [new DateTime(2026, 10, 28, 23, 0, 0), new DateTime(2026, 10, 29, 23, 0, 0)],
            day.Appointments.Select(a => a.Start));
        Assert.Equal(new DateTime(2026, 10, 29, 1, 0, 0), day.Appointments[0].End);
        Assert.Empty(day.Unreadable);
    }

    // 162 AC-7: a daily series from 1990 without COUNT shows today.
    [Fact]
    public void Day_DailySeriesFrom1990_ShowsToday()
    {
        Write("old.ics", Event("Standup", ":19900101T090000", ":19900101T091500", "RRULE:FREQ=DAILY\r\n"));

        Appointment a = Assert.Single(Day().Appointments);

        Assert.Equal(new DateTime(2026, 10, 29, 9, 0, 0), a.Start);
        Assert.Equal(new DateTime(2026, 10, 29, 9, 15, 0), a.End);
    }

    // 162 AC-10: All keeps one entry per VEVENT.
    [Fact]
    public void All_RecurringEvent_OneEntry()
    {
        Write("old.ics", Event("Standup", ":19900101T090000", ":19900101T091500", "RRULE:FREQ=DAILY\r\n"));

        Appointment a = Assert.Single(new CalendarStore(root, IcsParserTests.Zone).All([]).Appointments);

        Assert.Equal(new DateTime(1990, 1, 1, 9, 0, 0), a.Start);
    }

    // 162 AC-8, AC-9, 1167 AC-7: a file just under 5 MB of rules that never match (and of bad rules) spends at most
    // MaxSteps steps, and is not unreadable; the good event after them still shows. Work is counted, never timed, so a
    // busy machine changes nothing. MaxSteps is written out on purpose: raising RecurrenceBudget.StepsPerParse fails here.
    [Fact]
    public void Day_HostileRules_FastAndReadable()
    {
        const int MaxSteps = 1_000_000;
        string[] rules =
        [
            "RRULE:FREQ=DAILY;BYMONTH=2;BYMONTHDAY=31",
            "RRULE:FREQ=YEARLY;COUNT=2000000000;BYMONTH=2;BYMONTHDAY=30",
            "RRULE:FREQ=DAILY;COUNT=2000000000;BYMONTH=2;BYMONTHDAY=31",
            "RRULE:FREQ=YEARLY;BYDAY=MO,TU,WE,TH,FR,SA,SU,-1MO,-2MO,-3MO,1SU,2SU,3SU;BYMONTH=2;BYMONTHDAY=31",
            "RRULE:FREQ=HOURLY;BYSETPOS=1",
        ];
        System.Text.StringBuilder text = new System.Text.StringBuilder("BEGIN:VCALENDAR\r\n");
        int i = 0;
        while (text.Length < CalendarStore.MaxFileBytes - 4096)
        {
            text.Append(Event("x", ":00010101T090000", null, rules[i % rules.Length] + "\r\n"));
            i++;
        }

        text.Append(Event("Real", ":20261029T100000"));
        text.Append("END:VCALENDAR\r\n");
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, "hostile.ics");
        File.WriteAllText(path, text.ToString());
        Assert.True(new FileInfo(path).Length <= CalendarStore.MaxFileBytes);
        string hostile = File.ReadAllText(path);

        // The budget Parse makes itself when it gets none, as in the app.
        RecurrenceBudget standard = new RecurrenceBudget();
        _ = IcsParser.Parse(hostile, IcsParserTests.Zone, Today, findSystemZone: null, standard);
        Assert.True(standard.Used <= MaxSteps, $"the hostile file used {standard.Used} steps; the limit is {MaxSteps}");

        // The control: only the budget stops these rules, so with a larger one the same file uses more.
        RecurrenceBudget larger = new RecurrenceBudget(2 * MaxSteps);
        _ = IcsParser.Parse(hostile, IcsParserTests.Zone, Today, findSystemZone: null, larger);
        Assert.True(larger.Used > MaxSteps, $"with a larger budget the hostile file used only {larger.Used} steps");

        CalendarDay day = Day();
        Assert.Empty(day.Unreadable);
        Assert.Equal(["Real"], Titles(day));
    }

    // 1171 AC-2, AC-6, AC-7: for a month grid each count is the length of that day's list, for every kind of appointment
    // in files and the cached feed, and each text is parsed once for the whole grid.
    [Fact]
    public void Counts_EveryDayOfTheGrid_AsTheDayList_EachTextParsedOnce()
    {
        Write(
            "a.ics",
            Event("Single", ":20261029T100000", ":20261029T110000"),
            Event("Past", ":20261001T100000", ":20261001T110000"),
            Event("Late", ":20261030T230000", ":20261031T010000"),
            Event("Ends at midnight", ":20261030T230000", ":20261031T000000"),
            Event("All day", ";VALUE=DATE:20261103"),
            Event("Trip", ";VALUE=DATE:20261105", ";VALUE=DATE:20261109"),
            Event("Long before and after", ";VALUE=DATE:20260901", ";VALUE=DATE:20261201"),
            Event("Zero length", ":20261110T090000", ":20261110T090000"),
            Event("Zero at midnight", ":20261111T000000", ":20261111T000000"),
            Event("Declined", ":20261112T090000", ":20261112T100000", "ATTENDEE;PARTSTAT=DECLINED:mailto:a@example.com\r\n"),
            Event("Cancelled", ":20261112T090000", ":20261112T100000", "STATUS:CANCELLED\r\n"));
        Write(
            "b.ics",
            "BEGIN:VEVENT\r\nUID:daily@example.com\r\nSUMMARY:Daily\r\nDTSTART:20261005T090000\r\nDTEND:20261005T093000\r\n"
            + "RRULE:FREQ=DAILY;UNTIL=20261020T235959\r\nEXDATE:20261007T090000\r\nEND:VEVENT\r\n",
            "BEGIN:VEVENT\r\nUID:daily@example.com\r\nRECURRENCE-ID:20261008T090000\r\nSUMMARY:Moved\r\n"
            + "DTSTART:20261024T090000\r\nDTEND:20261024T093000\r\nEND:VEVENT\r\n",
            Event("Weekly nights", ":20260105T220000", ":20260106T020000", "RRULE:FREQ=WEEKLY\r\n"));
        File.WriteAllText(Path.Combine(folder, "broken.ics"), "no calendar");
        string cached = "BEGIN:VCALENDAR\r\n" + Event("Feed", ":20261029T100000", ":20261029T110000", "RRULE:FREQ=WEEKLY;COUNT=3\r\n")
            + "END:VCALENDAR\r\n";
        DateOnly first = new DateOnly(2026, 9, 28);
        int parses = 0;
        CalendarStore store = new CalendarStore(root, IcsParserTests.Zone) { BeforeParse = () => parses++ };

        IReadOnlyList<int> counts = store.Counts(first, 42, cached);

        Assert.Equal(4, parses);
        int[] expected = Enumerable.Range(0, 42)
            .Select(first.AddDays)
            .Select(day => store.Day(day, IcsParser.Parse(cached, IcsParserTests.Zone, day)).Appointments.Count)
            .ToArray();
        Assert.Equal(expected, counts);
        int On(int month, int day) => counts[new DateOnly(2026, month, day).DayNumber - first.DayNumber];
        Assert.Equal(3, On(10, 29));
        Assert.Equal((3, 2), (On(10, 30), On(10, 31)));
        Assert.Equal((3, 1, 2), (On(10, 6), On(10, 7), On(10, 24)));
        Assert.Equal((3, 2, 2, 1), (On(11, 5), On(11, 6), On(11, 8), On(10, 4)));
    }

    // 1171 AC-6: the last days of the calendar's range and of .NET's count without an overflow; no folder counts nothing.
    [Fact]
    public void Counts_NoFolder_AndNotCalendarText_Zero()
    {
        CalendarStore store = new CalendarStore(root, IcsParserTests.Zone);

        Assert.Equal(new int[42], store.Counts(new DateOnly(2100, 11, 29), 42, cached: null));
        Assert.Equal(new int[42], store.Counts(new DateOnly(2026, 9, 28), 42, "no calendar"));
    }

    // 1171 AC-7: a month of hostile rules spends one parse's budget, not one per day; the good event still counts.
    [Fact]
    public void Counts_HostileRules_OneBudgetForTheMonth()
    {
        System.Text.StringBuilder text = new System.Text.StringBuilder("BEGIN:VCALENDAR\r\n");
        text.Append(Event("Real", ":20261029T100000"));
        string hostileEvent = Event("x", ":00010101T090000", null, "RRULE:FREQ=DAILY;BYMONTH=2;BYMONTHDAY=31\r\n");
        while (text.Length < CalendarStore.MaxFileBytes - 4096)
        {
            text.Append(hostileEvent);
        }

        text.Append("END:VCALENDAR\r\n");
        string hostile = text.ToString();
        DateOnly first = new DateOnly(2026, 9, 28);

        RecurrenceBudget standard = new RecurrenceBudget();
        Assert.Single(IcsParser.Range(hostile, IcsParserTests.Zone, first, first.AddDays(41), findSystemZone: null, standard));
        Assert.True(standard.Used <= RecurrenceBudget.StepsPerParse, $"{standard.Used} steps");

        // The control: only the budget stops these rules.
        RecurrenceBudget larger = new RecurrenceBudget(2 * RecurrenceBudget.StepsPerParse);
        Assert.Single(IcsParser.Range(hostile, IcsParserTests.Zone, first, first.AddDays(41), findSystemZone: null, larger));
        Assert.True(larger.Used > RecurrenceBudget.StepsPerParse, $"{larger.Used} steps");

        Assert.Equal(1, new CalendarStore(root, IcsParserTests.Zone).Counts(first, 42, hostile).Sum());
    }

    // 1171 AC-7: a file over the size limit is not read.
    [Fact]
    public void Counts_FileOverTheLimit_NotCounted()
    {
        Write("big.ics", Event("Real", ":20261029T100000"), "X-PAD:" + new string('x', (int)CalendarStore.MaxFileBytes) + "\r\n");

        Assert.Equal(new int[42], new CalendarStore(root, IcsParserTests.Zone).Counts(new DateOnly(2026, 9, 28), 42, cached: null));
    }

    // Job 944 AC-5: a cancelled series in a calendar file shows its confirmed override, moved to today, and nothing else.
    [Fact]
    public void Day_CancelledSeriesConfirmedOverride_ShowsOverride()
    {
        Write(
            "work.ics",
            "BEGIN:VEVENT\r\nUID:abc@example.com\r\nSUMMARY:Weekly\r\nSTATUS:CANCELLED\r\n"
            + "DTSTART;TZID=Europe/Berlin:20261006T100000\r\nDTEND;TZID=Europe/Berlin:20261006T110000\r\n"
            + "RRULE:FREQ=WEEKLY\r\nEND:VEVENT\r\n",
            "BEGIN:VEVENT\r\nUID:abc@example.com\r\nRECURRENCE-ID;TZID=Europe/Berlin:20261027T100000\r\n"
            + "SUMMARY:Weekly (moved)\r\nSTATUS:CONFIRMED\r\nDTSTART;TZID=Europe/Berlin:20261029T150000\r\n"
            + "DTEND;TZID=Europe/Berlin:20261029T153000\r\nEND:VEVENT\r\n");

        CalendarDay day = Day();

        Assert.Equal(["Weekly (moved)"], Titles(day));
        Assert.Empty(day.Unreadable);
    }

    // Job 227 AC-4: private and confidential events in a calendar file are left out of the day.
    [Fact]
    public void Day_PrivateEventsInFile_LeftOut()
    {
        Write(
            "work.ics",
            Event("Open", ":20261029T090000"),
            Event("Secret", ":20261029T100000", extra: "CLASS:PRIVATE\r\n"),
            Event("Hush", ":20261029T110000", extra: "CLASS:confidential\r\n"),
            Event("Public", ":20261029T120000", extra: "CLASS:PUBLIC\r\n"));

        CalendarDay day = Day();

        Assert.Equal(["Open", "Public"], Titles(day));
        Assert.Empty(day.Unreadable);
    }

    // Job 227 AC-4: the feed's events (passed as extra) come through the parser, so its private ones are gone too.
    [Fact]
    public void Day_PrivateFeedEventsAsExtra_LeftOut()
    {
        string feed = "BEGIN:VCALENDAR\r\n" + Event("Feed open", ":20261029T090000")
            + Event("Feed secret", ":20261029T100000", extra: "CLASS:PRIVATE\r\n") + "END:VCALENDAR\r\n";
        CalendarFeedResult result = new CalendarFeedResult(CalendarFeedStatus.Fresh, feed, null, null);
        IReadOnlyList<Appointment> extra = CurrentView.FeedEvents(result, IcsParserTests.Zone, Today);
        Write("work.ics", Event("File open", ":20261029T080000"));

        CalendarDay day = new CalendarStore(root, IcsParserTests.Zone).Day(Today, extra);

        Assert.Equal(["File open", "Feed open"], Titles(day));
    }

    // 275 AC-1: a FIFO .ics with no writer next to a valid file doesn't hang the day; the valid file's events show.
    [Fact(Timeout = 30_000)]
    public async Task Day_FifoNextToValidFile_DoesNotHang()
    {
        Write("a.ics", Event("Standup", ":20261029T090000", ":20261029T093000"));
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using (System.Diagnostics.Process mkfifo = System.Diagnostics.Process.Start("mkfifo", Path.Combine(folder, "x.ics")))
        {
            mkfifo.WaitForExit();
        }

        CalendarDay day = await Task.Run(Day);

        Assert.Equal(["Standup"], Titles(day));
    }

    // 275 AC-1: ReadText reads a file of exactly MaxFileBytes and refuses one a byte bigger.
    [Fact]
    public void ReadText_AtAndOverMaxFileBytes()
    {
        Directory.CreateDirectory(folder);
        string exact = Path.Combine(folder, "exact.ics");
        File.WriteAllText(exact, "BEGIN:VCALENDAR" + new string(' ', (int)CalendarStore.MaxFileBytes - 15));
        string over = Path.Combine(folder, "over.ics");
        File.WriteAllText(over, "BEGIN:VCALENDAR" + new string(' ', (int)CalendarStore.MaxFileBytes - 14));

        string? text = CalendarStore.ReadText(exact);

        Assert.NotNull(text);
        Assert.Equal(CalendarStore.MaxFileBytes, text.Length);
        Assert.StartsWith("BEGIN:VCALENDAR", text);
        Assert.Null(CalendarStore.ReadText(over));
    }
}
