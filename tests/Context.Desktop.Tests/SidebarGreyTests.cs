using System.Globalization;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using Bunit;

namespace Context.Tests;

// 718 (story #721): job 707's book pattern behind the left sidebar is gone, its sidebar grey stays, and nothing in the
// left sidebar's CSS can make it scroll when its content fits.
public sealed class SidebarGreyTests : IDisposable
{
    // Opening a note runs DesktopState.ReadForEdit and the note area's panels behind Task.Run.
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private static readonly string[] PatternNames = ["sidebar-pattern", "SidebarPattern", "sidebar-book-tile"];

    private readonly DesktopFixture data = new();

    public void Dispose() => data.Dispose();

    private static string DesktopFile(params string[] parts)
    {
        List<string> all = [RepoFiles.Root(), RepoFiles.DesktopFolder];
        all.AddRange(parts);
        return Path.Combine(all.ToArray());
    }

    private static string AppCss() =>
        File.ReadAllText(DesktopFile("wwwroot", "app.css")).Replace("\r\n", "\n", StringComparison.Ordinal);

    // The body of the one top-level rule whose selector list is exactly selector.
    private static string Rule(string css, string selector)
    {
        MatchCollection matches = Regex.Matches(css, @"(?m)^" + Regex.Escape(selector) + @"\s*\{([^}]*)\}");
        Assert.Single(matches);
        return matches[0].Groups[1].Value;
    }

    // AC-1: with a note open and the page's own loads rendered, the left sidebar holds no pattern, only its panels.
    [Fact]
    public async Task Main_RendersNoPattern()
    {
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        int mounts = js.Calls("ContextEditor.mount").Count;
        await NoteOpener.OpenAsync(cut, "Plan");
        cut.WaitForAssertion(() => Assert.Equal(mounts + 1, js.Calls("ContextEditor.mount").Count), Wait);
        cut.WaitForAssertion(() => Assert.True(cut.FindComponent<NoteEditor>().Instance.IsReady), Wait);
        cut.WaitForAssertion(
            () =>
            {
                IReadOnlyList<IElement> links = cut.FindAll(".links-panel");
                Assert.NotEmpty(links);
                Assert.All(links, p => Assert.DoesNotContain("Loading…", p.TextContent, StringComparison.Ordinal));
            },
            Wait);

        IElement panels = cut.Find("#left-sidebar > div.sidebar-panels");
        Assert.False(panels.HasAttribute("hidden"));
        Assert.Empty(cut.FindAll("svg.sidebar-pattern"));
        Assert.Empty(cut.FindAll("#sidebar-book-tile"));
        Assert.Empty(cut.FindAll("#left-sidebar > div.sidebar-panels > svg"));
        Assert.NotNull(panels.FirstElementChild);
        Assert.NotEmpty(cut.FindComponents<NotesPanel>());
    }

