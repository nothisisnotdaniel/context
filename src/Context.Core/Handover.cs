using System.Globalization;
using System.Text;

namespace Context;

/// <summary>What <see cref="Handover.Ensure"/> found or did.</summary>
internal enum HandoverKind
{
    /// <summary>There was no handover note for the range; it was created.</summary>
    Created,

    /// <summary>The range's handover note exists (also when another writer created it first); nothing was written.</summary>
    Existing,

    /// <summary>The top-level <c>handover</c> note is sensitive; nothing was read or written.</summary>
    Sensitive,
}

/// <summary>The answer of <see cref="Handover.Ensure"/>: what happened and the page's name.</summary>
internal sealed record HandoverResult
{
    public HandoverResult(HandoverKind kind, string name)
    {
        Kind = kind;
        Name = name;
    }

    public HandoverKind Kind { get; }

    /// <summary>The page's full name (<c>handover/yyyy-MM-dd-yyyy-MM-dd</c>).</summary>
    public string Name { get; }

    /// <summary>Only the type name, like the view records.</summary>
    public override string ToString() => nameof(HandoverResult);
}

/// <summary>
/// One open todo of the handover note: its raw text (links to private notes already replaced), its due date
/// (<c>null</c> only for an undated note todo) and, for a note todo, the note's full name.
/// </summary>
internal sealed record HandoverTodo
{
    public HandoverTodo(string text, DateOnly? due, string? note)
    {
        Text = text;
        Due = due;
        Note = note;
    }

    public string Text { get; }

    public DateOnly? Due { get; }

    /// <summary>The note a note todo stands in; <c>null</c> for a <c>todos.json</c> todo.</summary>
    public string? Note { get; }

    /// <summary>Only the type name: the contents are raw outside text.</summary>
    public override string ToString() => nameof(HandoverTodo);
}

/// <summary>
/// One open waiting-for todo of the handover note (<see cref="WaitingFor.TryParse"/> of the text with the links to
/// private notes replaced), its follow-up date (<c>null</c> only for an undated note todo) and its note, if any.
/// </summary>
internal sealed record HandoverWaiting
{
    public HandoverWaiting(WaitingItem item, DateOnly? due, string? note)
    {
        Item = item;
        Due = due;
        Note = note;
    }

    public WaitingItem Item { get; }

    public DateOnly? Due { get; }

    public string? Note { get; }

    /// <summary>Only the type name: the contents are raw outside text.</summary>
    public override string ToString() => nameof(HandoverWaiting);
}

/// <summary>
/// The data of a handover note (<see cref="Handover.Read"/>), raw and uncleaned: the open todos, the waiting-for
/// items, the timed meetings of the range and the work item numbers with recent notes. A source that can't be read
/// is a flag; its list is then empty or holds only what the other sources gave.
/// </summary>
internal sealed record HandoverData
{
    public HandoverData(
        IReadOnlyList<HandoverTodo> todos,
        IReadOnlyList<HandoverWaiting> waiting,
        IReadOnlyList<Appointment> meetings,
        IReadOnlyList<int> items,
        bool todosUnreadable,
        bool notesUnreadable,
        bool calendarUnreadable)
    {
        Todos = todos;
        Waiting = waiting;
        Meetings = meetings;
        Items = items;
        TodosUnreadable = todosUnreadable;
        NotesUnreadable = notesUnreadable;
        CalendarUnreadable = calendarUnreadable;
    }

    /// <summary>The open todos that are not waiting-for items, in <see cref="NoteTodos.Merge"/> order.</summary>
    public IReadOnlyList<HandoverTodo> Todos { get; }

    /// <summary>The open waiting-for items, in <see cref="NoteTodos.Merge"/> order.</summary>
    public IReadOnlyList<HandoverWaiting> Waiting { get; }

    /// <summary>The timed appointments that overlap a day of the range, each once, by start, then title (ordinal).</summary>
    public IReadOnlyList<Appointment> Meetings { get; }

