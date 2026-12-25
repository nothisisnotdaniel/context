using System.Text.RegularExpressions;

namespace Context.Tests;

// 228 AC-5: the selected tag's heading cuts with an ellipsis next to buttons that keep their size, and the hidden
// row-count line has its rule.
public sealed class PanelBarCssTests
{
    // The declarations of the rule whose selector list ends with selector at the start of a line.
    private static string Block(string css, string selector)
    {
        Match match = Regex.Match(css, "(?m)^" + Regex.Escape(selector) + @"\s*\{([^}]*)\}");
        Assert.True(match.Success, selector + " not found");
        return match.Groups[1].Value;
    }

    private static string Css() =>
        File.ReadAllText(Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "wwwroot", "app.css"));

    [Fact]
    public void Cut_HidesOverflowWithAnEllipsisOnOneLine()
    {
        string block = Block(Css(), ".cut");
        Assert.Contains("overflow: hidden;", block, StringComparison.Ordinal);
        Assert.Contains("text-overflow: ellipsis;", block, StringComparison.Ordinal);
        Assert.Contains("white-space: nowrap;", block, StringComparison.Ordinal);
    }

    [Fact]
    public void PanelBar_HeadingShrinks_ButtonsKeepTheirSize()
    {
        string css = Css();
        Assert.Contains("min-width: 0;", Block(css, ".panel-bar h2"), StringComparison.Ordinal);
        Assert.Contains("flex: none;", Block(css, ".panel-bar > button"), StringComparison.Ordinal);
        Assert.Contains("flex: none;", Block(css, ".panel-bar .close"), StringComparison.Ordinal);
    }

    [Fact]
    public void VisuallyHidden_IsOnePixelClippedAndOutOfFlow()
    {
        string block = Block(Css(), ".visually-hidden");
        Assert.Contains("position: absolute;", block, StringComparison.Ordinal);
        Assert.Contains("width: 1px;", block, StringComparison.Ordinal);
        Assert.Contains("height: 1px;", block, StringComparison.Ordinal);
        Assert.Contains("overflow: hidden;", block, StringComparison.Ordinal);
        Assert.Contains("white-space: nowrap;", block, StringComparison.Ordinal);
        Assert.Contains("clip:", block, StringComparison.Ordinal);
    }
}
