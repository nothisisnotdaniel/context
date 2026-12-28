namespace Context.Tests;

// 1089 AC-2, AC-3, AC-4, AC-6, AC-7: DesktopActions.EditTodo: Done, the refusals for an empty or too long text and for a
// todo that was changed or went away, the unreadable text and the failed-write text; nothing is written unless Done.
public sealed class EditTodoActionsTests : IDisposable
{
    private readonly DesktopFixture data = new();

    public void Dispose() => data.Dispose();

    private string TodosPath => Path.Combine(data.Root, TodoStore.FileName);

    private async Task<TodoItem> OneTodo(string text = "Call Anna")
    {
        data.AddTodo(text, DesktopFixture.Today, null, new TimeOnly(9, 30));
        await data.RefreshAsync();
        return data.Todos!.List().Single();
    }

    // AC-2: the list has the new text (trimmed) and date at once, and a new store over the folder reads them.
    [Fact]
    public async Task Edit_Done_InTheSnapshotAndAfterARestart()
    {
        TodoItem todo = await OneTodo();
        DateOnly due = DesktopFixture.Today.AddDays(3);

        ActionResult result = await data.Actions!.EditTodo(todo, "  Call Anna about Q4 ", due);

        Assert.Equal((ActionKind.Done, "Call Anna about Q4"), (result.Kind, result.Text));
        foreach (TodoItem stored in new[] { data.State!.Snapshot!.Todos.Single(), new TodoStore(data.Root).List().Single() })
        {
            Assert.Equal((todo.Id, "Call Anna about Q4", due), (stored.Id, stored.Text, stored.Due));
            Assert.Equal((todo.Created, todo.Time), (stored.Created, stored.Time));
        }
    }

    // AC-3, AC-6
    [Theory]
    [InlineData("")]
    [InlineData(" \t ")]
    public async Task EmptyText_Refused_WritesNothing(string text)
    {
        TodoItem todo = await OneTodo();
        byte[] bytes = File.ReadAllBytes(TodosPath);

        ActionResult result = await data.Actions!.EditTodo(todo, text, DesktopFixture.Today.AddDays(1));

        Assert.Equal((ActionKind.Refused, ActionReason.Invalid, DesktopActions.EmptyTodoText), (result.Kind, result.Reason, result.Text));
        Assert.Equal(bytes, File.ReadAllBytes(TodosPath));
    }

    // AC-6: 200 characters are saved, 201 are not.
    [Fact]
    public async Task ChangedText_OverTheLimit_Refused_AtTheLimit_Done()
    {
        TodoItem todo = await OneTodo();
        byte[] bytes = File.ReadAllBytes(TodosPath);

        ActionResult tooLong = await data.Actions!.EditTodo(todo, new string('a', DesktopActions.MaxTodoLength + 1), todo.Due);

        Assert.Equal((ActionKind.Refused, ActionReason.Invalid, DesktopActions.TodoTooLongText), (tooLong.Kind, tooLong.Reason, tooLong.Text));
        Assert.Equal(bytes, File.ReadAllBytes(TodosPath));

        string longest = new string('a', DesktopActions.MaxTodoLength);
        Assert.Equal(ActionKind.Done, (await data.Actions.EditTodo(todo, longest, todo.Due)).Kind);
        Assert.Equal(longest, data.Todos!.List().Single().Text);
    }

    // AC-6: a stored text over the limit can get a new date while it stays as it is.
    [Fact]
    public async Task StoredTextOverTheLimit_NewDate_Done()
    {
        string text = new string('b', DesktopActions.MaxTodoLength + 50);
        TodoItem todo = await OneTodo(text);
        DateOnly due = DesktopFixture.Today.AddDays(1);

        ActionResult result = await data.Actions!.EditTodo(todo, text, due);

        Assert.Equal(ActionKind.Done, result.Kind);
        TodoItem stored = data.Todos!.List().Single();
        Assert.Equal((text, due), (stored.Text, stored.Due));
    }

    // AC-4, AC-7: ticked, or edited by another window, since it was shown.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ChangedElsewhere_Refused_WritesNothing(bool ticked)
    {
        TodoItem todo = await OneTodo();
        TodoStore other = new TodoStore(data.Root);
        Assert.NotNull(ticked ? other.Complete(todo) : other.SetTextAndDue(todo, "Call Bob", todo.Due));
        byte[] bytes = File.ReadAllBytes(TodosPath);

        ActionResult result = await data.Actions!.EditTodo(todo, "Call Cleo", todo.Due);

        Assert.Equal((ActionKind.Refused, ActionReason.Changed), (result.Kind, result.Reason));
        Assert.Equal(
            "This todo was changed or removed elsewhere. Nothing was saved. "
            + "Copy what you typed, then close. The list shows what is there now.", result.Text);
        Assert.Equal(bytes, File.ReadAllBytes(TodosPath));
    }

    [Fact]
    public async Task Unreadable_Failed_WritesNothing()
    {
        TodoItem todo = await OneTodo();
        File.WriteAllText(TodosPath, "[ {");

        ActionResult result = await data.Actions!.EditTodo(todo, "Call Bob", todo.Due);

        Assert.Equal((ActionKind.Failed, ActionReason.Unreadable, DesktopActions.TodosUnreadableText), (result.Kind, result.Reason, result.Text));
        Assert.Equal("[ {", File.ReadAllText(TodosPath));
    }

    [Fact]
    public async Task Locked_FailedWrite_WritesNothing()
    {
        data.TodoLockWait = _ => { };
        TodoItem todo = await OneTodo();
        byte[] bytes = File.ReadAllBytes(TodosPath);

        ActionResult result;
        using (FileStream held = PrivateFile.OpenLock(Path.Combine(data.Root, TodoStore.LockFileName)))
        {
            result = await data.Actions!.EditTodo(todo, "Call Bob", todo.Due);
        }

        Assert.Equal((ActionKind.Failed, ActionReason.WriteFailed, DesktopActions.TodosWriteFailedText), (result.Kind, result.Reason, result.Text));
        Assert.Equal(bytes, File.ReadAllBytes(TodosPath));
    }
}