    /// <summary>
    /// The work item numbers with a public note changed in the last <see cref="Handover.RecentDays"/> days, ascending.
    /// </summary>
    public IReadOnlyList<int> Items { get; }

    /// <summary>True when <c>todos.json</c> can't be read.</summary>
    public bool TodosUnreadable { get; }

    /// <summary>True when the notes or <c>context.db</c> can't be read: no note todos and no work items.</summary>
    public bool NotesUnreadable { get; }

    /// <summary>True when a day of the calendar couldn't be read.</summary>
    public bool CalendarUnreadable { get; }

    /// <summary>Only the type name: the contents are raw outside text.</summary>
    public override string ToString() => nameof(HandoverData);
}

/// <summary>
/// The vacation handover note (job 998): the stored page <c>handover/&lt;from&gt;-&lt;to&gt;</c> with the open
/// todos, the waiting-for items, the timed meetings of the range and the work item pages with recent notes. Nothing
/// private gets in (the <c>leaveOutPrivate</c> rules of <see cref="WorkItemView"/>). It is written once and never
/// refreshed; the calendar and Outlook are only read.
/// </summary>
internal static class Handover
{
    /// <summary>The top-level note the handover notes are subpages of.</summary>
    public const string FolderName = "handover";

    /// <summary>The most days a range may have (each day is one Outlook read).</summary>
    public const int MaxDays = 42;

    /// <summary>How many days back a note's change makes its work items count.</summary>
    public const int RecentDays = 14;

    /// <summary>The refusal when From is after To.</summary>
    public const string FromAfterToText = "From must be on or before To.";

    /// <summary>The refusal when the range has more than <see cref="MaxDays"/> days.</summary>
    public const string TooLongText = "Pick at most 42 days.";

    private const string DateFormat = "yyyy-MM-dd";

    /// <summary>The page's title for the range: <c>yyyy-MM-dd-yyyy-MM-dd</c>, in any culture.</summary>
    public static string TitleFor(DateOnly from, DateOnly to) => Date(from) + "-" + Date(to);

    /// <summary>The page's name for the range: <c>handover/yyyy-MM-dd-yyyy-MM-dd</c>, in any culture.</summary>
    public static string NameFor(DateOnly from, DateOnly to) => FolderName + "/" + TitleFor(from, to);

    /// <summary>
    /// <see cref="FromAfterToText"/> when <paramref name="from"/> is after <paramref name="to"/>,
    /// <see cref="TooLongText"/> when the range has more than <see cref="MaxDays"/> days, else <c>null</c>.
    /// </summary>
    public static string? Check(DateOnly from, DateOnly to)
    {
        if (from > to)
        {
            return FromAfterToText;
        }

        return to.DayNumber - from.DayNumber + 1 > MaxDays ? TooLongText : null;
    }

