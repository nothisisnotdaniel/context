namespace Context.Tests;

/// <summary>
/// The window's own title bar without a window (job 583): <see cref="Active"/> and <see cref="RightInset"/> are set by
/// the test (inactive by default, as on macOS), and every plan Main applies is recorded and releases
/// <see cref="Applied"/> once.
/// </summary>
internal sealed class FakeTitleBar : ITitleBar
{
    private readonly object gate = new();
    private readonly List<CaptionPlan> plans = [];

    public bool Active { get; set; }

    public double RightInset { get; set; }

    public double CaptionHeight { get; set; }

    /// <summary>Released once per <see cref="Apply"/> call, so a test awaits it off the renderer.</summary>
    public SemaphoreSlim Applied { get; } = new SemaphoreSlim(0);

    /// <summary>The plans applied so far, in order.</summary>
    public IReadOnlyList<CaptionPlan> Plans
    {
        get
        {
            lock (gate)
            {
                return [.. plans];
            }
        }
    }

    public void Apply(CaptionPlan plan)
    {
        lock (gate)
        {
            plans.Add(plan);
        }

        Applied.Release();
    }
}