    // AC-2: the component is gone and no desktop source, style or doc names the pattern.
    [Fact]
    public void Source_NoPatternLeft()
    {
        Assert.False(File.Exists(DesktopFile("SidebarPattern.razor")));
        string root = DesktopFile();
        string[] kinds = [".razor", ".cs", ".css", ".html", ".md", ".csproj"];
        List<string> files = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Where(f => kinds.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
            .Where(f =>
            {
                string relative = Path.GetRelativePath(root, f).Replace('\\', '/');
                return !relative.StartsWith("bin/", StringComparison.Ordinal)
                    && !relative.StartsWith("obj/", StringComparison.Ordinal)
                    && !relative.Contains("node_modules/", StringComparison.Ordinal);
            })
            .ToList();
        Assert.NotEmpty(files);
        foreach (string file in files)
        {
            string text = File.ReadAllText(file);
            foreach (string name in PatternNames)
            {
                Assert.False(
                    text.Contains(name, StringComparison.OrdinalIgnoreCase),
                    $"{Path.GetRelativePath(root, file)} names {name}");
            }
        }
    }

    // AC-3: the two reference pictures are gone from Assets.
    [Theory]
    [InlineData("sidebar-pattern-light.jpg")]
    [InlineData("sidebar-pattern-dark.jpg")]
    public void Assets_NoPatternReferences(string file)
    {
        Assert.False(File.Exists(DesktopFile("Assets", file)), file);
    }

    private static int GreyMix(string css)
    {
        Match m = Regex.Match(
            Rule(css, ".notes-region"), @"--sidebar-grey:\s*color-mix\(in srgb, var\(--text\) (\d+)%, var\(--grey\)\);");
        Assert.True(m.Success, "the sidebar grey's color-mix");
        return int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
    }

    // AC-4: the left sidebar keeps its own grey on the frame, and its panels draw every grey in it.
    [Fact]
    public void Css_SidebarGreyKept()
    {
        string css = AppCss();
        Assert.InRange(GreyMix(css), 1, 50);
        Assert.Contains("background: var(--frame);", Rule(css, ".notes-region"), StringComparison.Ordinal);
        Assert.Contains(
            "--grey: var(--sidebar-grey);", Rule(css, ".notes-region > .sidebar-panels"), StringComparison.Ordinal);
    }

    // The sRGB mix of a with p percent and b with the rest, rounded per channel.
    private static string Mix(string a, int percent, string b)
    {
        string result = "#";
        for (int i = 1; i < 7; i += 2)
        {
            int x = int.Parse(a.AsSpan(i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            int y = int.Parse(b.AsSpan(i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            int mixed = (int)Math.Round(((x * percent) + (y * (100 - percent))) / 100.0, MidpointRounding.AwayFromZero);
            result += mixed.ToString("x2", CultureInfo.InvariantCulture);
        }

        return result;
    }

    private static IEnumerable<(string Name, IReadOnlyDictionary<string, string> Set)> FrameSets()
    {
        yield return ("Light", ThemeColours.BuiltIn(AppTheme.Light));
        yield return ("Dark", ThemeColours.BuiltIn(AppTheme.Dark));
        yield return ("Cream", ThemeColours.BuiltIn(AppTheme.Cream));
        foreach (CustomTheme preset in ThemePresets.All)
        {
            yield return (preset.Name, ThemeColours.Merged(preset.Colours, ThemeColours.BuiltIn(preset.Base)));
        }
    }

    // AC-4: in every built-in theme and preset, the sidebar grey on the frame reaches 4.5:1 and at least the plain
    // grey's contrast on the frame.
    [Fact]
    public void Css_SidebarGreyReadableOnFrame()
    {
        int m = GreyMix(AppCss());
        List<(string Name, IReadOnlyDictionary<string, string> Set)> sets = FrameSets().ToList();
        Assert.True(sets.Count >= 4);
        foreach ((string name, IReadOnlyDictionary<string, string> set) in sets)
        {
            string grey = Mix(set["text"], m, set["grey"]);
            double sidebarGrey = ThemeColours.Contrast(grey, set["frame"]);
            double plain = ThemeColours.Contrast(set["grey"], set["frame"]);
            Assert.True(sidebarGrey >= 4.5, $"{name}: sidebar grey on frame {sidebarGrey:F2}");
            Assert.True(sidebarGrey >= plain, $"{name}: sidebar grey on frame {sidebarGrey:F2} < grey {plain:F2}");
        }
    }

    // AC-5: the left sidebar never scrolls sideways, scrolls down only when needed, and no rule for it or its panels
    // reaches past it (job 707's pattern sat at -16px with calc(100% + 32px)).
    [Fact]
    public void Css_NoOverflowCausingRule()
    {
        string css = Regex.Replace(AppCss(), @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);
        string region = Rule(css, ".notes-region");
        Assert.Contains("overflow-x: hidden;", region, StringComparison.Ordinal);
        // overflow-y: auto may sit in any top-level rule whose selector list names .notes-region on its own.
        Assert.Contains(
            Regex.Matches(css, @"(?m)^([^{}@]+)\{([^{}]*)\}").Where(r =>
                r.Groups[1].Value.Split(',').Any(s => s.Trim() == ".notes-region")),
            r => r.Groups[2].Value.Contains("overflow-y: auto;", StringComparison.Ordinal));
        Assert.DoesNotMatch(@"(?<![-\w])overflow(-y)?:", region);

        int checkedRules = 0;
        foreach (Match rule in Regex.Matches(css, @"([^{}]+)\{([^{}]*)\}"))
        {
            string selector = rule.Groups[1].Value;
            if (!selector.Contains("notes-region", StringComparison.Ordinal)
                && !selector.Contains("sidebar-panels", StringComparison.Ordinal))
            {
                continue;
            }

            checkedRules++;
            string body = rule.Groups[2].Value;
            string where = selector.Trim();
            Assert.DoesNotMatch(@"(?<![-\w])(left|right|top|bottom|inset|margin(-\w+)?):[^;]*-\d", body);
            Assert.False(body.Contains("calc(100% +", StringComparison.Ordinal), where);
            Assert.False(body.Contains("min-height: 100%", StringComparison.Ordinal), where);
            Assert.False(body.Contains("position: absolute", StringComparison.Ordinal), where);
        }

        Assert.True(checkedRules >= 3, $"{checkedRules} rules");
    }
}
