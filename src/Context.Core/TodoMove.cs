using System.Globalization;

namespace Context;

/// <summary>
/// One todo a save moves (job 599): its 0-based line in the saved text, the line as written, the line the target
/// gets (<c>- LATER &lt;text&gt;</c> or <c>- NOW &lt;text&gt;</c>, the keyword kept and the marker removed; job 602),
/// the parsed marker and the lines of its block (job 685). Raw note text.
/// </summary>
internal sealed record TodoMoveLine
{
    public TodoMoveLine(int index, string raw, string moved, TodoMoveTarget target)
        : this(index, raw, moved, target, [])
    {
    }

    public TodoMoveLine(int index, string raw, string moved, TodoMoveTarget target, IReadOnlyList<string> children)
    {
        Index = index;
        Raw = raw;
        Moved = moved;
        Target = target;
        Children = children;
    }

    public int Index { get; }

    /// <summary>
    /// The lines of the todo's block (<see cref="NoteTodoParser.BlockLength"/>, job 685) in line order, each
    /// <see cref="NoteTodoParser.Outdented"/> by the todo's indent, <c>\r</c> dropped, a blank line as an empty string.
    /// They follow the todo to its target and leave the source with it.
    /// </summary>
    public IReadOnlyList<string> Children { get; }

    /// <summary>The 0-based lines that leave the source when the todo moves: its own line, then its block's.</summary>
    public IEnumerable<int> Indexes => Enumerable.Range(Index, Children.Count + 1);

    /// <summary>Equal when every value is equal, <see cref="Children"/> compared element by element.</summary>
    public bool Equals(TodoMoveLine? other) =>
        other is not null
        && Index == other.Index
        && string.Equals(Raw, other.Raw, StringComparison.Ordinal)
        && string.Equals(Moved, other.Moved, StringComparison.Ordinal)
        && Target == other.Target
        && Children.SequenceEqual(other.Children, StringComparer.Ordinal);

    /// <summary>A hash over every value, <see cref="Children"/> element by element.</summary>
    public override int GetHashCode()
    {
        HashCode hash = new();
        hash.Add(Index);
        hash.Add(Raw, StringComparer.Ordinal);
        hash.Add(Moved, StringComparer.Ordinal);
        hash.Add(Target);
        foreach (string child in Children)
        {
            hash.Add(child, StringComparer.Ordinal);
        }

        return hash.ToHashCode();
    }

    public string Raw { get; }

    public string Moved { get; }

    public TodoMoveTarget Target { get; }

    /// <summary>Only the type name: the lines are raw note text.</summary>
    public override string ToString() => nameof(TodoMoveLine);
}

/// <summary>
/// What a save's moves did (job 599): the source text as finally saved, the lines that left it (in line order), the
/// targets they went to (in move order) and the refusals, each a fixed text that may name a note. Raw text.
/// </summary>
internal sealed record TodoMoveEdits
{
    public TodoMoveEdits(string text, IReadOnlyList<TodoMoveLine> moved, IReadOnlyList<string> targets, IReadOnlyList<string> refusals)
    {
        Text = text;
        Moved = moved;
        Targets = targets;
        Refusals = refusals;
    }

    public string Text { get; }

    public IReadOnlyList<TodoMoveLine> Moved { get; }

    public IReadOnlyList<string> Targets { get; }

    public IReadOnlyList<string> Refusals { get; }

    /// <summary>Only the type name: the text is raw note text.</summary>
    public override string ToString() => nameof(TodoMoveEdits);
}

/// <summary>The next instance of a meeting (job 599): its date and its note, or the appointment to create it from.</summary>
internal sealed record MeetingInstance
{
    public MeetingInstance(DateOnly date, NoteInfo? note, Appointment? appointment)
    {
        Date = date;
        Note = note;
        Appointment = appointment;
    }

    public DateOnly Date { get; }

    public NoteInfo? Note { get; }

    public Appointment? Appointment { get; }

    /// <summary>Only the type name.</summary>
    public override string ToString() => nameof(MeetingInstance);
}

