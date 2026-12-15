namespace Context;

/// <summary>
/// Job 683: a note todo the desktop closed in this session: its note, its 1-based line there, and the exact done-log
/// line (<see cref="DoneLog.Line"/>) that was appended for it. Kept in memory only.
/// </summary>
internal sealed record ClosedNoteSource
{
    public ClosedNoteSource(string note, int line, string logLine)
    {
        Note = note;
        Line = line;
        LogLine = logLine;
    }

    /// <summary>Returns only the type name: the note name and log line are raw outside text.</summary>
    public override string ToString() => nameof(ClosedNoteSource);

    /// <summary>The note's full name (<see cref="NoteTodo.Note"/>).</summary>
    public string Note { get; }

    /// <summary>The todo's 1-based line in the note (<see cref="NoteTodo.Line"/>).</summary>
    public int Line { get; }

    /// <summary>The line appended to the done log, without its newline.</summary>
    public string LogLine { get; }
}

/// <summary>One row of the last closed tasks: the entry's raw text and dates, and where a click opens it.</summary>
internal sealed record ClosedTask
{
    public ClosedTask(string text, DateOnly date, DateOnly? due, string note, int line, bool fromNote)
    {
        Text = text;
        Date = date;
        Due = due;
        Note = note;
        Line = line;
        FromNote = fromNote;
    }

    /// <summary>Returns only the type name, so the raw text never leaks through formatting.</summary>
    public override string ToString() => nameof(ClosedTask);

    /// <summary>The todo's text as the done log has it (raw: clean it before showing it).</summary>
    public string Text { get; }

    /// <summary>The day the todo was done.</summary>
    public DateOnly Date { get; }

    /// <summary>The todo's due date, when the log line has one.</summary>
    public DateOnly? Due { get; }

    /// <summary>The note a click opens: the todo's own note, or <see cref="DoneLog.NoteName"/>.</summary>
    public string Note { get; }

    /// <summary>The 1-based line a click jumps to in <see cref="Note"/>.</summary>
    public int Line { get; }

    /// <summary>True when the row opens the todo's own note (a source of this session), false for the done log.</summary>
    public bool FromNote { get; }
}

/// <summary>The last closed tasks, newest first, with no rendering.</summary>
internal sealed record LastClosedView
{
    public LastClosedView(IReadOnlyList<ClosedTask> tasks, bool unreadable)
    {
        Tasks = tasks;
        Unreadable = unreadable;
    }

    /// <summary>Returns only the type name, so the raw text never leaks through formatting.</summary>
    public override string ToString() => nameof(LastClosedView);

    /// <summary>At most <see cref="LastClosed.MaxCount"/> tasks, newest first.</summary>
    public IReadOnlyList<ClosedTask> Tasks { get; }

    /// <summary>True when the done note can't be read; then <see cref="Tasks"/> is empty.</summary>
    public bool Unreadable { get; }
}

/// <summary>
/// Job 683: the tasks closed most recently, taken from the done log so they survive a restart and include closes from
/// the command line. An entry that matches a note todo closed in this session opens that note at its line; every other
/// entry opens the done log at its own line.
/// </summary>
internal static class LastClosed
{
    /// <summary>How many tasks the view keeps.</summary>
    public const int MaxCount = 5;

    /// <summary>
    /// The first <see cref="MaxCount"/> of <paramref name="entries"/> (given in <see cref="DoneLogView"/> order: date
    /// descending, then line descending). An entry whose <see cref="DoneLog.Line"/> equals a source's
    /// <see cref="ClosedNoteSource.LogLine"/> and whose source note <paramref name="noteExists"/> targets that note and
    /// line; entries are paired newest first with <paramref name="sources"/> (newest first) and each source is used
    /// once. Every other entry targets <see cref="DoneLog.NoteName"/> at the entry's line. Pure.
    /// </summary>
    public static LastClosedView Build(
        IEnumerable<DoneEntry> entries,
        IReadOnlyList<ClosedNoteSource> sources,
        Func<string, bool> noteExists)
    {
        bool[] used = new bool[sources.Count];
        List<ClosedTask> tasks = [];
        foreach (DoneEntry entry in entries.Take(MaxCount))
        {
            string line = DoneLog.Line(entry.Date, entry.Text, entry.Due);
            ClosedNoteSource? match = null;
            for (int i = 0; i < sources.Count; i++)
            {
                if (!used[i] && string.Equals(sources[i].LogLine, line, StringComparison.Ordinal)
                    && noteExists(sources[i].Note))
                {
                    used[i] = true;
                    match = sources[i];
                    break;
                }
            }

            tasks.Add(match is { } source
                ? new ClosedTask(entry.Text, entry.Date, entry.Due, source.Note, source.Line, true)
                : new ClosedTask(entry.Text, entry.Date, entry.Due, DoneLog.NoteName, entry.Line, false));
        }

        return new LastClosedView(tasks, false);
    }
}
