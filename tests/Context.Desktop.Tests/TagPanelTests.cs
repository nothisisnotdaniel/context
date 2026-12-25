using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;

namespace Context.Tests;

// 697 AC-7: the tag panel's bar keeps its title, then the Board and Close pills, and both still raise their callbacks.
public sealed class TagPanelTests : IDisposable
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);

    private readonly DesktopFixture data = new();

    public void Dispose() => data.Dispose();

    [Fact]
    public async Task Bar_TitleThenBoardThenClose_ButtonsRaiseTheirCallbacks()
    {
        data.WriteNote("Plan", "#launch\n");
        await data.RefreshAsync();
        List<string> boards = [];
        int closes = 0;

        IRenderedComponent<TagPanel> cut = data.Bunit.Render<TagPanel>(p => p
            .Add(c => c.Tag, "launch")
            .Add(c => c.OnBoard, EventCallback.Factory.Create<string>(this, tag => boards.Add(tag)))
            .Add(c => c.OnClose, EventCallback.Factory.Create(this, () => closes++)));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".tag-panel .note-button")), Wait);

        IElement bar = cut.Find(".tag-panel > div.panel-bar");
        Assert.Equal(
            ["H2.cut", "BUTTON.board-open", "BUTTON.close"],
            bar.Children.Select(c => c.TagName + "." + c.ClassName).ToArray());
        Assert.Equal(["Board", "Close"], bar.QuerySelectorAll("button").Select(b => b.TextContent).ToArray());
        Assert.All(bar.QuerySelectorAll("button"), b => Assert.Equal("button", b.GetAttribute("type")));
        Assert.Empty(cut.FindAll(".page-subtitle"));

        await StaleClick.ClickAsync(cut, ".panel-bar button.board-open");
        Assert.Equal(["launch"], boards);

        await StaleClick.ClickAsync(cut, ".panel-bar button.close");
        Assert.Equal(1, closes);
    }

    // 228 AC-5: a long tag's heading is cut by CSS with the full tag in its title; the buttons stay after it.
    [Fact]
    public async Task Heading_LongTag_CutWithFullTagInTitle()
    {
        string tag = new string('a', 50);
        data.WriteNote("Plan", "#" + tag + "\n");
        await data.RefreshAsync();

        IRenderedComponent<TagPanel> cut = data.Bunit.Render<TagPanel>(p => p.Add(c => c.Tag, tag));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".tag-panel .note-button")), Wait);

        IElement heading = cut.Find(".tag-panel > .panel-bar > h2");
        Assert.True(heading.ClassList.Contains("cut"));
        Assert.Equal("#" + tag, heading.GetAttribute("title"));
        Assert.Equal("Notes with #" + tag, heading.TextContent);
        Assert.Equal(
            ["board-open", "close"],
            cut.FindAll(".tag-panel > .panel-bar > button").Select(b => b.ClassName ?? string.Empty).ToArray());
    }
}
