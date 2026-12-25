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

    // 238: how many times slower than the plain baseline file the hostile file may parse. Measured idle (Apple
    // M-series, best of 3 each): hostile/baseline ≈ 0.8 (190 ms against 237 ms); 4.0 is 5 times that, so a busy
    // machine slows both runs alike and passes, while a parser that spends 10 times as long on the hostile rules (job
    // 535 AC-4: a 100,000,000-step budget made it 3.9 s, 16.5 times the baseline) fails.
    private const double HostileSlowdownLimit = 4.0;

    // 162 AC-8, AC-9 (bound since job 535): a file just under 5 MB of rules that never match (and of bad rules) parses
    // within HostileSlowdownLimit times a plain file of the same size, and is not unreadable; the good event after them
    // still shows. Both files run through the same CalendarStore.Day, interleaved, best of 3 each, so machine load
    // weighs on both alike.
    [Fact]
    public void Day_HostileRules_FastAndReadable()
    {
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
        File.WriteAllText(Path.Combine(folder, "hostile.ics"), text.ToString());
        Assert.True(new FileInfo(Path.Combine(folder, "hostile.ics")).Length <= CalendarStore.MaxFileBytes);

        // The baseline: plain events without a rule, on another day, up to the same size, in a data folder of its own.
        string baselineRoot = Path.Combine(root, "baseline");
        string baselineFolder = Path.Combine(baselineRoot, CalendarStore.FolderName);
        System.Text.StringBuilder plain = new System.Text.StringBuilder("BEGIN:VCALENDAR\r\n");
        while (plain.Length < text.Length - 64)
        {
            plain.Append(Event("x", ":20250101T090000"));
        }

        plain.Append(Event("Real", ":20261029T100000"));
        plain.Append("END:VCALENDAR\r\n");
        Directory.CreateDirectory(baselineFolder);
        File.WriteAllText(Path.Combine(baselineFolder, "plain.ics"), plain.ToString());
        Assert.True(new FileInfo(Path.Combine(baselineFolder, "plain.ics")).Length <= CalendarStore.MaxFileBytes);
        CalendarStore baselineStore = new CalendarStore(baselineRoot, IcsParserTests.Zone);

        TimeSpan hostileBest = TimeSpan.MaxValue;
        TimeSpan baselineBest = TimeSpan.MaxValue;
        CalendarDay day = null!;
        CalendarDay baselineDay = null!;
        for (int run = 0; run < 3; run++)
        {
            System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();
            baselineDay = baselineStore.Day(Today);
            watch.Stop();
            baselineBest = watch.Elapsed < baselineBest ? watch.Elapsed : baselineBest;

            watch.Restart();
            day = Day();
            watch.Stop();
            hostileBest = watch.Elapsed < hostileBest ? watch.Elapsed : hostileBest;
        }

        Assert.True(
            hostileBest.TotalMilliseconds <= HostileSlowdownLimit * baselineBest.TotalMilliseconds,
            $"hostile best of 3 took {hostileBest.TotalMilliseconds:F0} ms, the plain baseline {baselineBest.TotalMilliseconds:F0} ms; "
            + $"the limit is {HostileSlowdownLimit} times the baseline");
        Assert.Equal(["Real"], Titles(baselineDay));
        Assert.Empty(day.Unreadable);
        Assert.Equal(["Real"], Titles(day));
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
