namespace Context.Tests;

/// <summary>
/// The running app's icon in tests (job 663): records every accent it is asked to show and can throw instead; it never
/// touches the Dock, a window or a file. Each call releases <see cref="Calls"/> once, so a test awaits a call (the icon
/// is not rendered, so no render-based wait sees it).
/// </summary>
internal sealed class FakeAppIcon : IAppIcon
{
    private readonly object gate = new();
    private readonly List<string> accents = [];

    /// <summary>When set, <see cref="Show"/> throws this after recording the accent.</summary>
    public Exception? Throws { get; set; }

    /// <summary>Released once per <see cref="Show"/> call.</summary>
    public SemaphoreSlim Calls { get; } = new SemaphoreSlim(0);

    /// <summary>Every accent passed to <see cref="Show"/>, in order.</summary>
    public IReadOnlyList<string> Accents
    {
        get
        {
            lock (gate)
            {
                return [.. accents];
            }
        }
    }

    public Task Show(string accent)
    {
        lock (gate)
        {
            accents.Add(accent);
        }

        Calls.Release();
        if (Throws is not null)
        {
            throw Throws;
        }

        return Task.CompletedTask;
    }
}
