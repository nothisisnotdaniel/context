namespace Context.Tests;

// Job 806: the split view setting: DesktopActions.SetSplit and DesktopState.SplitSetting. Job 1158: SetSplit and the
// other actions wait for each other.
public sealed class SplitActionsTests : IDisposable
{
    // Bounds every wait for a write that runs behind Task.Run.
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private static readonly SplitLayout Layout = new("A", "B", 35);

    private readonly DesktopFixture data = new();

    public void Dispose() => data.Dispose();

    private string SettingsPath => Path.Combine(data.Root, SettingsStore.FileName);

    // AC-12: a save answers Done with no text and stores the split, keeping the other properties; null removes it.
    [Fact]
    public async Task SetSplit_Done_StoresIt_NullRemoves()
    {
        data.WriteFile(SettingsStore.FileName, "{\"appearance\":{\"theme\":\"dark\"}}");
        await data.RefreshAsync();

        ActionResult result = await data.Actions!.SetSplit(new SplitLayout("A", "B", 35));

        Assert.Equal((ActionKind.Done, ActionReason.None, string.Empty), (result.Kind, result.Reason, result.Text));
        Assert.Equal(new SplitLayout("A", "B", 35), data.State!.SplitSetting());
        Assert.Equal(AppTheme.Dark, new SettingsStore(data.Root).ReadTheme());

        result = await data.Actions!.SetSplit(null);

        Assert.Equal(ActionKind.Done, result.Kind);
        Assert.Null(data.State!.SplitSetting());
        Assert.Equal(AppTheme.Dark, new SettingsStore(data.Root).ReadTheme());
    }

    // AC-12: a broken file is Failed, an over-64-KiB result and the same note twice are Refused, all with
    // SplitNotSavedText and nothing written.
    [Theory]
    [InlineData("broken", nameof(ActionKind.Failed))]
    [InlineData("large", nameof(ActionKind.Refused))]
    [InlineData("same", nameof(ActionKind.Refused))]
    public async Task SetSplit_NotSaved_Unchanged(string state, string kind)
    {
        data.WriteFile(
            SettingsStore.FileName,
            state switch
            {
                "broken" => "{\"savedSearches\":5}",
                "large" => "{\"padding\":\"" + new string('x', 65_516) + "\"}",
                _ => "{}",
            });
        byte[] before = File.ReadAllBytes(SettingsPath);
        await data.RefreshAsync();

        ActionResult result = await data.Actions!.SetSplit(new SplitLayout("A", state == "same" ? "a" : "B", 50));

        Assert.Equal((kind, DesktopActions.SplitNotSavedText), (result.Kind.ToString(), result.Text));
        Assert.Equal("Can't save the split view.", DesktopActions.SplitNotSavedText);
        Assert.Equal(before, File.ReadAllBytes(SettingsPath));
    }

    // AC-13: SplitSetting never throws; a missing, broken or unreadable file gives no split.
    [Theory]
    [InlineData(null)]
    [InlineData("not json")]
    [InlineData("[1]")]
    [InlineData("{\"split\":{\"left\":\"A\"}}")]
    public async Task SplitSetting_MissingOrBroken_IsNull(string? text)
    {
        if (text is not null)
        {
            data.WriteFile(SettingsStore.FileName, text);
        }

        await data.RefreshAsync();

        Assert.Null(data.State!.SplitSetting());
    }

