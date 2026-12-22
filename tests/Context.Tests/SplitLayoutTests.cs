namespace Context.Tests;

// Job 806 AC-16: the split view's layout record.
public sealed class SplitLayoutTests
{
    [Theory]
    [InlineData(50, 50)]
    [InlineData(20, 20)]
    [InlineData(80, 80)]
    [InlineData(19, 20)]
    [InlineData(81, 80)]
    [InlineData(int.MinValue, 20)]
    [InlineData(int.MaxValue, 80)]
    public void Divider_IsClamped(int divider, int expected)
    {
        Assert.Equal(expected, new SplitLayout("A", "B", divider).Divider);
        Assert.Equal(expected, new SplitLayout("A", "B", 50).WithDivider(divider).Divider);
        Assert.Equal(expected, SplitLayout.Clamp(divider));
        Assert.Equal(divider == expected, SplitLayout.IsDivider(divider));
    }

    [Fact]
    public void Constants_AndEquality()
    {
        Assert.Equal((50, 20, 80, 5), (SplitLayout.Default, SplitLayout.Min, SplitLayout.Max, SplitLayout.Step));
        Assert.Equal(new SplitLayout("A", "B", 40), new SplitLayout("A", "B", 40));
        Assert.NotEqual(new SplitLayout("A", "B", 40), new SplitLayout("B", "A", 40));
        Assert.NotEqual(new SplitLayout("A", "B", 40), new SplitLayout("A", "B", 45));
        SplitLayout layout = new SplitLayout("Left", "Right", 30);
        Assert.Equal(("Left", "Right", 30), (layout.Left, layout.Right, layout.Divider));
    }

    [Fact]
    public void NullName_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => new SplitLayout(null!, "B", 50));
        Assert.Throws<ArgumentNullException>(() => new SplitLayout("A", null!, 50));
    }
}
