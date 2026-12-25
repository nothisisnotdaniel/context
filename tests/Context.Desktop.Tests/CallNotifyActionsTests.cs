using System.Text;
using System.Text.Json.Nodes;

namespace Context.Tests;

// 986: the Teams call part of DesktopActions.AutoReminders and DesktopActions.SetCallNotify, against real calendar
// files, settings.json, the fixture's local clock (set by each test) and FakeNotifier. Nothing here waits on time.
public sealed class CallNotifyActionsTests : IDisposable
{
    private const string Link = "https://teams.microsoft.com/l/meetup-join/19%3ameeting_abc%40thread.v2/0";

    private readonly DesktopFixture data = new();

    public void Dispose() => data.Dispose();

    private string SettingsPath => Path.Combine(data.Root, SettingsStore.FileName);

    private static DateTime At(int hour, int minute) => new(2026, 10, 29, hour, minute, 0, DateTimeKind.Local);

    private static string TeamsEvent(string title, string start, string end) =>
        DesktopFixture.Event(title, start, end)
            .Replace("END:VEVENT", "DESCRIPTION:Join here\\n" + Link + "\r\nEND:VEVENT", StringComparison.Ordinal);

    // A 10:00-10:30 Teams call (link in its DESCRIPTION) and a 10:00-10:30 appointment without a link.
    private void WriteDay(bool on = true)
    {
        data.WriteCalendar("work.ics", DesktopFixture.Calendar(
            TeamsEvent("Weekly sync", "20261029T100000", "20261029T103000"),
            DesktopFixture.Event("Desk time", "20261029T100000", "20261029T103000", "Room 1")));
        if (on)
        {
            new SettingsStore(data.Root).SaveCallNotify(true);
        }
    }

    private async Task<ActionResult> TickAt(DateTime localNow)
    {
        data.LocalNow = localNow;
        return await data.Actions!.AutoReminders();
    }

    // AC-2, AC-5: at its start the Teams call raises one ("Context", CallText) notification and is offered; a tick 4
    // minutes later raises nothing more, and the appointment without a link never raises anything (AC-1).
    [Fact]
    public async Task AtStart_OneNotification_NeverTwice()
    {
        WriteDay();
        await data.RefreshAsync();

        ActionResult first = await TickAt(At(10, 0));
        Appointment? offered = data.State!.TakeCall();
        await TickAt(At(10, 4));

        Assert.Equal([("Context", "Teams call 10:00 Weekly sync. Open its note in Context.")], data.Notifier.Shown);
        Assert.Equal((ActionKind.Done, ActionReason.Unchanged), (first.Kind, first.Reason));
        Assert.NotNull(offered);
        Assert.Equal("Weekly sync", offered.Title);
        Assert.True(offered.TeamsCall);
        Assert.Null(data.State.TakeCall());
    }

    // AC-5: a tick before the start and one CallWindow or more after it raise nothing; a first tick inside the window
    // (start + 4 min) still raises the one notification.
    [Fact]
    public async Task BeforeStartAndAfterWindow_Nothing_InsideWindow_One()
    {
        WriteDay();
        await data.RefreshAsync();

        await TickAt(At(9, 59));
        Assert.Empty(data.Notifier.Shown);
        await TickAt(At(10, 0) + DesktopActions.CallWindow);
        Assert.Empty(data.Notifier.Shown);
        Assert.Null(data.State!.TakeCall());

        await TickAt(At(10, 4));

        Assert.Single(data.Notifier.Shown);
        Assert.Equal(TimeSpan.FromMinutes(5), DesktopActions.CallWindow);
    }

    // AC-5: a call that is already over (a 2-minute call at start + 3 min) raises nothing.
    [Fact]
    public async Task OverCall_Nothing()
    {
        data.WriteCalendar("work.ics", DesktopFixture.Calendar(TeamsEvent("Quick", "20261029T100000", "20261029T100200")));
        new SettingsStore(data.Root).SaveCallNotify(true);
        await data.RefreshAsync();

        await TickAt(At(10, 3));

        Assert.Empty(data.Notifier.Shown);
    }