    /// <summary>
    /// Reads everything the note needs. Syncs <paramref name="index"/>; reads <c>todos.json</c>, the note todos
    /// (<see cref="NoteTodos.Load"/>), each day of the range through <paramref name="day"/> (none when
    /// <see cref="Check"/> refuses the range) and the notes changed in the <see cref="RecentDays"/> days up to
    /// <paramref name="localNow"/> (their last-write time, local). Private content is left out: a todo with a
    /// <c>#private</c> line, a note todo of a private note or of a note under one, a private note's work items and the
    /// work items on private lines, a private <c>items/&lt;n&gt;</c> page, a meeting whose title has a private line;
    /// each <c>[[link]]</c> to a private note in a todo or meeting title is
    /// <see cref="PrivateText.LinkPlaceholder"/> (every link when the notes can't be read). Never writes and never
    /// throws: a source that can't be read is a flag.
    /// </summary>
    public static HandoverData Read(
        TagIndex index,
        NoteStore notes,
        TodoStore todos,
        Func<DateOnly, IReadOnlyList<Appointment>> day,
        DateOnly from,
        DateOnly to,
        DateTime localNow)
    {
        IReadOnlyList<TodoItem> stored;
        bool todosUnreadable = false;
        try
        {
            stored = todos.List().Where(t => !PrivateText.HasPrivateLine(t.Text)).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            stored = [];
            todosUnreadable = true;
        }

        IReadOnlyList<NoteTodo> noteTodos = [];
        IReadOnlyList<int> items = [];
        NameLookup? names = null;
        Func<string, bool> isPrivateName = _ => true;
        bool notesUnreadable = false;
        try
        {
            // A missing data folder has no notes, and context.db is not created for it.
            if (Directory.Exists(notes.Root))
            {
                IReadOnlyList<NoteTodo> loaded = NoteTodos.Load(notes, index);
                IReadOnlyList<NoteInfo> listed = notes.List();
                HashSet<string> privateNotes = new(index.NotesWithTag(PrivateText.Tag), StringComparer.Ordinal);
                Func<string, bool> isPrivate = name => PrivateText.IsPrivateName(name, privateNotes);
                IReadOnlyList<int> recent = RecentItems(index, listed, isPrivate, localNow);
                noteTodos = loaded
                    .Where(t => !isPrivate(t.Note) && !PrivateText.HasPrivateLine(t.Raw) && !PrivateText.HasPrivateLine(t.Text))
                    .ToList();
                items = recent;
                names = new NameLookup(listed.Select(n => n.Name));
                isPrivateName = isPrivate;
            }
            else
            {
                names = new NameLookup([]);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Every link is replaced: names stays null.
            notesUnreadable = true;
        }

        List<HandoverTodo> open = [];
        List<HandoverWaiting> waiting = [];
        foreach (TodoEntry entry in NoteTodos.Merge(stored, noteTodos))
        {
            string text = PrivateText.ReplaceLinks(entry.Text, names, isPrivateName);
            string? note = entry.Note?.Note;
            if (WaitingFor.TryParse(text) is { } item)
            {
                waiting.Add(new HandoverWaiting(item, entry.Due, note));
            }
            else
            {
                open.Add(new HandoverTodo(text, entry.Due, note));
            }
        }

        (IReadOnlyList<Appointment> found, bool calendarUnreadable) = Meetings(day, from, to);
        // Meeting titles are outside text too: a title with a private line is left out, and each link in the others
        // is replaced like a todo's (every link when the notes can't be read).
        IReadOnlyList<Appointment> meetings = found
            .Where(a => !PrivateText.HasPrivateLine(a.Title))
            .Select(a => new Appointment(
                PrivateText.ReplaceLinks(a.Title, names, isPrivateName),
                a.Location,
                a.Start,
                a.End,
                a.AllDay,
                a.Attendees,
                a.Organizer,
                a.OptionalAttendees,
                a.Uid))
            .ToList();
        return new HandoverData(open, waiting, meetings, items, todosUnreadable, notesUnreadable, calendarUnreadable);
    }

    /// <summary>
    /// The note's text for the range: <c># &lt;from&gt;-&lt;to&gt;</c>, a <c>Handover for</c> line, then
    /// <c>## Open todos</c>, <c>## Waiting for</c>, <c>## Meetings</c> and <c>## Work items</c>, each after a blank
    /// line. A section with nothing to list says <c>- None.</c>; a source that can't be read is one fixed line. All
    /// outside text is cleaned to one line, note links go through <see cref="NoteLinkText.Format"/>. <c>\n</c> line
    /// ends, ending in <c>\n</c>. Only formats.
    /// </summary>
    public static string Compose(HandoverData data, DateOnly from, DateOnly to)
    {
        StringBuilder text = new StringBuilder();
        text.Append("# ").Append(TitleFor(from, to)).Append('\n');
        text.Append("Handover for ").Append(Date(from)).Append(" to ").Append(Date(to)).Append(".\n");

        text.Append("\n## Open todos\n");
        bool any = Problems(text, data);
        foreach (HandoverTodo todo in data.Todos)
        {
            any = true;
            text.Append("- ").Append(OneLine(todo.Text)).Append(Brackets("due", todo.Due, todo.Note)).Append('\n');
        }

        None(text, any);

        text.Append("\n## Waiting for\n");
        any = Problems(text, data);
        foreach (HandoverWaiting item in data.Waiting)
        {
            any = true;
            text.Append("- ").Append(OneLine(item.Item.Person)).Append(": ").Append(OneLine(item.Item.Rest))
                .Append(Brackets("follow up", item.Due, item.Note)).Append('\n');
        }

        None(text, any);

        text.Append("\n## Meetings\n");
        any = false;
        if (data.CalendarUnreadable)
        {
            any = true;
            text.Append("- Can't read the calendar.\n");
        }

        foreach (Appointment meeting in data.Meetings)
        {
            any = true;
            string title = meeting.Title.Length == 0 ? "(no title)" : OneLine(meeting.Title);
            text.Append("- ")
                .Append(meeting.Start.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture))
                .Append('\u2013')
                .Append(meeting.End.ToString("HH:mm", CultureInfo.InvariantCulture))
                .Append(' ')
                .Append(title)
                .Append('\n');
        }

        None(text, any);

        text.Append("\n## Work items\n");
        any = false;
        if (data.NotesUnreadable)
        {
            any = true;
            text.Append("- Can't read the notes.\n");
        }

        foreach (int item in data.Items)
        {
            any = true;
            text.Append("- ").Append(NoteLinkText.Format(WorkItems.PageNote(item))).Append('\n');
        }

        None(text, any);
        return text.ToString();
    }

