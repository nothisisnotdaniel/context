using System.Globalization;
using System.Text;

namespace Context;

/// <summary>One calendar event, with its times in the zone it was parsed for.</summary>
internal sealed record Appointment
{
    /// <param name="title"><c>SUMMARY</c>, or an empty string when it is missing.</param>
    /// <param name="location"><c>LOCATION</c>, or <c>null</c> when it is missing.</param>
    /// <param name="start">Start in the local zone (all-day events: midnight of the first day).</param>
    /// <param name="end">End in the local zone (all-day events: midnight after the last day, exclusive).</param>
    /// <param name="allDay">True for a <c>VALUE=DATE</c> start.</param>
    /// <param name="attendees">The <c>CN</c> names of the <c>ATTENDEE</c>s; none when left out.</param>
    /// <param name="organizer">The <c>CN</c> name of the <c>ORGANIZER</c>; <c>null</c> when left out.</param>
    /// <param name="optionalAttendees">The optional ones of <paramref name="attendees"/>; none when left out.</param>
    /// <param name="uid">The event's <c>UID</c> (or Outlook's <c>outlook:</c> id); <c>null</c> without one.</param>
    /// <param name="teamsCall">True when the event's location or description holds a Teams join link.</param>
    public Appointment(
        string title,
        string? location,
        DateTime start,
        DateTime end,
        bool allDay,
        IReadOnlyList<string>? attendees = null,
        string? organizer = null,
        IReadOnlyList<string>? optionalAttendees = null,
        string? uid = null,
        bool teamsCall = false)
    {
        Title = title;
        Location = location;
        Start = start;
        End = end;
        AllDay = allDay;
        Attendees = attendees ?? [];
        Organizer = organizer;
        OptionalAttendees = optionalAttendees ?? [];
        Uid = uid;
        TeamsCall = teamsCall;
    }

    /// <summary><c>SUMMARY</c>, or an empty string when it is missing.</summary>
    public string Title { get; }

    /// <summary><c>LOCATION</c>, or <c>null</c> when it is missing.</summary>
    public string? Location { get; }

    /// <summary>Start in the local zone.</summary>
    public DateTime Start { get; }

    /// <summary>End in the local zone (exclusive for all-day events).</summary>
    public DateTime End { get; }

    /// <summary>True for an all-day event.</summary>
    public bool AllDay { get; }

    /// <summary>
    /// The names (<c>CN</c> parameter) of the event's <c>ATTENDEE</c>s, unescaped and normalized like a mention
    /// (<see cref="PersonParser.Normalize"/>), in file order. Attendees without a valid name are left out, and the
    /// attendee's address (the property value) is never read.
    /// </summary>
    public IReadOnlyList<string> Attendees { get; }

    /// <summary>
    /// The name (<c>CN</c> parameter) of the event's first <c>ORGANIZER</c> with a valid one, unescaped and normalized
    /// like an attendee; <c>null</c> without one. The organizer's address (the property value) is never read.
    /// </summary>
    public string? Organizer { get; }

    /// <summary>
    /// The attendees whose <c>ROLE</c> is <c>OPT-PARTICIPANT</c> or <c>NON-PARTICIPANT</c> (Outlook: its optional
    /// attendees), a subset of <see cref="Attendees"/> in the same order. Every other attendee counts as required.
    /// </summary>
    public IReadOnlyList<string> OptionalAttendees { get; }

    /// <summary>
    /// The event's trimmed <c>UID</c> (the same on every occurrence and override of a series), or for Outlook
    /// <c>outlook:</c> + its global id; <c>null</c> without one. Untrusted outside text, never shown. Not part of
    /// <see cref="Equals(Appointment?)"/> or <see cref="GetHashCode"/>.
    /// </summary>
    public string? Uid { get; }

    /// <summary>
    /// True when the event's location or description (Outlook: its location or body) holds a Teams join link
    /// (<see cref="TeamsLink.Has"/>, job 986). Only this answer is kept, never the link or the description. Not part
    /// of <see cref="Equals(Appointment?)"/> or <see cref="GetHashCode"/>.
    /// </summary>
    public bool TeamsCall { get; }

    /// <summary>Only the type name, so the Uid and the calendar text never leak through formatting.</summary>
    public override string ToString() => nameof(Appointment);

    /// <summary>
    /// Equal when every field but <see cref="Uid"/> and <see cref="TeamsCall"/> is, with <see cref="Attendees"/> and
    /// <see cref="OptionalAttendees"/> compared name by name (ordinal).
    /// </summary>
    public bool Equals(Appointment? other) =>
        other is not null
        && string.Equals(Title, other.Title, StringComparison.Ordinal)
        && string.Equals(Location, other.Location, StringComparison.Ordinal)
        && Start == other.Start
        && End == other.End
        && AllDay == other.AllDay
        && Attendees.SequenceEqual(other.Attendees, StringComparer.Ordinal)
        && string.Equals(Organizer, other.Organizer, StringComparison.Ordinal)
        && OptionalAttendees.SequenceEqual(other.OptionalAttendees, StringComparer.Ordinal);

    public override int GetHashCode() => HashCode.Combine(Title, Location, Start, End, AllDay, Attendees.Count);
}

