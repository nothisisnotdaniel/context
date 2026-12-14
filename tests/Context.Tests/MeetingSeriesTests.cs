using System.Globalization;

namespace Context.Tests;

// Job 661 AC-1 to AC-3: MeetingSeries.Earlier over in-memory note lists and a fake day reader that records its calls.
public sealed class MeetingSeriesTests
{
    private const string SeriesUid = "sync-1";

    private static readonly DateOnly PageDay = new(2026, 11, 19);

    private static Appointment At(string title, DateOnly day, string? uid, int hour = 11) =>
        new(title, null, day.ToDateTime(new TimeOnly(hour, 0)), day.ToDateTime(new TimeOnly(hour, 30)), false, uid: uid);

    private static List<NoteInfo> Notes(params string[] names) =>
        names.Select(n => new NoteInfo(n, new DateTime(2026, 1, 1), "/notes/" + n + ".md")).ToList();

    private static string Day(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    // A fake calendar: the appointments of each day, and every day asked for, in order.
    private sealed class FakeDays
    {
        public Dictionary<DateOnly, List<Appointment>> Days { get; } = [];

        public List<DateOnly> Calls { get; } = [];

        public IReadOnlyList<Appointment> Read(DateOnly day)
        {
            Calls.Add(day);
            return Days.TryGetValue(day, out List<Appointment>? found) ? found : [];
        }
    }

    // AC-1: notes of earlier occurrences with a series Uid count, new and legacy names in any case; a same-titled note
    // on a day with only another Uid's or a Uid-less appointment, a note of the page day, a later note and an unrelated
    // note don't.
    [Fact]
    public void Earlier_OnlyNotesOfSeriesOccurrencesBeforeDay()
    {
        DateOnly week1 = PageDay.AddDays(-21);
        DateOnly week2 = PageDay.AddDays(-14);
        DateOnly week3 = PageDay.AddDays(-7);
        DateOnly otherUid = PageDay.AddDays(-28);
        DateOnly noUid = PageDay.AddDays(-35);
        FakeDays calendar = new FakeDays();
        calendar.Days[week1] = [At("Sync", week1, SeriesUid)];
        calendar.Days[week2] = [At("Sync", week2, SeriesUid)];
        calendar.Days[week3] = [At("Sync", week3, SeriesUid)];
        calendar.Days[otherUid] = [At("Sync", otherUid, "other-1")];
        calendar.Days[noUid] = [At("Sync", noUid, null)];
        List<NoteInfo> listed = Notes(
            "Meetings",
            "Meetings/Sync",
            "Meetings/Sync/" + Day(week1),
            "MEETINGS/sync/" + Day(week2),
            Day(week3) + " Sync",
            "Meetings/Sync/" + Day(otherUid),
            "Meetings/Sync/" + Day(noUid),
            "Meetings/Sync/" + Day(PageDay),
            "Meetings/Sync/" + Day(PageDay.AddDays(7)),
            "Meetings/Other/" + Day(week1),
            "Sync notes");

        IReadOnlyList<SeriesNote> earlier = MeetingSeries.Earlier(listed, [At("Sync", PageDay, SeriesUid)], PageDay, calendar.Read);

        Assert.Equal(
            [
                new SeriesNote(Day(week3) + " Sync", week3),
                new SeriesNote("MEETINGS/sync/" + Day(week2), week2),
                new SeriesNote("Meetings/Sync/" + Day(week1), week1),
            ],
            earlier);
        Assert.DoesNotContain(calendar.Calls, d => d >= PageDay);
        Assert.Equal("SeriesNote", earlier[0].ToString());
    }

    // AC-1: an occurrence moved to another time of day on an earlier date still counts (its note names the date).
    [Fact]
    public void Earlier_MovedOccurrence_Counts()
    {
        DateOnly week1 = PageDay.AddDays(-7);
        FakeDays calendar = new FakeDays();
        calendar.Days[week1] = [At("Sync", week1, SeriesUid, hour: 15)];

        IReadOnlyList<SeriesNote> earlier = MeetingSeries.Earlier(
            Notes("Meetings/Sync/" + Day(week1)), [At("Sync", PageDay, SeriesUid)], PageDay, calendar.Read);

        Assert.Equal(new SeriesNote("Meetings/Sync/" + Day(week1), week1), Assert.Single(earlier));
    }

    // AC-2: newest day first, then name ignoring case (a new and a legacy note on the same day).
    [Fact]
    public void Earlier_OrderedNewestFirstThenName()
    {
        DateOnly week1 = PageDay.AddDays(-14);
        DateOnly week2 = PageDay.AddDays(-7);
        FakeDays calendar = new FakeDays();
        calendar.Days[week1] = [At("Sync", week1, SeriesUid)];
        calendar.Days[week2] = [At("Sync", week2, SeriesUid)];
        List<NoteInfo> listed = Notes(
            "meetings/Sync/" + Day(week2),
            "Meetings/Sync/" + Day(week1),
            Day(week2) + " Sync");

        IReadOnlyList<SeriesNote> earlier = MeetingSeries.Earlier(listed, [At("Sync", PageDay, SeriesUid)], PageDay, calendar.Read);

        Assert.Equal(
            [Day(week2) + " Sync", "meetings/Sync/" + Day(week2), "Meetings/Sync/" + Day(week1)],
            earlier.Select(e => e.Name));
        Assert.Equal([week2, week2, week1], earlier.Select(e => e.Day));
    }

    // AC-3: with no Uid among the occurrences the result is empty and no day is read.
    [Fact]
    public void Earlier_NoUid_EmptyAndNoRead()
    {
        DateOnly week1 = PageDay.AddDays(-7);
        FakeDays calendar = new FakeDays();
        calendar.Days[week1] = [At("Sync", week1, null)];

        IReadOnlyList<SeriesNote> earlier = MeetingSeries.Earlier(
            Notes("Meetings/Sync/" + Day(week1)), [At("Sync", PageDay, null)], PageDay, calendar.Read);

        Assert.Empty(earlier);
        Assert.Empty(calendar.Calls);
    }

    // AC-3: candidates on more than MaxDays dates: only the newest MaxDays are read, once each, newest first, and the
    // older ones are not listed.
    [Fact]
    public void Earlier_MoreThanMaxDays_ReadsNewestOnlyOnce()
    {
        int count = MeetingSeries.MaxDays + 5;
        FakeDays calendar = new FakeDays();
        List<string> names = [];
        for (int week = 1; week <= count; week++)
        {
            DateOnly day = PageDay.AddDays(-7 * week);
            calendar.Days[day] = [At("Sync", day, SeriesUid)];
            names.Add("Meetings/Sync/" + Day(day));
            names.Add(Day(day) + " Sync");
        }

        IReadOnlyList<SeriesNote> earlier = MeetingSeries.Earlier(
            Notes([.. names]), [At("Sync", PageDay, SeriesUid), At("Sync", PageDay, SeriesUid, hour: 15)], PageDay, calendar.Read);

        List<DateOnly> expected = Enumerable.Range(1, MeetingSeries.MaxDays).Select(w => PageDay.AddDays(-7 * w)).ToList();
        Assert.Equal(expected, calendar.Calls);
        Assert.Equal(expected, earlier.Select(e => e.Day).Distinct());
        Assert.Equal(2 * MeetingSeries.MaxDays, earlier.Count);
    }
}
