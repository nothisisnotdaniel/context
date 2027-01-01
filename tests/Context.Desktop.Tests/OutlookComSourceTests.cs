using System.Dynamic;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Context.Tests;

// 311: one Outlook item whose property throws a COMException is skipped as hidden; the rest of the read goes on.
// Only ReadAppointment, ReadStart, ReadFlagged (job 1004), ReadMonth (job 1171) and KindOf are called
// (Tests_NeverReferenceTheRealOutlookSource); none touches COM, so these run on every OS.
[SupportedOSPlatform("windows")]
public sealed class OutlookComSourceTests
{
    private static readonly DateTime Start = new(2026, 3, 10, 12, 0, 0, DateTimeKind.Unspecified);
    private static readonly DateTime End = new(2026, 3, 10, 13, 0, 0, DateTimeKind.Unspecified);
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.Local;

    public static TheoryData<int> HResults() => new()
    {
        unchecked((int)0x80004005), unchecked((int)0x80070005), unchecked((int)0x80004004), unchecked((int)0x800401E3),
    };

    // Positive control: a fully readable item gives its appointment and its day, so a skip below is not a binder error.
    [Fact]
    public void ReadableItem_GivesAppointmentAndDay()
    {
        FakeOutlookItem item = Good("Standup");

        Appointment? appointment = OutlookComSource.ReadAppointment(item, Zone);
        DateOnly? day = OutlookComSource.ReadStart(Good("Standup"), Zone);

        Assert.NotNull(appointment);
        Assert.Equal("Standup", appointment.Title);
        Assert.Equal("Room 1", appointment.Location);
        Assert.Equal(Start, appointment.Start);
        Assert.Equal(End, appointment.End);
        Assert.False(appointment.AllDay);
        Assert.Equal("Ada Lovelace", appointment.Organizer);
        Assert.Equal(["Alan Turing", "Grace Hopper"], appointment.Attendees);
        Assert.Equal(new DateOnly(2026, 3, 10), day);
        Assert.Equal("Sensitivity", item.Reads[0]);
    }

    // AC-1, AC-4, AC-6: Sensitivity throws: the item is skipped and nothing else of it is asked for.
    [Theory]
    [MemberData(nameof(HResults))]
    public void SensitivityThrows_ReadAppointment_SkipsAndReadsNothingElse(int hresult)
    {
        FakeOutlookItem item = Good("Secret", throws: "Sensitivity", hresult: hresult);

        Assert.Null(OutlookComSource.ReadAppointment(item, Zone));
        Assert.Equal(["Sensitivity"], item.Reads);
    }

    // AC-1, AC-4, AC-6: the same for the journal's start-day read.
    [Theory]
    [MemberData(nameof(HResults))]
    public void SensitivityThrows_ReadStart_SkipsAndReadsNothingElse(int hresult)
    {
        FakeOutlookItem item = Good("Secret", throws: "Sensitivity", hresult: hresult);

        Assert.Null(OutlookComSource.ReadStart(item, Zone));
        Assert.Equal(["Sensitivity"], item.Reads);
    }

    // AC-1: over good, bad, good items the two good appointments are read in order, and ReadStart gives the first
    // good day (AC-7 shows the loops then return Ok).
    [Fact]
    public void BadItemBetweenGood_RestOfTheDayReads()
    {
        FakeOutlookItem[] items = [Good("First"), Good("Secret", throws: "Sensitivity"), Good("Last")];

        List<string> titles = items
            .Select(i => OutlookComSource.ReadAppointment(i, Zone))
            .OfType<Appointment>()
            .Select(a => a.Title)
            .ToList();
        DateOnly? first = new[] { Good("Secret", throws: "Sensitivity"), Good("First") }
            .Select(i => OutlookComSource.ReadStart(i, Zone))
            .FirstOrDefault(d => d is not null);

        Assert.Equal(["First", "Last"], titles);
        Assert.Equal(new DateOnly(2026, 3, 10), first);
    }

