namespace Context;

/// <summary>An open <c>- GLATER ...</c> or <c>- GNOW ...</c> line of a plain note, as <see cref="TagIndex.NoteTodos"/> stores it.</summary>
internal sealed record NoteTodo
{
    public NoteTodo(
        string note,
        int line,
        string text,
        DateOnly? due,
        string raw,
        IReadOnlyList<NoteTodoChild>? children = null)
    {
        Note = note;
        Line = line;
        Text = text;
        Due = due;
        Raw = raw;
        Children = children ?? [];
    }

    /// <summary>
    /// Returns only the type name: the note name, text and line are raw outside text, so formatting this record must
    /// never print them.
    /// </summary>
    public override string ToString() => nameof(NoteTodo);

    /// <summary>The note's full name (<see cref="NoteInfo.Name"/>).</summary>
    public string Note { get; }

    /// <summary>The 1-based number of the line in the note.</summary>
    public int Line { get; }

    /// <summary>The todo's text (raw, see <see cref="ParsedNoteTodo.Text"/>).</summary>
    public string Text { get; }

    /// <summary>The due date, or <c>null</c> when the line has no <c>due:</c> token.</summary>
    public DateOnly? Due { get; }

    /// <summary>The whole line as it was when the note was indexed.</summary>
    public string Raw { get; }

    /// <summary>The sub-bullets under the todo in line order (job 675, see <see cref="ParsedNoteTodo.Children"/>).</summary>
    public IReadOnlyList<NoteTodoChild> Children { get; }

    /// <summary>
    /// Equal when every value is equal, <see cref="Children"/> compared element by element, so two loads of the same
    /// index give equal todos.
    /// </summary>
    public bool Equals(NoteTodo? other) =>
        other is not null
        && string.Equals(Note, other.Note, StringComparison.Ordinal)
        && Line == other.Line
        && string.Equals(Text, other.Text, StringComparison.Ordinal)
        && Due == other.Due
        && string.Equals(Raw, other.Raw, StringComparison.Ordinal)
        && Children.SequenceEqual(other.Children);

    /// <summary>A hash over every value, <see cref="Children"/> element by element.</summary>
    public override int GetHashCode()
    {
        HashCode hash = new();
        hash.Add(Note, StringComparer.Ordinal);
        hash.Add(Line);
        hash.Add(Text, StringComparer.Ordinal);
        hash.Add(Due);
        hash.Add(Raw, StringComparer.Ordinal);
        foreach (NoteTodoChild child in Children)
        {
            hash.Add(child);
        }

        return hash.ToHashCode();
    }
}

/// <summary>
/// One row of the merged todo list: a todo from <c>todos.json</c> (<see cref="Stored"/>) or a note todo
/// (<see cref="Note"/>), never both.
/// </summary>
internal sealed record TodoEntry
{
    public TodoEntry(TodoItem stored)
    {
        Stored = stored;
    }

    public TodoEntry(NoteTodo note)
    {
        Note = note;
    }

    /// <summary>Returns only the type name, so the raw text never leaks through formatting.</summary>
    public override string ToString() => nameof(TodoEntry);

    /// <summary>The todo from <c>todos.json</c>, or <c>null</c> for a note todo.</summary>
    public TodoItem? Stored { get; }

    /// <summary>The note todo, or <c>null</c> for a todo from <c>todos.json</c>.</summary>
    public NoteTodo? Note { get; }

    /// <summary>The due date; <c>null</c> only for an undated note todo.</summary>
    public DateOnly? Due => Stored?.Due ?? Note!.Due;

    /// <summary>The raw text.</summary>
    public string Text => Stored?.Text ?? Note!.Text;
}

/// <summary>How <see cref="NoteTodos.Complete"/> or <see cref="NoteTodos.Reopen"/> ended.</summary>
internal enum NoteTodoResult
{
    /// <summary>
    /// The line's <c>GLATER</c> or <c>GNOW</c> became <c>GDONE</c> (for a reopen: the other way
    /// round).
    /// </summary>
    Done,

    /// <summary>The line is no longer the todo's line as indexed, or the file changed meanwhile; nothing was written.</summary>
    Changed,

    /// <summary>The note no longer exists; nothing was written.</summary>
    Missing,

    /// <summary>The note couldn't be read or written; nothing was changed.</summary>
    Failed,
}

/// <summary>
/// Todos inside notes: loading them from the index, merging them with <c>todos.json</c>, ticking and reopening
/// them.
/// </summary>
internal static class NoteTodos
{
    private const string OccurrenceFormat = "yyyy-MM-dd";

    /// <summary>The refusal for <see cref="NoteTodoResult.Changed"/>; <paramref name="note"/> is the shown note name.</summary>
    public static string ChangedText(string note) =>
        $"The todo's line in {note} changed. Open the note and tick it there.";

    /// <summary>The refusal for <see cref="NoteTodoResult.Missing"/>.</summary>
    public static string MissingText(string note) => $"{note} no longer exists. Nothing was done.";

    /// <summary>The failure for <see cref="NoteTodoResult.Failed"/>.</summary>
    public static string FailedText(string note) => $"Can't write {note}.";

