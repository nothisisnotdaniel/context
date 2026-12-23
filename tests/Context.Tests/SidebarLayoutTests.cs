namespace Context.Tests;

// 490: the pure sidebar layout steps: bounds, clamping, toggling and moving an edge.
public sealed class SidebarLayoutTests
{
    // 490 AC-1: the default layout and the bounds.
    [Fact]
    public void Default_IsBothOpenAtDefaultWidths()
    {
        Assert.Equal(new SidebarLayout(240, false, 280, false), SidebarLayout.Default);
        Assert.Equal((160, 480), (SidebarLayout.Min(SidebarSide.Left), SidebarLayout.Max(SidebarSide.Left)));
        Assert.Equal((200, 520), (SidebarLayout.Min(SidebarSide.Right), SidebarLayout.Max(SidebarSide.Right)));
        Assert.Equal(16, SidebarLayout.Step);
        Assert.True(SidebarLayout.Default.IsValid);
    }

    // 490 AC-2: a width is in bounds inclusively at both ends.
    [Theory]
    [InlineData(true, 159, false)]
    [InlineData(true, 160, true)]
    [InlineData(true, 480, true)]
    [InlineData(true, 481, false)]
    [InlineData(false, 199, false)]
    [InlineData(false, 200, true)]
    [InlineData(false, 520, true)]
    [InlineData(false, 521, false)]
    public void IsWidth_ChecksTheSidesBounds(bool left, int width, bool expected) =>
        Assert.Equal(expected, SidebarLayout.IsWidth(left ? SidebarSide.Left : SidebarSide.Right, width));

    // 490 AC-5: a width is clamped into its side's bounds.
    [Fact]
    public void WithWidth_Clamps()
    {
        Assert.Equal(160, SidebarLayout.Default.WithWidth(SidebarSide.Left, 10).LeftWidth);
        Assert.Equal(480, SidebarLayout.Default.WithWidth(SidebarSide.Left, 9000).LeftWidth);
        Assert.Equal(200, SidebarLayout.Default.WithWidth(SidebarSide.Right, -5).RightWidth);
        Assert.Equal(520, SidebarLayout.Default.WithWidth(SidebarSide.Right, 600).RightWidth);
        Assert.Equal(280, SidebarLayout.Default.WithWidth(SidebarSide.Left, 300).RightWidth);
    }

    // 490 AC-5, AC-6: moving an edge right widens the left sidebar and narrows the right one.
    [Fact]
    public void EdgeMoved_LeftWidens_RightNarrows()
    {
        Assert.Equal(256, SidebarLayout.Default.EdgeMoved(SidebarSide.Left, 16).LeftWidth);
        Assert.Equal(224, SidebarLayout.Default.EdgeMoved(SidebarSide.Left, -16).LeftWidth);
        Assert.Equal(264, SidebarLayout.Default.EdgeMoved(SidebarSide.Right, 16).RightWidth);
        Assert.Equal(296, SidebarLayout.Default.EdgeMoved(SidebarSide.Right, -16).RightWidth);
        Assert.Equal(480, SidebarLayout.Default.EdgeMoved(SidebarSide.Left, 1000).LeftWidth);
        Assert.Equal(200, SidebarLayout.Default.EdgeMoved(SidebarSide.Right, 1000).RightWidth);
    }

    // 490 AC-4: a toggle flips only its side.
    [Fact]
    public void Toggled_FlipsOneSide()
    {
        SidebarLayout left = SidebarLayout.Default.Toggled(SidebarSide.Left);
        Assert.True(left.LeftCollapsed);
        Assert.False(left.RightCollapsed);
        Assert.False(left.Toggled(SidebarSide.Left).LeftCollapsed);
        Assert.True(SidebarLayout.Default.Toggled(SidebarSide.Right).Collapsed(SidebarSide.Right));
    }

    // 836 AC-6: the default layout shows both sides from 956 on, collapses only the right from 955 to 702 and both from
    // 701 down; the widths are kept.
    [Theory]
    [InlineData(1084, false, false)]
    [InlineData(956, false, false)]
    [InlineData(955, false, true)]
    [InlineData(702, false, true)]
    [InlineData(701, true, true)]
    [InlineData(400, true, true)]
    [InlineData(1, true, true)]
    public void Shown_Default_CollapsesRightThenLeft(int width, bool left, bool right)
    {
        SidebarLayout shown = SidebarLayout.Default.Shown(width);

        Assert.Equal(new SidebarLayout(240, left, 280, right), shown);
        Assert.Equal(360, SidebarLayout.MainMin);
        Assert.Equal(32, SidebarLayout.NarrowRail);
    }

    // 836 AC-6: with the right side saved collapsed the left collapses below 702; with the left saved collapsed the
    // right collapses below 710.
    [Theory]
    [InlineData(false, true, 702, false, true)]
    [InlineData(false, true, 701, true, true)]
    [InlineData(true, false, 710, true, false)]
    [InlineData(true, false, 709, true, true)]
    [InlineData(true, true, 300, true, true)]
    [InlineData(true, true, 2000, true, true)]
    public void Shown_SavedCollapsedSide_StaysCollapsed(bool savedLeft, bool savedRight, int width, bool left, bool right)
    {
        SidebarLayout saved = new SidebarLayout(240, savedLeft, 280, savedRight);

        Assert.Equal(new SidebarLayout(240, left, 280, right), saved.Shown(width));
    }

    // 836 AC-6: the thresholds follow the saved widths (300 + 360 needs 1096 for both and 762 for the left).
    [Fact]
    public void Shown_UsesTheSavedWidths()
    {
        SidebarLayout wide = new SidebarLayout(300, false, 360, false);

        Assert.Equal(wide, wide.Shown(1096));
        Assert.Equal(wide with { RightCollapsed = true }, wide.Shown(1095));
        Assert.Equal(wide with { RightCollapsed = true }, wide.Shown(762));
        Assert.Equal(wide with { LeftCollapsed = true, RightCollapsed = true }, wide.Shown(761));
    }

    // 836 AC-6: no width reported yet (0 or less) gives the layout unchanged.
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void Shown_NoWidth_IsUnchanged(int width)
    {
        Assert.Same(SidebarLayout.Default, SidebarLayout.Default.Shown(width));
        SidebarLayout left = new SidebarLayout(200, true, 300, false);
        Assert.Equal(left, left.Shown(width));
    }

    // 836 AC-1 (round 2): the top bar is narrow below 956 whatever the saved layout, and wider too while Shown
    // collapses a side kept open; no width is never narrow.
    [Fact]
    public void NarrowAt_FollowsTheWidth_WhateverIsSaved()
    {
        Assert.Equal(956, SidebarLayout.NarrowTopBarBelow);
        SidebarLayout bothCollapsed = new SidebarLayout(240, true, 280, true);
        Assert.True(bothCollapsed.NarrowAt(400));
        Assert.True(bothCollapsed.NarrowAt(480));
        Assert.True(bothCollapsed.NarrowAt(955));
        Assert.False(bothCollapsed.NarrowAt(956));
        Assert.False(bothCollapsed.NarrowAt(0));
        Assert.False(SidebarLayout.Default.NarrowAt(956));
        Assert.True(SidebarLayout.Default.NarrowAt(955));
        SidebarLayout wide = new SidebarLayout(480, false, 520, false);
        Assert.True(wide.NarrowAt(1400));
        Assert.False(wide.NarrowAt(1436));
    }
}
