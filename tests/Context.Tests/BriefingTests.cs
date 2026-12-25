using System.Text;

namespace Context.Tests;

// 172: the morning briefing in Core (compose AC-3, ensure AC-4, when to write AC-5).
public sealed class BriefingTests : IDisposable
{
    private const string SealedFixture = "{\"v\":1,\"text\":\"c2VhbGVk\"}";

    private static readonly DateOnly Today = new(2026, 11, 13);

    private readonly string parent;
    private readonly string root;
    private DateTime clock = new(2026, 11, 1, 9, 0, 0, DateTimeKind.Utc);

    public BriefingTests()
    {
        parent = Path.Combine(Path.GetTempPath(), "context-briefing-" + Guid.NewGuid().ToString("N"));
        root = Path.Combine(parent, "Context");
    }

    public void Dispose()
    {
        if (Directory.Exists(parent))
        {
            Directory.Delete(parent, recursive: true);
        }
    }

    private TodoStore Todos() => new(root, () => clock = clock.AddMinutes(1));

    private NoteStore Notes() => new(root);

    private CalendarStore Calendar() => new(root, IcsParserTests.Zone);

    private string Compose(
        IReadOnlyList<NoteReview>? reviews = null,
        bool unreadable = false,
        IReadOnlyList<Appointment>? outlook = null,
        string? outlookProblem = null) =>
        Briefing.Compose(
            Todos(),
            Calendar(),
            null,
            Today,
            unreadable ? null : reviews ?? [],
            outlook ?? [],
            outlookProblem);

    // An Outlook appointment of Today in local time, as the Outlook source gives it (job 605).
    private static Appointment Outlook(string title, string? location, int hour, int minute = 0) =>
        new(title, location, Today.ToDateTime(new TimeOnly(hour, minute)), Today.ToDateTime(new TimeOnly(hour + 1, minute)), false);

    // A calendar file in <root>/calendar with the given VEVENTs (job 605).
    private void WriteIcs(string name, params string[] events)
    {
        string folder = Path.Combine(root, CalendarStore.FolderName);
        Directory.CreateDirectory(folder);
        File.WriteAllText(
            Path.Combine(folder, name), "BEGIN:VCALENDAR\r\n" + string.Concat(events) + "END:VCALENDAR\r\n");
    }

    private static string IcsEvent(string title, string startUtc, string endUtc) =>
        $"BEGIN:VEVENT\r\nSUMMARY:{title}\r\nDTSTART:{startUtc}\r\nDTEND:{endUtc}\r\nEND:VEVENT\r\n";

    // The Appointments line DailyNote writes for an appointment of Today.
    private static string Line(Appointment appointment)
    {
        DateTime from = Today.ToDateTime(TimeOnly.MinValue);
        string location = appointment.Location is null ? string.Empty : " (" + appointment.Location + ")";
        return "- " + CurrentView.Time(appointment, from, from.AddDays(1)) + " " + appointment.Title + location + "\n";
    }

    // AC-3, 632 AC-9: the exact page: the daily note's sections byte for byte, then Follow-ups and To review; no
    // Open checkpoint or Flexitime balance section.
    // Job 584 AC-18: the briefing keeps the prose form of the daily note's sections, while a new daily note is now
    // bullet form; the same lines, each in its own form.
    private string ProseDaily()
    {
        StringBuilder text = new StringBuilder();
        text.Append("# ").Append(DailyNote.NameFor(Today)).Append('\n');
        DailyNote.AppendSections(text, Todos(), Calendar(), null, Today, DailyNoteForm.Prose);
        return text.ToString();
    }

    [Fact]
    public void Compose_FullPage_ExactText()
    {
        Todos().Add("call Anna", Today);

        string text = Compose();

        Assert.StartsWith(ProseDaily(), text, StringComparison.Ordinal);
        Assert.Equal(
            "# 2026-11-13\n\n## Appointments\n- No appointments.\n\n## Todos\n- call Anna\n\n## Follow-ups\n- No follow-ups due.\n\n## To review\n- Nothing to review.\n",
            text);
        Assert.DoesNotContain("## Open checkpoint", text, StringComparison.Ordinal);
        Assert.DoesNotContain("## Flexitime balance", text, StringComparison.Ordinal);
    }