    // AC-2, AC-6: a later property throws: the appointment is null (nothing of it reaches the result) and the next
    // good item still reads.
    [Theory]
    [InlineData("Subject")]
    [InlineData("Location")]
    [InlineData("Start")]
    [InlineData("End")]
    [InlineData("AllDayEvent")]
    [InlineData("Organizer")]
    [InlineData("RequiredAttendees")]
    [InlineData("OptionalAttendees")]
    public void OtherPropertyThrows_ReadAppointment_SkipsOnlyThatItem(string property)
    {
        FakeOutlookItem bad = Good("Secret", throws: property);

        Assert.Null(OutlookComSource.ReadAppointment(bad, Zone));
        Assert.Equal("Sensitivity", bad.Reads[0]);
        Assert.Contains(property, bad.Reads);
        Assert.Equal("Next", OutlookComSource.ReadAppointment(Good("Next"), Zone)?.Title);
    }

    // AC-2, AC-6: the same for ReadStart's two later reads.
    [Theory]
    [InlineData("Start")]
    [InlineData("AllDayEvent")]
    public void OtherPropertyThrows_ReadStart_SkipsOnlyThatItem(string property)
    {
        FakeOutlookItem bad = Good("Secret", throws: property);

        Assert.Null(OutlookComSource.ReadStart(bad, Zone));
        Assert.Equal("Sensitivity", bad.Reads[0]);
        Assert.Equal(new DateOnly(2026, 3, 10), OutlookComSource.ReadStart(Good("Next"), Zone));
    }

    // 986 AC-1: a Teams join link in Location or in the body sets TeamsCall; none, or a body that throws, leaves it
    // false and the item is still read; the body is asked for only when the location has no link.
    [Theory]
    [InlineData("https://teams.microsoft.com/l/meetup-join/abc", null, true, false)]
    [InlineData("Microsoft Teams Meeting", "Join: https://teams.microsoft.com/meet/123?p=x", true, true)]
    [InlineData("Room 1", "Agenda only", false, true)]
    [InlineData("Room 1", null, false, true)]
    public void ReadAppointment_TeamsLink_LocationOrBody(string location, string? body, bool teams, bool bodyRead)
    {
        FakeOutlookItem item = Good("Sync", location: location, body: body);

        Appointment? appointment = OutlookComSource.ReadAppointment(item, Zone);

        Assert.NotNull(appointment);
        Assert.Equal(teams, appointment.TeamsCall);
        Assert.Equal(bodyRead, item.Reads.Contains("Body"));
    }

    // 986 AC-1: a body that throws a COM error counts as no link; the appointment is kept.
    [Fact]
    public void ReadAppointment_BodyThrows_KeptWithoutTeamsCall()
    {
        FakeOutlookItem item = Good("Sync", throws: "Body", body: "https://teams.live.com/meet/1");

        Appointment? appointment = OutlookComSource.ReadAppointment(item, Zone);

        Assert.NotNull(appointment);
        Assert.Equal("Sync", appointment.Title);
        Assert.False(appointment.TeamsCall);
        Assert.Contains("Body", item.Reads);
    }

    // 986 AC-1: a private item is skipped before its body is read; a body past TeamsLink.MaxScan isn't scanned there.
    [Fact]
    public void ReadAppointment_PrivateOrLongBody_NoBodyLink()
    {
        FakeOutlookItem secret = Good("Secret", body: "https://teams.live.com/meet/1", sensitivity: 2);
        FakeOutlookItem padded = Good("Long", body: new string('x', TeamsLink.MaxScan) + "https://teams.live.com/meet/1");

        Assert.Null(OutlookComSource.ReadAppointment(secret, Zone));
        Assert.DoesNotContain("Body", secret.Reads);
        Assert.False(OutlookComSource.ReadAppointment(padded, Zone)!.TeamsCall);
    }

    // AC-3: read-level failures map as before.
    [Fact]
    public void KindOf_MapsReadLevelFailures()
    {
        Assert.Equal(OutlookReadKind.Denied, OutlookComSource.KindOf(new UnauthorizedAccessException()));
        Assert.Equal(OutlookReadKind.Denied, OutlookComSource.KindOf(new COMException(null, unchecked((int)0x80070005))));
        Assert.Equal(OutlookReadKind.Denied, OutlookComSource.KindOf(new COMException(null, unchecked((int)0x80004004))));
        Assert.Equal(OutlookReadKind.NotRunning, OutlookComSource.KindOf(new COMException(null, unchecked((int)0x800401E3))));
        Assert.Equal(OutlookReadKind.Failed, OutlookComSource.KindOf(new COMException(null, unchecked((int)0x80004005))));
        Assert.Equal(OutlookReadKind.Failed, OutlookComSource.KindOf(new InvalidOperationException()));
    }

