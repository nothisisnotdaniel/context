namespace Context.Tests;

/// <summary>The status bar's Undo pause (job 1077) without a clock: every wait ends only when the test says so.</summary>
internal sealed class FakeUndoPause : IUndoPause
{
    private readonly object gate = new();
    private readonly List<TaskCompletionSource> waits = [];

    /// <summary>How many waits were started so far.</summary>
    public int Started
    {
        get
        {
            lock (gate)
            {
                return waits.Count;
            }
        }
    }

    public Task WaitAsync()
    {
        TaskCompletionSource wait = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (gate)
        {
            waits.Add(wait);
        }

        return wait.Task;
    }

    /// <summary>Ends the wait started as number <paramref name="index"/> (from 0).</summary>
    public void Elapse(int index)
    {
        TaskCompletionSource wait;
        lock (gate)
        {
            wait = waits[index];
        }

        wait.TrySetResult();
    }

    /// <summary>Ends every wait started so far.</summary>
    public void Elapse()
    {
        for (int i = 0; i < Started; i++)
        {
            Elapse(i);
        }
    }
}
