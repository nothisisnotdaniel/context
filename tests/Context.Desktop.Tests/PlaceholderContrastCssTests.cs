using System.Text.RegularExpressions;

namespace Context.Tests;

public sealed class PlaceholderContrastCssTests
{
    private static Match PlaceholderRule()
    {
        Match m = Regex.Match(ThemeContrastCssTests.Css(), @"([^{}]*::placeholder)\s*\{([^}]*)\}");
        Assert.True(m.Success, "no ::placeholder rule");
        return m;
    }

    [Theory]
    [InlineData(":root")]
    [InlineData(":root:not([data-theme=\"light\"])")]
    [InlineData(":root[data-theme=\"dark\"]")]
    [InlineData(":root[data-theme=\"cream\"]")]
    [InlineData(":root[data-theme=\"cream\"] .dialog")]
    public void Placeholder_HasContrastOnFieldBackground(string themeSelector)
    {
        // The placeholder color is var(--grey) (checked below), the field background is var(--background).
        Assert.Matches(@"(?<![-\w])color:\s*var\(--grey\)\s*;", PlaceholderRule().Groups[2].Value);
        string body = ThemeContrastCssTests.Body(themeSelector);
        double ratio = ThemeContrastCssTests.Contrast(ThemeContrastCssTests.Var(body, "--grey"), ThemeContrastCssTests.Var(body, "--background"));
        Assert.True(ratio >= 4.5, themeSelector + " " + ratio);
    }

    [Fact]
    public void Placeholder_CoversSharedFields()
    {
        string selectors = PlaceholderRule().Groups[1].Value;
        Assert.Contains("input[type=\"text\"]::placeholder", selectors);
        Assert.Contains("input[type=\"search\"]::placeholder", selectors);
        Assert.Contains("input[type=\"password\"]::placeholder", selectors);
    }

    [Fact]
    public void Placeholder_SetsOnlyColor()
    {
        string body = PlaceholderRule().Groups[2].Value;
        string[] declarations = body.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Single(declarations);
        Assert.StartsWith("color:", declarations[0]);
        Assert.DoesNotContain("--", Regex.Replace(body, @"var\(--grey\)", ""));
    }
}
