using System.Globalization;
using System.Text;

namespace Context;

/// <summary>What <see cref="DailyNote.Ensure"/> found or did.</summary>
internal enum DailyNoteKind
{
    /// <summary>There was no daily note; it was created.</summary>
    Created,

    /// <summary>The plain daily note exists; nothing was written.</summary>
    Existing,

    /// <summary>The daily note is a sensitive (sealed) note; nothing was read or written.</summary>
    Sensitive,
}

/// <summary>The answer of <see cref="DailyNote.Ensure"/>: what happened and the note's name.</summary>
internal sealed record DailyNoteResult
{
    public DailyNoteResult(DailyNoteKind kind, string name, DailyTemplateProblem? problem = null)
    {
        Kind = kind;
        Name = name;
        Problem = problem;
    }

    /// <summary>Job 1181: why the created note got the standard sections instead of a template; <c>null</c> otherwise.</summary>
    public DailyTemplateProblem? Problem { get; }

    /// <summary>Only the type name, like the view records.</summary>
    public override string ToString() => nameof(DailyNoteResult);

    public DailyNoteKind Kind { get; }

    /// <summary>The daily note's name (<c>yyyy-MM-dd</c>).</summary>
    public string Name { get; }
}

/// <summary>
/// The text of a new daily note (job 1181): the text, whether it opens as an outline note, and the template problem
/// that made it the standard note (<c>null</c> when there was none).
/// </summary>
internal sealed record DailyNoteText
{
    public DailyNoteText(string text, bool outline, DailyTemplateProblem? problem)
    {
        Text = text;
        Outline = outline;
        Problem = problem;
    }

    public string Text { get; }

    /// <summary>True when the created note goes into <c>outline-notes.json</c>.</summary>
    public bool Outline { get; }

    public DailyTemplateProblem? Problem { get; }

    /// <summary>Only the type name, like the view records.</summary>
    public override string ToString() => nameof(DailyNoteText);
}

/// <summary>
/// The two forms a daily note's sections take (job 584): <see cref="Prose"/>, a <c>## Heading</c> after a blank line
/// with <c>- </c> lines under it (notes written before job 584, and the briefing); <see cref="Bullet"/>, one bullet
/// list with a <c>- ## Heading</c> bullet per section and its lines as <c>  - </c> children, no blank lines (an
/// outline note).
/// </summary>
internal enum DailyNoteForm
{
    /// <summary>Headings and <c>- </c> lines, each section after a blank line.</summary>
    Prose,

    /// <summary>One bullet list: <c>- ## Heading</c>, then <c>  - &lt;line&gt;</c> children.</summary>
    Bullet,
}

/// <summary>
/// The daily note: the top-level note <c>yyyy-MM-dd</c> for a day. When it is missing it is created with a title,
/// the day's appointments and the due todos; an existing one (plain or sensitive) is never read, changed or replaced.
/// </summary>
internal static class DailyNote
{
    private const string NameFormat = "yyyy-MM-dd";

    /// <summary>The daily note's name for <paramref name="day"/>: <c>yyyy-MM-dd</c>, in any culture.</summary>
    public static string NameFor(DateOnly day) => day.ToString(NameFormat, CultureInfo.InvariantCulture);

    /// <summary>
    /// True when <paramref name="name"/> is a daily note's name (job 1182): exactly <c>yyyy-MM-dd</c> in the invariant
    /// culture, the same text <see cref="NameFor"/> gives for <paramref name="day"/>.
    /// </summary>
    public static bool TryParseName(string? name, out DateOnly day)
    {
        if (name is not null
            && DateOnly.TryParseExact(name, NameFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out day)
            && NameFor(day) == name)
        {
            return true;
        }

        day = default;
        return false;
    }

    /// <summary>
    /// The text of a new daily note in the bullet form (job 584): <c># &lt;name&gt;</c>, then the bullet
    /// <c>- ## Appointments</c> with one <c>  - </c> child per appointment (or <c>  - No appointments.</c>) and one
    /// per calendar problem, then <c>- ## Todos</c> with one child per due todo (or <c>  - Nothing due.</c>, or
    /// <c>  - Can't read todos.json.</c>), no blank lines. Every inserted text is cleaned to one line, so it can't start a heading or a
    /// line of its own. <c>\n</c> line ends, ending in <c>\n</c>.
    /// </summary>
    public static string Format(
        DateOnly day,
        IReadOnlyList<Appointment> appointments,
        IReadOnlyList<string> unreadableCalendarFiles,
        CalendarFeedStatus status,
        string? reason,
        bool todosUnreadable,
        IReadOnlyList<DueTodo> due)
    {
        StringBuilder sections = new StringBuilder();
        AppendAppointments(sections, day, appointments, unreadableCalendarFiles, status, reason);
        AppendTodos(sections, todosUnreadable, due);
        StringBuilder text = new StringBuilder();
        text.Append("# ").Append(NameFor(day)).Append('\n').Append(Bulleted(sections.ToString()));
        return text.ToString();
    }

