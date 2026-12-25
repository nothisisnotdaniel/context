namespace Context.Tests;

// 945 (#221): SystemNotifier's background watch of the helper process, through FakeHelperRunner only (no real process,
// so nothing is shown and the tests pass on every OS). A timeout is the fake wait completed with false, an exit in
// time with true; the tests await the fake's recorded dispose with the class's Wait, never a delay.
public sealed class SystemNotifierTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    private readonly FakeHelperRunner runner = new();
    private readonly List<string> logged = [];

    private SystemNotifier Create() => new SystemNotifier(runner, Log);

    private void Log(string line)
    {
        lock (logged)
        {
            logged.Add(line);
        }
    }

    private int LogCount()
    {
        lock (logged)
        {
            return logged.Count;
        }
    }

    // AC-1, AC-7: Show returns with the wait pending and no kill; a second Show starts its own helper; the timed-out
    // helper is then killed with the 10 s limit passed to its wait, disposed and logged.
    [Fact]
    public async Task Show_HelperTimesOut_ShowReturnsFirst_ThenKilledAndDisposed()
    {
        SystemNotifier notifier = Create();

        notifier.Show("Context", "09:30 Call Anna");

        FakeHelperProcess first = Assert.Single(runner.Started);
        Assert.Equal([SystemNotifier.HelperTimeout], first.Waits);
        Assert.Equal(TimeSpan.FromSeconds(10), SystemNotifier.HelperTimeout);
        Assert.Equal(0, first.Kills);
        Assert.Equal(0, first.Disposes);

        notifier.Show("Context", "10:05 Lunch");
        Assert.Equal(2, runner.Started.Count);
        Assert.Equal([("Context", "09:30 Call Anna"), ("Context", "10:05 Lunch")], runner.Texts);

        first.Exit.SetResult(false);
        await first.Disposed.Task.WaitAsync(Wait);

        Assert.Equal(1, first.Kills);
        Assert.Equal(1, first.Disposes);
        Assert.Equal(1, LogCount());
        Assert.Equal(0, runner.Started[1].Kills);
    }

    // AC-2: a helper that exits in time is disposed, never killed, and logs nothing.
    [Fact]
    public async Task Show_HelperExitsInTime_NotKilled_NoLog()
    {
        Create().Show("Context", "09:30 Call Anna");
        FakeHelperProcess process = Assert.Single(runner.Started);

        process.Exit.SetResult(true);
        await process.Disposed.Task.WaitAsync(Wait);

        Assert.Equal(0, process.Kills);
        Assert.Equal(1, process.Disposes);
        Assert.Equal(0, LogCount());
    }

    // AC-3: three timed-out helpers and a failing start through one notifier log one fixed line, with no todo text.
    [Fact]
    public async Task Show_ManyFailures_LogOnce()
    {
        SystemNotifier notifier = Create();
        for (int i = 0; i < 3; i++)
        {
            notifier.Show("Context", "Secret todo " + i);
            FakeHelperProcess process = runner.Started[i];
            process.Exit.SetResult(false);
            await process.Disposed.Task.WaitAsync(Wait);
        }

        runner.StartThrows = new InvalidOperationException("no helper");
        notifier.Show("Context", "Secret todo 3");

        Assert.Equal(4, runner.Texts.Count);
        string line = Assert.Single(logged);
        Assert.Equal(SystemNotifier.LogLine, line);
        Assert.DoesNotContain("Secret", line, StringComparison.Ordinal);
    }

    // AC-5, AC-8: a kill that throws (the helper exited meanwhile) is swallowed; the process is still disposed and logged.
    [Fact]
    public async Task Show_KillThrows_Swallowed_StillDisposedAndLogged()
    {
        runner.KillThrows = new InvalidOperationException("already exited");
        Create().Show("Context", "09:30 Call Anna");
        FakeHelperProcess process = Assert.Single(runner.Started);

        process.Exit.SetResult(false);
        await process.Disposed.Task.WaitAsync(Wait);

        Assert.Equal(1, process.Kills);
        Assert.Equal(1, process.Disposes);
        Assert.Equal(1, LogCount());
    }

    // AC-5, AC-8: a start that throws never escapes Show; it logs, and nothing is left to dispose.
    [Fact]
    public void Show_StartThrows_DoesNotEscape_Logs()
    {
        runner.StartThrows = new InvalidOperationException("no helper");

        Create().Show("Context", "09:30 Call Anna");

        Assert.Empty(runner.Started);
        Assert.Single(runner.Texts);
        Assert.Equal(1, LogCount());
    }

    // AC-8: a wait that throws is logged and the process disposed, never killed.
    [Fact]
    public async Task Show_WaitThrows_DisposedAndLogged()
    {
        runner.WaitThrows = new InvalidOperationException("wait failed");
        Create().Show("Context", "09:30 Call Anna");
        FakeHelperProcess process = Assert.Single(runner.Started);

        await process.Disposed.Task.WaitAsync(Wait);

        Assert.Equal(0, process.Kills);
        Assert.Equal(1, process.Disposes);
        Assert.Equal(1, LogCount());
    }

    // AC-8: a wait whose task faults is handled the same way.
    [Fact]
    public async Task Show_WaitFaults_DisposedAndLogged()
    {
        Create().Show("Context", "09:30 Call Anna");
        FakeHelperProcess process = Assert.Single(runner.Started);

        process.Exit.SetException(new InvalidOperationException("wait failed"));
        await process.Disposed.Task.WaitAsync(Wait);

        Assert.Equal(0, process.Kills);
        Assert.Equal(1, process.Disposes);
        Assert.Equal(1, LogCount());
    }

    // AC-8: a log that throws never escapes Show or faults the watch, and the process is still disposed.
    [Fact]
    public async Task Watch_LogAndKillThrow_CompletesWithoutFault_Disposed()
    {
        int calls = 0;
        SystemNotifier notifier = new SystemNotifier(runner, _ =>
        {
            Interlocked.Increment(ref calls);
            throw new InvalidOperationException("log failed");
        });
        runner.KillThrows = new InvalidOperationException("already exited");
        FakeHelperProcess process = new FakeHelperProcess(null, runner.KillThrows);

        Task watch = notifier.Watch(process);
        process.Exit.SetResult(false);
        await watch.WaitAsync(Wait);

        Assert.True(watch.IsCompletedSuccessfully);
        Assert.Equal(1, process.Kills);
        Assert.Equal(1, process.Disposes);

        runner.StartThrows = new InvalidOperationException("no helper");
        notifier.Show("Context", "09:30 Call Anna");
        Assert.Equal(1, Volatile.Read(ref calls));
    }

    // AC-1: a helper of a system with none (Linux) is no process: nothing is watched or logged.
    [Fact]
    public void Show_NoHelperOnThisSystem_DoesNothing()
    {
        runner.NoHelper = true;

        Create().Show("Context", "09:30 Call Anna");

        Assert.Empty(runner.Started);
        Assert.Equal(0, LogCount());
    }

    public enum Failure
    {
        Hang,
        StartThrows,
        KillThrows,
    }

    // AC-4: through DesktopActions.AutoReminders, a hanging, failing or killed helper leaves the todo notified once and a
    // second run starts no new helper.
    [Theory]
    [InlineData(Failure.Hang)]
    [InlineData(Failure.StartThrows)]
    [InlineData(Failure.KillThrows)]
    public async Task AutoReminders_HelperFails_TodoNotifiedOnce_NoSecondHelper(Failure failure)
    {
        if (failure == Failure.StartThrows)
        {
            runner.StartThrows = new InvalidOperationException("no helper");
        }
        else if (failure == Failure.KillThrows)
        {
            runner.KillThrows = new InvalidOperationException("already exited");
        }

        using DesktopFixture data = new DesktopFixture { ActionsNotifier = Create() };
        data.AddTodo("Call Anna", DesktopFixture.Today, null, new TimeOnly(9, 30));
        await data.RefreshAsync();

        ActionResult result = await data.Actions!.AutoReminders();

        Assert.Equal((ActionKind.Done, "1"), (result.Kind, result.Text));
        Assert.Single(runner.Texts);
        TodoItem todo = Assert.Single(new TodoStore(data.Root).List());
        Assert.NotNull(todo.Notified);
        if (failure != Failure.StartThrows)
        {
            FakeHelperProcess process = Assert.Single(runner.Started);
            Assert.Equal(0, process.Kills);
            process.Exit.SetResult(false);
            await process.Disposed.Task.WaitAsync(Wait);
            Assert.Equal(1, process.Kills);
        }

        ActionResult again = await data.Actions.AutoReminders();

        Assert.Equal((ActionKind.Done, ActionReason.Unchanged), (again.Kind, again.Reason));
        Assert.Single(runner.Texts);
        Assert.Equal(todo.Notified, Assert.Single(new TodoStore(data.Root).List()).Notified);
        Assert.Equal(1, LogCount());
    }
}

