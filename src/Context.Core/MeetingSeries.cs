using System.Globalization;

namespace Context;

/// <summary>One earlier meeting note of a series (job 661): the note's full name and its day. Raw text.</summary>
internal sealed record SeriesNote
{
    public SeriesNote(string name, DateOnly day)
    {
        Name = name;
        Day = day;
    }

    /// <summary>The note's full name (raw).</summary>
    public string Name { get; }

    /// <summary>The day of the occurrence the note belongs to.</summary>
    public DateOnly Day { get; }

    /// <summary>Returns only the type name, so formatting it never prints note text.</summary>
    public override string ToString() => nameof(SeriesNote);
}

/// <summary>
/// The earlier meeting notes of a recurring meeting (job 661): the listed notes of occurrences before a day that
/// share a <see cref="Appointment.Uid"/> with that day's appointments of the same title.
/// </summary>
internal static class MeetingSeries
{
    /// <summary>The most candidate days read through the calendar for one page.</summary>
    public const int MaxDays = 100;

    private const string DateFormat = "yyyy-MM-dd";

    /// <summary>
    /// The earlier meeting notes of the series of <paramref name="occurrences"/> (the appointments of
    /// <paramref name="day"/> with the page's title). The series Uids are their non-null Uids; with none the result is
    /// empty and <paramref name="readDay"/> is never called. A candidate is a note of <paramref name="listed"/> dated
    /// <c>d &lt; day</c> that is the meeting note (<see cref="MeetingNote.IsNoteOf"/>, new or legacy name, ignoring
    /// case) of one of <paramref name="occurrences"/> moved to <c>d</c>. The distinct candidate days are read newest
    /// first through <paramref name="readDay"/>, once each and at most <see cref="MaxDays"/> of them (older ones are
    /// neither read nor listed); a candidate counts when its day has an appointment with a series Uid (ordinal) whose
    /// meeting note it is. Ordered by day descending, then name ordinal ignoring case. Raw names, no cap on rows.
    /// </summary>
    public static IReadOnlyList<SeriesNote> Earlier(
        IReadOnlyList<NoteInfo> listed,
        IReadOnlyList<Appointment> occurrences,
        DateOnly day,
        Func<DateOnly, IReadOnlyList<Appointment>> readDay)
    {
        HashSet<string> uids = occurrences
            .Select(a => a.Uid)
            .OfType<string>()
            .ToHashSet(StringComparer.Ordinal);
        if (uids.Count == 0)
        {
            return [];
        }

        List<SeriesNote> candidates = [];
        foreach (NoteInfo note in listed)
        {
            if (DateOf(note.Name) is not { } date || date >= day)
            {
                continue;
            }

            if (occurrences.Any(o => MeetingNote.IsNoteOf(MovedTo(o, date), note.Name)))
            {
                candidates.Add(new SeriesNote(note.Name, date));
            }
        }

        List<DateOnly> days = candidates
            .Select(c => c.Day)
            .Distinct()
            .OrderByDescending(d => d)
            .Take(MaxDays)
            .ToList();
        List<SeriesNote> found = [];
        foreach (DateOnly date in days)
        {
            List<Appointment> series = readDay(date)
                .Where(a => a.Uid is not null && uids.Contains(a.Uid))
                .ToList();
            found.AddRange(candidates.Where(c => c.Day == date && series.Any(a => MeetingNote.IsNoteOf(a, c.Name))));
        }

        return found
            .OrderByDescending(c => c.Day)
            .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    // The date in a meeting note's name: the last segment of Meetings/<part>/yyyy-MM-dd, or the start of a legacy
    // top-level "yyyy-MM-dd <title>"; null for any other name.
    private static DateOnly? DateOf(string name)
    {
        string[] parts = name.Split('/');
        string? text = parts.Length switch
        {
            3 when string.Equals(parts[0], MeetingNote.FolderName, StringComparison.OrdinalIgnoreCase) => parts[2],
            1 when name.Length > DateFormat.Length && name[DateFormat.Length] == ' ' => name[..DateFormat.Length],
            _ => null,
        };
        return text is not null
            && DateOnly.TryParseExact(text, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly date)
            ? date
            : null;
    }

    // The occurrence on another day: same title and time of day, so its meeting note names that day.
    private static Appointment MovedTo(Appointment occurrence, DateOnly date) =>
        new Appointment(
            occurrence.Title,
            occurrence.Location,
            date.ToDateTime(TimeOnly.FromDateTime(occurrence.Start)),
            date.ToDateTime(TimeOnly.FromDateTime(occurrence.Start)),
            occurrence.AllDay,
            uid: occurrence.Uid);
}
