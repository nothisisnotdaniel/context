using System.Text.RegularExpressions;

namespace Context.Tests;

public sealed class ThemeContrastCssTests
{
    private static string Css() => File.ReadAllText(Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "wwwroot", "app.css"));

    private static string Body(string selector)
    {
        Match m = Regex.Match(Css(), Regex.Escape(selector) + @"\s*\{([^}]*)\}");
        Assert.True(m.Success, selector);
        return m.Groups[1].Value;
    }

    [Fact]
    public void ContrastLine_UsesTextColour()
    {
        Assert.Matches(@"(?<![-\w])color:\s*var\(--text\)\s*;", Body(".settings-panel .theme-contrast"));
    }

    [Fact]
    public void ContrastLine_KeepsYellowBar()
    {
        Assert.Matches(@"border-left:\s*3px solid var\(--yellow\)\s*;", Body(".settings-panel .theme-contrast"));
    }

    [Fact]
    public void ContrastLine_HasYellowWarningSign()
    {
        string body = Body(".settings-panel .theme-contrast::before");
        Assert.Contains("\\26A0", body);
        Assert.Matches(@"(?<![-\w])color:\s*var\(--yellow\)\s*;", body);
    }
}