    // 1158 AC-2: a note's todo or a stored todo ticked while the split is saved waits for that save; both are Done.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Complete_WhileSplitIsSaved_WaitsAndIsDone(bool noteTodo)
    {
        data.WriteNote("Meeting", "# Meeting\n\n- GLATER call Anna\n");
        data.AddTodo("Send report", DesktopFixture.Today);
        DesktopSnapshot before = await data.RefreshAsync();

        (ActionResult split, ActionResult done) = await StartWhileHeld(
            () => data.Actions!.SetSplit(Layout),
            () => noteTodo
                ? data.Actions!.CompleteNoteTodo(Assert.Single(before.NoteTodos))
                : data.Actions!.CompleteTodo(Assert.Single(before.Todos)));

        Assert.Equal((ActionKind.Done, ActionKind.Done), (split.Kind, done.Kind));
        Assert.Equal(Layout, data.State!.SplitSetting());
        Assert.Equal(noteTodo ? 1 : 0, data.Todos!.List().Count);
        Assert.Equal(noteTodo ? 0 : 1, data.State.Snapshot!.NoteTodos.Count);
    }

    // 1158 AC-3: a split saved while another action writes waits for it, and neither change is lost, also when both
    // write settings.json.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SetSplit_WhileActionWrites_WaitsAndIsDone(bool sameFile)
    {
        SidebarLayout sidebars = new SidebarLayout(200, true, 300, false);
        data.AddTodo("Send report", DesktopFixture.Today);
        DesktopSnapshot before = await data.RefreshAsync();

        (ActionResult action, ActionResult split) = await StartWhileHeld(
            () => sameFile ? data.Actions!.SetSidebars(sidebars) : data.Actions!.CompleteTodo(Assert.Single(before.Todos)),
            () => data.Actions!.SetSplit(Layout));

        Assert.Equal((ActionKind.Done, ActionKind.Done), (action.Kind, split.Kind));
        Assert.Equal(Layout, data.State!.SplitSetting());
        if (sameFile)
        {
            Assert.Equal(sidebars, new SettingsStore(data.Root).ReadSidebars());
        }
        else
        {
            Assert.Empty(data.Todos!.List());
        }
    }

    // 1158 AC-5: a write that throws, the split's or another action's, holds up neither the next split nor the next action.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WriteThrows_NextSplitAndActionRun(bool splitThrows)
    {
        data.AddTodo("Send report", DesktopFixture.Today);
        DesktopSnapshot before = await data.RefreshAsync();
        TodoItem todo = Assert.Single(before.Todos);
        data.Actions!.BeforeWrite = () => throw new InvalidOperationException("test");

        Task<ActionResult> throwing = splitThrows ? data.Actions.SetSplit(Layout) : data.Actions.CompleteTodo(todo);
        ActionResult thrown = await throwing.WaitAsync(Wait);

        Assert.Equal((ActionKind.Failed, DesktopActions.FailedText), (thrown.Kind, thrown.Text));
        data.Actions.BeforeWrite = null;
        Assert.Equal(ActionKind.Done, (await data.Actions.SetSplit(Layout).WaitAsync(Wait)).Kind);
        Assert.Equal(ActionKind.Done, (await data.Actions.CompleteTodo(todo).WaitAsync(Wait)).Kind);
        Assert.Equal(Layout, data.State!.SplitSetting());
        Assert.Empty(data.Todos!.List());
    }

    // Holds the first call's write, starts the second meanwhile, checks that it waits, and lets the write go on.
    private async Task<(ActionResult First, ActionResult Second)> StartWhileHeld(
        Func<Task<ActionResult>> first, Func<Task<ActionResult>> second)
    {
        using ManualResetEventSlim entered = new ManualResetEventSlim();
        using ManualResetEventSlim release = new ManualResetEventSlim();
        int writes = 0;
        data.Actions!.BeforeWrite = () =>
        {
            if (Interlocked.Increment(ref writes) == 1)
            {
                entered.Set();
                release.Wait(Wait);
            }
        };

        try
        {
            Task<ActionResult> held = first();
            Assert.True(entered.Wait(Wait));
            Task<ActionResult> waiting = second();
            Assert.False(waiting.IsCompleted);
            Assert.False(held.IsCompleted);
            release.Set();
            return (await held.WaitAsync(Wait), await waiting.WaitAsync(Wait));
        }
        finally
        {
            release.Set();
        }
    }
}