/// <summary>
/// Moving todos by their marker (job 599): finds the marked lines, resolves page and meeting targets against the note
/// list and the calendar, plans the line edits and holds the fixed texts. Writes nothing; the desktop writes.
/// </summary>
internal static class TodoMove
{
    /// <summary>The most moves one save makes; the rest wait for the next save.</summary>
    public const int MaxMoves = 20;

    /// <summary>The most block lines a todo moves with (job 685); a todo with more is refused.</summary>
    public const int MaxChildLines = 200;

    /// <summary>How many days, from the first allowed date, the next instance is looked for.</summary>
    public const int WindowDays = 35;

    private const string DateFormat = "yyyy-MM-dd";

    /// <summary>Accent: one todo moved.</summary>
    public static string MovedText(string target) => $"Moved to {target}.";

    /// <summary>Accent: several todos moved.</summary>
    public static string MovedCountText(int count) =>
        $"Moved {count.ToString(CultureInfo.InvariantCulture)} todos.";

    /// <summary>Red: no page has that name.</summary>
    public static string NoPageText(string name) => $"No page {name}. The todo stays.";

    /// <summary>Red: the target is the note that holds the todo.</summary>
    public static string SameNoteText(string name) => $"This todo is already in {name}. The todo stays.";

    /// <summary>Red: the target is a sensitive note.</summary>
    public static string SensitiveText(string name) => $"Can't move todos into {name}.";

    /// <summary>Red: the target could not be written or created.</summary>
    public static string WriteFailedText(string name) => $"Can't write {name}. The todo stays.";

    /// <summary>Red: the meeting has no instance in the window.</summary>
    public static string NoNextText(string part) => $"No next {part} meeting. The todo stays.";

    /// <summary>Red: the todo's block has more than <see cref="MaxChildLines"/> lines (job 685).</summary>
    public static string TooManyLinesText(string name) => "Too many lines under this todo. The todo stays.";

    /// <summary>Red: <c>[=&gt;@next]</c> outside a meeting occurrence note.</summary>
    public const string NotMeetingNoteText = "[=>@next] works only in a meeting note. The todo stays.";

    /// <summary>Red: no meeting page and no appointment has that name.</summary>
    public static string NoMeetingText(string name) => $"No meeting {name}. The todo stays.";

    /// <summary>
    /// The status a save's moves show: <see cref="MovedText"/> or <see cref="MovedCountText"/> (accent) when nothing
    /// was refused; else the first refusal (after the moved text when some moved), <paramref name="red"/> true.
    /// <c>null</c> when there were no moves.
    /// </summary>
    public static string? StatusText(TodoMoveEdits? edits, out bool red)
    {
        red = false;
        if (edits is null || (edits.Moved.Count == 0 && edits.Refusals.Count == 0))
        {
            return null;
        }

        string? moved = edits.Targets.Count switch
        {
            0 => null,
            1 => MovedText(edits.Targets[0]),
            _ => MovedCountText(edits.Targets.Count),
        };
        if (edits.Refusals.Count == 0)
        {
            return moved;
        }

        red = true;
        return moved is null ? edits.Refusals[0] : $"{moved} {edits.Refusals[0]}";
    }