    /// <summary>
    /// The merged list: by due date; on the same date the stored todos first (in the order given, which is
    /// <see cref="TodoStore.List"/> order), then note todos by note name ignoring case, then ordinal, then line; note
    /// todos without a due date after every dated one, in the same note and line order.
    /// </summary>
    public static IReadOnlyList<TodoEntry> Merge(IReadOnlyList<TodoItem> stored, IReadOnlyList<NoteTodo> notes)
    {
        List<NoteTodo> sortedNotes = notes
            .OrderBy(t => t.Note, StringComparer.OrdinalIgnoreCase)
            .ThenBy(t => t.Note, StringComparer.Ordinal)
            .ThenBy(t => t.Line)
            .ToList();
        List<TodoEntry> merged = new(stored.Count + notes.Count);
        int s = 0;
        foreach (NoteTodo note in sortedNotes.Where(t => t.Due is not null).OrderBy(t => t.Due))
        {
            // OrderBy is stable, so the note/line order holds within one date.
            while (s < stored.Count && stored[s].Due <= note.Due)
            {
                merged.Add(new TodoEntry(stored[s]));
                s++;
            }

            merged.Add(new TodoEntry(note));
        }

        while (s < stored.Count)
        {
            merged.Add(new TodoEntry(stored[s]));
            s++;
        }

        merged.AddRange(sortedNotes.Where(t => t.Due is null).Select(t => new TodoEntry(t)));
        return merged;
    }

    /// <summary>
    /// The open note todos of <paramref name="open"/> without the copies a meeting carry-over left behind (job 578), in
    /// the order given. A note is an occurrence when its name is <c>&lt;page&gt;/&lt;title&gt;</c> with a non-empty page
    /// and a title of exactly <c>yyyy-MM-dd</c> (ASCII digits, a real date), as in <see cref="MeetingCarryOver.Previous"/>.
    /// An open todo in occurrence <c>P/D</c> is left out when another occurrence of the same page (ignoring case) with a
    /// later date has an open todo (in <paramref name="open"/>) or a done todo (in <paramref name="done"/>) with the same
    /// text (ordinal): the latest occurrence holding the text decides. A todo in a note that is no occurrence is always
    /// kept and never hides another.
    /// </summary>
    internal static IReadOnlyList<NoteTodo> DropCarriedCopies(
        IReadOnlyList<NoteTodo> open,
        IReadOnlyList<(string Note, string Text)> done)
    {
        // Page (ignoring case) -> text (ordinal) -> the latest date of an occurrence holding that text.
        Dictionary<string, Dictionary<string, DateOnly>> latest = new(StringComparer.OrdinalIgnoreCase);
        foreach ((string note, string text) in open.Select(t => (t.Note, t.Text)).Concat(done))
        {
            if (!TryOccurrence(note, out string page, out DateOnly day))
            {
                continue;
            }

            if (!latest.TryGetValue(page, out Dictionary<string, DateOnly>? texts))
            {
                texts = new Dictionary<string, DateOnly>(StringComparer.Ordinal);
                latest[page] = texts;
            }

            if (!texts.TryGetValue(text, out DateOnly seen) || day > seen)
            {
                texts[text] = day;
            }
        }

        List<NoteTodo> kept = new(open.Count);
        foreach (NoteTodo todo in open)
        {
            if (TryOccurrence(todo.Note, out string page, out DateOnly day)
                && latest[page].TryGetValue(todo.Text, out DateOnly last)
                && last > day)
            {
                continue;
            }

            kept.Add(todo);
        }

        return kept;
    }

    // True when the note name is "<page>/<yyyy-MM-dd>" with a non-empty page and a real date.
    private static bool TryOccurrence(string note, out string page, out DateOnly day)
    {
        page = string.Empty;
        day = default;
        int slash = note.LastIndexOf('/');
        if (slash <= 0)
        {
            return false;
        }

        string title = note[(slash + 1)..];
        if (title.Length != OccurrenceFormat.Length
            || !title.All(c => char.IsAsciiDigit(c) || c == '-')
            || !DateOnly.TryParseExact(
                title,
                OccurrenceFormat,
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None,
                out day))
        {
            return false;
        }

        page = note[..slash];
        return true;
    }

    /// <summary>
    /// Syncs <paramref name="index"/> with <paramref name="store"/> and returns its note todos; a missing data folder
    /// has none and is not created. Throws <see cref="TagIndexException"/> when <c>context.db</c> can't be read.
    /// </summary>
    public static IReadOnlyList<NoteTodo> Load(NoteStore store, TagIndex index)
    {
        if (!Directory.Exists(store.Root))
        {
            return [];
        }

        index.Sync(store);
        return index.NoteTodos();
    }

