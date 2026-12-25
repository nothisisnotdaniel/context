using System.Dynamic;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Context.Tests;

// 311: one Outlook item whose property throws a COMException is skipped as hidden; the rest of the read goes on.
// Only ReadAppointment, ReadStart and KindOf are called (Tests_NeverReferenceTheRealOutlookSource); none touches COM,
// so these run on every OS.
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
    private static FakeOutlookItem Good(string subject, string? throws = null, int hresult = unchecked((int)0x80004005)) =>
        new(
            new Dictionary<string, object?>
            {
                ["Sensitivity"] = 0,
                ["Subject"] = subject,
                ["Location"] = "Room 1",
                ["Start"] = Start,
                ["End"] = End,
                ["AllDayEvent"] = false,
                ["GlobalAppointmentID"] = null,
                ["Organizer"] = "Ada Lovelace",
                ["RequiredAttendees"] = "Alan Turing",
                ["OptionalAttendees"] = "Grace Hopper",
            },
            throws,
            hresult);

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
