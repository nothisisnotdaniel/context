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

    // Job 1156: a layout with pages is equal by value, page by page, and names no note or subject as text.
    [Fact]
    public void Pages_EqualByValue_NoTextInToString()
    {
        SplitLayout one = new SplitLayout("Secret", [SplitPage.Of("board", "work")!], null, [SplitPage.Of("people")!], 40);

        Assert.Equal(one, new SplitLayout("Secret", [SplitPage.Of("board", "work")!], null, [SplitPage.Of("people")!], 40));
        Assert.Equal(one.GetHashCode(), new SplitLayout("Secret", [SplitPage.Of("board", "work")!], null, [SplitPage.Of("people")!], 40).GetHashCode());
        Assert.NotEqual(one, new SplitLayout("Secret", [SplitPage.Of("board", "home")!], null, [SplitPage.Of("people")!], 40));
        Assert.NotEqual(one, new SplitLayout("Secret", [], null, [SplitPage.Of("people")!], 40));
        Assert.NotEqual(SplitLayout.Alone([SplitPage.Of("people")!]), new SplitLayout(null, [SplitPage.Of("people")!], null, [], 50));
        Assert.False(SplitLayout.Alone([SplitPage.Of("people")!]).IsSplit);
        Assert.Equal(one.LeftPages, one.WithDivider(60).LeftPages);
        Assert.Equal(("SplitLayout", "SplitPage"), (one.ToString(), one.LeftPages[0].ToString()));
    }

    // Job 1156 AC-7: only a known word gives a page, in its exact case; only the pages of one subject keep one.
    [Fact]
    public void Page_Of_ChecksWordAndSubject()
    {
        Assert.Null(SplitPage.Of(null));
        Assert.Null(SplitPage.Of(""));
        Assert.Null(SplitPage.Of("People"));
        Assert.Null(SplitPage.Of("find"));
        Assert.Null(SplitPage.Of("tag"));
        Assert.Null(SplitPage.Of("appointment", "Sync"));
        Assert.Null(SplitPage.Of("search", "typed")!.Subject);
        Assert.Null(SplitPage.Of("question", "Question 9"));
        Assert.Equal("ab12-9", SplitPage.Of("question", "ab12-9")!.Subject);
    }

    // Job 1156 AC-5, AC-7: a pane holds one page and its panels, in one order; the Journal hides the panels and the Tags
    // page the tag.
    [Theory]
    [InlineData("similar,review,people,todos", "people,review,similar")]
    [InlineData("journal,review,similar", "journal")]
    [InlineData("tags,tag,review", "tags,review")]
    [InlineData("similar,tag,review,board", "board,review,tag,similar")]
    [InlineData("", "")]
    public void Page_InPane(string words, string expected)
    {
        IEnumerable<SplitPage> pages = words.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(w => SplitPage.Of(w, "work")!);

        IReadOnlyList<SplitPage> kept = SplitPage.InPane(pages);

        Assert.Equal(expected, string.Join(',', kept.Select(p => p.Word)));
        Assert.True(kept.Count <= SplitPage.MaxInPane);
    }
}