    /// <summary>
    /// Ticks <paramref name="todo"/> in its note: reads the note (<see cref="NoteStore.ReadForEdit"/>) and, only when
    /// line <see cref="NoteTodo.Line"/> is still exactly <see cref="NoteTodo.Raw"/> (ordinal) and still an open todo
    /// outside a fence, turns its keyword (<c>GLATER</c> or <c>GNOW</c>) into <c>GDONE</c> and saves through
    /// <see cref="NoteStore.SaveIfUnchanged(EditableNote, string, out EditableNote?, NoteHistory?)"/> (every other byte,
    /// CRLF and BOM kept; the version is checked again before the move, a change in between is
    /// <see cref="NoteTodoResult.Changed"/>). With <paramref name="history"/> the previous bytes are kept as a version.
    /// Never throws for a read or write failure (<see cref="NoteTodoResult.Failed"/>).
    /// </summary>
    public static NoteTodoResult Complete(NoteStore store, NoteTodo todo, NoteHistory? history = null) =>
        Complete(store, todo, history, null);

    /// <summary>Like <see cref="Complete(NoteStore, NoteTodo, NoteHistory?)"/>; <paramref name="beforeSave"/> runs after the read, before the save.</summary>
    internal static NoteTodoResult Complete(NoteStore store, NoteTodo todo, NoteHistory? history, Action? beforeSave) =>
        Rewrite(store, todo, history, beforeSave, Tick);

    /// <summary>
    /// The reverse of <see cref="Complete(NoteStore, NoteTodo, NoteHistory?)"/> (job 1077), with the same checks, save
    /// and results: only when line <see cref="NoteTodo.Line"/> is still exactly the <c>GDONE</c> line that
    /// <c>Complete</c> wrote for <paramref name="todo"/> (ordinal, outside a fence), it becomes
    /// <see cref="NoteTodo.Raw"/> again, every other byte kept.
    /// </summary>
    public static NoteTodoResult Reopen(NoteStore store, NoteTodo todo, NoteHistory? history = null) =>
        Reopen(store, todo, history, null);

    /// <summary>
    /// Like <see cref="Reopen(NoteStore, NoteTodo, NoteHistory?)"/>; <paramref name="beforeSave"/> runs after
    /// the read, before the save.
    /// </summary>
    internal static NoteTodoResult Reopen(NoteStore store, NoteTodo todo, NoteHistory? history, Action? beforeSave) =>
        Rewrite(store, todo, history, beforeSave, Untick);

    // Reads the todo's note, saves what edit gives for its text (null: the line changed) and maps every failure.
    private static NoteTodoResult Rewrite(
        NoteStore store, NoteTodo todo, NoteHistory? history, Action? beforeSave, Func<string, NoteTodo, string?> edit)
    {
        try
        {
            if (!store.TryFind(todo.Note, out NoteInfo? found) || found is null
                || !string.Equals(found.Name, todo.Note, StringComparison.Ordinal))
            {
                return NoteTodoResult.Missing;
            }

            EditableNote opened = store.ReadForEdit(found);
            string? edited = edit(opened.Text, todo);
            if (edited is null)
            {
                return NoteTodoResult.Changed;
            }

            beforeSave?.Invoke();
            return store.SaveIfUnchanged(opened, edited, out _, history) switch
            {
                NoteSaveResult.Saved => NoteTodoResult.Done,
                NoteSaveResult.Missing => NoteTodoResult.Missing,
                NoteSaveResult.TooLarge => NoteTodoResult.Failed,
                _ => NoteTodoResult.Changed,
            };
        }
        catch (FileNotFoundException)
        {
            return NoteTodoResult.Missing;
        }
        catch (DirectoryNotFoundException)
        {
            return NoteTodoResult.Missing;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NoteHistoryException)
        {
            return NoteTodoResult.Failed;
        }
    }

    // The text with the todo's line ticked, or null when that line is not the todo's line as indexed any more.
    private static string? Tick(string text, NoteTodo todo)
    {
        ParsedNoteTodo? current = NoteTodoParser.Parse(text).FirstOrDefault(t => t.Line == todo.Line);
        if (current is null || !string.Equals(current.Raw, todo.Raw, StringComparison.Ordinal))
        {
            return null;
        }

        int start = 0;
        for (int n = 1; n < todo.Line; n++)
        {
            start = text.IndexOf('\n', start) + 1;
        }

        return string.Concat(text.AsSpan(0, start), TickedLine(current.Raw), text.AsSpan(start + current.Raw.Length));
    }

    // The text with the todo's line as it was before Tick, or null when that line is not the one Tick wrote any more.
    private static string? Untick(string text, NoteTodo todo)
    {
        string ticked = TickedLine(todo.Raw);
        foreach ((int number, int start, string line) in TagParser.IndexedLinesOutsideFences(text))
        {
            if (number == todo.Line)
            {
                return string.Equals(line, ticked, StringComparison.Ordinal)
                    ? string.Concat(text.AsSpan(0, start), todo.Raw, text.AsSpan(start + ticked.Length))
                    : null;
            }
        }

        return null;
    }

    // An open todo's line with its keyword (GLATER or GNOW) turned into GDONE.
    private static string TickedLine(string raw)
    {
        int keyword = NoteTodoParser.MarkerStart(raw, out int length, NoteTodoParser.GlobalLater, NoteTodoParser.GlobalNow);
        return string.Concat(raw.AsSpan(0, keyword), NoteTodoParser.GlobalDone, raw.AsSpan(keyword + length));
    }
}
