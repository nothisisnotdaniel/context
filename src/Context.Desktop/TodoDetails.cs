namespace Context;

/// <summary>
/// The todo whose details <see cref="TodoDialog"/> shows, as it was when the dialog opened: a todo from
/// <c>todos.json</c> (<see cref="Stored"/>) or a todo inside a note (<see cref="Note"/>), never both. Public only
/// because a component parameter carries it; nothing outside this assembly can create one.
/// </summary>
public sealed class TodoDetails
{
    internal TodoDetails(TodoItem stored)
    {
        Stored = stored;
    }

    internal TodoDetails(NoteTodo note)
    {
        Note = note;
    }

    /// <summary>The todo from <c>todos.json</c>, or <c>null</c> for a note todo.</summary>
    internal TodoItem? Stored { get; }

    /// <summary>The note todo, or <c>null</c> for a todo from <c>todos.json</c>.</summary>
    internal NoteTodo? Note { get; }
}
