using System.Text.RegularExpressions;

namespace Context.Tests;

public sealed class PlaceholderContrastCssTests
{
    private static string Css() => File.ReadAllText(Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "wwwroot", "app.css"));

    private static string Body(string selector)
    {
        Match m = Regex.Match(Css(), Regex.Escape(selector) + @"\s*\{([^}]*)\}");
        Assert.True(m.Success, selector);
        return m.Groups[1].Value;
    }

    private static string Var(string body, string name)
    {
        Match m = Regex.Match(body, @"(?<![-\w])" + Regex.Escape(name) + @":\s*(#[0-9a-fA-F]{6})\s*;");
        Assert.True(m.Success, name);
        return m.Groups[1].Value;
    }

    private static double Luminance(string hex)
    {
        double Channel(int at)
        {
            double c = Convert.ToInt32(hex.Substring(at, 2), 16) / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(1) + 0.7152 * Channel(3) + 0.0722 * Channel(5);
    }

    private static double Contrast(string a, string b)
    {
        double x = Luminance(a), y = Luminance(b);
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    private static Match PlaceholderRule()
    {
        Match m = Regex.Match(Css(), @"([^{}]*::placeholder)\s*\{([^}]*)\}");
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
        string body = Body(themeSelector);
        double ratio = Contrast(Var(body, "--grey"), Var(body, "--background"));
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
