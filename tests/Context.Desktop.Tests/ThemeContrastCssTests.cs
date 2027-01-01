using System.Globalization;
using System.Text.RegularExpressions;

namespace Context.Tests;

public sealed class ThemeContrastCssTests
{
    internal static string Css() => File.ReadAllText(Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "wwwroot", "app.css")).ReplaceLineEndings("\n");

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

    // 1169 AC-3: the outline is a --panel box on the sidebar's --background card, its title is --grey.
    [Fact]
    public void Outline_PanelBoxOnBackgroundCard_GreyTitle()
    {
        Assert.Matches(@"(?<![-\w])background:\s*var\(--panel\)\s*;", Body(".todos-region .outline-panel"));
        Assert.Matches(@"(?<![-\w])color:\s*var\(--grey\)\s*;", Body(".todos-region .outline-panel h3"));
        Assert.Matches(@"(?<![-\w])background:\s*var\(--background\)\s*;", Body("\n.current-region,\n.todos-region"));
    }

    // 798, 1169 AC-3: in every built-in theme the outline's box differs from the card it sits on, and its title and
    // links have enough contrast on it.
    [Theory]
    [InlineData(":root")]
    [InlineData(":root:not([data-theme=\"light\"])")]
    [InlineData(":root[data-theme=\"dark\"]")]
    [InlineData(":root[data-theme=\"cream\"] .dialog")]
    public void Outline_HasOwnBackgroundAndContrast(string themeSelector)
    {
        // The Cream block `.dialog` is shared with `.todos-region` (app.css); keep it so if the rule is split.
        // Light has every colour in :root; Dark (chosen or the system's) and Cream set all four in their own block.
        string body = Body(themeSelector);
        AssertOutlineReadable(
            themeSelector, Var(body, "--background"), Var(body, "--panel"), Var(body, "--grey"), Var(body, "--accent-strong"));
    }

    // 1169 AC-3: the same for each preset theme, with its card colours merged over those of its base.
    [Fact]
    public void Outline_Presets_HaveOwnBackgroundAndContrast()
    {
        Assert.Contains(ThemePresets.All, p => p.Slug == ThemePresets.DimCream);
        Assert.All(ThemePresets.All, preset =>
        {
            Assert.Equal(AppTheme.Cream, preset.Base);
            IReadOnlyDictionary<string, string> card =
                ThemeColours.Merged(preset.CardColours, ThemeColours.BuiltIn(preset.Base, card: true));
            AssertOutlineReadable(preset.Name, card["background"], card["panel"], card["grey"], card["accent-strong"]);
        });
    }

    // 1172 AC-3: removed words are crossed out, added ones underlined, in the colour of their line.
    [Fact]
    public void DiffWords_DifferByDecoration_InTheLinesColour()
    {
        Assert.Matches(@"(?<![-\w])text-decoration:\s*line-through\s*;", Body(".history-panel del.diff-word"));
        Assert.Matches(@"(?<![-\w])text-decoration:\s*underline\s*;", Body(".history-panel ins.diff-word"));
        Assert.Matches(@"(?<![-\w])color:\s*inherit\s*;", Body(".history-panel .diff-word"));
        Assert.Matches(@"(?<![-\w])color:\s*var\(--red\)\s*;", Body("\n.red,\n.overdue"));
        Assert.Matches(@"(?<![-\w])color:\s*var\(--accent-strong\)\s*;", Body("\n.accent,\n.today"));
    }

    // 1172 AC-3: the red and the accent text on their own tint have 4.5:1 in every built-in theme. Light, both Dark
    // blocks and the Cream card set all three colours in their own block.
    [Theory]
    [InlineData(":root")]
    [InlineData(":root:not([data-theme=\"light\"])")]
    [InlineData(":root[data-theme=\"dark\"]")]
    [InlineData(":root[data-theme=\"cream\"] .dialog")]
    public void DiffWords_AreReadable(string themeSelector)
    {
        // The Cream block `.dialog` is shared with `.current-region`, where the History panel is.
        string body = Body(themeSelector);
        AssertDiffWordsReadable(themeSelector, Var(body, "--background"), Var(body, "--red"), Var(body, "--accent-strong"));
    }

    // 1172 AC-3: the same for each preset theme, with its card colours merged over those of its base.
    [Fact]
    public void DiffWords_Presets_AreReadable()
    {
        Assert.Contains(ThemePresets.All, p => p.Slug == ThemePresets.DimCream);
        Assert.All(ThemePresets.All, preset =>
        {
            IReadOnlyDictionary<string, string> card =
                ThemeColours.Merged(preset.CardColours, ThemeColours.BuiltIn(preset.Base, card: true));
            AssertDiffWordsReadable(preset.Name, card["background"], card["red"], card["accent-strong"]);
        });
    }

    // 1172 AC-4, AC-10: lines wrap in the History panel only; the clean-up dialog's lines keep the shared rule.
    [Fact]
    public void DiffLines_WrapInTheHistoryPanelOnly()
    {
        string panel = Body(".history-panel .diff-line");
        Assert.Matches(@"(?<![-\w])white-space:\s*pre-wrap\s*;", panel);
        Assert.Matches(@"(?<![-\w])overflow-wrap:\s*anywhere\s*;", panel);
        Assert.Matches(@"(?<![-\w])padding-left:\s*2ch\s*;", panel);
        Assert.Matches(@"(?<![-\w])text-indent:\s*-2ch\s*;", panel);
        Assert.Matches(@"(?<![-\w])white-space:\s*pre\s*;", Body("\n.diff-line"));
    }

    private static void AssertDiffWordsReadable(string theme, string background, string removed, string added)
    {
        Match tint = Regex.Match(
            Body(".history-panel .diff-word"),
            @"(?<![-\w])background:\s*color-mix\(in srgb, currentColor (\d+)%, transparent\)\s*;");
        Assert.True(tint.Success, "no tint");
        double share = int.Parse(tint.Groups[1].Value, CultureInfo.InvariantCulture) / 100.0;
        double removedRatio = Contrast(removed, Mix(removed, background, share));
        Assert.True(removedRatio >= 4.5, theme + " removed " + removedRatio);
        double addedRatio = Contrast(added, Mix(added, background, share));
        Assert.True(addedRatio >= 4.5, theme + " added " + addedRatio);
    }

    // The colour a share of one colour gives over another, as the browser blends it.
    private static string Mix(string colour, string over, double share)
    {
        string Channel(int at)
        {
            double mixed = (Convert.ToInt32(colour.Substring(at, 2), 16) * share)
                + (Convert.ToInt32(over.Substring(at, 2), 16) * (1 - share));
            return ((int)Math.Round(mixed)).ToString("x2", CultureInfo.InvariantCulture);
        }

        return "#" + Channel(1) + Channel(3) + Channel(5);
    }

    // 1171 AC-5: the calendar's markers take the day's own text colour, which reaches 3:1 on every state of a day, in the
    // top bar's and the sidebar's colours of every built-in theme and preset; the two differ in shape.
    [Fact]
    public void CalendarMarkers_UseTheDaysColour_Readable_DifferInShape()
    {
        Assert.Contains("background: currentColor;", Body(".day-pick .appointment-mark"), StringComparison.Ordinal);
        // A contrast theme drops backgrounds; it paints the transparent outline, inside the mark.
        Assert.Contains("outline: 1px solid transparent;", Body(".day-pick .appointment-mark"), StringComparison.Ordinal);
        Assert.Contains("outline-offset: -1px;", Body(".day-pick .appointment-mark"), StringComparison.Ordinal);
        Assert.DoesNotMatch(@"(?<![-\w])(color|background|opacity):", MarkShape(".day-pick .note-mark"));
        Assert.DoesNotMatch(@"(?<![-\w])(color|background|opacity):", MarkShape(".day-pick .appointment-mark"));
        Assert.Matches(@"border-radius: 50%;[^}]*height: 4px;[^}]*width: 4px;", MarkShape(".day-pick .note-mark"));
        string bar = MarkShape(".day-pick .appointment-mark");
        Assert.Matches(@"height: 2px;[^}]*width: 8px;", bar);
        Assert.DoesNotContain("border-radius", bar, StringComparison.Ordinal);
        Assert.Contains("color: var(--text);", Body(".day-pick .day"), StringComparison.Ordinal);
        Assert.Contains("color: var(--grey);", Body(".day-pick .day.outside"), StringComparison.Ordinal);
        Assert.Contains("color: var(--on-accent);", Body(".day-pick .day.selected"), StringComparison.Ordinal);

        foreach (bool card in new[] { false, true })
        {
            foreach (AppTheme theme in Enum.GetValues<AppTheme>())
            {
                AssertMarkersReadable($"{theme}, card {card}", ThemeColours.BuiltIn(theme, card));
            }

            foreach (CustomTheme preset in ThemePresets.All)
            {
                AssertMarkersReadable(
                    $"{preset.Name}, card {card}",
                    ThemeColours.Merged(card ? preset.CardColours : preset.Colours, ThemeColours.BuiltIn(preset.Base, card)));
            }
        }
    }

    // The marker's own rule, after the one both share.
    private static string MarkShape(string selector)
    {
        Match own = Regex.Match(Css(), @"\}\s*" + Regex.Escape(selector) + @" \{([^}]*)\}");
        Assert.True(own.Success, selector);
        return own.Groups[1].Value;
    }

    private static void AssertMarkersReadable(string theme, IReadOnlyDictionary<string, string> colours)
    {
        foreach ((string mark, string day) in new[]
        {
            ("text", "panel"), ("text", "background"), ("grey", "panel"), ("grey", "background"), ("on-accent", "accent-strong"),
        })
        {
            double ratio = Contrast(colours[mark], colours[day]);
            Assert.True(ratio >= 3, $"{theme}: {mark} on {day} is {ratio:0.00}:1");
        }
    }

    private static void AssertOutlineReadable(string theme, string background, string panel, string title, string link)
    {
        Assert.False(string.Equals(background, panel, StringComparison.OrdinalIgnoreCase), theme + ": no tint");
        double titleRatio = Contrast(title, panel);
        Assert.True(titleRatio >= 4.5, theme + " title " + titleRatio);
        double linkRatio = Contrast(link, panel);
        Assert.True(linkRatio >= 4.5, theme + " link " + linkRatio);
    }
}