    /// <summary>
    /// Makes sure <c>handover/&lt;from&gt;-&lt;to&gt;</c> exists, as <see cref="Briefing.Ensure"/> does for a briefing:
    /// a sensitive top-level <c>handover</c> gives <see cref="HandoverKind.Sensitive"/> with nothing read or written;
    /// an existing page gives <see cref="HandoverKind.Existing"/> without calling <paramref name="compose"/> and is
    /// never changed. Otherwise <c>handover</c> (<c># handover\n</c>) is created when it is missing, then the page
    /// through <see cref="NoteStore.CreateChild(string, string, string)"/> with <paramref name="compose"/>'s text.
    /// Throws <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> when the folder can't be read or
    /// written.
    /// </summary>
    public static HandoverResult Ensure(NoteStore notes, DateOnly from, DateOnly to, Func<string> compose)
    {
        string title = TitleFor(from, to);
        string name = NameFor(from, to);
        if (notes.TryFindSensitive(FolderName, out _))
        {
            return new HandoverResult(HandoverKind.Sensitive, name);
        }

        if (!notes.TryFind(FolderName, out NoteInfo? folder) || folder is null)
        {
            try
            {
                folder = notes.Create(FolderName);
            }
            catch (NoteExistsException)
            {
                // Created by someone else between the check and the write.
                if (notes.TryFindSensitive(FolderName, out _))
                {
                    return new HandoverResult(HandoverKind.Sensitive, name);
                }

                if (!notes.TryFind(FolderName, out folder) || folder is null)
                {
                    throw new IOException("The handover note can't be found.");
                }
            }
        }

        if (notes.TryFind(folder.Name + "/" + title, out NoteInfo? page) && page is not null)
        {
            return new HandoverResult(HandoverKind.Existing, page.Name);
        }

        string text = compose();
        string heading = "# " + title + "\n";
        string body = text.StartsWith(heading, StringComparison.Ordinal) ? text[heading.Length..] : text;
        try
        {
            NoteInfo created = notes.CreateChild(folder.Name, title, body);
            return new HandoverResult(HandoverKind.Created, created.Name);
        }
        catch (NoteExistsException)
        {
            return new HandoverResult(HandoverKind.Existing, folder.Name + "/" + title);
        }
    }