    // 243 AC-5: one line per open waiting-for todo due today or earlier, in List() order; an overdue one with its
    // date; future ones, plain todos and done ones left out; text through OneLine; the other sections unchanged.
    [Fact]
    public void Compose_FollowUps_DueAndOverdue()
    {
        TodoStore todos = Todos();
        todos.Add("waiting: @[Anna  Schmidt] send the slides", Today);
        todos.Add("WAITING:\t@[Bob] contract\u0007 draft", Today.AddDays(-2));
        todos.Add("waiting: @[Cleo] later", Today.AddDays(1));
        todos.Add("plain todo", Today);
        TodoItem done = todos.Add("waiting: @[Dora] done already", Today);
        todos.Complete(done);

        string text = Compose();

        Assert.Contains(
            "\n\n## Follow-ups\n- Bob: contract\uFFFD draft (due 2026-11-11)\n- Anna Schmidt: send the slides\n\n## To review\n- Nothing to review.\n",
            text,
            StringComparison.Ordinal);
        Assert.StartsWith(ProseDaily(), text, StringComparison.Ordinal);
        Assert.DoesNotContain("Cleo", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Dora", text, StringComparison.Ordinal);
    }

    // 243 AC-5: none due, and a bad todos.json.
    [Fact]
    public void Compose_FollowUps_NoneAndUnreadable()
    {
        Todos().Add("waiting: @[Cleo] later", Today.AddDays(1));
        Assert.EndsWith("\n\n## Follow-ups\n- No follow-ups due.\n\n## To review\n- Nothing to review.\n", Compose(), StringComparison.Ordinal);

        File.WriteAllText(Path.Combine(root, TodoStore.FileName), "{ broken");
        string text = Compose();
        Assert.EndsWith("\n\n## Follow-ups\n- Can't read todos.json.\n\n## To review\n- Nothing to review.\n", text, StringComparison.Ordinal);
        Assert.StartsWith(ProseDaily(), text, StringComparison.Ordinal);
    }

    // AC-4: creates briefings and the page with the composed text.
    [Fact]
    public void Ensure_CreatesFolderAndPage()
    {
        BriefingResult result = Briefing.Ensure(Notes(), Today, () => Compose());

        Assert.Equal(BriefingKind.Created, result.Kind);
        Assert.Equal("briefings/2026-11-13", result.Name);
        Assert.Equal("# briefings\n", File.ReadAllText(Path.Combine(root, "briefings.md")));
        Assert.Equal(Compose(), File.ReadAllText(Path.Combine(root, "briefings", "2026-11-13.md")));
    }

    // AC-4: an existing briefings note is kept; a second call is Existing without composing; the page is kept.
    [Fact]
    public void Ensure_Existing_ChangesNothing()
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "briefings.md"), "# mine\nkeep\n");
        int composed = 0;

        Assert.Equal(BriefingKind.Created, Briefing.Ensure(Notes(), Today, () => { composed++; return "# 2026-11-13\nbody\n"; }).Kind);
        Assert.Equal("# 2026-11-13\nbody\n", File.ReadAllText(Path.Combine(root, "briefings", "2026-11-13.md")));
        File.WriteAllText(Path.Combine(root, "briefings", "2026-11-13.md"), "# 2026-11-13\nedited\n");

        BriefingResult again = Briefing.Ensure(Notes(), Today, () => { composed++; return "other"; });

        Assert.Equal(BriefingKind.Existing, again.Kind);
        Assert.Equal("briefings/2026-11-13", again.Name);
        Assert.Equal(1, composed);
        Assert.Equal("# mine\nkeep\n", File.ReadAllText(Path.Combine(root, "briefings.md")));
        Assert.Equal("# 2026-11-13\nedited\n", File.ReadAllText(Path.Combine(root, "briefings", "2026-11-13.md")));
    }

    // AC-4: a sensitive briefings note gives Sensitive and nothing is read or written.
    [Fact]
    public void Ensure_SensitiveFolder_WritesNothing()
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "briefings" + NoteStore.SensitiveExtension), SealedFixture);
        SortedDictionary<string, string> before = FileSnapshot.Take(root);
        int composed = 0;

        BriefingResult result = Briefing.Ensure(Notes(), Today, () => { composed++; return Compose(); });

        Assert.Equal(BriefingKind.Sensitive, result.Kind);
        Assert.Equal(0, composed);
        Assert.Equal(before, FileSnapshot.Take(root));
    }

    // AC-5, 632 AC-9: only the start counts, and only on Monday to Friday.
    [Theory]
    [InlineData("2026-11-09", true, true)]
    [InlineData("2026-11-13", true, true)]
    [InlineData("2026-11-14", true, false)]
    [InlineData("2026-11-15", true, false)]
    [InlineData("2026-11-13", false, false)]
    [InlineData("2026-11-14", false, false)]
    public void ShouldCreate_Rules(string date, bool atStart, bool expected)
    {
        DateOnly day = DateOnly.Parse(date, System.Globalization.CultureInfo.InvariantCulture);

        Assert.Equal(expected, Briefing.ShouldCreate(day, atStart));
    }

    // 256 AC-6, AC-9: one link per due note after Follow-ups, overdue ones with their date; future rows are left out.
    [Fact]
    public void Compose_ToReview_DueNotesAfterFollowUps()
    {
        NoteReview[] reviews =
        [
            new("later", 1, Today.AddDays(1), "review:2026-11-14"),
            new("beta", 2, Today, "review:2026-11-13"),
            new("Alpha", 3, Today, "review:2026-11-13"),
            new("Old\nname\u0007", 1, new DateOnly(2026, 10, 1), "review:2026-10-01"),
        ];

        string text = Compose(reviews: reviews);

        Assert.Contains(
            "\n\n## Follow-ups\n- No follow-ups due.\n\n## To review\n- [[Old name\uFFFD]] (due 2026-10-01)\n- [[Alpha]]\n- [[beta]]\n",
            text,
            StringComparison.Ordinal);
        Assert.DoesNotContain("later", text, StringComparison.Ordinal);
    }

    // 957 AC-2, AC-7: a due note named "Plan [draft]" is linked in the escaped form, which parses back to that name;
    // a name without brackets is written as before.
    [Fact]
    public void Compose_ToReview_BracketNameEscaped()
    {
        string text = Compose(reviews: [new("Plan [draft]", 1, Today, "review:2026-11-13"), new("Plan", 1, Today, "x")]);

        Assert.Contains("\n## To review\n- [[Plan]]\n- [[Plan \\[draft\\]]]\n", text, StringComparison.Ordinal);
        Assert.Contains("Plan [draft]", NoteLinkParser.Parse(text));
    }

    // 256 AC-6: nothing due, and an index that can't be read.
    [Fact]
    public void Compose_ToReview_NoneAndUnreadable()
    {
        Assert.Contains(
            "\n## To review\n- Nothing to review.\n",
            Compose(reviews: [new("later", 1, Today.AddDays(1), "review:2026-11-14")]),
            StringComparison.Ordinal);
        Assert.EndsWith("\n## To review\n- Can't read the review dates.\n", Compose(unreadable: true), StringComparison.Ordinal);
    }

    // 605 AC-2: Outlook's appointments join the calendar files' in CalendarStore.Day order.
    [Fact]
    public void Compose_Outlook_JoinsTheFileAppointmentsInDayOrder()
    {
        WriteIcs(
            "a.ics",
            IcsEvent("Standup", "20261113T080000Z", "20261113T083000Z"),
            IcsEvent("Lunch", "20261113T110000Z", "20261113T120000Z"));
        Appointment[] outlook = [Outlook("Review", "Room 1", 14), Outlook("Planning", null, 10, 30)];
        IReadOnlyList<Appointment> expected = Calendar().Day(Today, outlook).Appointments;

        string text = Compose(outlook: outlook);

        Assert.Equal(["Standup", "Planning", "Lunch", "Review"], expected.Select(a => a.Title).ToArray());
        Assert.Contains(
            "\n## Appointments\n" + string.Concat(expected.Select(Line)) + "\n## Todos\n",
            text,
            StringComparison.Ordinal);
        Assert.Contains(
            "\n## Appointments\n- 09:00-09:30 Standup\n- 10:30-11:30 Planning\n- 12:00-13:00 Lunch\n- 14:00-15:00 Review (Room 1)\n\n",
            text,
            StringComparison.Ordinal);
        Assert.DoesNotContain("No appointments.", text, StringComparison.Ordinal);
    }

    // 605 AC-4: Outlook's status line is one more line after the appointments (and after "No appointments.").
    [Fact]
    public void Compose_OutlookProblem_OneLineInAppointments()
    {
        WriteIcs("a.ics", IcsEvent("Standup", "20261113T080000Z", "20261113T083000Z"));

        Assert.Contains(
            "\n## Appointments\n- 09:00-09:30 Standup\n- Outlook isn't running. Start it to see its appointments.\n\n## Todos\n",
            Compose(outlookProblem: "Outlook isn't running. Start it to see its appointments."),
            StringComparison.Ordinal);
        File.Delete(Path.Combine(root, CalendarStore.FolderName, "a.ics"));
        Assert.Contains(
            "\n## Appointments\n- No appointments.\n- Can't read Outlook (timed out).\n\n## Todos\n",
            Compose(outlookProblem: "Can't read Outlook (timed out)."),
            StringComparison.Ordinal);
    }

    // 605 AC-5: an Outlook title, location or problem text with a control character or a line break is one cleaned line.
    [Fact]
    public void Compose_OutlookText_CleanedToOneLine()
    {
        string text = Compose(outlook: [Outlook("Stand\nup\u0007", "Room\r\n1\u001b", 9)], outlookProblem: "bad\nline\u0007");

        Assert.Contains(
            "\n## Appointments\n- 09:00-10:00 Stand up\uFFFD (Room 1\uFFFD)\n- bad line\uFFFD\n\n## Todos\n",
            text,
            StringComparison.Ordinal);
    }

    // 605 AC-3/AC-7: without Outlook items or a problem the briefing's sections are the prose daily sections, and
    // the daily note (bullet form) has no Outlook line.
    [Fact]
    public void Compose_NoOutlook_SameTextAsBefore()
    {
        WriteIcs("a.ics", IcsEvent("Standup", "20261113T080000Z", "20261113T083000Z"));

        Assert.StartsWith(ProseDaily(), Compose(), StringComparison.Ordinal);
        Assert.StartsWith(
            "# 2026-11-13\n\n## Appointments\n- 09:00-09:30 Standup\n\n## Todos\n- Nothing due.\n\n## Follow-ups\n",
            Compose(),
            StringComparison.Ordinal);
        Assert.Equal(
            "# 2026-11-13\n- ## Appointments\n  - 09:00-09:30 Standup\n- ## Todos\n  - Nothing due.\n",
            DailyNote.Compose(Todos(), Calendar(), null, Today));
    }
}