/// <summary>
/// A helper runner that records each start and hands out a <see cref="FakeHelperProcess"/>; it never starts a process.
/// It can throw from <see cref="Start"/>, or give processes whose wait or kill throws.
/// </summary>
internal sealed class FakeHelperRunner : IHelperRunner
{
    private readonly object gate = new();
    private readonly List<(string Title, string Body)> texts = [];
    private readonly List<FakeHelperProcess> started = [];

    /// <summary>When set, <see cref="Start"/> throws this after recording the texts.</summary>
    public Exception? StartThrows { get; set; }

    /// <summary>When set, each new process throws this from its wait.</summary>
    public Exception? WaitThrows { get; set; }

    /// <summary>When set, each new process throws this from its kill (after counting it).</summary>
    public Exception? KillThrows { get; set; }

    /// <summary>When true, <see cref="Start"/> returns null, as on a system with no helper.</summary>
    public bool NoHelper { get; set; }

    /// <summary>Every <c>(title, body)</c> passed to <see cref="Start"/>, in order.</summary>
    public IReadOnlyList<(string Title, string Body)> Texts
    {
        get
        {
            lock (gate)
            {
                return [.. texts];
            }
        }
    }

    /// <summary>Every process handed out, in order.</summary>
    public IReadOnlyList<FakeHelperProcess> Started
    {
        get
        {
            lock (gate)
            {
                return [.. started];
            }
        }
    }

