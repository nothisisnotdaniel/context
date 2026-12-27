using System.Text.RegularExpressions;

namespace Context.Tests;

// 228 AC-5: the selected tag's heading cuts with an ellipsis next to buttons that keep their size, and the hidden
// row-count line has its rule. 1076: the window itself never scrolls, only the panels, More actions and the
// search hits do.
public sealed class PanelBarCssTests
{
    // The declarations of the rule whose selector list ends with selector at the start of a line.
    private static string Block(string css, string selector)
    {
        Match match = Regex.Match(css, "(?m)^" + Regex.Escape(selector) + @"\s*\{([^}]*)\}");
        Assert.True(match.Success, selector + " not found");
        return match.Groups[1].Value;
    }

    // With LF line endings on every checkout, so a selector list over two lines is found.
    private static string Css() =>
        File.ReadAllText(Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "wwwroot", "app.css")).ReplaceLineEndings("\n");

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

    [Fact]
    public void Window_NeverScrollsOrBounces()
    {
        string css = Css();
        string block = Block(css, "html,\nbody");
        Assert.Contains("overflow: hidden;", block, StringComparison.Ordinal);
        Assert.Contains("overscroll-behavior: none;", block, StringComparison.Ordinal);

        foreach ((string selector, string property, string value) in Declarations(css))
        {
            if (!Regex.IsMatch(Subject(selector), @"^(html|body|app|:root)(?![\w-])"))
            {
                continue;
            }

            if (property.StartsWith("overflow", StringComparison.Ordinal))
            {
                Assert.True(value == "hidden", selector + " sets " + property + ": " + value);
            }

            if (property.StartsWith("overscroll-behavior", StringComparison.Ordinal))
            {
                Assert.True(value == "none", selector + " sets " + property + ": " + value);
            }
        }
    }

    [Fact]
    public void CurrentRegion_IsPositionedWithoutZIndexAndScrolls()
    {
        Assert.Equal("relative", Value(".current-region", "position"));
        Assert.Null(Value(".current-region", "z-index"));
        Assert.Equal("auto", Value(".current-region", "overflow-y"));
        Assert.Equal("var(--editor-bar-height)", Value(".current-region", "scroll-padding-top"));
    }

    [Fact]
    public void NoteEditor_IsPositionedWithoutZIndexOrOverflow()
    {
        Assert.Equal("relative", Value(".note-editor", "position"));
        Assert.Null(Value(".note-editor", "z-index"));
        Assert.DoesNotContain(Declarations(Css()), rule => rule.Selector == ".note-editor"
            && rule.Property.StartsWith("overflow", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(".current-region")]
    [InlineData(".notes-region")]
    [InlineData(".todos-region")]
    [InlineData(".activity-strip")]
    [InlineData(".status-bar.recovery")]
    public void Panels_KeepScrolling(string panel)
    {
        Assert.Equal("auto", Value(panel, "overflow-y"));
        Assert.DoesNotContain(Declarations(Css()), rule => rule.Property.StartsWith("overscroll-behavior", StringComparison.Ordinal)
            && Regex.IsMatch(Subject(rule.Selector), Regex.Escape(panel) + @"(?![\w-])"));
    }

    // AC-9: More actions ends above the status bar in the smallest window and scrolls by itself, since the window can't.
    [Fact]
    public void PageMenu_FitsTheWindowAndScrolls()
    {
        Assert.Equal("border-box", Value(".page-menu", "box-sizing"));
        Assert.Equal("auto", Value(".page-menu", "overflow-y"));
        Assert.Equal("calc(100vh - 84px - var(--status-bar-height))", Value(".page-menu", "max-height"));
    }

    // AC-10: the search popover's hits leave room for the top bar, the count, the "more" line and the status bar.
    [Fact]
    public void SearchHits_LeaveRoomForTheStatusBar()
    {
        Assert.Equal("auto", Value("ul.search-pop-hits", "overflow-y"));
        Assert.Equal("calc(100vh - 200px)", Value("ul.search-pop-hits", "max-height"));
    }

    // The value the last rule with exactly this selector gives the property, or null when none sets it.
    private static string? Value(string selector, string property)
    {
        string? value = null;
        foreach ((string Selector, string Property, string Value) rule in Declarations(Css()))
        {
            if (rule.Selector == selector && rule.Property == property)
            {
                value = rule.Value;
            }
        }

        return value;
    }

    // The element a selector styles: its part after the last combinator.
    private static string Subject(string selector) => Regex.Split(selector, @"[\s>+~]+")[^1];

    // Every declaration of every rule, one entry per selector of its list, rules inside @media included.
    private static List<(string Selector, string Property, string Value)> Declarations(string css)
    {
        List<(string Selector, string Property, string Value)> found = [];
        string plain = Regex.Replace(css, @"/\*.*?\*/", "", RegexOptions.Singleline);
        foreach (Match rule in Regex.Matches(plain, @"([^{};]+)\{([^{}]*)\}"))
        {
            foreach (string selector in rule.Groups[1].Value.Split(','))
            {
                foreach (string declaration in rule.Groups[2].Value.Split(';'))
                {
                    int colon = declaration.IndexOf(':', StringComparison.Ordinal);
                    if (colon > 0)
                    {
                        found.Add((selector.Trim(), declaration[..colon].Trim(), declaration[(colon + 1)..].Trim()));
                    }
                }
            }
        }

        return found;
    }
}
