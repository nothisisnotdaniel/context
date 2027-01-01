using System.Text;

namespace Context;

/// <summary>How a <see cref="DayEnd"/> run ended.</summary>
internal enum DayEndKind
{
    /// <summary>Everything that was due was written (possibly nothing).</summary>
    Done,

    /// <summary>A daily note it needed is sensitive (<see cref="DayEndResult.Name"/>); it was neither read nor written.</summary>
    Sensitive,

    /// <summary><c>todos.json</c> can't be read; no todos moved.</summary>
    TodosUnreadable,

    /// <summary>The file in <see cref="DayEndResult.Name"/> (a note or <c>todos.json</c>) couldn't be written.</summary>
    WriteFailed,
}

/// <summary>
/// The answer of a <see cref="DayEnd"/> run: how it ended, the name it concerns (the day's note, or the note or file
/// that failed), the todos it moved and where to, and whether anything was written.
/// </summary>
internal sealed record DayEndResult
{
    public DayEndResult(
        DayEndKind kind,
        string name,
        IReadOnlyList<TodoItem> moved,
        DateOnly to,
        bool changed,
        DailyTemplateProblem? templateProblem = null)
    {
        Kind = kind;
        Name = name;
        Moved = moved;
        To = to;
        Changed = changed;
        TemplateProblem = templateProblem;
    }

    /// <summary>
    /// Job 1181: why a daily note this run created got the standard sections instead of the graph's template: the
    /// day's note's problem when the run created that note, else the next day's; <c>null</c> when there was none.
    /// </summary>
    public DailyTemplateProblem? TemplateProblem { get; }

    public DayEndKind Kind { get; }

    /// <summary>The closed day's note name when done, else the note (or file) the problem is about; raw.</summary>
    public string Name { get; }

    /// <summary>The moved todos (with their new due date), in <see cref="TodoStore.List"/> order.</summary>
    public IReadOnlyList<TodoItem> Moved { get; }

    /// <summary>The day the todos moved to (the closed day plus one).</summary>
    public DateOnly To { get; }

    /// <summary>True when a note or <c>todos.json</c> was written.</summary>
    public bool Changed { get; }

    /// <summary>Only the type name, like the view records.</summary>
    public override string ToString() => nameof(DayEndResult);
}

/// <summary>
/// Closes a day in its daily notes: <see cref="MoveTodos"/> (also <see cref="CloseDay"/>) moves the open todos due on
/// or before the day to the next day and lists them in both daily notes. It never writes a <c>## Worked</c> section;
/// an existing one stays as it is. A sensitive daily note is never read or written. Each note
/// gets its sections in its own form (job 584, <see cref="DailyForm"/>): a prose note as <c>## Heading</c> sections, a
/// bullet-form note as <c>- ## Heading</c> bullets with <c>  - </c> children, so it stays one bullet list.
/// </summary>
internal sealed class DayEnd
{
    /// <summary>The heading of an older worked section, which a prose note's moved list follows.</summary>
    public const string WorkedHeading = "## Worked";

    /// <summary>The heading of the moved list in the closed day's note.</summary>
    public const string MovedToHeading = "## Moved to tomorrow";

    /// <summary>The heading of the standup section (job 265).</summary>
    public const string StandupHeading = "## Standup";

    /// <summary>How many times a note write re-reads and retries when the note changed on disk in between.</summary>
    public const int MaxRetries = 3;

    private readonly NoteStore notes;
    private readonly TodoStore todos;
    private readonly CalendarStore calendar;
    private readonly CalendarFeed? feed;
    private readonly Func<DateTime> localNow;

    /// <summary>
    /// A day's end over the stores. <paramref name="localNow"/> is the local clock a daily note template's
    /// <c>{{time}}</c> is filled from (job 1181); <see cref="DateTime.Now"/> when not given.
    /// </summary>
    public DayEnd(
        NoteStore notes,
        TodoStore todos,
        CalendarStore calendar,
        CalendarFeed? feed,
        Func<DateTime>? localNow = null)
    {
        this.notes = notes;
        this.todos = todos;
        this.calendar = calendar;
        this.feed = feed;
        this.localNow = localNow ?? (() => DateTime.Now);
    }

    /// <summary>Runs after each note read and before each save (tests change the note in between).</summary>
    internal Action? BeforeNoteSave { get; set; }

