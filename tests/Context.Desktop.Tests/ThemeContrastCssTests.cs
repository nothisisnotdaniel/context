using System.Text.RegularExpressions;

namespace Context.Tests;

public sealed class ThemeContrastCssTests
{
    internal static string Css() => File.ReadAllText(Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "wwwroot", "app.css"));

    internal static string Body(string selector)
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

    internal static string Var(string body, string name)
    {
        Match m = Regex.Match(body, @"(?<![-\w])" + Regex.Escape(name) + @":\s*(#[0-9a-fA-F]{6})\s*;");
        Assert.True(m.Success, name);
        return m.Groups[1].Value;
    }

    internal static double Luminance(string hex)
    {
        double Channel(int at)
        {
            double c = Convert.ToInt32(hex.Substring(at, 2), 16) / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(1) + 0.7152 * Channel(3) + 0.0722 * Channel(5);
    }

    internal static double Contrast(string a, string b)
    {
        double x = Luminance(a), y = Luminance(b);
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    [Fact]
    public void OutlineLink_UsesAccentStrong()
    {
        Assert.Matches(@"(?<![-\w])color:\s*var\(--accent-strong\)\s*;", Body(".outline-item"));
    }

    [Theory]
    [InlineData(":root")]
    [InlineData(":root[data-theme=\"dark\"]")]
    [InlineData(":root[data-theme=\"cream\"] .dialog")]
    public void OutlineLink_HasContrastOnPanel(string themeSelector)
    {
        // The Cream block `.dialog` is shared with `.todos-region` (app.css); keep it so if the rule is split.
        // Light has --panel and --accent-strong in :root; Dark and Cream set both in their own block.
        string body = Body(themeSelector);
        double ratio = Contrast(Var(body, "--accent-strong"), Var(body, "--panel"));
        Assert.True(ratio >= 4.5, themeSelector + " " + ratio);
    }
}
