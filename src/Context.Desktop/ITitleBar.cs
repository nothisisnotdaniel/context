namespace Context;

/// <summary>
/// Job 583: the window's own title bar. On Windows (<c>WindowsTitleBar</c>) the page's <c>.top-bar</c> takes the place
/// of the system title bar: the system keeps its caption buttons, and the page reports where its empty parts are, which
/// become the window's drag strips. Everywhere else, and whenever that setup failed, it is <see cref="NoTitleBar"/>.
/// </summary>
internal interface ITitleBar
{
    /// <summary>True when the page draws the title bar; read by Main after its first render.</summary>
    public bool Active { get; }

    /// <summary>
    /// The width the system's caption buttons take at the right edge, in DIPs (CSS pixels); 0 when inactive.
    /// </summary>
    public double RightInset { get; }

    /// <summary>
    /// The height of the system's caption buttons, in DIPs (CSS pixels): the frame strip the page keeps free above the
    /// right column so the buttons sit on the window frame; 0 when inactive.
    /// </summary>
    public double CaptionHeight { get; }

    /// <summary>Sets the drag strips and caption button colours of <paramref name="plan"/>; never throws.</summary>
    public void Apply(CaptionPlan plan);
}

/// <summary>
/// No title bar of the page's own (macOS, other systems, or a failed Windows setup): the system draws it.
/// </summary>
internal sealed class NoTitleBar : ITitleBar
{
    public bool Active => false;

    public double RightInset => 0;

    public double CaptionHeight => 0;

    public void Apply(CaptionPlan plan)
    {
        // The system title bar stays; nothing to set.
    }
}