    /// <summary>The heading of the moved list in the next day's note: <c>## Moved from yyyy-MM-dd</c>.</summary>
    public static string MovedFromHeading(DateOnly day) => "## Moved from " + DailyNote.NameFor(day);

    /// <summary>
    /// The form of a daily note's <paramref name="text"/> (job 584): <see cref="DailyNoteForm.Bullet"/> when the body
    /// after its first line (when that is a <c># </c> title line) is not blank and every non-blank line of it starts
    /// with <c>- </c> or two spaces, else <see cref="DailyNoteForm.Prose"/>.
    /// </summary>
    public static DailyNoteForm DailyForm(string text)
    {
        string[] lines = text.Split('\n');
        int first = lines[0].StartsWith("# ", StringComparison.Ordinal) ? 1 : 0;
        bool any = false;
        for (int i = first; i < lines.Length; i++)
        {
            string line = lines[i].TrimEnd('\r');
            if (line.Trim().Length == 0)
            {
                continue;
            }

            if (!line.StartsWith("- ", StringComparison.Ordinal) && !line.StartsWith("  ", StringComparison.Ordinal))
            {
                return DailyNoteForm.Prose;
            }

            any = true;
        }

        return any ? DailyNoteForm.Bullet : DailyNoteForm.Prose;
    }

    /// <summary>
    /// Writes the <c>## Standup</c> section of <paramref name="day"/>'s daily note: <c>## Standup</c>, a blank line and
    /// <see cref="Standup.Compose(TodoStore, CalendarStore, CalendarFeed?, DateOnly, TimeZoneInfo)"/>'s text
    /// for that day in <paramref name="zone"/>. The note is created first (<see cref="DailyNote.Ensure"/>) when it is
    /// missing; an existing section (the line that is exactly <c>## Standup</c>, up to the next <c>## </c> line) is
    /// replaced, else one is appended after a blank line; the rest of the note is unchanged. A sensitive note gives
    /// <see cref="DayEndKind.Sensitive"/> with nothing read. An unreadable <c>todos.json</c> is a line of the text,
    /// not an error, and so is a calendar that throws while the standup is composed (<c>- Can't read the
    /// calendar.</c>, job 958). Never reads or writes <c>settings.json</c> or <c>todos.json</c>. Never throws: any
    /// other exception (for example the calendar throwing while a missing note is composed) gives
    /// <see cref="DayEndKind.WriteFailed"/> with the day's note name and <c>Changed</c> false. On a
    /// bullet-form note (<see cref="DailyForm"/>) the section is the bullet <c>- ## Standup</c> with each block's label
    /// as <c>  - &lt;label&gt;</c> and its <c>- </c> lines as <c>    - &lt;text&gt;</c>, blank lines dropped.
    /// </summary>
    public DayEndResult RefreshStandup(DateOnly day, TimeZoneInfo zone)
    {
        string name = DailyNote.NameFor(day);
        DateOnly to = day.AddDays(1);
        if (IsSensitive(day))
        {
            return new DayEndResult(DayEndKind.Sensitive, name, [], to, false);
        }

        try
        {
            string standup = Standup.Compose(todos, calendar, feed, day, zone);
            string section = StandupHeading + "\n\n" + standup;
            string bullet = "- " + StandupHeading + "\n" + NestedStandup(standup);
            TemplateRun run = new TemplateRun(notes);
            NoteEdit edit = Edit(day, run, text => DailyForm(text) == DailyNoteForm.Bullet
                ? ReplaceBullet(text, "- " + StandupHeading, bullet)
                : ReplaceSection(text, StandupHeading, section));
            return new DayEndResult(edit.Kind, name, [], to, edit.Changed, run.Problem);
        }
        catch (Exception)
        {
            // Last resort (job 958): the promise above holds on its own; the exception is dropped unread.
            return new DayEndResult(DayEndKind.WriteFailed, name, [], to, false);
        }
    }