/// <summary>
/// Reads the part of iCalendar (RFC 5545) that <c>/current</c> and the person pages need: the <c>SUMMARY</c>,
/// <c>LOCATION</c>, <c>DTSTART</c>, <c>DTEND</c>, <c>STATUS</c>, <c>CLASS</c>, <c>ORGANIZER</c> name and
/// <c>ATTENDEE</c> names and roles of each <c>VEVENT</c>, whether its first <c>DESCRIPTION</c> holds a Teams join
/// link (the text itself is dropped), and
/// for <see cref="Parse(string, TimeZoneInfo, DateOnly)"/> its recurrence (<c>UID</c>, <c>RRULE</c> through
/// <see cref="RecurrenceRule"/>, <c>RDATE</c>, <c>EXDATE</c>, <c>RECURRENCE-ID</c>). Everything else, including
/// nested components such as <c>VALARM</c> and <c>VTIMEZONE</c>, is ignored. The input is untrusted: it is scanned
/// once, line by line, with no regexes, and rule expansion is bounded (<see cref="RecurrenceRule.MaxPeriodsPerEvent"/>,
/// <see cref="RecurrenceBudget.StepsPerParse"/>). The first line of each property wins (<c>STATUS</c> too), and
/// each distinct <c>TZID</c> is looked up once per call; an unknown one counts as local time.
/// </summary>
internal static class IcsParser
{
    private const string DateFormat = "yyyyMMdd";
    private const string DateTimeFormat = "yyyyMMdd'T'HHmmss";

    /// <summary>
    /// Returns every event in <paramref name="text"/> that has a valid <c>DTSTART</c>, isn't
    /// <c>STATUS:CANCELLED</c>, isn't private (<c>CLASS:PRIVATE</c> or <c>CLASS:CONFIDENTIAL</c>) and doesn't end
    /// before it starts, in file order. An event with a <c>RECURRENCE-ID</c> whose <c>UID</c> belongs to a private
    /// series is left out too, even without a <c>CLASS</c> of its own, as in
    /// <see cref="Parse(string, TimeZoneInfo, DateOnly)"/>. Start and end are converted to <paramref name="local"/>.
    /// </summary>
    /// <remarks>Recurrence is not expanded: each <c>VEVENT</c> gives at most one appointment, its <c>DTSTART</c>.</remarks>
    /// <exception cref="FormatException">The text has no <c>BEGIN:VCALENDAR</c> line.</exception>
    public static IReadOnlyList<Appointment> Parse(string text, TimeZoneInfo local) =>
        Parse(text, local, findSystemZone: null);

    /// <summary>
    /// <see cref="Parse(string, TimeZoneInfo)"/> with <paramref name="findSystemZone"/> as the raw zone lookup
    /// (<see cref="TimeZoneInfo.FindSystemTimeZoneById"/> when <c>null</c>); each <c>TZID</c> is looked up at most
    /// once per call.
    /// </summary>
    internal static IReadOnlyList<Appointment> Parse(
        string text, TimeZoneInfo local, Func<string, TimeZoneInfo>? findSystemZone)
    {
        List<EventBuilder> events = Scan(text, new ZoneCache(findSystemZone));
        HashSet<string> privateSeries = PrivateSeries(events);
        List<Appointment> result = [];
        foreach (EventBuilder builder in events)
        {
            Appointment? appointment = builder.RecurrenceId is null
                ? builder.Build(local)
                : VisibleOverride(builder, local, privateSeries);
            if (appointment is not null)
            {
                result.Add(appointment);
            }
        }

        return result;
    }

    /// <summary>
    /// Returns every occurrence whose local span touches <paramref name="day"/> (the rule of
    /// <see cref="CalendarStore.Overlaps"/>), in file order: each series expanded (<c>DTSTART</c>, the
    /// <c>RRULE</c>, <c>RDATE</c>s, without <c>EXDATE</c>s and without the occurrences replaced by a
    /// <c>RECURRENCE-ID</c> event of the same <c>UID</c>), plus every override and single event. Each occurrence
    /// keeps <c>DTSTART</c>'s wall-clock time in its source zone and the event's duration, converted to
    /// <paramref name="local"/>. An unsupported or invalid rule only drops the rule's occurrences. A cancelled
    /// series shows none of its own occurrences but each of its overrides that is not cancelled or private itself
    /// (each override has its own <c>STATUS</c>, RFC 5545); a private (<c>CLASS:PRIVATE</c>/<c>CONFIDENTIAL</c>)
    /// series shows none of its occurrences and none of its overrides; a cancelled or private override only removes
    /// the occurrence it replaces.
    /// </summary>
    /// <exception cref="FormatException">The text has no <c>BEGIN:VCALENDAR</c> line.</exception>
    public static IReadOnlyList<Appointment> Parse(string text, TimeZoneInfo local, DateOnly day) =>
        Parse(text, local, day, findSystemZone: null);

