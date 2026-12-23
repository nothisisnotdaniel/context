namespace Context;

/// <summary>One of the desktop window's two sidebars (job 490).</summary>
internal enum SidebarSide
{
    /// <summary>The notes sidebar on the left.</summary>
    Left,

    /// <summary>The todos sidebar on the right.</summary>
    Right,
}

/// <summary>
/// The desktop sidebars' widths in CSS pixels and whether each is collapsed (job 490), stored in <c>settings.json</c>
/// as <c>"sidebars":{"left":{"width":N,"collapsed":B},"right":{…}}</c>. Every step is pure and returns a new layout;
/// widths are always kept inside their side's bounds.
/// </summary>
internal sealed record SidebarLayout(int LeftWidth, bool LeftCollapsed, int RightWidth, bool RightCollapsed)
{
    /// <summary>The narrowest left sidebar.</summary>
    public const int LeftMin = 160;

    /// <summary>The widest left sidebar.</summary>
    public const int LeftMax = 480;

    /// <summary>The left sidebar's default width.</summary>
    public const int LeftDefault = 240;

    /// <summary>The narrowest right sidebar.</summary>
    public const int RightMin = 200;

    /// <summary>The widest right sidebar.</summary>
    public const int RightMax = 520;

    /// <summary>The right sidebar's default width.</summary>
    public const int RightDefault = 280;

    /// <summary>How far one arrow key moves a sidebar's edge.</summary>
    public const int Step = 16;

    /// <summary>
    /// The narrowest the main column may get before the narrow view collapses a sidebar (job 836), in CSS pixels.
    /// </summary>
    public const int MainMin = 360;

    /// <summary>The width of the collapsed right sidebar's rail (job 836), in CSS pixels.</summary>
    public const int NarrowRail = 32;

    // The window's fixed columns around the sidebars (app.css): the 56px icon strip, each open side's 6px separator
    // and the frame's 8px right padding.
    private const int Strip = 56;
    private const int Separator = 6;
    private const int FramePadding = 8;

    /// <summary>Both sidebars open at their default widths.</summary>
    public static SidebarLayout Default { get; } = new(LeftDefault, false, RightDefault, false);

    /// <summary>The narrowest width of <paramref name="side"/>.</summary>
    public static int Min(SidebarSide side) => side == SidebarSide.Left ? LeftMin : RightMin;

    /// <summary>The widest width of <paramref name="side"/>.</summary>
    public static int Max(SidebarSide side) => side == SidebarSide.Left ? LeftMax : RightMax;

    /// <summary>True when <paramref name="width"/> is inside the bounds of <paramref name="side"/>.</summary>
    public static bool IsWidth(SidebarSide side, int width) => width >= Min(side) && width <= Max(side);

    /// <summary><paramref name="width"/> moved into the bounds of <paramref name="side"/>.</summary>
    public static int Clamp(SidebarSide side, int width) => Math.Clamp(width, Min(side), Max(side));

    /// <summary>True when both widths are inside their bounds.</summary>
    public bool IsValid => IsWidth(SidebarSide.Left, LeftWidth) && IsWidth(SidebarSide.Right, RightWidth);

    /// <summary>The width of <paramref name="side"/>.</summary>
    public int Width(SidebarSide side) => side == SidebarSide.Left ? LeftWidth : RightWidth;

    /// <summary>Whether <paramref name="side"/> is collapsed.</summary>
    public bool Collapsed(SidebarSide side) => side == SidebarSide.Left ? LeftCollapsed : RightCollapsed;

    /// <summary>This layout with <paramref name="side"/> at <paramref name="width"/>, clamped to that side's bounds.</summary>
    public SidebarLayout WithWidth(SidebarSide side, int width) => side == SidebarSide.Left
        ? this with { LeftWidth = Clamp(side, width) }
        : this with { RightWidth = Clamp(side, width) };

    /// <summary>This layout with <paramref name="side"/> collapsed or expanded.</summary>
    public SidebarLayout WithCollapsed(SidebarSide side, bool collapsed) => side == SidebarSide.Left
        ? this with { LeftCollapsed = collapsed }
        : this with { RightCollapsed = collapsed };

    /// <summary>This layout with the collapsed state of <paramref name="side"/> flipped.</summary>
    public SidebarLayout Toggled(SidebarSide side) => WithCollapsed(side, !Collapsed(side));