    /// <summary>
    /// Moves the open todos due on or before <paramref name="day"/> to the next day (<see cref="TodoStore.MoveDue"/>)
    /// and lists each as <c>- &lt;text&gt;</c> under <c>## Moved to tomorrow</c> in the day's note (at the section's
    /// end; a new section goes after <c>## Worked</c>, or at the end) and under <c>## Moved from yyyy-MM-dd</c> in the
    /// next day's note (created first when missing, after the move). When either note is sensitive nothing moves and
    /// nothing is written; when nothing is due, nothing is written. Never throws. A bullet-form note gets the lines as
    /// <c>  - &lt;text&gt;</c> children of the bullets <c>- ## Moved to tomorrow</c> and <c>- ## Moved from …</c>; a new
    /// <c>- ## Moved to tomorrow</c> bullet goes at the note's end.
    /// </summary>
    public DayEndResult MoveTodos(DateOnly day)
    {
        string name = DailyNote.NameFor(day);
        DateOnly to = day.AddDays(1);
        if (IsSensitive(day))
        {
            return new DayEndResult(DayEndKind.Sensitive, name, [], to, false);
        }

        if (IsSensitive(to))
        {
            return new DayEndResult(DayEndKind.Sensitive, DailyNote.NameFor(to), [], to, false);
        }

        IReadOnlyList<TodoItem> moved;
        try
        {
            moved = todos.MoveDue(day, to);
        }
        catch (TodoStoreException)
        {
            return new DayEndResult(DayEndKind.TodosUnreadable, TodoStore.FileName, [], to, false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new DayEndResult(DayEndKind.WriteFailed, TodoStore.FileName, [], to, false);
        }

        if (moved.Count == 0)
        {
            return new DayEndResult(DayEndKind.Done, name, [], to, false);
        }

        string lines = string.Concat(moved.Select(t => "- " + OneLine(t.Text) + "\n"));
        string children = string.Concat(moved.Select(t => "  - " + OneLine(t.Text) + "\n"));
        TemplateRun run = new TemplateRun(notes);
        NoteEdit here = Edit(day, run, text => DailyForm(text) == DailyNoteForm.Bullet
            ? AddTodayBullet(text, children)
            : AddToday(text, lines));
        NoteEdit there = Edit(to, run, text => DailyForm(text) == DailyNoteForm.Bullet
            ? AppendToBullet(text, "- " + MovedFromHeading(day), children)
            : AppendToSection(text, MovedFromHeading(day), lines));
        if (here.Kind != DayEndKind.Done)
        {
            return new DayEndResult(here.Kind, name, moved, to, true, run.Problem);
        }

        if (there.Kind != DayEndKind.Done)
        {
            return new DayEndResult(there.Kind, DailyNote.NameFor(to), moved, to, true, run.Problem);
        }

        return new DayEndResult(DayEndKind.Done, name, moved, to, true, run.Problem);
    }

    /// <summary>
    /// Closes <paramref name="day"/>: exactly <see cref="MoveTodos"/>. Never reads or writes <c>settings.json</c>.
    /// Never throws.
    /// </summary>
    public DayEndResult CloseDay(DateOnly day) => MoveTodos(day);

    // True when the day's note is sensitive: no plain note of that name, but a sealed one.
    private bool IsSensitive(DateOnly day)
    {
        string name = DailyNote.NameFor(day);
        return !(notes.TryFind(name, out NoteInfo? plain) && plain is not null)
            && notes.TryFindSensitive(name, out NoteInfo? sealedNote) && sealedNote is not null;
    }

    // Ensures the day's note (a missing one composed through run, job 1181), then applies change through
    // ReadForEdit and SaveIfUnchanged, retrying on a change on disk.
    private NoteEdit Edit(DateOnly day, TemplateRun run, Func<string, string> change)
    {
        bool changed = false;
        try
        {
            for (int attempt = 0; attempt <= MaxRetries; attempt++)
            {
                DailyNoteResult ensured = DailyNote.EnsureText(
                    notes, day, () => DailyNote.ComposeWith(run.Lookup(), notes.Root, todos, calendar, feed, day, localNow()));
                if (ensured.Problem is { } problem)
                {
                    run.Problem ??= problem;
                }

                if (ensured.Kind == DailyNoteKind.Sensitive)
                {
                    return new NoteEdit(DayEndKind.Sensitive, changed);
                }

                changed |= ensured.Kind == DailyNoteKind.Created;
                if (!notes.TryFind(ensured.Name, out NoteInfo? note) || note is null)
                {
                    continue;
                }

                EditableNote opened = notes.ReadForEdit(note);
                string text = change(opened.Text);
                if (text == opened.Text)
                {
                    return new NoteEdit(DayEndKind.Done, changed);
                }

                BeforeNoteSave?.Invoke();
                switch (notes.SaveIfUnchanged(opened, text, out _))
                {
                    case NoteSaveResult.Saved:
                        return new NoteEdit(DayEndKind.Done, true);
                    case NoteSaveResult.TooLarge:
                        return new NoteEdit(DayEndKind.WriteFailed, changed);
                    default:
                        // ChangedOnDisk or Missing: read again.
                        continue;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return new NoteEdit(DayEndKind.WriteFailed, changed);
        }

        return new NoteEdit(DayEndKind.WriteFailed, changed);
    }

    /// <summary>
    /// <paramref name="text"/> with the section under <paramref name="heading"/> (the line that is exactly it, up to
    /// the next <c>## </c> line or the end) replaced by <paramref name="section"/>, keeping a blank line before a
    /// following heading; with no such line, the section appended after a blank line.
    /// </summary>
    internal static string ReplaceSection(string text, string heading, string section)
    {
        int start = FindHeading(text, heading);
        if (start < 0)
        {
            return Append(text, section);
        }

        int end = SectionEnd(text, start);
        string replacement = end < text.Length ? section + "\n" : section;
        return string.Concat(text.AsSpan(0, start), replacement, text.AsSpan(end));
    }

    /// <summary>
    /// <paramref name="text"/> with <paramref name="lines"/> added after the last non-blank line of the section under
    /// <paramref name="heading"/>; with no such section, <c>heading</c> and the lines appended after a blank line.
    /// </summary>
    internal static string AppendToSection(string text, string heading, string lines)
    {
        int start = FindHeading(text, heading);
        if (start < 0)
        {
            return Append(text, heading + "\n" + lines);
        }

        int at = ContentEnd(text, start);
        string prefix = at > 0 && text[at - 1] != '\n' ? "\n" : string.Empty;
        return string.Concat(text.AsSpan(0, at), prefix + lines, text.AsSpan(at));
    }

    // The closed day's moved list: at the end of an existing one, else a new section after Worked, else at the end.
    private static string AddToday(string text, string lines)
    {
        if (FindHeading(text, MovedToHeading) >= 0)
        {
            return AppendToSection(text, MovedToHeading, lines);
        }

        int worked = FindHeading(text, WorkedHeading);
        if (worked < 0)
        {
            return Append(text, MovedToHeading + "\n" + lines);
        }

        int at = ContentEnd(text, worked);
        string prefix = at > 0 && text[at - 1] != '\n' ? "\n\n" : "\n";
        string suffix = at < text.Length && text[at] != '\n' ? "\n" : string.Empty;
        return string.Concat(text.AsSpan(0, at), prefix + MovedToHeading + "\n" + lines + suffix, text.AsSpan(at));
    }

    /// <summary>
    /// The bullet-form <paramref name="text"/> with the bullet <paramref name="heading"/> (the line that is exactly it)
    /// and its children up to its last non-blank one replaced by <paramref name="section"/> (ending in <c>\n</c>);
    /// with no such line, the section appended after the last non-blank line (<see cref="AppendBullet"/>).
    /// </summary>
    internal static string ReplaceBullet(string text, string heading, string section)
    {
        int start = FindHeading(text, heading);
        if (start < 0)
        {
            return AppendBullet(text, section);
        }

        int end = BulletContentEnd(text, start);
        string replacement = end < text.Length || text.EndsWith('\n') ? section : section.TrimEnd('\n');
        return string.Concat(text.AsSpan(0, start), replacement, text.AsSpan(end));
    }

    /// <summary>
    /// The bullet-form <paramref name="text"/> with the child lines <paramref name="lines"/> added after the last
    /// non-blank child of the bullet <paramref name="heading"/>; with no such bullet, <c>heading</c> and the lines
    /// appended (<see cref="AppendBullet"/>).
    /// </summary>
    internal static string AppendToBullet(string text, string heading, string lines)
    {
        int start = FindHeading(text, heading);
        if (start < 0)
        {
            return AppendBullet(text, heading + "\n" + lines);
        }

        return InsertAt(text, BulletContentEnd(text, start), lines);
    }

    // The closed day's moved bullet: at the end of an existing one, else a new bullet at the note's end.
    private static string AddTodayBullet(string text, string lines) => AppendToBullet(text, "- " + MovedToHeading, lines);

    // text with block (whole lines) inserted at index, which is just after a line; a missing final newline is added.
    private static string InsertAt(string text, int index, string block)
    {
        string prefix = index > 0 && text[index - 1] != '\n' ? "\n" : string.Empty;
        return string.Concat(text.AsSpan(0, index), prefix + block, text.AsSpan(index));
    }

    // The bullet-form text up to its last non-blank line, with a final newline, then block: one bullet list, no blank
    // line in between.
    private static string AppendBullet(string text, string block)
    {
        int end = text.Length;
        while (end > 0)
        {
            int lineStart = text.LastIndexOf('\n', end - 1) + 1;
            if (!text.AsSpan(lineStart, end - lineStart).IsWhiteSpace())
            {
                break;
            }

            end = lineStart > 0 ? lineStart - 1 : 0;
        }

        return end == 0 ? block : string.Concat(text.AsSpan(0, end), "\n", block);
    }

    // Just after the last non-blank child line (one that starts with a space) of the bullet line at start, before the
    // next line that is neither blank nor indented; the bullet line itself when it has no children.
    private static int BulletContentEnd(string text, int start)
    {
        int at = NextLine(text, start);
        int line = at;
        while (line < text.Length)
        {
            int next = NextLine(text, line);
            ReadOnlySpan<char> content = text.AsSpan(line, next - line);
            if (!content.IsWhiteSpace())
            {
                if (content[0] != ' ')
                {
                    break;
                }

                at = next;
            }

            line = next;
        }

        return Math.Min(at, text.Length);
    }

    // Standup.Compose's text as children of the standup bullet: a label line becomes "  - <label>", a "- " line
    // "    - <text>"; blank lines are dropped.
    private static string NestedStandup(string standup)
    {
        StringBuilder text = new StringBuilder();
        foreach (string line in standup.Split('\n'))
        {
            if (line.Trim().Length == 0)
            {
                continue;
            }

            text.Append(line.StartsWith("- ", StringComparison.Ordinal) ? "    " : "  - ").Append(line).Append('\n');
        }

        return text.ToString();
    }

    // text, a final newline when missing, a blank line unless it already ends with one, then block.
    private static string Append(string text, string block)
    {
        if (text.Length == 0)
        {
            return block;
        }

        string body = text.EndsWith('\n') ? text : text + "\n";
        return body.EndsWith("\n\n", StringComparison.Ordinal) || body == "\n" ? body + block : body + "\n" + block;
    }

    // The index of the line that is exactly heading, or -1.
    private static int FindHeading(string text, string heading)
    {
        int start = 0;
        while (start <= text.Length)
        {
            int end = text.IndexOf('\n', start);
            int lineEnd = end < 0 ? text.Length : end;
            if (text.AsSpan(start, lineEnd - start).SequenceEqual(heading))
            {
                return start;
            }

            if (end < 0)
            {
                return -1;
            }

            start = end + 1;
        }

        return -1;
    }

    // The start of the first line after the heading line at start that begins with "## ", or the text's length.
    private static int SectionEnd(string text, int start)
    {
        int next = NextLine(text, start);
        while (next < text.Length)
        {
            if (text.AsSpan(next).StartsWith("## ", StringComparison.Ordinal))
            {
                return next;
            }

            next = NextLine(text, next);
        }

        return text.Length;
    }

    // Just after the last non-blank line of the section whose heading starts at start (the heading line itself when
    // the section is empty).
    private static int ContentEnd(string text, int start)
    {
        int end = SectionEnd(text, start);
        int at = NextLine(text, start);
        int line = at;
        while (line < end)
        {
            int next = NextLine(text, line);
            if (!text.AsSpan(line, next - line).IsWhiteSpace())
            {
                at = next;
            }

            line = next;
        }

        return Math.Min(at, text.Length);
    }

    // The start of the line after the one starting at index (just past its '\n'), or the text's length.
    private static int NextLine(string text, int index)
    {
        int end = text.IndexOf('\n', index);
        return end < 0 ? text.Length : end + 1;
    }

    private static string OneLine(string text) => SafeText.Clean(text).Replace('\n', ' ');

    // One run's template lookup (job 1181): done at most once, when the first note is created, and the first
    // template problem of the run (the day's note is ensured before the next day's).
    private sealed class TemplateRun
    {
        private readonly NoteStore notes;
        private DailyTemplateLookup? lookup;

        public TemplateRun(NoteStore notes)
        {
            this.notes = notes;
        }

        public DailyTemplateProblem? Problem { get; set; }

        public DailyTemplateLookup Lookup() => lookup ??= DailyNoteTemplate.Find(notes);
    }

    private readonly record struct NoteEdit
    {
        public NoteEdit(DayEndKind kind, bool changed)
        {
            Kind = kind;
            Changed = changed;
        }

        public DayEndKind Kind { get; }

        public bool Changed { get; }
    }
}
