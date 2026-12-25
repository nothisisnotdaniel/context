namespace Context.Tests;

/// <summary>
/// A <see cref="TaskScheduler"/> for <see cref="DesktopState.OutlookScheduler"/> (job 949) that counts every queued
/// task and runs each on its own background thread, as a long-running task does: <see cref="Queued"/> is the number
/// of Outlook threads the state started.
/// </summary>
internal sealed class CountingTaskScheduler : TaskScheduler
{
    private int queued;

    /// <summary>How many tasks were queued so far.</summary>
    public int Queued => Volatile.Read(ref queued);

    protected override void QueueTask(Task task)
    {
        Interlocked.Increment(ref queued);
        Thread thread = new(() => TryExecuteTask(task)) { IsBackground = true };
        thread.Start();
    }

    protected override bool TryExecuteTaskInline(Task task, bool taskWasPreviouslyQueued) => false;

    protected override IEnumerable<Task> GetScheduledTasks() => [];
}
