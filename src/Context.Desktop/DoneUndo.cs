namespace Context;

/// <summary>
/// Job 1077: what one Done wrote, so the <c>UndoDone</c> action can take back exactly that: a stored todo
/// (<see cref="Stored"/>, <see cref="WasActive"/>, <see cref="Next"/>) or a note todo (<see cref="Note"/>), never both,
/// and the done log line. Kept in memory only.
/// </summary>
internal sealed record DoneUndo
{
    private DoneUndo(string text)
    {
        Text = text;
    }

    /// <summary>The undo of a todo from <c>todos.json</c>.</summary>
    public static DoneUndo ForStored(TodoItem done, bool wasActive, TodoItem? next, string? logLine) =>
        new(done.Text) { Stored = done, WasActive = wasActive, Next = next, LogLine = logLine };

    /// <summary>
    /// The undo of a todo in a note; <paramref name="closed"/> as the state recorded it, <c>null</c> without a
    /// log line.
    /// </summary>
    public static DoneUndo ForNote(NoteTodo todo, ClosedNoteSource? closed) =>
        new(todo.Text) { Note = todo, Closed = closed, LogLine = closed?.LogLine };

    /// <summary>Returns only the type name: the texts and the note name are raw outside text.</summary>
    public override string ToString() => nameof(DoneUndo);

    /// <summary>The todo's raw text: clean it before showing it.</summary>
    public string Text { get; }

    /// <summary>The stored todo as the Done left it; <c>null</c> for a note todo.</summary>
    public TodoItem? Stored { get; private init; }

    /// <summary>Whether <see cref="Stored"/> was active before the Done.</summary>
    public bool WasActive { get; private init; }

    /// <summary>The todo the Done added for a repeating one; <c>null</c> otherwise.</summary>
    public TodoItem? Next { get; private init; }

    /// <summary>The note todo as it was before the Done; <c>null</c> for a stored todo.</summary>
    public NoteTodo? Note { get; private init; }

    /// <summary>
    /// What <see cref="DesktopState.RecordClosedNote"/> got for <see cref="Note"/>; <c>null</c>
    /// otherwise.
    /// </summary>
    public ClosedNoteSource? Closed { get; private init; }

    /// <summary>The line the Done added to the done log, without its newline; <c>null</c> when it added none.</summary>
    public string? LogLine { get; private init; }
}