    // A readable Normal appointment, optionally with one property whose get throws a COMException.
    // Job 986: a body only when one is given (without one, asking for it fails as the binder does).
    private static FakeOutlookItem Good(
        string subject,
        string? throws = null,
        int hresult = unchecked((int)0x80004005),
        string location = "Room 1",
        string? body = null,
        int sensitivity = 0)
    {
        Dictionary<string, object?> values = new()
        {
            ["Sensitivity"] = sensitivity,
            ["Subject"] = subject,
            ["Location"] = location,
            ["Start"] = Start,
            ["End"] = End,
            ["AllDayEvent"] = false,
            ["GlobalAppointmentID"] = null,
            ["Organizer"] = "Ada Lovelace",
            ["RequiredAttendees"] = "Alan Turing",
            ["OptionalAttendees"] = "Grace Hopper",
        };
        if (body is not null)
        {
            values["Body"] = body;
        }

        return new FakeOutlookItem(values, throws, hresult);
    }

    // 1004 AC-9: a readable flagged mail gives its EntryID, sender, subject and received time (in UTC), reading
    // Sensitivity first and then only EntryID, Subject, SenderName and ReceivedTime.
    [Fact]
    public void ReadFlagged_ReadableMail_GivesTheFourFieldsOnly()
    {
        DateTime received = new(2026, 3, 10, 9, 30, 0, DateTimeKind.Unspecified);
        FakeOutlookItem item = Flagged(0, received);

        FlaggedMail? mail = OutlookComSource.ReadFlagged(item);

        Assert.NotNull(mail);
        Assert.Equal("00AB12", mail.EntryId);
        Assert.Equal("Ada Lovelace", mail.Sender);
        Assert.Equal("Budget review", mail.Subject);
        Assert.Equal(TimeZoneInfo.ConvertTimeToUtc(received, TimeZoneInfo.Local), mail.ReceivedUtc);
        Assert.Equal(["Sensitivity", "EntryID", "Subject", "SenderName", "ReceivedTime"], item.Reads);
    }

    // 1004 AC-2: a private flagged mail (Sensitivity 2, and 3) is skipped; nothing but its Sensitivity is read.
    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void ReadFlagged_PrivateMail_SkipsAndReadsNothingElse(int sensitivity)
    {
        FakeOutlookItem item = Flagged(sensitivity, new DateTime(2026, 3, 10, 9, 30, 0, DateTimeKind.Unspecified));

        Assert.Null(OutlookComSource.ReadFlagged(item));
        Assert.Equal(["Sensitivity"], item.Reads);
    }

    // 1004: an item that is no mail (no ReceivedTime) is skipped, not thrown.
    [Fact]
    public void ReadFlagged_NoMailItem_IsSkipped()
    {
        Dictionary<string, object?> values = new()
        {
            ["Sensitivity"] = 0,
            ["EntryID"] = "00AB12",
            ["Subject"] = "Task",
            ["SenderName"] = "Ada Lovelace",
        };

        Assert.Null(OutlookComSource.ReadFlagged(new FakeOutlookItem(values, null, 0)));
    }

    private static FakeOutlookItem Flagged(int sensitivity, DateTime received)
    {
        Dictionary<string, object?> values = new()
        {
            ["Sensitivity"] = sensitivity,
            ["EntryID"] = "00AB12",
            ["Subject"] = "Budget review",
            ["SenderName"] = "Ada Lovelace",
            ["ReceivedTime"] = received,
        };
        return new FakeOutlookItem(values, null, unchecked((int)0x80004005));
    }

    private static readonly DateOnly MonthStart = new(2026, 2, 23);