    /// <summary>
    /// The marked todos of <paramref name="text"/> in line order, at most <see cref="MaxMoves"/>: every open local
    /// checkbox (<see cref="NoteTodoParser.ParseCheckboxes"/>: <c>LATER</c> or <c>NOW</c>, so outside fences and never
    /// a topic) whose raw text after the keyword has a marker (<see cref="TodoMoveMarker.TryParse"/>) and some text
    /// before it. Each comes with its block (<see cref="TodoMoveLine.Children"/>, job 685); a marked todo inside the
    /// block of one already found is skipped, since it travels inside its parent's block.
    /// </summary>
    public static IReadOnlyList<TodoMoveLine> Find(string text)
    {
        List<TodoMoveLine> found = [];
        string[] lines = text.Split('\n');
        int covered = -1;
        foreach (ParsedNoteTodo todo in NoteTodoParser.ParseCheckboxes(text))
        {
            if (todo.Line - 1 <= covered)
            {
                continue;
            }

            string raw = todo.Raw;
            int at = NoteTodoParser.MarkerStart(raw, out int length, NoteTodoParser.Later, NoteTodoParser.Now);
            if (at < 0)
            {
                continue;
            }

            int box = at + length + 1;
            if (!TodoMoveMarker.TryParse(raw[box..], out TodoMoveTarget? target) || target is null)
            {
                continue;
            }

            string body = raw[box..(box + target.Start)].Trim();
            if (body.Length == 0)
            {
                continue;
            }

            int index = todo.Line - 1;
            int block = NoteTodoParser.BlockLength(lines, index);
            string prefix = NoteTodoParser.Indent(raw);
            List<string> children = new List<string>(block);
            for (int j = index + 1; j <= index + block; j++)
            {
                children.Add(NoteTodoParser.Outdented(lines[j].Replace("\r", string.Empty, StringComparison.Ordinal), prefix));
            }

            covered = index + block;
            found.Add(new TodoMoveLine(
                index, raw.TrimEnd('\r'), "- " + raw[at..(at + length)] + " " + body, target, children));
            if (found.Count == MaxMoves)
            {
                break;
            }
        }

        return found;
    }

    /// <summary><paramref name="text"/> without the lines at <paramref name="indexes"/> (0-based), each with its line end.</summary>
    public static string Without(string text, IEnumerable<int> indexes)
    {
        HashSet<int> drop = [.. indexes];
        System.Text.StringBuilder kept = new System.Text.StringBuilder(text.Length);
        int start = 0;
        for (int i = 0; start < text.Length; i++)
        {
            int newline = text.IndexOf('\n', start);
            int end = newline < 0 ? text.Length : newline + 1;

            // Each line leaves with its own line end, so the line before a dropped last line keeps its own.
            if (!drop.Contains(i))
            {
                kept.Append(text, start, end - start);
            }

            start = end;
        }

        return kept.ToString();
    }

    /// <summary><paramref name="text"/> with <paramref name="line"/> as its last line, after a missing final newline.</summary>
    public static string Appended(string text, string line) => Appended(text, line, []);

    /// <summary>
    /// <paramref name="text"/> with <paramref name="line"/> and then each of <paramref name="children"/> as its last
    /// lines (job 685), after a missing final newline.
    /// </summary>
    public static string Appended(string text, string line, IReadOnlyList<string> children)
    {
        System.Text.StringBuilder appended = new System.Text.StringBuilder(text);
        if (text.Length > 0 && !text.EndsWith('\n'))
        {
            appended.Append('\n');
        }

        appended.Append(line).Append('\n');
        foreach (string child in children)
        {
            appended.Append(child).Append('\n');
        }

        return appended.ToString();
    }