    /// <summary>
    /// The text of a new daily note for <paramref name="today"/>, in the bullet form of <see cref="Format"/>: the open
    /// todos due on or before it (<see cref="TodoStore.List"/> order), the day's appointments from the calendar files
    /// and the feed (fetched once, like <see cref="CurrentView.Build"/>) and their problems. Never touches
    /// <c>context.db</c>.
    /// </summary>
    public static string Compose(TodoStore todos, CalendarStore calendar, CalendarFeed? feed, DateOnly today)
    {
        StringBuilder text = new StringBuilder();
        text.Append("# ").Append(NameFor(today)).Append('\n');
        AppendSections(text, todos, calendar, feed, today, DailyNoteForm.Bullet);
        return text.ToString();
    }

    /// <summary>
    /// Appends the daily note's <c>## Appointments</c> and <c>## Todos</c> sections for <paramref name="today"/> in
    /// <paramref name="form"/> (prose: each after a blank line), read like <see cref="Compose"/>: the feed is fetched
    /// once and <c>context.db</c> is never opened. Shared with the morning briefing, which passes the prose form, so
    /// both hold the same lines for the same data, each in its own form. The briefing (job 605) also passes Outlook's
    /// appointments as <paramref name="extra"/>, which join the feed's in <see cref="CalendarStore.Day"/> order, and
    /// Outlook's status line as <paramref name="problem"/>, one more <c>- </c> line (cleaned to one line) after the
    /// feed's; the daily note passes neither.
    /// </summary>
    internal static void AppendSections(
        StringBuilder text,
        TodoStore todos,
        CalendarStore calendar,
        CalendarFeed? feed,
        DateOnly today,
        DailyNoteForm form,
        IReadOnlyList<Appointment>? extra = null,
        string? problem = null)
    {
        (string appointments, string due) = SectionLines(todos, calendar, feed, today, extra);
        StringBuilder sections = new StringBuilder();
        sections.Append("\n## Appointments\n").Append(appointments);
        if (problem is not null)
        {
            sections.Append("- ").Append(OneLine(problem)).Append('\n');
        }

        sections.Append("\n## Todos\n").Append(due);
        text.Append(form == DailyNoteForm.Bullet ? Bulleted(sections.ToString()) : sections.ToString());
    }

    /// <summary>
    /// The lines of the daily note's two sections for <paramref name="today"/>, without their headings, read like
    /// <see cref="AppendSections"/> (the feed fetched once, <c>context.db</c> never opened): the <c>## Appointments</c>
    /// lines (one <c>- </c> line per appointment or <c>- No appointments.</c>, then the calendar problems) and the
    /// <c>## Todos</c> lines (<c>- Nothing due.</c>, <c>- Can't read todos.json.</c> or one line per due todo). Each
    /// line ends in <c>\n</c>. Shared with <see cref="DailyNoteTemplate.Compose"/> (job 1181), so a template's
    /// <c>{{appointments}}</c> and <c>{{todos}}</c> hold the standard note's lines.
    /// </summary>
    internal static (string Appointments, string Todos) SectionLines(
        TodoStore todos,
        CalendarStore calendar,
        CalendarFeed? feed,
        DateOnly today,
        IReadOnlyList<Appointment>? extra = null)
    {
        CalendarFeedResult result = CurrentView.Fetch(feed);
        CalendarDay day = calendar.Day(today, [.. CurrentView.FeedEvents(result, calendar.Zone, today), .. extra ?? []]);

        IReadOnlyList<DueTodo> due = [];
        bool todosUnreadable = false;
        try
        {
            due = CurrentView.DueOn(todos.List(), today);
        }
        catch (TodoStoreException)
        {
            todosUnreadable = true;
        }

        StringBuilder appointments = new StringBuilder();
        if (day.Appointments.Count == 0)
        {
            appointments.Append("- No appointments.\n");
        }

        AppendAppointmentLines(appointments, today, day.Appointments, day.Unreadable, result.Status, result.Reason);
        StringBuilder todoLines = new StringBuilder();
        AppendTodoLines(todoLines, todosUnreadable, due);
        return (appointments.ToString(), todoLines.ToString());
    }

