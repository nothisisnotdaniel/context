using System.Globalization;
using System.Text.RegularExpressions;

namespace Context;

/// <summary>Whether an <see cref="OnThisDayAgo"/> counts months or years.</summary>
internal enum OnThisDayAgoKind
{
    /// <summary>1, 3 or 6 months ago.</summary>
    Months,

    /// <summary>1 or more years ago.</summary>
    Years,
}

/// <summary>How long ago a note's date is, as one of the On this day offsets (job 1005).</summary>
internal sealed record OnThisDayAgo
{
    public OnThisDayAgo(OnThisDayAgoKind kind, int count)
    {
        Kind = kind;
        Count = count;
    }

    /// <summary>Months or years.</summary>
    public OnThisDayAgoKind Kind { get; }

    /// <summary>How many months (1, 3 or 6) or years (1 or more).</summary>
    public int Count { get; }
}

/// <summary>One note of the On this day list: its full name (raw), the date in its name and how long ago that is.</summary>
internal sealed record OnThisDayNote
{
    public OnThisDayNote(string name, DateOnly date, OnThisDayAgo ago)
    {
        Name = name;
        Date = date;
        Ago = ago;
    }

    /// <summary>Returns only the type name, so formatting never prints the raw name.</summary>
    public override string ToString() => nameof(OnThisDayNote);

    /// <summary>The note's full name (raw).</summary>
    public string Name { get; }

    /// <summary>The date read from the name (<see cref="OnThisDay.NameDate"/>).</summary>
    public DateOnly Date { get; }

    /// <summary>The offset the date matches.</summary>
    public OnThisDayAgo Ago { get; }
}

/// <summary>The notes from this day in earlier months and years (<see cref="OnThisDay.Find(NoteStore, DateOnly)"/>).</summary>
internal sealed record OnThisDayView
{
    public OnThisDayView(IReadOnlyList<OnThisDayNote> notes, bool unreadable)
    {
        Notes = notes;
        Unreadable = unreadable;
    }

    /// <summary>The view with no notes, for a snapshot that has none yet.</summary>
    public static OnThisDayView Empty { get; } = new([], false);

    /// <summary>Returns only the type name, so formatting never prints the raw names.</summary>
    public override string ToString() => nameof(OnThisDayView);

    /// <summary>Every match, newest date first, ties by name (ordinal).</summary>
    public IReadOnlyList<OnThisDayNote> Notes { get; }

    /// <summary>True when the notes could not be listed; then <see cref="Notes"/> is empty.</summary>
    public bool Unreadable { get; }
}

/// <summary>
/// On this day (job 1005): the date-named notes (daily notes and other names holding a <c>yyyy-MM-dd</c> date) from
/// 1, 3 and 6 months ago and from the same date in each earlier year. Reads only; never writes.
/// </summary>
internal static partial class OnThisDay
{
    /// <summary>The month offsets, in months.</summary>
    public static readonly IReadOnlyList<int> Months = [1, 3, 6];

    /// <summary>
    /// The date in <paramref name="name"/> (the full note name): the first <c>yyyy-MM-dd</c> token (ASCII digits) with
    /// no digit right before or after it that is a real date (invariant, exact). A token that is no real date is
    /// skipped and the next one is tried; <c>null</c> when none is.
    /// </summary>
    public static DateOnly? NameDate(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        foreach (Match match in DateToken().Matches(name))
        {
            if (DateOnly.TryParseExact(
                match.Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly date))
            {
                return date;
            }
        }

        return null;
    }

    /// <summary>
    /// How long before <paramref name="today"/> the <paramref name="date"/> is, when it matches an offset: for N in
    /// <see cref="Months"/> and each k of 1 or more years, the start <c>s</c> is <c>today.AddMonths(-N)</c> or
    /// <c>today.AddYears(-k)</c> (.NET keeps the day within the month). The date matches when it equals <c>s</c>, or,
    /// when <paramref name="today"/> is the last day of its month, when it is a later day of <c>s</c>'s month (days a
    /// shorter month cuts off). <c>null</c> for any other date, today and later included.
    /// </summary>
    public static OnThisDayAgo? Ago(DateOnly date, DateOnly today)
    {
        if (date >= today)
        {
            return null;
        }

        bool monthEnd = today.Day == DateTime.DaysInMonth(today.Year, today.Month);
        foreach (int months in Months)
        {
            if (Matches(date, today.AddMonths(-months), monthEnd))
            {
                return new OnThisDayAgo(OnThisDayAgoKind.Months, months);
            }
        }

        int years = today.Year - date.Year;
        if (years >= 1 && Matches(date, today.AddYears(-years), monthEnd))
        {
            return new OnThisDayAgo(OnThisDayAgoKind.Years, years);
        }

        return null;
    }

    /// <summary>
    /// The plain notes (<see cref="NoteStore.List"/> only, never the sensitive ones) whose name date
    /// (<see cref="NameDate"/>) matches an offset of <paramref name="today"/> (<see cref="Ago"/>), newest date first,
    /// ties by name (ordinal). A note that is <c>#private</c>, under a <c>#private</c> note or can't be read is left
    /// out (<see cref="PrivateText.TaggedInStore"/>). When the notes can't be listed the view is
    /// <see cref="OnThisDayView.Unreadable"/>. Writes nothing.
    /// </summary>
    public static OnThisDayView Find(NoteStore notes, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(notes);
        IReadOnlyList<NoteInfo> listed;
        try
        {
            listed = notes.List();
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            return new OnThisDayView([], true);
        }

        return Find(notes, listed, today);
    }

    /// <summary>
    /// Like <see cref="Find(NoteStore, DateOnly)"/> over the notes <paramref name="listed"/> already listed from
    /// <paramref name="notes"/> (the desktop snapshot lists them once).
    /// </summary>
    public static OnThisDayView Find(NoteStore notes, IReadOnlyList<NoteInfo> listed, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(notes);
        ArgumentNullException.ThrowIfNull(listed);
        List<OnThisDayNote> found = [];
        Func<string, bool>? isPrivate = null;
        foreach (NoteInfo note in listed)
        {
            if (NameDate(note.Name) is not { } date || Ago(date, today) is not { } ago)
            {
                continue;
            }

            // Read only for the notes that match: the private check reads the note and the notes above it.
            isPrivate ??= PrivateText.TaggedInStore(notes, listed);
            if (PrivateText.IsPrivateName(note.Name, isPrivate))
            {
                continue;
            }

            found.Add(new OnThisDayNote(note.Name, date, ago));
        }

        found.Sort((a, b) =>
        {
            int byDate = b.Date.CompareTo(a.Date);
            return byDate != 0 ? byDate : string.CompareOrdinal(a.Name, b.Name);
        });
        return new OnThisDayView(found, false);
    }

    private static bool Matches(DateOnly date, DateOnly start, bool monthEnd) =>
        date == start || (monthEnd && date.Year == start.Year && date.Month == start.Month && date.Day > start.Day);

    [GeneratedRegex(@"(?<![0-9])[0-9]{4}-[0-9]{2}-[0-9]{2}(?![0-9])", RegexOptions.CultureInvariant)]
    private static partial Regex DateToken();
}
