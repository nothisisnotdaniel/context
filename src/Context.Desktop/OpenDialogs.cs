namespace Context;

/// <summary>
/// How many dialogs are open in the window (job 1150). Each dialog component counts itself from its start until it is
/// disposed, whoever shows it, so Back and Forward can't take a page away from under one.
/// </summary>
internal sealed class OpenDialogs
{
    private int count;

    /// <summary>Whether at least one dialog is open.</summary>
    public bool Any => Volatile.Read(ref count) > 0;

    /// <summary>Counts one dialog until the result is disposed; disposing it twice counts once.</summary>
    public IDisposable Open()
    {
        Interlocked.Increment(ref count);
        return new Opened(this);
    }

    private sealed class Opened : IDisposable
    {
        private OpenDialogs? dialogs;

        public Opened(OpenDialogs dialogs)
        {
            this.dialogs = dialogs;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref dialogs, null) is { } open)
            {
                Interlocked.Decrement(ref open.count);
            }
        }
    }
}