    /// <summary>
    /// The text of a new daily note for <paramref name="day"/> (job 1181): the graph's template for daily notes
    /// (<see cref="DailyNoteTemplate.Find"/>) filled by <see cref="DailyNoteTemplate.Compose"/> when there is exactly
    /// one readable one, else <see cref="Compose"/>'s standard text with the template problem, if any. A template-made
    /// note is an outline note only when the template (<c>templates/&lt;name&gt;</c>) is in <c>outline-notes.json</c>;
    /// the standard note always is. Reads only.
    /// </summary>
    public static DailyNoteText ComposeFor(
        NoteStore notes, TodoStore todos, CalendarStore calendar, CalendarFeed? feed, DateOnly day, DateTime localNow) =>
        ComposeWith(DailyNoteTemplate.Find(notes), notes.Root, todos, calendar, feed, day, localNow);

    /// <summary>
    /// <see cref="ComposeFor"/> with the template <paramref name="lookup"/> already done, so a day's end that creates
    /// two notes looks up once.
    /// </summary>
    internal static DailyNoteText ComposeWith(
        DailyTemplateLookup lookup,
        string root,
        TodoStore todos,
        CalendarStore calendar,
        CalendarFeed? feed,
        DateOnly day,
        DateTime localNow)
    {
        string name = NameFor(day);
        if (lookup.Kind == DailyTemplateKind.Found && lookup.Name is { } template)
        {
            string? filled = DailyNoteTemplate.Compose(lookup.Text, day, localNow, () => SectionLines(todos, calendar, feed, day));
            if (filled is not null)
            {
                string full = NoteTemplates.FolderName + "/" + template;
                bool outline = new OutlineNotesStore(root).Read().Contains(full, StringComparer.Ordinal);
                return new DailyNoteText(filled, outline, null);
            }

            return new DailyNoteText(
                Compose(todos, calendar, feed, day), true, new DailyTemplateProblem(DailyTemplateKind.Unreadable, [template], name));
        }

        DailyTemplateProblem? problem = lookup.Kind is DailyTemplateKind.None or DailyTemplateKind.Found
            ? null
            : new DailyTemplateProblem(lookup.Kind, lookup.Names, name);
        return new DailyNoteText(Compose(todos, calendar, feed, day), true, problem);
    }

    /// <summary>
    /// The prose sections in <paramref name="prose"/> in the bullet form: blank lines dropped, a <c>## Heading</c> line
    /// becomes the bullet <c>- ## Heading</c> and every other line a child two spaces in (<c>- x</c> becomes
    /// <c>  - x</c>). <c>\n</c> line ends; each line ends in <c>\n</c>.
    /// </summary>
    internal static string Bulleted(string prose)
    {
        StringBuilder text = new StringBuilder();
        foreach (string line in prose.Split('\n'))
        {
            if (line.Trim().Length == 0)
            {
                continue;
            }

            text.Append(line.StartsWith("## ", StringComparison.Ordinal) ? "- " : "  ").Append(line).Append('\n');
        }

        return text.ToString();
    }

    /// <summary>
    /// Makes sure the daily note for <paramref name="today"/> exists. An existing plain note gives
    /// <see cref="DailyNoteKind.Existing"/> and a sensitive one <see cref="DailyNoteKind.Sensitive"/>, both without
    /// calling <paramref name="compose"/> or writing anything. Otherwise the top-level note is created with
    /// <paramref name="compose"/>'s text through <see cref="NoteStore.CreateWithText"/> (temp file and a move that
    /// never overwrites); a note that appeared in between counts as existing. A created note is added to
    /// <c>outline-notes.json</c> (job 584, <see cref="OutlineNotesStore"/>), best-effort: when that write fails the
    /// result is still <see cref="DailyNoteKind.Created"/> and the note opens as prose. Throws
    /// <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> when the folder can't be read or written.
    /// </summary>
    public static DailyNoteResult Ensure(NoteStore notes, DateOnly today, Func<string> compose) =>
        EnsureText(notes, today, () => new DailyNoteText(compose(), true, null));

    /// <summary>
    /// Like <see cref="Ensure(NoteStore, DateOnly, Func{string})"/> with a <see cref="DailyNoteText"/> (job 1181): the
    /// note is added to <c>outline-notes.json</c> only when <see cref="DailyNoteText.Outline"/>, and the result carries
    /// <see cref="DailyNoteText.Problem"/> only when it created the note.
    /// </summary>
    public static DailyNoteResult EnsureText(NoteStore notes, DateOnly today, Func<DailyNoteText> compose)
    {
        string name = NameFor(today);
        if (Existing(notes, name) is { } found)
        {
            return found;
        }

        try
        {
            DailyNoteText text = compose();
            NoteInfo created = notes.CreateWithText(name, text.Text);
            if (text.Outline)
            {
                FlagOutline(notes.Root, created.Name);
            }

            return new DailyNoteResult(DailyNoteKind.Created, created.Name, text.Problem);
        }
        catch (NoteExistsException)
        {
            return Existing(notes, name) ?? new DailyNoteResult(DailyNoteKind.Existing, name);
        }
    }