    /// <summary>
    /// The layout after moving the edge of <paramref name="side"/> by <paramref name="delta"/> pixels to the right
    /// (negative: to the left): the left sidebar widens and the right one narrows as its inner edge moves right.
    /// </summary>
    public SidebarLayout EdgeMoved(SidebarSide side, int delta) =>
        WithWidth(side, side == SidebarSide.Left ? Width(side) + delta : Width(side) - delta);

    /// <summary>
    /// The layout the window shows at <paramref name="viewportWidth"/> CSS pixels (job 836), for the view only: an open
    /// right side is shown collapsed when the window is narrower than both open sides (as far as saved) need with a
    /// <see cref="MainMin"/> main column, then an open left side when it is narrower than an open left side and the
    /// collapsed right rail need. Widths are kept, a saved-collapsed side is never shown open, and a width of 0 or less
    /// (none reported yet) gives this layout unchanged.
    /// </summary>
    public SidebarLayout Shown(int viewportWidth)
    {
        if (viewportWidth <= 0)
        {
            return this;
        }

        SidebarLayout shown = this;
        if (!RightCollapsed && viewportWidth < Need(!LeftCollapsed, true))
        {
            shown = shown with { RightCollapsed = true };
        }

        if (!LeftCollapsed && viewportWidth < Need(true, false))
        {
            shown = shown with { LeftCollapsed = true };
        }

        return shown;
    }

    /// <summary>
    /// The window width in CSS pixels below which the top bar takes its narrow form (job 836), whatever the saved
    /// layout: the width the default layout needs with both sides open (956), so a window with both sides saved
    /// collapsed fits its top bar from the same width as one with both open.
    /// </summary>
    public static int NarrowTopBarBelow => Default.Need(true, true);

    /// <summary>
    /// Whether the top bar takes its narrow form at <paramref name="viewportWidth"/> (job 836): the window is narrower
    /// than <see cref="NarrowTopBarBelow"/>, or <see cref="Shown"/> collapses a side this layout keeps open. A width of
    /// 0 or less (none reported yet) is never narrow.
    /// </summary>
    public bool NarrowAt(int viewportWidth) =>
        viewportWidth > 0 && (viewportWidth < NarrowTopBarBelow || Shown(viewportWidth) != this);

    // The window width this layout needs with the main column at MainMin and each side open or collapsed.
    private int Need(bool leftOpen, bool rightOpen) =>
        Strip + (leftOpen ? LeftWidth + Separator : 0) + MainMin + (rightOpen ? Separator + RightWidth : NarrowRail)
        + FramePadding;
}

/// <summary>
/// One foldable section of the left notes sidebar (job 696), stored in <c>settings.json</c> as
/// <c>"sidebarFolds":["saved-searches","pinned","recent"]</c> (the folded ones only).
/// </summary>
internal enum SidebarSection
{
    /// <summary>The saved searches; stored as <c>saved-searches</c>.</summary>
    SavedSearches,

    /// <summary>The pinned notes; stored as <c>pinned</c>.</summary>
    Pinned,

    /// <summary>The recent notes; stored as <c>recent</c>.</summary>
    Recent,
}

/// <summary>The stored ids of <see cref="SidebarSection"/> (job 696).</summary>
internal static class SidebarSections
{
    /// <summary>Every section, in sidebar order.</summary>
    public static IReadOnlyList<SidebarSection> All { get; } =
        [SidebarSection.SavedSearches, SidebarSection.Pinned, SidebarSection.Recent];

    /// <summary>The id <paramref name="section"/> is stored as.</summary>
    public static string Stored(SidebarSection section) => section switch
    {
        SidebarSection.SavedSearches => "saved-searches",
        SidebarSection.Pinned => "pinned",
        SidebarSection.Recent => "recent",
        _ => throw new ArgumentOutOfRangeException(nameof(section)),
    };

    /// <summary>The section stored as <paramref name="id"/> (exact, ordinal), or null for any other text.</summary>
    public static SidebarSection? Parse(string? id) => id switch
    {
        "saved-searches" => SidebarSection.SavedSearches,
        "pinned" => SidebarSection.Pinned,
        "recent" => SidebarSection.Recent,
        _ => null,
    };
}