    // The work items of the public notes changed in the RecentDays days up to localNow: the #<n> on their non-private
    // lines, and n for a changed items/<n> page itself. A private items/<n> page keeps n out.
    private static IReadOnlyList<int> RecentItems(
        TagIndex index, IReadOnlyList<NoteInfo> listed, Func<string, bool> isPrivate, DateTime localNow)
    {
        DateTime since = localNow.AddDays(-RecentDays);
        List<string> recent = listed
            .Where(n => n.Modified >= since && n.Modified <= localNow)
            .Select(n => n.Name)
            .ToList();
        HashSet<int> hidden = listed
            .Where(n => WorkItems.ItemOf(n.Name) is not null && isPrivate(n.Name))
            .Select(n => WorkItems.ItemOf(n.Name)!.Value)
            .ToHashSet();
        SortedSet<int> found = [];
        IReadOnlyList<IReadOnlyList<int>> parsed = index.TextsOf<IReadOnlyList<int>>(recent, (note, body) =>
            isPrivate(note) || PrivateText.IsPrivateNote(body)
                ? null
                : WorkItemParser.Parse(PrivateText.BlankLines(body)));
        foreach (IReadOnlyList<int> numbers in parsed)
        {
            found.UnionWith(numbers);
        }

        foreach (string note in recent)
        {
            if (WorkItems.ItemOf(note) is int own && !isPrivate(note))
            {
                found.Add(own);
            }
        }

        found.ExceptWith(hidden);
        return found.ToList();
    }

    // The timed appointments of each day of the range, each once (title ordinal, start and end), by start, then
    // title (ordinal). A day that can't be read sets the flag; the others still count.
    private static (IReadOnlyList<Appointment>, bool) Meetings(
        Func<DateOnly, IReadOnlyList<Appointment>> day, DateOnly from, DateOnly to)
    {
        if (Check(from, to) is not null)
        {
            return ([], false);
        }

        List<Appointment> found = [];
        HashSet<(string, DateTime, DateTime)> seen = [];
        bool unreadable = false;
        for (DateOnly d = from; d <= to; d = d.AddDays(1))
        {
            IReadOnlyList<Appointment> read;
            try
            {
                read = day(d);
            }
            catch (Exception)
            {
                unreadable = true;
                continue;
            }

            foreach (Appointment appointment in read)
            {
                if (!appointment.AllDay && seen.Add((appointment.Title, appointment.Start, appointment.End)))
                {
                    found.Add(appointment);
                }
            }
        }

        return (found.OrderBy(a => a.Start).ThenBy(a => a.Title, StringComparer.Ordinal).ToList(), unreadable);
    }

    // The fixed lines of the todo sources that can't be read; true when there was one.
    private static bool Problems(StringBuilder text, HandoverData data)
    {
        if (data.TodosUnreadable)
        {
            text.Append("- Can't read todos.json.\n");
        }

        if (data.NotesUnreadable)
        {
            text.Append("- Can't read the notes.\n");
        }

        return data.TodosUnreadable || data.NotesUnreadable;
    }

    private static void None(StringBuilder text, bool any)
    {
        if (!any)
        {
            text.Append("- None.\n");
        }
    }

    // " (<label> <date>)", " (<label> <date>, in [[note]])", " (in [[note]])" or nothing.
    private static string Brackets(string label, DateOnly? due, string? note)
    {
        string? link = note is null ? null : "in " + NoteLinkText.Format(OneLine(note));
        if (due is { } date)
        {
            return " (" + label + " " + Date(date) + (link is null ? string.Empty : ", " + link) + ")";
        }

        return link is null ? string.Empty : " (" + link + ")";
    }

    private static string Date(DateOnly day) => day.ToString(DateFormat, CultureInfo.InvariantCulture);

    private static string OneLine(string text) => SafeText.Clean(text).Replace('\n', ' ');
}
