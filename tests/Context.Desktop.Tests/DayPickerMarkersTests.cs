using System.Reflection;
using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components.Web;

namespace Context.Tests;

// 1171: the month calendar's markers: a dot for days with notes, a bar for days with appointments, and the words in
// the day's label. The fixture's today is 2026-10-29, so the grid runs from 2026-09-28 to 2026-11-08.
public sealed class DayPickerMarkersTests : IDisposable
{
    // The markers load on the thread pool; every wait passes this bounded timeout.
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private static readonly DateOnly October = new(2026, 9, 28);
    private static readonly DateOnly November = new(2026, 10, 26);

    // Longer than any test holds the gate, so a waiting read never times out by itself.
    private readonly DesktopFixture data = new() { OutlookTimeout = TimeSpan.FromMinutes(5) };

    public void Dispose() => data.Dispose();

    private async Task<IRenderedComponent<DayPicker>> Open(DateOnly? today = null, DateOnly? selected = null)
    {
        await data.RefreshAsync();
        return data.Bunit.Render<DayPicker>(p => p.Add(c => c.Today, today ?? DesktopFixture.Today).Add(c => c.Selected, selected));
    }

    private void OutlookOn() => new SettingsStore(data.Root).SaveOutlook(true);

    private void OutlookHas(DateOnly day, int count) =>
        data.Outlook.Days[day] = Enumerable.Range(0, count)
            .Select(i => new Appointment($"Outlook {i}", null, day.ToDateTime(new TimeOnly(9, 0)), day.ToDateTime(new TimeOnly(10, 0)), false))
            .ToList();

    private static IElement Day<T>(IRenderedComponent<T> cut, string label)
        where T : Microsoft.AspNetCore.Components.IComponent =>
        cut.Find($".day-pick button.day[aria-label^='{label}']");

    // The day's label, its title, its text and its markers all say the same.
    private static void AssertDay<T>(IRenderedComponent<T> cut, string day, string markers)
        where T : Microsoft.AspNetCore.Components.IComponent
    {
        IElement button = Day(cut, day);
        Assert.Equal(day + markers, button.GetAttribute("aria-label"));
        Assert.Equal(day + markers, button.GetAttribute("title"));
        Assert.Equal(day.Split(' ')[1], button.TextContent.Trim());
        List<string> expected = [];
        if (markers.Contains("has notes", StringComparison.Ordinal))
        {
            expected.Add("note-mark");
        }

        if (markers.Contains("appointment", StringComparison.Ordinal))
        {
            expected.Add("appointment-mark");
        }

        Assert.Equal(expected, button.Children.Select(c => c.ClassName));
        Assert.All(button.Children, mark =>
        {
            Assert.Equal("true", mark.GetAttribute("aria-hidden"));
            Assert.Equal(string.Empty, mark.TextContent);
        });
    }

    private static void WaitForDay<T>(IRenderedComponent<T> cut, string day, string markers)
        where T : Microsoft.AspNetCore.Components.IComponent =>
        cut.WaitForAssertion(() => AssertDay(cut, day, markers), Wait);

    private async Task Settle()
    {
        await data.State!.OutlookSettled().WaitAsync(Wait);
        await data.State.ReloadsSettled().WaitAsync(Wait);
    }