    // AC-2: an all-day Teams item never notifies, not even at midnight.
    [Fact]
    public async Task AllDayTeamsItem_Nothing()
    {
        data.WriteCalendar("work.ics", DesktopFixture.Calendar(
            "BEGIN:VEVENT\r\nSUMMARY:Offsite\r\nLOCATION:" + Link + "\r\nDTSTART;VALUE=DATE:20261029\r\n"
            + "DTEND;VALUE=DATE:20261030\r\nEND:VEVENT\r\n"));
        new SettingsStore(data.Root).SaveCallNotify(true);
        await data.RefreshAsync();

        await TickAt(At(0, 0));
        await TickAt(At(0, 2));

        Assert.Empty(data.Notifier.Shown);
        Assert.Null(data.State!.TakeCall());
    }

    // AC-2: while the setting is off (missing, or saved off) nothing is raised or offered.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SettingOff_Nothing(bool savedOff)
    {
        WriteDay(on: false);
        if (savedOff)
        {
            new SettingsStore(data.Root).SaveCallNotify(false);
        }

        await data.RefreshAsync();

        await TickAt(At(10, 0));

        Assert.Empty(data.Notifier.Shown);
        Assert.Null(data.State!.TakeCall());
    }

    // AC-1: an appointment without a Teams link at its start raises nothing, also with the setting on.
    [Fact]
    public async Task NonTeamsAppointment_Nothing()
    {
        data.WriteCalendar("work.ics", DesktopFixture.Calendar(
            DesktopFixture.Event("Desk time", "20261029T100000", "20261029T103000", "https://example.org/meet/x")));
        new SettingsStore(data.Root).SaveCallNotify(true);
        await data.RefreshAsync();

        await TickAt(At(10, 0));

        Assert.Empty(data.Notifier.Shown);
    }

    // AC-5: a notifier that throws leaves the call marked: later ticks inside the window raise nothing for it.
    [Fact]
    public async Task NotifierThrows_CallStaysMarked()
    {
        WriteDay();
        await data.RefreshAsync();
        data.Notifier.Throws = new InvalidOperationException("helper");

        ActionResult first = await TickAt(At(10, 0));
        await TickAt(At(10, 1));
        await TickAt(At(10, 4));

        Assert.Single(data.Notifier.Shown);
        Assert.Equal(ActionKind.Done, first.Kind);
        Assert.NotNull(data.State!.TakeCall());
    }

    // AC-5: the notification is one line, also for a title with a line break, and an empty title is "(no title)".
    [Fact]
    public async Task Text_IsOneLine()
    {
        data.WriteCalendar("work.ics", DesktopFixture.Calendar(
            TeamsEvent("Plan\\nreview", "20261029T100000", "20261029T103000"),
            TeamsEvent(string.Empty, "20261029T100000", "20261029T103000")));
        new SettingsStore(data.Root).SaveCallNotify(true);
        await data.RefreshAsync();

        await TickAt(At(10, 0));

        Assert.Equal(
            ["Teams call 10:00 (no title). Open its note in Context.", "Teams call 10:00 Plan review. Open its note in Context."],
            data.Notifier.Shown.Select(s => s.Body).Order(StringComparer.Ordinal));
        Assert.All(data.Notifier.Shown, s => Assert.DoesNotContain('\n', s.Body));
        Assert.All(data.Notifier.Shown, s => Assert.DoesNotContain("teams.microsoft.com", s.Body, StringComparison.Ordinal));
    }

    // AC-6: the same call in the calendar files and in Outlook (same title and start) gives one notification.
    [Fact]
    public async Task SameCallFromTwoSources_OneNotification()
    {
        WriteDay();
        new SettingsStore(data.Root).SaveOutlook(true);
        data.Outlook.Days[DesktopFixture.Today] =
        [
            new Appointment("Weekly sync", "Microsoft Teams Meeting", new DateTime(2026, 10, 29, 10, 0, 0), new DateTime(2026, 10, 29, 10, 30, 0), false, teamsCall: true),
        ];
        await data.RefreshAsync();
        // The day view waits for Outlook's read, so the tick finds it finished in the cache.
        DayAppointmentsView day = await data.State!.DayAppointments(DesktopFixture.Today);
        Assert.Equal(OutlookStatus.Ok, day.Outlook);

        await TickAt(At(10, 0));

        Assert.Single(data.Notifier.Shown);
    }