    /// <summary>
    /// The page <paramref name="name"/> names among <paramref name="list"/>: an exact match first, then one ignoring
    /// case; <c>null</c> when none.
    /// </summary>
    public static NoteInfo? FindPage(IReadOnlyList<NoteInfo> list, string name) =>
        list.FirstOrDefault(n => string.Equals(n.Name, name, StringComparison.Ordinal))
        ?? list.FirstOrDefault(n => string.Equals(n.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Whether <paramref name="name"/> is a meeting occurrence note <c>Meetings/&lt;part&gt;/yyyy-MM-dd</c> (the folder
    /// in any case, the date a real invariant date), with its part and date.
    /// </summary>
    public static bool TryOccurrence(string name, out string part, out DateOnly date)
    {
        part = string.Empty;
        date = default;
        string[] segments = name.Split('/');
        if (segments.Length != 3
            || !string.Equals(segments[0], MeetingNote.FolderName, StringComparison.OrdinalIgnoreCase)
            || segments[1].Length == 0
            || segments[2].Length != DateFormat.Length
            || !segments[2].All(c => char.IsAsciiDigit(c) || c == '-')
            || !DateOnly.TryParseExact(segments[2], DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out date))
        {
            return false;
        }

        part = segments[1];
        return true;
    }

    /// <summary>
    /// The meeting a <c>&lt;name&gt;@next</c> names: <paramref name="name"/> without a leading <c>Meetings/</c> (any
    /// case), trimmed; empty when nothing is left or it holds another <c>/</c>.
    /// </summary>
    public static string MeetingPart(string name)
    {
        string part = name.Trim();
        string prefix = MeetingNote.FolderName + "/";
        if (part.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            part = part[prefix.Length..].Trim();
        }

        return part.Contains('/', StringComparison.Ordinal) ? string.Empty : part;
    }

    /// <summary>The meeting page <c>Meetings/&lt;part&gt;</c> among <paramref name="list"/>, ignoring case; else <c>null</c>.</summary>
    public static NoteInfo? FindMeetingPage(IReadOnlyList<NoteInfo> list, string part) =>
        FindPage(list, MeetingNote.FolderName + "/" + part);

    /// <summary>
    /// The next instance of the meeting <paramref name="part"/> on or after <paramref name="from"/>, within
    /// <see cref="WindowDays"/> days: the earliest date among the occurrence notes <c>Meetings/&lt;part&gt;/yyyy-MM-dd</c>
    /// of <paramref name="list"/> (part ignoring case) and the appointments whose <see cref="MeetingNote.TitlePartFor"/>
    /// equals <paramref name="part"/> ignoring case and that start on that day, looked up day by day with
    /// <see cref="CalendarStore.Day(DateOnly, IReadOnlyList{Appointment})"/> (<paramref name="feedFor"/> gives the feed's
    /// events of a day). A note on the date wins over the appointment. <c>null</c> when there is none.
    /// </summary>
    public static MeetingInstance? Next(
        IReadOnlyList<NoteInfo> list,
        CalendarStore calendar,
        Func<DateOnly, IReadOnlyList<Appointment>> feedFor,
        string part,
        DateOnly from)
    {
        DateOnly last = from.AddDays(WindowDays - 1);
        NoteInfo? note = null;
        DateOnly noteDate = DateOnly.MaxValue;
        foreach (NoteInfo candidate in list)
        {
            if (TryOccurrence(candidate.Name, out string candidatePart, out DateOnly date)
                && string.Equals(candidatePart, part, StringComparison.OrdinalIgnoreCase)
                && date >= from && date <= last && date < noteDate)
            {
                note = candidate;
                noteDate = date;
            }
        }

        DateOnly end = note is null ? last : noteDate.AddDays(-1);
        for (DateOnly day = from; day <= end; day = day.AddDays(1))
        {
            foreach (Appointment appointment in calendar.Day(day, feedFor(day)).Appointments)
            {
                if (DateOnly.FromDateTime(appointment.Start) == day
                    && string.Equals(MeetingNote.TitlePartFor(appointment), part, StringComparison.OrdinalIgnoreCase))
                {
                    return new MeetingInstance(day, null, appointment);
                }
            }
        }

        return note is null ? null : new MeetingInstance(noteDate, note, null);
    }

    // An open checkbox (LATER or NOW, job 602) written with any list marker as "- <keyword> <text>", its text trimmed;
    // any other line as it is.
    private static string Normalized(string line)
    {
        int at = NoteTodoParser.MarkerStart(line, out int length, NoteTodoParser.Later, NoteTodoParser.Now);
        return at == 2
            ? "- " + line[at..(at + length)] + " " + line[(at + length + 1)..].Trim()
            : line;
    }

    /// <summary>
    /// A filter for <see cref="MeetingNote.Ensure"/>'s carry-over: keeps a line unless, without its marker
    /// (<see cref="TodoMoveMarker.Unmarked"/>), it is one of <paramref name="moved"/>. The carry-over applies it to the
    /// first line of each group (job 685), so a dropped todo's block is dropped with it.
    /// </summary>
    public static Func<string, bool> CarryFilter(IReadOnlyList<TodoMoveLine> moved)
    {
        HashSet<string> lines = [.. moved.Select(m => m.Moved)];
        return line => !lines.Contains(Normalized(TodoMoveMarker.Unmarked(line).TrimStart(' ', '\t')));
    }
}
