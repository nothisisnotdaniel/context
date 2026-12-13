namespace Context;

/// <summary>
/// The order of the sidebar todo list (job 657): what matters now comes first.
/// </summary>
internal static class TodoFocus
{
    /// <summary>
    /// <paramref name="entries"/> in focus order: active stored todos first, then high priority, then normal (note
    /// todos count as normal), then low. A stable sort, so within each rank the given order is kept.
    /// </summary>
    public static IReadOnlyList<TodoEntry> Order(IReadOnlyList<TodoEntry> entries) =>
        entries.OrderBy(Rank).ToList();

    private static int Rank(TodoEntry entry) => entry.Stored switch
    {
        { Active: true } => 0,
        { Priority: TodoPriority.High } => 1,
        { Priority: TodoPriority.Low } => 3,
        _ => 2,
    };
}