    // AC-1: a Teams call that only Outlook knows (its link read from location or body) notifies too.
    [Fact]
    public async Task OutlookOnlyCall_Notifies()
    {
        new SettingsStore(data.Root).SaveCallNotify(true);
        new SettingsStore(data.Root).SaveOutlook(true);
        data.Outlook.Days[DesktopFixture.Today] =
        [
            new Appointment("From Outlook", null, new DateTime(2026, 10, 29, 10, 0, 0), new DateTime(2026, 10, 29, 10, 30, 0), false, teamsCall: true),
            new Appointment("Plain", null, new DateTime(2026, 10, 29, 10, 0, 0), new DateTime(2026, 10, 29, 10, 30, 0), false),
        ];
        await data.RefreshAsync();
        await data.State!.DayAppointments(DesktopFixture.Today);

        await TickAt(At(10, 0));

        Assert.Equal(["Teams call 10:00 From Outlook. Open its note in Context."], data.Notifier.Shown.Select(s => s.Body));
    }

    // AC-8: with the setting on, a tick that notifies and offers writes no file.
    [Fact]
    public async Task Tick_WritesNoFile()
    {
        WriteDay();
        await data.RefreshAsync();
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root);

        await TickAt(At(10, 0));

        Assert.Single(data.Notifier.Shown);
        Assert.Equal(before, FileSnapshot.Take(data.Root));
    }

    // The todo part keeps its result: a due todo and a Teams call in the same tick both notify, and the result is the
    // todo part's.
    [Fact]
    public async Task TodoPartKeepsItsResult()
    {
        WriteDay();
        data.AddTodo("Call Anna", DesktopFixture.Today, null, new TimeOnly(9, 30));
        await data.RefreshAsync();

        ActionResult result = await TickAt(At(10, 0));

        Assert.Equal((ActionKind.Done, ActionReason.None, "1"), (result.Kind, result.Reason, result.Text));
        Assert.Equal(
            ["09:30 Call Anna", "Teams call 10:00 Weekly sync. Open its note in Context."],
            data.Notifier.Shown.Select(s => s.Body));
    }

    // AC-7: SetCallNotify writes only the calls key and keeps every other key.
    [Fact]
    public async Task SetCallNotify_KeepsOtherKeys()
    {
        data.CreateState();
        data.WriteFile(SettingsStore.FileName, "{\"paste\":{\"fetchTitles\":true},\"other\":[1,2]}");

        ActionResult on = await data.Actions!.SetCallNotify(true);
        JsonObject afterOn = JsonNode.Parse(File.ReadAllText(SettingsPath))!.AsObject();
        ActionResult off = await data.Actions.SetCallNotify(false);
        JsonObject afterOff = JsonNode.Parse(File.ReadAllText(SettingsPath))!.AsObject();

        Assert.Equal((ActionKind.Done, DesktopActions.CallNotifyOnText), (on.Kind, on.Text));
        Assert.Equal((ActionKind.Done, DesktopActions.CallNotifyOffText), (off.Kind, off.Text));
        Assert.Equal("Teams call notifications on.", DesktopActions.CallNotifyOnText);
        Assert.Equal("Teams call notifications off.", DesktopActions.CallNotifyOffText);
        Assert.Equal("{\"notify\":true}", afterOn["calls"]!.ToJsonString());
        Assert.Equal("{\"notify\":false}", afterOff["calls"]!.ToJsonString());
        foreach (JsonObject document in new[] { afterOn, afterOff })
        {
            Assert.Equal(["paste", "other", "calls"], document.Select(p => p.Key));
            Assert.Equal("{\"fetchTitles\":true}", document["paste"]!.ToJsonString());
            Assert.Equal("[1,2]", document["other"]!.ToJsonString());
        }

        Assert.False(new SettingsStore(data.Root).ReadCallNotify());
    }

    // AC-7: a broken settings.json gives the Failed text and is not written.
    [Fact]
    public async Task SetCallNotify_BrokenFile_FailedNothingWritten()
    {
        data.CreateState();
        data.WriteFile(SettingsStore.FileName, "{not json");
        byte[] broken = Encoding.UTF8.GetBytes("{not json");
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root);

        ActionResult result = await data.Actions!.SetCallNotify(true);

        Assert.Equal(
            (ActionKind.Failed, "Can't read settings.json. Nothing was saved."),
            (result.Kind, result.Text));
        Assert.Equal(broken, File.ReadAllBytes(SettingsPath));
        Assert.Equal(before, FileSnapshot.Take(data.Root));
    }
}
