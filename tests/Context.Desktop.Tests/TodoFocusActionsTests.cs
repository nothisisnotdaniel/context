namespace Context.Tests;

// 657 AC-10: DesktopActions.SetTodoActive and SetTodoPriority: Done, the changed text for a todo that went away, the
// unreadable text and the failed-write text (a locked file too); nothing is written unless Done.
public sealed class TodoFocusActionsTests : IDisposable
{
    private readonly DesktopFixture data = new();

    public void Dispose() => data.Dispose();

    private string TodosPath => Path.Combine(data.Root, TodoStore.FileName);

    private async Task<TodoItem> OneTodo()
    {
        data.AddTodo("Call Anna", DesktopFixture.Today);
        await data.RefreshAsync();
        return data.Todos!.List().Single();
    }

    [Fact]
    public async Task SetTodoActive_And_Priority_Done_WriteAndClear()
    {
        TodoItem todo = await OneTodo();
        byte[] plain = File.ReadAllBytes(TodosPath);

        ActionResult started = await data.Actions!.SetTodoActive(todo, true);
        ActionResult high = await data.Actions.SetTodoPriority(todo, TodoPriority.High);

        Assert.Equal((ActionKind.Done, "Call Anna"), (started.Kind, started.Text));
        Assert.Equal((ActionKind.Done, "Call Anna"), (high.Kind, high.Text));
        TodoItem stored = data.Todos!.List().Single();
        Assert.True(stored.Active);
        Assert.Equal(TodoPriority.High, stored.Priority);
        Assert.True(data.State!.Snapshot!.Todos.Single().Active);

        Assert.Equal(ActionKind.Done, (await data.Actions.SetTodoActive(todo, false)).Kind);
        Assert.Equal(ActionKind.Done, (await data.Actions.SetTodoPriority(todo, null)).Kind);
        Assert.Equal(plain, File.ReadAllBytes(TodosPath));
    }

    [Fact]
    public async Task Gone_RefusedChanged_WritesNothing()
    {
        TodoItem todo = await OneTodo();
        new TodoStore(data.Root).Complete(todo.Id);
        byte[] bytes = File.ReadAllBytes(TodosPath);

        ActionResult active = await data.Actions!.SetTodoActive(todo, true);
        ActionResult priority = await data.Actions.SetTodoPriority(todo, TodoPriority.Low);

        foreach (ActionResult result in new[] { active, priority })
        {
            Assert.Equal((ActionKind.Refused, ActionReason.Changed), (result.Kind, result.Reason));
            Assert.Equal("The todo list changed. Nothing was changed.", result.Text);
            Assert.Equal(DesktopActions.TodoChangedText, result.Text);
        }

        Assert.Equal(bytes, File.ReadAllBytes(TodosPath));
    }

    [Fact]
    public async Task Unreadable_FailedUnreadable_WritesNothing()
    {
        TodoItem todo = await OneTodo();
        File.WriteAllText(TodosPath, "[ {");

        ActionResult active = await data.Actions!.SetTodoActive(todo, true);
        ActionResult priority = await data.Actions.SetTodoPriority(todo, TodoPriority.High);

        foreach (ActionResult result in new[] { active, priority })
        {
            Assert.Equal((ActionKind.Failed, ActionReason.Unreadable, DesktopActions.TodosUnreadableText), (result.Kind, result.Reason, result.Text));
        }

        Assert.Equal("[ {", File.ReadAllText(TodosPath));
    }

    [Fact]
    public async Task Locked_FailedWrite_WritesNothing()
    {
        data.TodoLockWait = _ => { };
        TodoItem todo = await OneTodo();
        byte[] bytes = File.ReadAllBytes(TodosPath);

        ActionResult active;
        ActionResult priority;
        using (FileStream held = PrivateFile.OpenLock(Path.Combine(data.Root, TodoStore.LockFileName)))
        {
            active = await data.Actions!.SetTodoActive(todo, true);
            priority = await data.Actions.SetTodoPriority(todo, TodoPriority.High);
        }

        foreach (ActionResult result in new[] { active, priority })
        {
            Assert.Equal((ActionKind.Failed, ActionReason.WriteFailed, DesktopActions.TodosWriteFailedText), (result.Kind, result.Reason, result.Text));
        }

        Assert.Equal(bytes, File.ReadAllBytes(TodosPath));
    }
}