    /// <summary>
    /// <see cref="Parse(string, TimeZoneInfo, DateOnly)"/> with <paramref name="findSystemZone"/> as the raw zone
    /// lookup (<see cref="TimeZoneInfo.FindSystemTimeZoneById"/> when <c>null</c>); each <c>TZID</c> is looked up at
    /// most once per call. <paramref name="budget"/> is for tests only (job 1167): the app passes none and gets
    /// <see cref="RecurrenceBudget.StepsPerParse"/> steps.
    /// </summary>
    internal static IReadOnlyList<Appointment> Parse(
        string text, TimeZoneInfo local, DateOnly day, Func<string, TimeZoneInfo>? findSystemZone,
        RecurrenceBudget? budget = null) =>
        Range(text, local, day, day, findSystemZone, budget).ToList();

    /// <summary>
    /// The occurrences touching any day from <paramref name="first"/> to <paramref name="last"/> (job 1171, the month
    /// calendar's markers), each once, by the same rules and in the same order as
    /// <see cref="Parse(string, TimeZoneInfo, DateOnly)"/>. The text is scanned once, at the first element, and the
    /// whole range shares one <see cref="RecurrenceBudget"/>; occurrences are made one series at a time, so a caller
    /// that only counts never holds them all.
    /// </summary>
    /// <exception cref="FormatException">
    /// Before the first element: the text has no <c>BEGIN:VCALENDAR</c> line.
    /// </exception>
    internal static IEnumerable<Appointment> Range(
        string text, TimeZoneInfo local, DateOnly first, DateOnly last, Func<string, TimeZoneInfo>? findSystemZone = null,
        RecurrenceBudget? budget = null)
    {
        List<EventBuilder> events = Scan(text, new ZoneCache(findSystemZone));
        DateTime from = first.ToDateTime(TimeOnly.MinValue);
        DateTime to = last == DateOnly.MaxValue ? DateTime.MaxValue : last.AddDays(1).ToDateTime(TimeOnly.MinValue);

        Dictionary<string, Exclusions> replaced = Replacements(events, local);
        HashSet<string> privateSeries = PrivateSeries(events);
        budget ??= new RecurrenceBudget();
        foreach (EventBuilder builder in events)
        {
            if (builder.RecurrenceId is not null)
            {
                Appointment? single = VisibleOverride(builder, local, privateSeries);
                if (single is not null && CalendarStore.Overlaps(single, from, to))
                {
                    yield return single;
                }

                continue;
            }

            Exclusions? overridden = null;
            if (builder.Uid is not null)
            {
                replaced.TryGetValue(builder.Uid, out overridden);
            }

            foreach (Appointment occurrence in Occurrences(builder, local, first, last, overridden, budget))
            {
                if (CalendarStore.Overlaps(occurrence, from, to))
                {
                    yield return occurrence;
                }
            }
        }
    }

    /// <summary>
    /// The occurrences of one series that could touch a day from <paramref name="firstDay"/> to
    /// <paramref name="lastDay"/>: <c>DTSTART</c>, the rule's occurrences near those days, the <c>RDATE</c>s, minus the
    /// <c>EXDATE</c>s and <paramref name="overridden"/>.
    /// </summary>
    private static List<Appointment> Occurrences(
        EventBuilder builder, TimeZoneInfo local, DateOnly firstDay, DateOnly lastDay, Exclusions? overridden,
        RecurrenceBudget budget, Action<DateOnly>? incomplete = null)
    {
        Appointment? first = builder.Build(local);
        if (first is null || builder.Start is null)
        {
            return [];
        }

        SourceTime? source = ReadSource(builder.Start.Value, builder.Start, local);
        if (source is null)
        {
            return [];
        }

        TimeSpan duration = first.End - first.Start;
        List<DateTime> starts = [first.Start];
        HashSet<DateTime> seen = [first.Start];

        Exclusions excluded = new Exclusions();
        foreach (ContentLine line in builder.ExceptionDates)
        {
            foreach (string part in line.Value.Split(','))
            {
                excluded.Add(part, line, local);
            }
        }

        bool Eligible(DateTime start) => !excluded.Contains(start, first.AllDay)
            && overridden?.Contains(start, first.AllDay) != true && DateTime.MaxValue - start >= duration;

        RecurrenceRule? rule = builder.Rules.Count == 1 ? RecurrenceRule.Parse(builder.Rules[0]) : null;
        if ((incomplete is null || !Eligible(first.Start)) && rule is not null && TryUntil(rule.Until, source.Value, local, out DateTime? until))
        {
            long days = (long)Math.Ceiling(Math.Max(0, duration.TotalDays));
            long fromDay = Math.Max(0, firstDay.DayNumber - Math.Min(days, DateOnly.MaxValue.DayNumber) - 2);
            long toDay = Math.Min(DateOnly.MaxValue.DayNumber, (long)lastDay.DayNumber + 2);
            List<DateTime>? walls = rule.Occurrences(
                source.Value.Wall,
                until,
                incomplete is not null ? DateOnly.FromDateTime(source.Value.Wall) : DateOnly.FromDayNumber((int)fromDay),
                DateOnly.FromDayNumber((int)toDay),
                budget,
                incomplete is not null ? wall => TryLocal(source.Value.At(wall), local) is { } at && Eligible(at) : null,
                incomplete is null ? null : pending =>
                {
                    // Source and display zones can differ by more than one calendar day.
                    int lower = Math.Max(DateOnly.FromDateTime(first.Start).DayNumber, pending.DayNumber - 2);
                    incomplete(DateOnly.FromDayNumber(lower));
                });
            foreach (DateTime wall in walls ?? [])
            {
                DateTime? start = TryLocal(source.Value.At(wall), local);
                if (start is not null && seen.Add(start.Value))
                {
                    starts.Add(start.Value);
                }
            }
        }

        AddRecurrenceDates(builder, local, source.Value, starts, seen);

        List<Appointment> result = [];
        foreach (DateTime start in starts)
        {
            if (!Eligible(start))
            {
                continue;
            }

            result.Add(new Appointment(first.Title, first.Location, start, start + duration, first.AllDay, first.Attendees, first.Organizer, first.OptionalAttendees, first.Uid, first.TeamsCall));
        }

        return result;
    }