    // Adds a created daily note to outline-notes.json; a failed write (a broken file, a read-only folder) is ignored.
    private static void FlagOutline(string root, string name)
    {
        try
        {
            new OutlineNotesStore(root).Change(list => OutlineNotes.Add(list, name));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The note stays prose; nothing else depends on the flag.
        }
    }

    // The existing daily note called name, plain first, or null when there is none.
    private static DailyNoteResult? Existing(NoteStore notes, string name)
    {
        if (notes.TryFind(name, out NoteInfo? plain) && plain is not null)
        {
            return new DailyNoteResult(DailyNoteKind.Existing, plain.Name);
        }

        if (notes.TryFindSensitive(name, out NoteInfo? sealedNote) && sealedNote is not null)
        {
            return new DailyNoteResult(DailyNoteKind.Sensitive, sealedNote.Name);
        }

        return null;
    }

    // The blank line and the ## Appointments section: one line per appointment (or "- No appointments."), then one per
    // unreadable calendar file and one for a failed feed.
    private static void AppendAppointments(
        StringBuilder text,
        DateOnly day,
        IReadOnlyList<Appointment> appointments,
        IReadOnlyList<string> unreadableCalendarFiles,
        CalendarFeedStatus status,
        string? reason)
    {
        text.Append("\n## Appointments\n");
        if (appointments.Count == 0)
        {
            text.Append("- No appointments.\n");
        }

        AppendAppointmentLines(text, day, appointments, unreadableCalendarFiles, status, reason);
    }

    /// <summary>
    /// The <c>## Appointments</c> lines without the heading and without <c>- No appointments.</c>: one per
    /// appointment, then one per unreadable calendar file and one for a failed feed. Shared with the standup.
    /// </summary>
    internal static void AppendAppointmentLines(
        StringBuilder text,
        DateOnly day,
        IReadOnlyList<Appointment> appointments,
        IReadOnlyList<string> unreadableCalendarFiles,
        CalendarFeedStatus status,
        string? reason)
    {
        DateTime from = day.ToDateTime(TimeOnly.MinValue);
        foreach (Appointment appointment in appointments)
        {
            string title = appointment.Title.Length == 0 ? "(no title)" : OneLine(appointment.Title);
            text.Append("- ").Append(CurrentView.Time(appointment, from, from.AddDays(1))).Append(' ').Append(title);
            if (!string.IsNullOrEmpty(appointment.Location))
            {
                text.Append(" (").Append(OneLine(appointment.Location)).Append(')');
            }

            text.Append('\n');
        }

        foreach (string file in unreadableCalendarFiles)
        {
            text.Append("- Can't read ").Append(CalendarStore.FolderName).Append('/').Append(OneLine(file)).Append(".\n");
        }

        if (status == CalendarFeedStatus.Failed)
        {
            text.Append("- Can't download the Exchange calendar (").Append(OneLine(reason ?? string.Empty)).Append(").\n");
        }
    }

    // The blank line and the ## Todos section: one line per due todo, "- Nothing due." or "- Can't read todos.json.".
    private static void AppendTodos(StringBuilder text, bool todosUnreadable, IReadOnlyList<DueTodo> due)
    {
        text.Append("\n## Todos\n");
        AppendTodoLines(text, todosUnreadable, due);
    }

    // The ## Todos lines without the heading.
    private static void AppendTodoLines(StringBuilder text, bool todosUnreadable, IReadOnlyList<DueTodo> due)
    {
        if (todosUnreadable)
        {
            text.Append("- Can't read todos.json.\n");
        }
        else if (due.Count == 0)
        {
            text.Append("- Nothing due.\n");
        }
        else
        {
            foreach (DueTodo todo in due)
            {
                AppendTodoLine(text, todo);
            }
        }
    }

    /// <summary>One <c>## Todos</c> line: <c>- &lt;text&gt;</c>, <c> (due yyyy-MM-dd)</c> when overdue. Shared with the standup.</summary>
    internal static void AppendTodoLine(StringBuilder text, DueTodo todo)
    {
        text.Append("- ").Append(OneLine(todo.Text));
        if (todo.Overdue)
        {
            text.Append(" (due ").Append(NameFor(todo.Due)).Append(')');
        }

        text.Append('\n');
    }

    private static string OneLine(string text) => SafeText.Clean(text).Replace('\n', ' ');
}
