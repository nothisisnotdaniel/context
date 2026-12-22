namespace Context;

/// <summary>
/// The desktop split view (job 806): the note in the left pane, the note in the right pane and the left pane's width
/// in percent of the note area, stored in <c>settings.json</c> as
/// <c>"split":{"left":"&lt;name&gt;","right":"&lt;name&gt;","divider":N}</c>. The divider is always kept inside
/// <see cref="Min"/> to <see cref="Max"/>.
/// </summary>
internal sealed record SplitLayout
{
    /// <summary>The divider of a new split: both panes equal.</summary>
    public const int Default = 50;

    /// <summary>The narrowest left pane, in percent.</summary>
    public const int Min = 20;

    /// <summary>The widest left pane, in percent.</summary>
    public const int Max = 80;

    /// <summary>How far one arrow key moves the divider.</summary>
    public const int Step = 5;

    /// <summary>A split of <paramref name="left"/> and <paramref name="right"/> with the divider clamped to its bounds.</summary>
    public SplitLayout(string left, string right, int divider)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        Left = left;
        Right = right;
        Divider = Clamp(divider);
    }

    /// <summary>The note in the left pane.</summary>
    public string Left { get; }

    /// <summary>The note in the right pane.</summary>
    public string Right { get; }

    /// <summary>The left pane's width in percent of the note area, within <see cref="Min"/> to <see cref="Max"/>.</summary>
    public int Divider { get; }

    /// <summary>True when <paramref name="divider"/> is inside the bounds.</summary>
    public static bool IsDivider(int divider) => divider >= Min && divider <= Max;

    /// <summary><paramref name="divider"/> moved into the bounds.</summary>
    public static int Clamp(int divider) => Math.Clamp(divider, Min, Max);

    /// <summary>This split with the divider at <paramref name="divider"/>, clamped to the bounds.</summary>
    public SplitLayout WithDivider(int divider) => new(Left, Right, divider);
}
