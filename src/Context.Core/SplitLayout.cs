namespace Context;

/// <summary>
/// The saved desktop layout. A split view (job 806) has a left and a right pane, each with its note, its pages (job 1156)
/// or both, and the left pane's width in percent of the note area. Without a split it is the pages of the one pane, as a
/// note alone is not saved. In <c>settings.json</c> it is
/// <c>"split":{"left":"&lt;name&gt;","right":"&lt;name&gt;","divider":N,"leftPages":[…],"rightPages":[…]}</c>, where a pane
/// leaves out what it doesn't have, or <c>"split":{"pages":[…]}</c>. The divider is always kept inside <see cref="Min"/> to
/// <see cref="Max"/>.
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

    /// <summary>A split of two notes, with the divider clamped to its bounds.</summary>
    public SplitLayout(string left, string right, int divider)
        : this(left ?? throw new ArgumentNullException(nameof(left)), [], right ?? throw new ArgumentNullException(nameof(right)), [], divider)
    {
    }

    /// <summary>A split of two panes, each with a note (or null) and pages, with the divider clamped to its bounds.</summary>
    public SplitLayout(string? left, IReadOnlyList<SplitPage> leftPages, string? right, IReadOnlyList<SplitPage> rightPages, int divider)
        : this(true, left, leftPages, right, rightPages, divider)
    {
    }

    private SplitLayout(bool isSplit, string? left, IReadOnlyList<SplitPage> leftPages, string? right, IReadOnlyList<SplitPage> rightPages, int divider)
    {
        IsSplit = isSplit;
        Left = left;
        LeftPages = leftPages;
        Right = right;
        RightPages = rightPages;
        Divider = Clamp(divider);
    }

    /// <summary>The pages of the only pane, without a split.</summary>
    public static SplitLayout Alone(IReadOnlyList<SplitPage> pages) => new(false, null, pages, null, [], Default);

    /// <summary>False when it is the pages of the only pane (<see cref="LeftPages"/>).</summary>
    public bool IsSplit { get; }

    /// <summary>The note in the left pane, also one a page covers; null for none.</summary>
    public string? Left { get; }

    /// <summary>The pages in the left pane, or in the only one.</summary>
    public IReadOnlyList<SplitPage> LeftPages { get; }

    /// <summary>The note in the right pane, also one a page covers; null for none.</summary>
    public string? Right { get; }

    /// <summary>The pages in the right pane.</summary>
    public IReadOnlyList<SplitPage> RightPages { get; }

    /// <summary>The left pane's width in percent of the note area, within <see cref="Min"/> to <see cref="Max"/>.</summary>
    public int Divider { get; }

    /// <summary>True when <paramref name="divider"/> is inside the bounds.</summary>
    public static bool IsDivider(int divider) => divider >= Min && divider <= Max;

    /// <summary><paramref name="divider"/> moved into the bounds.</summary>
    public static int Clamp(int divider) => Math.Clamp(divider, Min, Max);

    /// <summary>This split with the divider at <paramref name="divider"/>, clamped to the bounds.</summary>
    public SplitLayout WithDivider(int divider) => new(IsSplit, Left, LeftPages, Right, RightPages, divider);

    /// <summary>Equal in every value, the pages one by one.</summary>
    public bool Equals(SplitLayout? other) =>
        other is not null && IsSplit == other.IsSplit && Divider == other.Divider
        && string.Equals(Left, other.Left, StringComparison.Ordinal) && string.Equals(Right, other.Right, StringComparison.Ordinal)
        && LeftPages.SequenceEqual(other.LeftPages) && RightPages.SequenceEqual(other.RightPages);

    public override int GetHashCode() => HashCode.Combine(IsSplit, Left, Right, Divider, LeftPages.Count, RightPages.Count);

    /// <summary>The type name only, so no note name or subject ends up in a log by accident.</summary>
    public override string ToString() => nameof(SplitLayout);
}