    /// <summary>The occurrence starts that <c>RECURRENCE-ID</c> events replace, by the <c>UID</c> of their series.</summary>
    private static Dictionary<string, Exclusions> Replacements(List<EventBuilder> events, TimeZoneInfo local)
    {
        Dictionary<string, Exclusions> replaced = new Dictionary<string, Exclusions>(StringComparer.Ordinal);
        foreach (EventBuilder builder in events)
        {
            if (builder.Uid is null || builder.RecurrenceId is null)
            {
                continue;
            }

            if (!replaced.TryGetValue(builder.Uid, out Exclusions? exclusions))
            {
                exclusions = new Exclusions();
                replaced.Add(builder.Uid, exclusions);
            }

            exclusions.Add(builder.RecurrenceId.Value, builder.RecurrenceId, local);
        }

        return replaced;
    }

    /// <summary>
    /// The <c>UID</c>s of the private series: their overrides are hidden too. A cancelled series is not listed: its
    /// overrides keep their own <c>STATUS</c> and <c>CLASS</c> (job 944). Reads no date, so it looks up no
    /// <c>TZID</c>.
    /// </summary>
    private static HashSet<string> PrivateSeries(List<EventBuilder> events)
    {
        HashSet<string> privateSeries = new HashSet<string>(StringComparer.Ordinal);
        foreach (EventBuilder builder in events)
        {
            if (builder.Uid is not null && builder.RecurrenceId is null && builder.Private)
            {
                privateSeries.Add(builder.Uid);
            }
        }

        return privateSeries;
    }

    internal static IReadOnlyList<Appointment> HistoryStarts(string text, TimeZoneInfo local, DateOnly through, Action<DateOnly> incomplete)
    {
        List<EventBuilder> events = Scan(text, new ZoneCache(null));
        Dictionary<string, Exclusions> replaced = Replacements(events, local);
        HashSet<string> privateSeries = PrivateSeries(events);
        RecurrenceBudget budget = new RecurrenceBudget();
        List<Appointment> result = [];
        foreach (EventBuilder item in events)
        {
            if (item.RecurrenceId is not null)
            {
                if (VisibleOverride(item, local, privateSeries) is { } single)
                {
                    result.Add(single);
                }
                continue;
            }

            Exclusions? overridden = null;
            if (item.Uid is not null)
            {
                replaced.TryGetValue(item.Uid, out overridden);
            }
            result.AddRange(Occurrences(item, local, through, through, overridden, budget, incomplete));
        }
        return result;
    }

    /// <summary>
    /// The appointment of the <c>RECURRENCE-ID</c> event <paramref name="item"/>, or <c>null</c> when its series is
    /// private or the event itself gives none (<c>EventBuilder.Build</c>).
    /// </summary>
    private static Appointment? VisibleOverride(EventBuilder item, TimeZoneInfo local, HashSet<string> privateSeries) =>
        item.Uid is not null && privateSeries.Contains(item.Uid) ? null : item.Build(local);

