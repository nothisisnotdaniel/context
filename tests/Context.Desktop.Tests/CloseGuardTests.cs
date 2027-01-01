namespace Context.Tests;

// 203 AC-9: the window close guard with a fake close action and a fake save-first result; no window, no page.
public sealed class CloseGuardTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);

    private int closes;

    // Nothing attached, nothing unsaved: the close goes on and the close action is not needed.
    [Fact]
    public void Closing_NothingUnsaved_Proceeds()
    {
        CloseGuard guard = new CloseGuard(() => closes++);
        Assert.False(guard.Closing());

        int saves = 0;
        guard.Attach(() => false, () => { saves++; return Task.FromResult(true); }, () => Task.CompletedTask, NoFail);

        Assert.False(guard.Closing());
        Assert.Equal((0, 0), (saves, closes));
    }

    // Unsaved changes: the close is cancelled, the save runs, and on success the close action is called once.
    [Fact]
    public async Task Closing_Unsaved_SaveSucceeds_ClosesOnce()
    {
        TaskCompletionSource<bool> save = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int saves = 0;
        int asks = 0;
        CloseGuard guard = new CloseGuard(() =>
        {
            Interlocked.Increment(ref closes);
            closed.TrySetResult();
        });
        guard.Attach(() => true, () => { saves++; return save.Task; }, () => { asks++; return Task.CompletedTask; }, NoFail);

        Assert.True(guard.Closing());
        Assert.True(guard.Closing());
        Assert.Equal(1, saves);
        Assert.Equal(0, closes);
        save.SetResult(true);
        await closed.Task.WaitAsync(Wait);

        Assert.Equal((1, 0), (closes, asks));
        Assert.False(guard.Closing());
        Assert.Equal(1, closes);
    }

    // A failed save asks; Discard closes once, and nothing closes without it.
    [Fact]
    public async Task Closing_Unsaved_SaveFails_AsksThenDiscardCloses()
    {
        TaskCompletionSource asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        CloseGuard guard = new CloseGuard(() => Interlocked.Increment(ref closes));
        guard.Attach(() => true, () => Task.FromResult(false), () =>
        {
            asked.TrySetResult();
            return Task.CompletedTask;
        }, NoFail);

        Assert.True(guard.Closing());
        await asked.Task.WaitAsync(Wait);
        Assert.Equal(0, closes);

        guard.Discard();
        guard.Discard();

        Assert.Equal(1, closes);
        Assert.False(guard.Closing());
    }

    // A save that throws leaves the window open; a later close asks again.
    [Fact]
    public async Task Closing_SaveThrows_StaysOpen_NextCloseTriesAgain()
    {
        int saves = 0;
        TaskCompletionSource<bool> second = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        CloseGuard guard = new CloseGuard(() => Interlocked.Increment(ref closes));
        guard.Attach(
            () => true,
            () => ++saves == 1 ? Task.FromException<bool>(new InvalidOperationException("page gone")) : second.Task,
            () => Task.CompletedTask,
            () => Task.CompletedTask);

        Assert.True(guard.Closing());
        Assert.True(guard.Closing());

        Assert.Equal(2, saves);
        Assert.Equal(0, closes);
        second.SetResult(false);
    }

    // After Detach (the page is gone) a close goes on.
    [Fact]
    public void Detach_ThenClosing_Proceeds()
    {
        CloseGuard guard = new CloseGuard(() => closes++);
        guard.Attach(() => true, () => Task.FromResult(true), () => Task.CompletedTask, NoFail);

        guard.Detach();

        Assert.False(guard.Closing());
        Assert.Equal(0, closes);
    }

    // 616 AC-1: a save that throws calls the failed callback once; nothing asks and nothing closes.
    [Fact]
    public async Task Closing_SaveThrows_CallsFailedOnce_NoAskNoClose()
    {
        TaskCompletionSource failedSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int asks = 0;
        int fails = 0;
        CloseGuard guard = new CloseGuard(() => Interlocked.Increment(ref closes));
        guard.Attach(
            () => true,
            () => Task.FromException<bool>(new InvalidOperationException("page gone")),
            () => { Interlocked.Increment(ref asks); return Task.CompletedTask; },
            () =>
            {
                Interlocked.Increment(ref fails);
                failedSignal.TrySetResult();
                return Task.CompletedTask;
            });

        Assert.True(guard.Closing());
        await failedSignal.Task.WaitAsync(Wait);

        Assert.Equal((1, 0, 0), (fails, asks, closes));
    }

    // 616 AC-2: a false save asks and never calls failed.
    [Fact]
    public async Task Closing_SaveFalse_AsksNotFailed()
    {
        TaskCompletionSource asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int fails = 0;
        CloseGuard guard = new CloseGuard(() => Interlocked.Increment(ref closes));
        guard.Attach(
            () => true,
            () => Task.FromResult(false),
            () => { asked.TrySetResult(); return Task.CompletedTask; },
            () => { Interlocked.Increment(ref fails); return Task.CompletedTask; });

        Assert.True(guard.Closing());
        await asked.Task.WaitAsync(Wait);

        Assert.Equal((0, 0), (fails, closes));
    }

    // 616 AC-2: a true save closes once and calls neither ask nor failed.
    [Fact]
    public async Task Closing_SaveTrue_ClosesOnce_NoAskNoFailed()
    {
        TaskCompletionSource closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int asks = 0;
        int fails = 0;
        CloseGuard guard = new CloseGuard(() =>
        {
            Interlocked.Increment(ref closes);
            closed.TrySetResult();
        });
        guard.Attach(
            () => true,
            () => Task.FromResult(true),
            () => { Interlocked.Increment(ref asks); return Task.CompletedTask; },
            () => { Interlocked.Increment(ref fails); return Task.CompletedTask; });

        Assert.True(guard.Closing());
        await closed.Task.WaitAsync(Wait);

        Assert.Equal((1, 0, 0), (closes, asks, fails));
    }

    // 616 AC-3: a failed callback that throws (or returns a faulted task) escapes nowhere, nothing closes, and the
    // next close starts a new save.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Closing_FailedCallbackThrows_NothingEscapes_NextCloseSavesAgain(bool throwsAtOnce)
    {
        TaskCompletionSource failedSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource secondSave = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<bool> second = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int saves = 0;
        CloseGuard guard = new CloseGuard(() => Interlocked.Increment(ref closes));
        guard.Attach(
            () => true,
            () =>
            {
                if (Interlocked.Increment(ref saves) == 1)
                {
                    return Task.FromException<bool>(new InvalidOperationException("page gone"));
                }

                secondSave.TrySetResult();
                return second.Task;
            },
            () => Task.CompletedTask,
            () =>
            {
                failedSignal.TrySetResult();
                if (throwsAtOnce)
                {
                    throw new InvalidOperationException("callback gone");
                }

                return Task.FromException(new ObjectDisposedException("page"));
            });

        Assert.True(guard.Closing());
        await failedSignal.Task.WaitAsync(Wait);

        // The save and the callback fault without waiting, so the first try has ended once Closing returned.
        Assert.True(guard.Closing());
        await secondSave.Task.WaitAsync(Wait);
        Assert.Equal(2, saves);
        Assert.Equal(0, closes);
        second.SetResult(false);
    }

    // 616 AC-4: after Detach a close goes on and failed is never called.
    [Fact]
    public void Detach_ThenClosing_NeverCallsFailed()
    {
        int saves = 0;
        int fails = 0;
        CloseGuard guard = new CloseGuard(() => closes++);
        guard.Attach(
            () => true,
            () => { saves++; return Task.FromException<bool>(new InvalidOperationException("page gone")); },
            () => Task.CompletedTask,
            () => { fails++; return Task.CompletedTask; });

        guard.Detach();

        Assert.False(guard.Closing());
        Assert.Equal((0, 0, 0), (saves, fails, closes));
    }

    // 666 AC-11: Close from the page closes at once with nothing unsaved, and saves first (then closes once) with
    // unsaved edits.
    [Fact]
    public void Close_NothingUnsaved_ClosesAtOnce()
    {
        CloseGuard guard = new CloseGuard(() => closes++);
        guard.Attach(() => false, () => Task.FromResult(true), () => Task.CompletedTask, NoFail);

        guard.Close();
        guard.Close();

        Assert.Equal(1, closes);
    }

    [Fact]
    public async Task Close_Unsaved_SavesThenClosesOnce()
    {
        TaskCompletionSource<bool> save = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int saves = 0;
        CloseGuard guard = new CloseGuard(() =>
        {
            Interlocked.Increment(ref closes);
            closed.TrySetResult();
        });
        guard.Attach(() => true, () => { saves++; return save.Task; }, () => Task.CompletedTask, NoFail);

        guard.Close();
        Assert.Equal((1, 0), (saves, Volatile.Read(ref closes)));

        save.SetResult(true);
        await closed.Task.WaitAsync(Wait);
        Assert.Equal(1, Volatile.Read(ref closes));
    }

    // 1167 AC-1, AC-6: while the question (or the red line after a save that threw) is still being shown, closing again
    // saves and reports a second time, so the close right after Cancel is never ignored.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Closing_CallbackNotCompleted_NextCloseReportsAgain(bool saveThrows)
    {
        TaskCompletionSource[] entered =
        [
            new(TaskCreationOptions.RunContinuationsAsynchronously),
            new(TaskCreationOptions.RunContinuationsAsynchronously),
        ];
        TaskCompletionSource release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int saves = 0;
        int reports = 0;
        int others = 0;
        Task Report()
        {
            entered[Interlocked.Increment(ref reports) - 1].TrySetResult();
            return release.Task;
        }

        Task Other()
        {
            Interlocked.Increment(ref others);
            return Task.CompletedTask;
        }

        CloseGuard guard = new CloseGuard(() => Interlocked.Increment(ref closes));
        guard.Attach(
            () => true,
            () =>
            {
                Interlocked.Increment(ref saves);
                return saveThrows
                    ? Task.FromException<bool>(new InvalidOperationException("page gone"))
                    : Task.FromResult(false);
            },
            saveThrows ? Other : Report,
            saveThrows ? Report : Other);
        try
        {
            Assert.True(guard.Closing());
            await entered[0].Task.WaitAsync(Wait);

            Assert.True(guard.Closing());
            await entered[1].Task.WaitAsync(Wait);

            Assert.Equal((2, 2, 0, 0), (saves, reports, others, closes));
        }
        finally
        {
            release.TrySetResult();
        }
    }

    // 1167 AC-6: while a save runs, and after it succeeded (the window's own closing event included), closing again
    // starts no second save or question, and the window closes once.
    [Fact]
    public async Task Closing_WhileSavingAndAfterSuccess_OneSaveNoQuestionClosesOnce()
    {
        TaskCompletionSource<bool> save = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<bool> cancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int saves = 0;
        int reports = 0;
        Task Report()
        {
            Interlocked.Increment(ref reports);
            return Task.CompletedTask;
        }

        CloseGuard? guard = null;
        guard = new CloseGuard(() =>
        {
            Interlocked.Increment(ref closes);
            cancelled.TrySetResult(guard!.Closing());
        });
        guard.Attach(() => true, () => { Interlocked.Increment(ref saves); return save.Task; }, Report, Report);

        Assert.True(guard.Closing());
        Assert.True(guard.Closing());
        Assert.Equal((1, 0, 0), (saves, reports, closes));
        save.SetResult(true);

        Assert.False(await cancelled.Task.WaitAsync(Wait));
        Assert.False(guard.Closing());
        Assert.Equal((1, 0, 1), (saves, reports, closes));
    }

    private static Task NoFail() => Task.CompletedTask;
}