    private static FakeOutlookItem Span(DateTime start, DateTime end, bool allDay = false, int sensitivity = 0, string? throws = null) =>
        new(
            new Dictionary<string, object?> { ["Sensitivity"] = sensitivity, ["Start"] = start, ["End"] = end, ["AllDayEvent"] = allDay },
            throws,
            unchecked((int)0x80004005));

    private static int On(OutlookRead<int> read, int month, int day) =>
        read.Items[new DateOnly(2026, month, day).DayNumber - MonthStart.DayNumber];

    // 1171 AC-2, AC-13: each day an item touches counts it; Sensitivity is asked first and alone for a private item,
    // the others are asked for the four fields only; an item that throws is skipped.
    [Fact]
    public void ReadMonth_CountsPerDay_ReadsOnlyTheFourFields()
    {
        FakeOutlookItem normal = Span(Start, End);
        FakeOutlookItem hidden = Span(Start, End, sensitivity: 2);
        FakeOutlookItem broken = Span(Start, End, throws: "End");
        FakeOutlookItems items = new(
            [
                normal,
                hidden,
                broken,
                Span(new DateTime(2026, 3, 12), new DateTime(2026, 3, 14), allDay: true),
                Span(new DateTime(2026, 3, 16, 9, 0, 0), new DateTime(2026, 3, 16, 9, 0, 0)),
                Span(new DateTime(2026, 3, 17), new DateTime(2026, 3, 17)),
            ]);

        OutlookRead<int> read = OutlookComSource.ReadMonth(items, MonthStart, 42, Zone);

        Assert.Equal(OutlookReadKind.Ok, read.Kind);
        Assert.Equal(42, read.Items.Count);
        Assert.Equal(1, On(read, 3, 10));
        Assert.Equal((0, 1, 1, 0), (On(read, 3, 11), On(read, 3, 12), On(read, 3, 13), On(read, 3, 14)));
        Assert.Equal((1, 0), (On(read, 3, 16), On(read, 3, 17)));
        Assert.Equal(4, read.Items.Sum());
        Assert.Equal(["Sensitivity", "Start", "End", "AllDayEvent"], normal.Reads);
        Assert.Equal(["Sensitivity"], hidden.Reads);
    }

    // 1171 AC-7: one item below the cap counts; at the cap the read fails without counts and asks for no more items.
    [Theory]
    [InlineData(1999, true)]
    [InlineData(2000, false)]
    [InlineData(2500, false)]
    public void ReadMonth_Cap_FailsWithoutCounts(int count, bool ok)
    {
        FakeOutlookItems items = new(Enumerable.Range(0, count).Select(_ => Span(Start, End)).ToArray());

        OutlookRead<int> read = OutlookComSource.ReadMonth(items, MonthStart, 42, Zone);

        Assert.Equal(ok ? OutlookReadKind.Ok : OutlookReadKind.Failed, read.Kind);
        Assert.Equal(ok ? count : 0, read.Items.Sum());
        Assert.Equal(2000, items.Asked);
    }

    // The restricted items: GetFirst, then GetNext until null; Asked counts both.
    private sealed class FakeOutlookItems(IReadOnlyList<object> items) : DynamicObject
    {
        public int Asked { get; private set; }

        public override bool TryInvokeMember(InvokeMemberBinder binder, object?[]? args, out object? result)
        {
            bool known = binder.Name == (Asked == 0 ? "GetFirst" : "GetNext");
            result = known && Asked < items.Count ? items[Asked] : null;
            Asked++;
            return known;
        }
    }

    // A late-bound item: gets return the given values (an unknown name fails as the binder does), the named one
    // throws, and every member asked for is recorded in order.
    private sealed class FakeOutlookItem(IReadOnlyDictionary<string, object?> values, string? throws, int hresult)
        : DynamicObject
    {
        public List<string> Reads { get; } = [];

        public override bool TryGetMember(GetMemberBinder binder, out object? result)
        {
            Reads.Add(binder.Name);
            if (binder.Name == throws)
            {
                throw new COMException(null, hresult);
            }

            return values.TryGetValue(binder.Name, out result);
        }

        public override bool TryInvokeMember(InvokeMemberBinder binder, object?[]? args, out object? result)
        {
            Reads.Add(binder.Name);
            result = null;
            return false;
        }
    }
}