    private static void AddRecurrenceDates(EventBuilder builder, TimeZoneInfo local, SourceTime source,
        List<DateTime> starts, HashSet<DateTime> seen)
    {
        foreach (ContentLine line in builder.RecurrenceDates)
        {
            if (string.Equals(line.Parameter("VALUE"), "PERIOD", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            foreach (string part in line.Value.Split(','))
            {
                if (part.Contains('/'))
                {
                    continue;
                }

                SourceTime? added = ReadSource(part, line, local);
                if (added is null)
                {
                    continue;
                }

                DateTime? start;
                if (source.Date)
                {
                    start = TryLocal(added.Value, local)?.Date;
                }
                else if (added.Value.Date)
                {
                    start = TryLocal(source.At(added.Value.Wall + source.Wall.TimeOfDay), local);
                }
                else
                {
                    start = TryLocal(added.Value, local);
                }

                if (start is not null && seen.Add(start.Value))
                {
                    starts.Add(start.Value);
                }
            }
        }
    }

    /// <summary>
    /// The rule's <c>UNTIL</c> in the wall clock of <paramref name="source"/> (a date: the end of that day), or
    /// <c>null</c> without one. False when it can't be converted, which makes the rule unusable.
    /// </summary>
    private static bool TryUntil(RecurrenceUntil? value, SourceTime source, TimeZoneInfo local, out DateTime? until)
    {
        until = null;
        if (value is null)
        {
            return true;
        }

        if (value.Date)
        {
            until = value.Value.AddTicks(TimeSpan.TicksPerDay - 1);
            return true;
        }

        if (!value.Utc || source.Utc)
        {
            until = value.Value;
            return true;
        }

        try
        {
            TimeZoneInfo zone = source.Zone ?? local;
            until = Unspecified(TimeZoneInfo.ConvertTimeFromUtc(value.Value, zone));
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>
    /// Reads the <c>VEVENT</c>s, in file order, with their properties. Nested components are skipped. Every line
    /// resolves its <c>TZID</c> through <paramref name="zones"/>, the one cache of this parse.
    /// </summary>
    /// <exception cref="FormatException">The text has no <c>BEGIN:VCALENDAR</c> line.</exception>
    private static List<EventBuilder> Scan(string text, ZoneCache zones)
    {
        List<string> lines = Unfold(text);
        bool calendar = false;
        List<EventBuilder> result = [];
        EventBuilder? current = null;
        int nested = 0;
        foreach (string line in lines)
        {
            ContentLine? content = ContentLine.Read(line, zones);
            if (content is null)
            {
                continue;
            }

            if (content.Is("BEGIN"))
            {
                string component = content.Value.Trim();
                if (component.Equals("VCALENDAR", StringComparison.OrdinalIgnoreCase))
                {
                    calendar = true;
                }
                else if (current is not null)
                {
                    nested++;
                }
                else if (component.Equals("VEVENT", StringComparison.OrdinalIgnoreCase))
                {
                    current = new EventBuilder();
                    nested = 0;
                }

                continue;
            }

            if (content.Is("END"))
            {
                if (current is null)
                {
                    continue;
                }

                if (nested > 0)
                {
                    nested--;
                }
                else
                {
                    result.Add(current);
                    current = null;
                }

                continue;
            }

            if (current is not null && nested == 0)
            {
                current.Add(content);
            }
        }

        if (!calendar)
        {
            throw new FormatException("Not an iCalendar file: no BEGIN:VCALENDAR line.");
        }

        return result;
    }

    /// <summary>Splits on CRLF, LF or CR and joins each line that starts with a space or tab to the one before.</summary>
    private static List<string> Unfold(string text)
    {
        List<string> lines = [];
        StringBuilder? current = null;
        int start = 0;
        for (int i = 0; i <= text.Length; i++)
        {
            if (i < text.Length && text[i] != '\r' && text[i] != '\n')
            {
                continue;
            }

            ReadOnlySpan<char> line = text.AsSpan(start, i - start);
            if (line.Length > 0 && (line[0] == ' ' || line[0] == '\t') && current is not null)
            {
                current.Append(line[1..]);
            }
            else
            {
                if (current is not null)
                {
                    lines.Add(current.ToString());
                }

                current = new StringBuilder().Append(line);
            }

            if (i < text.Length - 1 && text[i] == '\r' && text[i + 1] == '\n')
            {
                i++;
            }

            start = i + 1;
        }

        if (current is not null)
        {
            lines.Add(current.ToString());
        }

        return lines;
    }

    /// <summary>Turns <c>\n \N \, \; \\</c> into the characters they stand for; other backslashes are kept.</summary>
    internal static string Unescape(string value)
    {
        if (!value.Contains('\\'))
        {
            return value;
        }

        StringBuilder builder = new StringBuilder(value.Length);
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (c != '\\' || i + 1 >= value.Length)
            {
                builder.Append(c);
                continue;
            }

            char next = value[i + 1];
            switch (next)
            {
                case 'n':
                case 'N':
                    builder.Append('\n');
                    i++;
                    break;
                case ',':
                case ';':
                case '\\':
                    builder.Append(next);
                    i++;
                    break;
                default:
                    builder.Append(c);
                    break;
            }
        }

        return builder.ToString();
    }

    /// <summary>A parsed <c>DTSTART</c> or <c>DTEND</c>: the local time and whether it is a date only.</summary>
    private readonly record struct When
    {
        public When(DateTime time, bool date)
        {
            Time = time;
            Date = date;
        }

        public DateTime Time { get; }

        public bool Date { get; }
    }

    /// <summary>
    /// A date or date-time as written, with the zone it is in: <see cref="Utc"/> for <c>…Z</c>, <see cref="Zone"/>
    /// for a known <c>TZID</c> other than the local one, else (floating, unknown or local <c>TZID</c>, date) local.
    /// </summary>
    private readonly record struct SourceTime
    {
        public SourceTime(DateTime wall, bool date, bool utc, TimeZoneInfo? zone)
        {
            Wall = wall;
            Date = date;
            Utc = utc;
            Zone = zone;
        }

        public DateTime Wall { get; }

        public bool Date { get; }

        public bool Utc { get; }

        public TimeZoneInfo? Zone { get; }

        /// <summary>The same kind of time and zone at another wall-clock time.</summary>
        public SourceTime At(DateTime wall) => new SourceTime(wall, Date, Utc, Zone);
    }

    /// <summary>Reads a date or date-time in one of the four supported forms, or <c>null</c> if it isn't valid.</summary>
    private static When? ReadWhen(ContentLine content, TimeZoneInfo local) => ReadWhen(content.Value, content, local);

    /// <summary>Like <see cref="ReadWhen(ContentLine, TimeZoneInfo)"/> for one value of a (list) property.</summary>
    private static When? ReadWhen(string value, ContentLine content, TimeZoneInfo local)
    {
        SourceTime? source = ReadSource(value, content, local);
        if (source is null)
        {
            return null;
        }

        try
        {
            return new When(ToLocal(source.Value, local), source.Value.Date);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    /// <summary>Reads <paramref name="raw"/> with <paramref name="content"/>'s <c>VALUE</c> and <c>TZID</c>, without converting it.</summary>
    private static SourceTime? ReadSource(string raw, ContentLine content, TimeZoneInfo local)
    {
        string value = raw.Trim();
        string? valueType = content.Parameter("VALUE");
        bool dateOnly = string.Equals(valueType, "DATE", StringComparison.OrdinalIgnoreCase)
            || (value.Length == DateFormat.Length && !value.Contains('T'));
        if (dateOnly)
        {
            if (!DateTime.TryParseExact(
                value, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime date))
            {
                return null;
            }

            return new SourceTime(DateTime.SpecifyKind(date, DateTimeKind.Unspecified), true, false, null);
        }

        bool utc = value.EndsWith('Z') || value.EndsWith('z');
        string bare = utc ? value[..^1] : value;
        if (!DateTime.TryParseExact(
            bare, DateTimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime time))
        {
            return null;
        }

        time = DateTime.SpecifyKind(time, DateTimeKind.Unspecified);
        if (utc)
        {
            return new SourceTime(time, false, true, null);
        }

        TimeZoneInfo? source = content.Zone();
        if (source is null || source.Id == local.Id)
        {
            return new SourceTime(time, false, false, null);
        }

        return new SourceTime(time, false, false, source);
    }

    /// <summary>Converts <paramref name="time"/> to <paramref name="local"/>; may throw <see cref="ArgumentOutOfRangeException"/>.</summary>
    private static DateTime ToLocal(SourceTime time, TimeZoneInfo local)
    {
        if (time.Utc)
        {
            return Unspecified(TimeZoneInfo.ConvertTimeFromUtc(time.Wall, local));
        }

        if (time.Zone is null)
        {
            return time.Wall;
        }

        return Unspecified(Convert(time.Wall, time.Zone, local));
    }

    /// <summary>Like <see cref="ToLocal"/>, but <c>null</c> instead of an exception near the ends of the calendar.</summary>
    private static DateTime? TryLocal(SourceTime time, TimeZoneInfo local)
    {
        try
        {
            return ToLocal(time, local);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// The occurrence starts an <c>EXDATE</c> or a <c>RECURRENCE-ID</c> removes: exact local times, and whole local
    /// days for date values (and for any value on an all-day event).
    /// </summary>
    private sealed class Exclusions
    {
        private readonly HashSet<DateTime> times = [];
        private readonly HashSet<DateOnly> dates = [];
        private readonly HashSet<DateOnly> timeDates = [];

        public void Add(string value, ContentLine content, TimeZoneInfo local)
        {
            When? when = ReadWhen(value, content, local);
            if (when is null)
            {
                return;
            }

            DateOnly date = DateOnly.FromDateTime(when.Value.Time);
            if (when.Value.Date)
            {
                dates.Add(date);
            }
            else
            {
                times.Add(when.Value.Time);
                timeDates.Add(date);
            }
        }

        public bool Contains(DateTime start, bool allDay)
        {
            DateOnly date = DateOnly.FromDateTime(start);
            return times.Contains(start) || dates.Contains(date) || (allDay && timeDates.Contains(date));
        }
    }

    private static DateTime Convert(DateTime time, TimeZoneInfo source, TimeZoneInfo local)
    {
        try
        {
            return TimeZoneInfo.ConvertTime(time, source, local);
        }
        catch (ArgumentException)
        {
            // A time that doesn't exist in the source zone (skipped by a clock change): use its standard offset.
            DateTime utc = DateTime.SpecifyKind(time - source.BaseUtcOffset, DateTimeKind.Utc);
            return TimeZoneInfo.ConvertTimeFromUtc(utc, local);
        }
    }

    private static DateTime Unspecified(DateTime time) => DateTime.SpecifyKind(time, DateTimeKind.Unspecified);

    /// <summary>
    /// The zone with the trimmed <paramref name="id"/>, or <c>null</c> (treated as local) when there is none. Only
    /// the not-found, invalid-zone and argument errors of <paramref name="findSystemZone"/> are caught; any other
    /// exception leaves the parse.
    /// </summary>
    private static TimeZoneInfo? FindZone(string trimmed, Func<string, TimeZoneInfo> findSystemZone)
    {
        if (trimmed.Length == 0)
        {
            return null;
        }

        try
        {
            return findSystemZone(trimmed);
        }
        catch (TimeZoneNotFoundException)
        {
            return null;
        }
        catch (InvalidTimeZoneException)
        {
            return null;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// The zone lookups of one parse call, keyed by the trimmed <c>TZID</c> (ordinal), misses stored as
    /// <c>null</c>, so each distinct <c>TZID</c> costs one lookup (and at most one caught exception) per call. A new
    /// cache is made for every call and never kept.
    /// </summary>
    private sealed class ZoneCache
    {
        private readonly Dictionary<string, TimeZoneInfo?> zones = new(StringComparer.Ordinal);
        private readonly Func<string, TimeZoneInfo> findSystemZone;

        public ZoneCache(Func<string, TimeZoneInfo>? findSystemZone)
        {
            this.findSystemZone = findSystemZone ?? TimeZoneInfo.FindSystemTimeZoneById;
        }

        public TimeZoneInfo? Find(string id)
        {
            string trimmed = id.Trim();
            if (!zones.TryGetValue(trimmed, out TimeZoneInfo? zone))
            {
                zone = FindZone(trimmed, findSystemZone);
                zones[trimmed] = zone;
            }

            return zone;
        }
    }

    /// <summary>
    /// Collects the properties of one <c>VEVENT</c>; the first of each kind wins (<c>STATUS</c> too). <c>CLASS</c>
    /// is the exception: any private one hides the event.
    /// </summary>
    private sealed class EventBuilder
    {
        private string? summary;
        private string? location;
        private bool descriptionRead;
        private bool teamsInDescription;
        private ContentLine? start;
        private ContentLine? end;
        private bool? cancelled;
        private bool isPrivate;
        private string? organizer;
        private readonly List<string> attendees = [];
        private readonly List<string> optionalAttendees = [];
        private readonly List<string> rules = [];
        private readonly List<ContentLine> recurrenceDates = [];
        private readonly List<ContentLine> exceptionDates = [];

        /// <summary>The first <c>DTSTART</c> line, or <c>null</c>.</summary>
        public ContentLine? Start => start;

        /// <summary>The trimmed first <c>UID</c>, or <c>null</c> when it is missing or empty.</summary>
        public string? Uid { get; private set; }

        /// <summary>The first <c>RECURRENCE-ID</c> line, or <c>null</c> for a series or single event.</summary>
        public ContentLine? RecurrenceId { get; private set; }

        /// <summary>True when the first <c>STATUS</c> line is <c>CANCELLED</c> (trimmed, ignoring case).</summary>
        public bool Cancelled => cancelled == true;

        /// <summary>True when any <c>CLASS</c> line is <c>PRIVATE</c> or <c>CONFIDENTIAL</c> (trimmed, ignoring case).</summary>
        public bool Private => isPrivate;

        /// <summary>Every <c>RRULE</c> value; only exactly one is expanded.</summary>
        public IReadOnlyList<string> Rules => rules;

        /// <summary>Every <c>RDATE</c> line.</summary>
        public IReadOnlyList<ContentLine> RecurrenceDates => recurrenceDates;

        /// <summary>Every <c>EXDATE</c> line.</summary>
        public IReadOnlyList<ContentLine> ExceptionDates => exceptionDates;

        public void Add(ContentLine content)
        {
            if (content.Is("UID"))
            {
                if (Uid is null)
                {
                    string uid = content.Value.Trim();
                    Uid = uid.Length == 0 ? null : uid;
                }

                return;
            }

            if (content.Is("RECURRENCE-ID"))
            {
                RecurrenceId ??= content;
                return;
            }

            if (content.Is("RRULE"))
            {
                rules.Add(content.Value);
                return;
            }

            if (content.Is("RDATE"))
            {
                recurrenceDates.Add(content);
                return;
            }

            if (content.Is("EXDATE"))
            {
                exceptionDates.Add(content);
                return;
            }

            if (content.Is("SUMMARY"))
            {
                summary ??= Unescape(content.Value);
            }
            else if (content.Is("LOCATION"))
            {
                location ??= Unescape(content.Value);
            }
            else if (content.Is("DESCRIPTION"))
            {
                // Only whether the first DESCRIPTION holds a Teams join link; its text is dropped.
                if (!descriptionRead)
                {
                    descriptionRead = true;
                    teamsInDescription = TeamsLink.Has(Unescape(content.Value));
                }
            }
            else if (content.Is("DTSTART"))
            {
                start ??= content;
            }
            else if (content.Is("DTEND"))
            {
                end ??= content;
            }
            else if (content.Is("ATTENDEE"))
            {
                // Only the CN name; the value (the mailto: address) is never read.
                string? common = content.Parameter("CN");
                string? name = common is null ? null : PersonParser.Normalize(Unescape(common));
                if (name is not null)
                {
                    attendees.Add(name);
                    if (IsOptional(content.Parameter("ROLE")))
                    {
                        optionalAttendees.Add(name);
                    }
                }
            }
            else if (content.Is("ORGANIZER"))
            {
                // Only the CN name, as for attendees; the first valid one wins.
                if (organizer is null)
                {
                    string? common = content.Parameter("CN");
                    organizer = common is null ? null : PersonParser.Normalize(Unescape(common));
                }
            }
            else if (content.Is("STATUS"))
            {
                // The first STATUS line wins, like SUMMARY and LOCATION.
                cancelled ??= content.Value.Trim().Equals("CANCELLED", StringComparison.OrdinalIgnoreCase);
            }
            else if (content.Is("CLASS"))
            {
                string value = content.Value.Trim();
                if (value.Equals("PRIVATE", StringComparison.OrdinalIgnoreCase)
                    || value.Equals("CONFIDENTIAL", StringComparison.OrdinalIgnoreCase))
                {
                    isPrivate = true;
                }
            }
        }

        /// <summary><c>OPT-PARTICIPANT</c> or <c>NON-PARTICIPANT</c> (trimmed, ignoring case); anything else is required.</summary>
        private static bool IsOptional(string? role)
        {
            if (role is null)
            {
                return false;
            }

            string value = role.Trim();
            return value.Equals("OPT-PARTICIPANT", StringComparison.OrdinalIgnoreCase)
                || value.Equals("NON-PARTICIPANT", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// The event at its <c>DTSTART</c>, or <c>null</c> when it is cancelled, private, has no valid start or ends
        /// before it starts.
        /// </summary>
        public Appointment? Build(TimeZoneInfo local)
        {
            if (Cancelled || isPrivate || start is null)
            {
                return null;
            }

            When? from = ReadWhen(start, local);
            if (from is null)
            {
                return null;
            }

            DateTime startTime = from.Value.Time;
            bool allDay = from.Value.Date;
            DateTime endTime;
            When? to = end is null ? null : ReadWhen(end, local);
            if (to is not null)
            {
                endTime = to.Value.Time;
            }
            else if (allDay)
            {
                if (startTime.Date == DateTime.MaxValue.Date)
                {
                    return null;
                }

                endTime = startTime.AddDays(1);
            }
            else
            {
                endTime = startTime;
            }

            if (endTime < startTime)
            {
                return null;
            }

            bool teamsCall = TeamsLink.Has(location) || teamsInDescription;
            return new Appointment(summary ?? string.Empty, location, startTime, endTime, allDay, attendees, organizer, optionalAttendees, Uid, teamsCall);
        }
    }

    /// <summary>One unfolded line: <c>NAME;PARAM=value;…:value</c>.</summary>
    private sealed class ContentLine
    {
        private readonly string name;
        private readonly List<KeyValuePair<string, string>> parameters;
        private readonly ZoneCache zones;
        private bool zoneRead;
        private TimeZoneInfo? zone;

        private ContentLine(string name, List<KeyValuePair<string, string>> parameters, string value, ZoneCache zones)
        {
            this.name = name;
            this.parameters = parameters;
            this.zones = zones;
            Value = value;
        }

        public string Value { get; }

        /// <summary>
        /// The zone named by the <c>TZID</c> parameter, or <c>null</c> (local) when there is none or it is unknown.
        /// Read once per line, through the parse's <see cref="ZoneCache"/>, so each distinct <c>TZID</c> is looked
        /// up once per parse.
        /// </summary>
        public TimeZoneInfo? Zone()
        {
            if (!zoneRead)
            {
                string? zoneId = Parameter("TZID");
                zone = zoneId is null ? null : zones.Find(zoneId);
                zoneRead = true;
            }

            return zone;
        }

        public bool Is(string property) => name.Equals(property, StringComparison.OrdinalIgnoreCase);

        public string? Parameter(string key)
        {
            foreach (KeyValuePair<string, string> parameter in parameters)
            {
                if (parameter.Key.Equals(key, StringComparison.OrdinalIgnoreCase))
                {
                    return parameter.Value;
                }
            }

            return null;
        }

        /// <summary>
        /// Splits <paramref name="line"/> in one pass. <c>:</c> and <c>;</c> inside double-quoted parameter
        /// values don't count. Returns <c>null</c> when there is no value separator.
        /// </summary>
        public static ContentLine? Read(string line, ZoneCache zones)
        {
            int nameEnd = 0;
            while (nameEnd < line.Length && line[nameEnd] != ';' && line[nameEnd] != ':')
            {
                nameEnd++;
            }

            if (nameEnd == line.Length)
            {
                return null;
            }

            string name = line[..nameEnd].Trim();
            List<KeyValuePair<string, string>> parameters = [];
            int i = nameEnd;
            while (i < line.Length && line[i] == ';')
            {
                int keyStart = i + 1;
                int j = keyStart;
                while (j < line.Length && line[j] != '=' && line[j] != ';' && line[j] != ':')
                {
                    j++;
                }

                string key = line[keyStart..j];
                StringBuilder value = new StringBuilder();
                if (j < line.Length && line[j] == '=')
                {
                    j++;
                    bool quoted = false;
                    while (j < line.Length && (quoted || (line[j] != ';' && line[j] != ':')))
                    {
                        if (line[j] == '"')
                        {
                            quoted = !quoted;
                        }
                        else
                        {
                            value.Append(line[j]);
                        }

                        j++;
                    }
                }

                parameters.Add(new KeyValuePair<string, string>(key.Trim(), value.ToString()));
                i = j;
            }

            if (i >= line.Length || line[i] != ':')
            {
                return null;
            }

            return new ContentLine(name, parameters, line[(i + 1)..], zones);
        }
    }
}