    // Runs hook before every later parse of a calendar text, on the thread that parses it.
    private void BeforeParse(Action hook)
    {
        object store = typeof(DesktopState).GetField("calendar", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(data.State)!;
        typeof(CalendarStore).GetProperty(nameof(CalendarStore.BeforeParse), BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(store, hook);
    }

    // Holds the next parse until gate is set, and lets every later one through; the task ends when that parse waits.
    private Task HoldNextParse(ManualResetEventSlim gate)
    {
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int parses = 0;
        BeforeParse(() =>
        {
            if (Interlocked.Increment(ref parses) == 1)
            {
                entered.SetResult();
                Assert.True(gate.Wait(Wait));
            }
        });
        return entered.Task;
    }

    private static Task Previous(IRenderedComponent<DayPicker> cut) => StaleClick.ClickAsync(cut, "button.day-pick-prev");

    private static Task Next(IRenderedComponent<DayPicker> cut) => StaleClick.ClickAsync(cut, "button.day-pick-next");

    // AC-1, AC-3, AC-10: daily, meeting, old meeting, locked and future notes mark their day at once; near misses don't.
    [Fact]
    public async Task Notes_MarkTheirDay_FromTheirNames()
    {
        data.Keys = FakeKeyStore.Ready();
        data.WriteNote("2026-10-05", "daily");
        data.WriteMeeting("Weekly", "2026-10-06", "meeting");
        data.WriteNote("2026-10-07 Old weekly", "old meeting");
        data.WriteSensitive("2026-10-08", "locked");
        data.WriteNote("2026-11-04", "future");
        data.WriteMeeting("x", "notes", "no day");
        data.WriteNote("2026-13-40", "no day");
        int agrees = data.Keys.Agrees;

        IRenderedComponent<DayPicker> cut = await Open();

        AssertDay(cut, "Monday, 5 October 2026", ", has notes");
        AssertDay(cut, "Tuesday, 6 October 2026", ", has notes");
        AssertDay(cut, "Wednesday, 7 October 2026", ", has notes");
        AssertDay(cut, "Thursday, 8 October 2026", ", has notes");
        AssertDay(cut, "Wednesday, 4 November 2026", ", has notes");
        AssertDay(cut, "Friday, 9 October 2026", string.Empty);
        Assert.Equal(5, cut.FindAll(".note-mark").Count);
        await Settle();
        Assert.Equal(agrees, data.Keys.Agrees);
        Assert.Empty(cut.FindAll(".appointment-mark"));
    }

    // AC-2, AC-3, AC-6, AC-10: files, the cached feed and Outlook added up, one and several, with and without a note,
    // the same in the top bar's and the sidebar's calendar.
    [Theory]
    [InlineData("button.day-pick-open")]
    [InlineData(".day-appointments-open")]
    public async Task Appointments_FilesFeedAndOutlook_AddUp_InBothCalendars(string open)
    {
        string one = DesktopFixture.Event("One", "20261014T100000", "20261014T110000");
        data.WriteCalendar("work.ics", DesktopFixture.Calendar(one, DesktopFixture.Event("Two", "20261015T100000", "20261015T110000")));
        data.SaveLink("https://example.com/calendar.ics");
        data.WriteCache(DesktopFixture.Calendar(one), data.UtcNow);
        data.WriteNote("2026-10-14", "daily");
        OutlookOn();
        OutlookHas(new DateOnly(2026, 10, 14), 1);
        OutlookHas(new DateOnly(2026, 11, 2), 2);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await StaleClick.ClickAsync(cut, open);

        WaitForDay(cut, "Wednesday, 14 October 2026", ", has notes, 3 appointments");
        WaitForDay(cut, "Thursday, 15 October 2026", ", 1 appointment");
        WaitForDay(cut, "Monday, 2 November 2026", ", 2 appointments");
        AssertDay(cut, "Friday, 16 October 2026", string.Empty);
        Assert.Empty(cut.FindAll(".day-pick .outlook-status"));
    }

    // AC-4, AC-7: while the calendar texts are parsed (off the renderer's thread, or this would hang) the grid and the
    // note markers are there; each text is parsed once, and nothing is downloaded.
    [Fact]
    public async Task Open_WhileParsing_ShowsTheMonth_EachTextParsedOnce_NoDownload()
    {
        string text = DesktopFixture.Calendar(DesktopFixture.Event("Plan", "20261014T100000", "20261014T110000"));
        data.WriteCalendar("a.ics", text);
        data.WriteCalendar("b.ics", text);
        data.SaveLink("https://example.com/calendar.ics");
        data.WriteCache(text, data.UtcNow.AddDays(-3));
        data.WriteNote("2026-10-14", "daily");
        await data.RefreshAsync();
        int downloads = data.Http.Requests;
        int parses = 0;
        using ManualResetEventSlim gate = new(initialState: false);
        Action hook = () =>
        {
            Interlocked.Increment(ref parses);
            Assert.True(gate.Wait(Wait));
        };
        BeforeParse(hook);

        IRenderedComponent<DayPicker> cut = data.Bunit.Render<DayPicker>(p => p.Add(c => c.Today, DesktopFixture.Today));
        try
        {
            Assert.Equal(42, cut.FindAll("button.day").Count);
            AssertDay(cut, "Wednesday, 14 October 2026", ", has notes");
        }
        finally
        {
            gate.Set();
        }

        WaitForDay(cut, "Wednesday, 14 October 2026", ", has notes, 3 appointments");
        await Settle();
        Assert.Equal(3, parses);
        Assert.Equal(downloads, data.Http.Requests);
    }

    // AC-4, AC-11: the month is usable and without a line while Outlook has not answered; its markers follow, and it
    // was asked once. Paging back within the 5 minutes asks nothing again.
    [Fact]
    public async Task Outlook_Waiting_NoLine_ThenTheMarkersFollow_AskedOncePerMonth()
    {
        data.WriteCalendar("work.ics", DesktopFixture.Calendar(DesktopFixture.Event("Plan", "20261014T100000", "20261014T110000")));
        OutlookOn();
        OutlookHas(new DateOnly(2026, 10, 14), 2);
        data.Outlook.BlockMonths();
        IRenderedComponent<DayPicker> cut = await Open();
        await data.Outlook.MonthEntered.Task.WaitAsync(Wait);
        WaitForDay(cut, "Wednesday, 14 October 2026", ", 1 appointment");
        Assert.Empty(cut.FindAll(".outlook-status"));

        data.Outlook.Release();

        WaitForDay(cut, "Wednesday, 14 October 2026", ", 3 appointments");
        await Settle();
        Assert.Equal([October], data.Outlook.MonthCalls);
        Assert.Empty(cut.FindAll(".outlook-status"));

        await Next(cut);
        cut.WaitForAssertion(() => Assert.Equal([October, November], data.Outlook.MonthCalls), Wait);
        await Settle();
        await Previous(cut);
        WaitForDay(cut, "Wednesday, 14 October 2026", ", 3 appointments");
        await Settle();
        Assert.Equal([October, November], data.Outlook.MonthCalls);
    }

    // AC-4, AC-7, AC-11: an unreadable Outlook says so under the grid and the files' markers stay. Failed is also the
    // answer of a month with too many items.
    [Theory]
    [InlineData("Failed", false, "red", "Can't read Outlook (error).")]
    [InlineData("Ok", true, "red", "Can't read Outlook (error).")]
    [InlineData("Denied", false, "red", "Can't read Outlook (access denied).")]
    [InlineData("NotRunning", false, "grey", "Outlook isn't running. Start it to see its appointments.")]
    public async Task Outlook_Unreadable_LineUnderTheGrid(string kind, bool throws, string css, string text)
    {
        data.WriteCalendar("work.ics", DesktopFixture.Calendar(DesktopFixture.Event("Plan", "20261014T100000", "20261014T110000")));
        OutlookOn();
        OutlookHas(new DateOnly(2026, 10, 14), 2);
        data.Outlook.MonthKind = Enum.Parse<OutlookReadKind>(kind);
        data.Outlook.MonthThrows = throws ? new InvalidOperationException("secret") : null;

        IRenderedComponent<DayPicker> cut = await Open();

        cut.WaitForAssertion(() => Assert.Equal(text, cut.Find(".day-pick > .outlook-status").TextContent), Wait);
        IElement line = cut.Find(".day-pick > .outlook-status");
        Assert.Equal("status", line.GetAttribute("role"));
        Assert.Contains(css, line.ClassList);
        Assert.Equal("TABLE", line.PreviousElementSibling!.TagName);
        WaitForDay(cut, "Wednesday, 14 October 2026", ", 1 appointment");
    }

    // AC-4, AC-11: an answer after the timeout still fills the month, and the line goes.
    [Fact]
    public async Task Outlook_TimedOut_Line_ThenTheLateAnswerFillsTheMonth()
    {
        data.OutlookTimeout = TimeSpan.FromMilliseconds(50);
        OutlookOn();
        OutlookHas(new DateOnly(2026, 10, 14), 2);
        data.Outlook.BlockMonths();
        IRenderedComponent<DayPicker> cut = await Open();
        cut.WaitForAssertion(() => Assert.Equal("Can't read Outlook (timed out).", cut.Find(".outlook-status").TextContent), Wait);

        data.Outlook.Release();

        WaitForDay(cut, "Wednesday, 14 October 2026", ", 2 appointments");
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".outlook-status")), Wait);
        Assert.Equal([October], data.Outlook.MonthCalls);
    }

    // AC-4, AC-9: another Outlook read runs while three months are paged: no line, no month asked; once it ends only the
    // shown month is asked, once.
    [Fact]
    public async Task Outlook_Busy_AsksOnlyTheShownMonth_OnceItIsFree()
    {
        OutlookOn();
        OutlookHas(new DateOnly(2026, 12, 16), 1);
        data.Outlook.BlockAppointments();
        await data.RefreshAsync();
        Task day = data.State!.DayAppointments(DesktopFixture.Today);
        await data.Outlook.AppointmentsEntered.Task.WaitAsync(Wait);
        IRenderedComponent<DayPicker> cut = await Open();
        await Next(cut);
        await Next(cut);
        await data.State.ReloadsSettled().WaitAsync(Wait);
        Assert.Empty(data.Outlook.MonthCalls);
        Assert.Empty(cut.FindAll(".outlook-status"));

        data.Outlook.Release();

        WaitForDay(cut, "Wednesday, 16 December 2026", ", 1 appointment");
        await day.WaitAsync(Wait);
        await Settle();
        Assert.Equal([new DateOnly(2026, 11, 30)], data.Outlook.MonthCalls);
    }

    // AC-4, AC-9: paged past while its own read runs: the late October answer marks nothing in December's grid, and
    // November is never asked.
    [Fact]
    public async Task Outlook_LateAnswerForAnotherMonth_Ignored()
    {
        OutlookOn();
        OutlookHas(new DateOnly(2026, 10, 2), 4);
        OutlookHas(new DateOnly(2026, 12, 16), 1);
        data.Outlook.BlockMonths();
        IRenderedComponent<DayPicker> cut = await Open();
        await data.Outlook.MonthEntered.Task.WaitAsync(Wait);
        await Next(cut);
        await Next(cut);

        data.Outlook.Release();

        WaitForDay(cut, "Wednesday, 16 December 2026", ", 1 appointment");
        await Settle();
        Assert.Single(cut.FindAll(".appointment-mark"));
        Assert.Equal([October, new DateOnly(2026, 11, 30)], data.Outlook.MonthCalls);
    }

    // AC-4: while November's Outlook read runs, October's Outlook counts mark nothing in November's grid; back in October,
    // November's late answer takes none of October's markers away, not even for one render.
    [Fact]
    public async Task Outlook_OtherMonthsCounts_NeverInTheShownGrid()
    {
        const string Marked = "Friday, 2 October 2026, 4 appointments";
        data.WriteCalendar("work.ics", DesktopFixture.Calendar(DesktopFixture.Event("Plan", "20261118T100000", "20261118T110000")));
        OutlookOn();
        OutlookHas(new DateOnly(2026, 10, 2), 4);
        OutlookHas(new DateOnly(2026, 11, 3), 1);
        IRenderedComponent<DayPicker> cut = await Open();
        WaitForDay(cut, "Friday, 2 October 2026", ", 4 appointments");
        await Settle();

        data.Outlook.BlockMonths();
        await Next(cut);
        await data.Outlook.MonthEntered.Task.WaitAsync(Wait);

        // The files' counts of November are in, so only Outlook's are missing; 30 October is where 2 October was.
        WaitForDay(cut, "Wednesday, 18 November 2026", ", 1 appointment");
        AssertDay(cut, "Friday, 30 October 2026", string.Empty);
        Assert.Single(cut.FindAll(".appointment-mark"));

        await Previous(cut);
        WaitForDay(cut, "Friday, 2 October 2026", ", 4 appointments");
        int lost = 0;
        cut.OnMarkupUpdated += (_, _) =>
        {
            if (!cut.Markup.Contains(Marked, StringComparison.Ordinal))
            {
                Interlocked.Increment(ref lost);
            }
        };
        data.Outlook.Release();
        await Settle();

        Assert.Equal(0, lost);
        AssertDay(cut, "Friday, 2 October 2026", ", 4 appointments");
        Assert.Equal([October, November], data.Outlook.MonthCalls);
    }

    // AC-4: the same for the files' counts: October's mark nothing in November's grid while November is parsed, and
    // November's late counts don't replace October's.
    [Fact]
    public async Task Files_OtherMonthsCounts_NeverInTheShownGrid()
    {
        string first = DesktopFixture.Event("One", "20261014T100000", "20261014T110000");
        data.WriteCalendar("work.ics", DesktopFixture.Calendar(first));
        IRenderedComponent<DayPicker> cut = await Open();
        WaitForDay(cut, "Wednesday, 14 October 2026", ", 1 appointment");
        await Settle();
        using ManualResetEventSlim gate = new(initialState: false);
        Task held = HoldNextParse(gate);
        try
        {
            await Next(cut);
            await held.WaitAsync(Wait);
            AssertDay(cut, "Wednesday, 11 November 2026", string.Empty);
            Assert.Empty(cut.FindAll(".appointment-mark"));

            // The second appointment shows that October was read again before November's answer comes.
            data.WriteCalendar("work.ics", DesktopFixture.Calendar(first, DesktopFixture.Event("Two", "20261014T120000", "20261014T130000")));
            await Previous(cut);
            WaitForDay(cut, "Wednesday, 14 October 2026", ", 2 appointments");
        }
        finally
        {
            gate.Set();
        }

        await Settle();
        AssertDay(cut, "Wednesday, 14 October 2026", ", 2 appointments");
    }

    // AC-11: October's Outlook line doesn't show under November while November is still being read.
    [Fact]
    public async Task Outlook_OtherMonthsLine_NotShown()
    {
        OutlookOn();
        data.Outlook.MonthKind = OutlookReadKind.NotRunning;
        IRenderedComponent<DayPicker> cut = await Open();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".outlook-status")), Wait);
        await Settle();

        data.Outlook.BlockMonths();
        await Next(cut);
        await data.Outlook.MonthEntered.Task.WaitAsync(Wait);

        Assert.Empty(cut.FindAll(".outlook-status"));
        data.Outlook.Release();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".outlook-status")), Wait);
    }

    // AC-9: with Outlook off it is never asked and no line shows.
    [Fact]
    public async Task Outlook_Off_NeverAsked()
    {
        IRenderedComponent<DayPicker> cut = await Open();
        await Next(cut);
        await Settle();

        Assert.Empty(data.Outlook.MonthCalls);
        Assert.Empty(cut.FindAll(".outlook-status"));
    }

    // AC-9: turned off while the read runs, its answer is dropped; no marker, no line.
    [Fact]
    public async Task Outlook_TurnedOffDuringTheRead_AnswerDropped()
    {
        OutlookOn();
        OutlookHas(new DateOnly(2026, 10, 14), 2);
        data.Outlook.BlockMonths();
        IRenderedComponent<DayPicker> cut = await Open();
        await data.Outlook.MonthEntered.Task.WaitAsync(Wait);
        await data.Actions!.SetOutlookEnabled(false).WaitAsync(Wait);

        data.Outlook.Release();
        await Settle();

        AssertDay(cut, "Wednesday, 14 October 2026", string.Empty);
        Assert.Empty(cut.FindAll(".outlook-status"));
        Assert.Equal([October], data.Outlook.MonthCalls);
    }

    // AC-8: a note and a calendar file added, then removed, change the markers of the open calendar; month and focus day
    // stay, and Outlook is not asked again.
    [Fact]
    public async Task Open_FilesChange_MarkersFollow_MonthAndFocusStay()
    {
        OutlookOn();
        IRenderedComponent<DayPicker> cut = await Open();
        await Next(cut);
        cut.WaitForAssertion(() => Assert.Contains(November, data.Outlook.MonthCalls), Wait);
        await Settle();
        int asked = data.Outlook.MonthCalls.Count;

        data.WriteNote("2026-11-18", "daily");
        data.WriteCalendar("work.ics", DesktopFixture.Calendar(DesktopFixture.Event("Plan", "20261118T100000", "20261118T110000")));
        await data.State!.Refresh();
        WaitForDay(cut, "Wednesday, 18 November 2026", ", has notes, 1 appointment");
        AssertNovember();

        File.Delete(Path.Combine(data.Root, "2026-11-18.md"));
        File.Delete(Path.Combine(data.Root, CalendarStore.FolderName, "work.ics"));
        await data.State.Refresh();
        WaitForDay(cut, "Wednesday, 18 November 2026", string.Empty);
        AssertNovember();
        await Settle();
        Assert.Equal(asked, data.Outlook.MonthCalls.Count);

        void AssertNovember()
        {
            Assert.Equal("November 2026", cut.Find(".day-pick-month").TextContent);
            Assert.StartsWith("Sunday, 29 November 2026", cut.Find("button.day[tabindex='0']").GetAttribute("aria-label"), StringComparison.Ordinal);
        }
    }

    // AC-8: the old markers stay while the changed files are parsed, also when the calendar renders meanwhile.
    [Fact]
    public async Task Open_FilesChange_OldMarkersStayUntilTheNewAreRead()
    {
        string first = DesktopFixture.Event("One", "20261014T100000", "20261014T110000");
        data.WriteCalendar("work.ics", DesktopFixture.Calendar(first));
        IRenderedComponent<DayPicker> cut = await Open();
        WaitForDay(cut, "Wednesday, 14 October 2026", ", 1 appointment");
        await Settle();
        data.WriteCalendar("work.ics", DesktopFixture.Calendar(first, DesktopFixture.Event("Two", "20261014T120000", "20261014T130000")));
        using ManualResetEventSlim gate = new(initialState: false);
        Task held = HoldNextParse(gate);
        try
        {
            // Without a refresh, whose own parse of today would be the one held.
            data.State!.RaiseChanged();
            await held.WaitAsync(Wait);
            cut.Render();
            AssertDay(cut, "Wednesday, 14 October 2026", ", 1 appointment");
        }
        finally
        {
            gate.Set();
        }

        WaitForDay(cut, "Wednesday, 14 October 2026", ", 2 appointments");
    }

    // AC-10: the days outside 1900..2100 are disabled and stay without markers; the first and last day get theirs.
    [Theory]
    [InlineData("1900-01-01", "Monday, 1 January 1900")]
    [InlineData("2100-12-31", "Friday, 31 December 2100")]
    public async Task Edges_OnlyDaysInRangeAreMarked(string edge, string label)
    {
        DateOnly day = DateOnly.ParseExact(edge, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        data.WriteNote(edge, "daily");
        data.WriteNote("2101-01-01", "outside");
        data.WriteNote("1899-12-31", "outside");
        data.WriteCalendar("work.ics", DesktopFixture.Calendar(
            DesktopFixture.Event("A", "18991231T100000", "19000101T110000"),
            DesktopFixture.Event("B", "21001231T100000", "21010101T110000")));

        IRenderedComponent<DayPicker> cut = await Open(today: day);

        WaitForDay(cut, label, ", has notes, 1 appointment");
        Assert.All(cut.FindAll("button.day[disabled]"), b => Assert.Empty(b.Children));
        Assert.Single(cut.FindAll(".note-mark"));
        Assert.Single(cut.FindAll(".appointment-mark"));
    }

    // AC-12: closed while Outlook is read: no handler stays on the state, and the late answer renders nothing.
    [Fact]
    public async Task Closed_DuringTheRead_NoHandler_NoRender()
    {
        OutlookOn();
        OutlookHas(new DateOnly(2026, 10, 14), 2);
        await data.RefreshAsync();
        FieldInfo changed = typeof(DesktopState).GetField("Changed", BindingFlags.Instance | BindingFlags.NonPublic)!;
        int handlers = Handlers();
        data.Outlook.BlockMonths();
        IRenderedComponent<DayPicker> cut = await Open();
        await data.Outlook.MonthEntered.Task.WaitAsync(Wait);
        Assert.Equal(handlers + 1, Handlers());

        await cut.InvokeAsync(() => cut.Instance.DisposeAsync().AsTask());
        int renders = cut.RenderCount;
        Assert.Equal(handlers, Handlers());
        data.Outlook.Release();
        await Settle();

        Assert.Equal(renders, cut.RenderCount);
        Assert.Equal([October], data.Outlook.MonthCalls);

        int Handlers() => (changed.GetValue(data.State) as Delegate)?.GetInvocationList().Length ?? 0;
    }
}