    public IHelperProcess? Start(string title, string body)
    {
        lock (gate)
        {
            texts.Add((title, body));
            if (StartThrows is not null)
            {
                throw StartThrows;
            }

            if (NoHelper)
            {
                return null;
            }

            FakeHelperProcess process = new FakeHelperProcess(WaitThrows, KillThrows);
            started.Add(process);
            return process;
        }
    }
}

/// <summary>
/// A helper process the test controls: its wait returns <see cref="Exit"/>'s task (true: exited in time, false: timed
/// out), and it records the limits, kills and disposes; <see cref="Disposed"/> completes on the first dispose.
/// </summary>
internal sealed class FakeHelperProcess : IHelperProcess
{
    private readonly object gate = new();
    private readonly List<TimeSpan> waits = [];
    private readonly Exception? waitThrows;
    private readonly Exception? killThrows;
    private int kills;
    private int disposes;

    public FakeHelperProcess(Exception? waitThrows, Exception? killThrows)
    {
        this.waitThrows = waitThrows;
        this.killThrows = killThrows;
    }

    /// <summary>The result of every wait; the test completes it.</summary>
    public TaskCompletionSource<bool> Exit { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Completes on the first <see cref="Dispose"/>.</summary>
    public TaskCompletionSource Disposed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>The limit of every wait, in order.</summary>
    public IReadOnlyList<TimeSpan> Waits
    {
        get
        {
            lock (gate)
            {
                return [.. waits];
            }
        }
    }

    public int Kills => Volatile.Read(ref kills);

    public int Disposes => Volatile.Read(ref disposes);

    public Task<bool> WaitForExit(TimeSpan limit)
    {
        lock (gate)
        {
            waits.Add(limit);
        }

        if (waitThrows is not null)
        {
            throw waitThrows;
        }

        return Exit.Task;
    }

    public void Kill()
    {
        Interlocked.Increment(ref kills);
        if (killThrows is not null)
        {
            throw killThrows;
        }
    }

    public void Dispose()
    {
        Interlocked.Increment(ref disposes);
        Disposed.TrySetResult();
    }
}
