using System.Collections.Concurrent;

namespace Context.Tests;

/// <summary>
/// The window a show request brings back (job 518), without any native window: it records every call in order on a
/// thread-safe list, runs <see cref="Invoke"/> inline, keeps an <see cref="IsMinimized"/> flag that a test sets and
/// <see cref="Restore"/> clears, answers <see cref="Raise"/> from a queue (true when it is empty) and can throw from any
/// member.
/// </summary>
internal sealed class FakeFrontWindow : IFrontWindow
{
    private readonly ConcurrentQueue<string> calls = new ConcurrentQueue<string>();
    private readonly ConcurrentQueue<bool> raiseResults = new ConcurrentQueue<bool>();
    private volatile bool minimized;

    /// <summary>The member that throws (<c>Invoke</c>, <c>IsMinimized</c>, <c>Restore</c>, <c>Raise</c> or <c>Flash</c>), after it is recorded.</summary>
    public string? ThrowsFrom { get; set; }

    /// <summary>How many more calls of <see cref="ThrowsFrom"/> throw; below zero, every one does.</summary>
    public int ThrowCount { get; set; } = -1;

    /// <summary>Every call, in order: <c>Invoke</c>, <c>Restore</c>, <c>Raise</c>, <c>Flash</c>.</summary>
    public string[] Calls => calls.ToArray();

    public bool IsMinimized
    {
        get
        {
            ThrowIf(nameof(IsMinimized));
            return minimized;
        }
    }

    /// <summary>Sets the minimized flag, as the user minimizing the window would.</summary>
    public void Minimize() => minimized = true;

    /// <summary>Queues the answers of the next <see cref="Raise"/> calls.</summary>
    public void RaiseAnswers(params bool[] answers)
    {
        foreach (bool answer in answers)
        {
            raiseResults.Enqueue(answer);
        }
    }

    public void Invoke(Action action)
    {
        calls.Enqueue(nameof(Invoke));
        ThrowIf(nameof(Invoke));
        action();
    }

    public void Restore()
    {
        calls.Enqueue(nameof(Restore));
        ThrowIf(nameof(Restore));
        minimized = false;
    }

    public bool Raise()
    {
        calls.Enqueue(nameof(Raise));
        ThrowIf(nameof(Raise));
        return !raiseResults.TryDequeue(out bool answer) || answer;
    }

    public void Flash()
    {
        calls.Enqueue(nameof(Flash));
        ThrowIf(nameof(Flash));
    }

    private void ThrowIf(string member)
    {
        if (!string.Equals(ThrowsFrom, member, StringComparison.Ordinal) || ThrowCount == 0)
        {
            return;
        }

        if (ThrowCount > 0)
        {
            ThrowCount--;
        }

        throw new InvalidOperationException(member + " failed");
    }
}
