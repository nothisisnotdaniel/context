namespace Context.Tests;

// 657 AC-7: the sidebar's focus order: active stored todos, then high, then normal and note todos, then low.
public sealed class TodoFocusTests
{
    private static readonly DateTime Created = new(2026, 11, 1, 9, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly Due = new(2026, 11, 10);

    private static TodoEntry Stored(string text, bool active = false, TodoPriority? priority = null) =>
        new(new TodoItem(Guid.NewGuid(), text, Due, Created, active: active, priority: priority));

    private static TodoEntry Note(string text) => new(new NoteTodo("Plan", 1, text, Due, "- GLATER " + text));

    private static string[] Texts(IReadOnlyList<TodoEntry> entries) =>
        entries.Select(e => e.Stored?.Text ?? e.Note!.Text).ToArray();

    [Fact]
    public void Order_ActiveThenHighThenNormalAndNotesThenLow_StableWithinRank()
    {
        IReadOnlyList<TodoEntry> entries =
        [
            Stored("low 1", priority: TodoPriority.Low),
            Stored("normal 1"),
            Note("note 1"),
            Stored("high 1", priority: TodoPriority.High),
            Stored("active low", active: true, priority: TodoPriority.Low),
            Stored("normal 2"),
            Stored("high 2", priority: TodoPriority.High),
            Stored("active 1", active: true),
            Note("note 2"),
            Stored("low 2", priority: TodoPriority.Low),
            Stored("active high", active: true, priority: TodoPriority.High),
        ];

        IReadOnlyList<TodoEntry> ordered = TodoFocus.Order(entries);

        Assert.Equal(
            [
                "active low", "active 1", "active high",
                "high 1", "high 2",
                "normal 1", "note 1", "normal 2", "note 2",
                "low 1", "low 2",
            ],
            Texts(ordered));
    }

    [Fact]
    public void Order_NothingSet_KeepsGivenOrder()
    {
        IReadOnlyList<TodoEntry> entries = [Stored("b"), Note("a"), Stored("c")];

        Assert.Equal(["b", "a", "c"], Texts(TodoFocus.Order(entries)));
        Assert.Empty(TodoFocus.Order([]));
    }
}
