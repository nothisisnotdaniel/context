using System.Globalization;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components.Web;

namespace Context.Tests;

// 707 (story #694): the faint book pattern behind the expanded left sidebar: its place in Main, the seamless tile, the
// look of its books, its theme colour, the readability of the sidebar's text on it, and the two reference pictures.
public sealed class SidebarPatternTests : IDisposable
{
    // Opening a note runs DesktopState.ReadForEdit and the note area's panels behind Task.Run.
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private static readonly string[] Banned = ["style", "href", "src=", "<script", "<image", "<foreignObject"];

    private readonly DesktopFixture data = new();

    public void Dispose() => data.Dispose();

    private static string DesktopFile(params string[] parts)
    {
        List<string> all = [RepoFiles.Root(), RepoFiles.DesktopFolder];
        all.AddRange(parts);
        return Path.Combine(all.ToArray());
    }

    private static string AppCss() => File.ReadAllText(DesktopFile("wwwroot", "app.css"));

    // The body of the one top-level rule whose selector list is exactly selector.
    private static string Rule(string css, string selector)
    {
        MatchCollection matches = Regex.Matches(css, @"(?m)^" + Regex.Escape(selector) + @"\s*\{([^}]*)\}");
        Assert.Single(matches);
        return matches[0].Groups[1].Value;
    }

    // ---- AC-1, AC-2, AC-7: through Main ----

    // Renders Main, opens Plan and waits until its editor and the page's own loads have rendered.
    private async Task<(IRenderedComponent<Main> Cut, EditorJs Js)> OpenPlanAsync()
    {
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await OpenAsync(cut, js, "Plan");
        return (cut, js);
    }

    private static async Task OpenAsync(IRenderedComponent<Main> cut, EditorJs js, string name)
    {
        int mounts = js.Calls("ContextEditor.mount").Count;
        await NoteOpener.OpenAsync(cut, name);
        cut.WaitForAssertion(() => Assert.Equal(mounts + 1, js.Calls("ContextEditor.mount").Count), Wait);
        WaitSettled(cut);
    }

    // Waits until the open note's editor is ready and every links panel has loaded.
    private static void WaitSettled(IRenderedComponent<Main> cut)
    {
        cut.WaitForAssertion(() => Assert.True(cut.FindComponent<NoteEditor>().Instance.IsReady), Wait);
        cut.WaitForAssertion(
            () =>
            {
                IReadOnlyList<IElement> links = cut.FindAll(".links-panel");
                Assert.NotEmpty(links);
                Assert.All(links, p => Assert.DoesNotContain("Loading…", p.TextContent, StringComparison.Ordinal));
            },
            Wait);
    }

    // AC-1: expanded, the panels' first child is the one decorative SVG, with no text and no banned markup.
    [Fact]
    public async Task Expanded_PatternIsFirstChildOfLeftPanels()
    {
        (IRenderedComponent<Main> cut, _) = await OpenPlanAsync();

        IElement panels = cut.Find("#left-sidebar > div.sidebar-panels");
        Assert.False(panels.HasAttribute("hidden"));
        IElement svg = Assert.Single(cut.FindAll("svg.sidebar-pattern"));
        Assert.Same(svg, panels.FirstElementChild);
        Assert.Equal("true", svg.GetAttribute("aria-hidden"));
        Assert.Equal("false", svg.GetAttribute("focusable"));
        Assert.Equal(string.Empty, svg.TextContent.Trim());
        foreach (string banned in Banned)
        {
            Assert.DoesNotContain(banned, svg.OuterHtml, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Single(cut.FindAll("#sidebar-book-tile"));
        Assert.Empty(cut.FindAll("#right-sidebar svg.sidebar-pattern"));
    }

    // AC-2: collapsing the left sidebar hides the panels, and with them the pattern.
    [Fact]
    public async Task Collapsed_PatternHiddenWithPanels()
    {
        (IRenderedComponent<Main> cut, _) = await OpenPlanAsync();

        await StaleClick.ClickAsync(cut, "nav.activity-strip .left-toggle");

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("#left-sidebar .sidebar-panels[hidden]")), Wait);
        Assert.Single(cut.FindAll("#left-sidebar .sidebar-panels[hidden] > svg.sidebar-pattern"));
    }

    // AC-2: focus mode hides the aside, and with it the pattern.
    [Fact]
    public async Task FocusMode_PatternHiddenWithAside()
    {
        (IRenderedComponent<Main> cut, _) = await OpenPlanAsync();

        await StaleClick.KeyDownAsync(cut, ".layout", new KeyboardEventArgs { Key = "K", CtrlKey = true });
        await StaleClick.InputAsync(cut, ".palette-input", new Microsoft.AspNetCore.Components.ChangeEventArgs { Value = "/focus" });
        await StaleClick.KeyDownAsync(cut, ".palette-input", new KeyboardEventArgs { Key = "Enter" });

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("aside.notes-region[hidden]")), Wait);
        Assert.Single(cut.FindAll("aside.notes-region[hidden] svg.sidebar-pattern"));
    }

    // AC-7: with the pattern rendered, a click on a recent note's name still reaches its button and opens the note.
    [Fact]
    public async Task RecentNoteClick_OpensNote_WithPattern()
    {
        data.WriteNote("Beta", "# Beta\n");
        data.WriteRecent("Beta");
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenPlanAsync();
        Assert.Single(cut.FindAll("svg.sidebar-pattern"));
        int mounts = js.Calls("ContextEditor.mount").Count;

        await StaleClick.ClickAsync(cut, ".notes-region ul.recent-notes button.name[title='Beta']");

        cut.WaitForAssertion(() => Assert.Equal("Beta", cut.Find(".note-title").TextContent), Wait);
        cut.WaitForAssertion(() => Assert.Equal(mounts + 1, js.Calls("ContextEditor.mount").Count), Wait);
        WaitSettled(cut);
        Assert.Single(cut.FindAll("svg.sidebar-pattern"));
    }

    // ---- AC-3, AC-4: the tile ----

    private static (double Width, double Height, IReadOnlyList<(double X, double Y, double Angle, double StrokeWidth, IElement Element)> Books) Tile()
    {
        using BunitContext bunit = new BunitContext();
        IRenderedComponent<SidebarPattern> cut = bunit.Render<SidebarPattern>();
        IElement pattern = cut.Find("pattern#sidebar-book-tile");
        Assert.Equal("userSpaceOnUse", pattern.GetAttribute("patternUnits"));
        double width = Number(pattern.GetAttribute("width"));
        double height = Number(pattern.GetAttribute("height"));
        List<(double X, double Y, double Angle, double StrokeWidth, IElement Element)> books = [];
        foreach (IElement g in cut.FindAll("g.tile-book"))
        {
            Match m = Regex.Match(
                g.GetAttribute("transform") ?? string.Empty,
                @"^translate\((-?[\d.]+) (-?[\d.]+)\) rotate\((-?[\d.]+)\)$");
            Assert.True(m.Success, g.GetAttribute("transform"));
            books.Add((
                Number(m.Groups[1].Value), Number(m.Groups[2].Value), Number(m.Groups[3].Value),
                Number(g.GetAttribute("stroke-width")), g));
        }

        // The rect fills the SVG with the tile.
        IElement rect = cut.Find("svg.sidebar-pattern > rect");
        Assert.Equal("url(#sidebar-book-tile)", rect.GetAttribute("fill"));
        return (width, height, books);
    }

    private static double Number(string? text) => double.Parse(text!, NumberStyles.Float, CultureInfo.InvariantCulture);

    // Every point of a path made of absolute M, L, H, V, Q and Z commands, Q's control points included.
    private static List<(double X, double Y)> Points(string d)
    {
        List<(double X, double Y)> points = [];
        MatchCollection tokens = Regex.Matches(d, @"[A-Za-z]|-?\d+(?:\.\d+)?");
        Assert.Equal(d.Trim(), string.Join(" ", tokens.Select(t => t.Value)));
        double x = 0;
        double y = 0;
        int i = 0;
        double Next()
        {
            i++;
            return Number(tokens[i - 1].Value);
        }

        while (i < tokens.Count)
        {
            string command = tokens[i].Value;
            i++;
            Assert.Contains(command, new[] { "M", "L", "H", "V", "Q", "Z" });
            if (command == "M" || command == "L")
            {
                x = Next();
                y = Next();
                points.Add((x, y));
            }
            else if (command == "H")
            {
                x = Next();
                points.Add((x, y));
            }
            else if (command == "V")
            {
                y = Next();
                points.Add((x, y));
            }
            else if (command == "Q")
            {
                points.Add((Next(), Next()));
                x = Next();
                y = Next();
                points.Add((x, y));
            }
        }

        return points;
    }

    // AC-3: every point of every book, turned and moved, lies inside the tile by half the stroke width.
    [Fact]
    public void Tile_EveryBookInsideTile()
    {
        (double width, double height, IReadOnlyList<(double X, double Y, double Angle, double StrokeWidth, IElement Element)> books) = Tile();
        Assert.True(width > 0 && height > 0);
        foreach ((double X, double Y, double Angle, double StrokeWidth, IElement Element) book in books)
        {
            double radians = book.Angle * Math.PI / 180;
            double margin = book.StrokeWidth / 2;
            IHtmlCollection<IElement> paths = book.Element.QuerySelectorAll("path");
            Assert.NotEmpty(paths);
            foreach (IElement path in paths)
            {
                foreach ((double px, double py) in Points(path.GetAttribute("d")!))
                {
                    double x = book.X + (px * Math.Cos(radians)) - (py * Math.Sin(radians));
                    double y = book.Y + (px * Math.Sin(radians)) + (py * Math.Cos(radians));
                    Assert.InRange(x, margin, width - margin);
                    Assert.InRange(y, margin, height - margin);
                }
            }
        }
    }

    // AC-4: at least three books, each turned a little (non-zero, within 20 degrees, two angles at least), with one
    // cover, spine and ribbon each, all stroked in currentColor and unfilled.
    [Fact]
    public void Tile_BooksLookAsSpecified()
    {
        (_, _, IReadOnlyList<(double X, double Y, double Angle, double StrokeWidth, IElement Element)> books) = Tile();
        Assert.True(books.Count >= 3, $"{books.Count} books");
        Assert.All(books, b => Assert.True(b.Angle != 0 && b.Angle >= -20 && b.Angle <= 20, $"angle {b.Angle}"));
        Assert.True(books.Select(b => b.Angle).Distinct().Count() >= 2);
        Assert.True(books.Select(b => b.Y).Distinct().Count() >= 2, "two rows");
        foreach ((double X, double Y, double Angle, double StrokeWidth, IElement Element) book in books)
        {
            Assert.Single(book.Element.QuerySelectorAll("path.tile-cover"));
            Assert.Single(book.Element.QuerySelectorAll("path.tile-spine"));
            Assert.Single(book.Element.QuerySelectorAll("path.tile-mark"));
            Assert.Equal("currentColor", book.Element.GetAttribute("stroke"));
            Assert.Equal("none", book.Element.GetAttribute("fill"));
            Assert.True(book.StrokeWidth > 0);
            foreach (IElement path in book.Element.QuerySelectorAll("path"))
            {
                Assert.Contains(path.GetAttribute("stroke"), new[] { null, "currentColor" });
                Assert.Contains(path.GetAttribute("fill"), new[] { null, "none" });
            }
        }

        // The rows are shifted against each other: no book of one row sits right above one of the other.
        double[] rows = books.Select(b => b.Y).Distinct().ToArray();
        double[] first = books.Where(b => b.Y == rows[0]).Select(b => b.X).ToArray();
        double[] second = books.Where(b => b.Y == rows[1]).Select(b => b.X).ToArray();
        Assert.Empty(first.Intersect(second));
    }

    // AC-1, AC-5: the component's source has no colour literal and none of the banned markup.
    [Fact]
    public void Source_NoColourLiteralNoBannedMarkup()
    {
        string source = File.ReadAllText(DesktopFile("SidebarPattern.razor"));
        Assert.DoesNotMatch(@"#[0-9a-fA-F]{3,8}\b", source);
        Assert.DoesNotMatch(@"(?i)\b(rgb|rgba|hsl|hsla)\(", source);
        foreach (string banned in Banned)
        {
            Assert.DoesNotContain(banned, source, StringComparison.OrdinalIgnoreCase);
        }
    }

    // ---- AC-5, AC-6: the colours ----

    private static int PatternMix(string css)
    {
        Match m = Regex.Match(
            Rule(css, ".sidebar-pattern"), @"(?<![-\w])color:\s*color-mix\(in srgb, var\(--text\) (\d+)%, var\(--frame\)\);");
        Assert.True(m.Success, "the pattern's color-mix");
        return int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
    }

    private static int GreyMix(string css)
    {
        Match m = Regex.Match(
            Rule(css, ".notes-region"), @"--sidebar-grey:\s*color-mix\(in srgb, var\(--text\) (\d+)%, var\(--grey\)\);");
        Assert.True(m.Success, "the sidebar grey's color-mix");
        return int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
    }

    // AC-5: the pattern is a few percent of --text over --frame, lets clicks through and names no colour.
    [Fact]
    public void Css_PatternColourFromTheme()
    {
        string css = AppCss();
        int n = PatternMix(css);
        Assert.InRange(n, 4, 8);
        string body = Rule(css, ".sidebar-pattern");
        Assert.Contains("pointer-events: none;", body, StringComparison.Ordinal);
        Assert.Contains("z-index: -1;", body, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"#[0-9a-fA-F]{3,8}\b|(?i)\b(rgb|rgba|hsl|hsla)\(", body);
        Assert.DoesNotContain("url(", css, StringComparison.OrdinalIgnoreCase);

        // The left panels hold the pattern and draw their grey in the sidebar grey, which only moves toward --text.
        string panels = Rule(css, ".notes-region > .sidebar-panels");
        Assert.Contains("--grey: var(--sidebar-grey);", panels, StringComparison.Ordinal);
        Assert.Contains("isolation: isolate;", panels, StringComparison.Ordinal);
        Assert.Contains("position: relative;", panels, StringComparison.Ordinal);
        Assert.InRange(GreyMix(css), 1, 50);
        Assert.Contains("background: var(--frame);", Rule(css, ".notes-region"), StringComparison.Ordinal);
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

    // AC-6: in every built-in frame set and preset, text stays at 7:1 on the pattern, and the sidebar grey at 4.5:1
    // and at least today's grey-on-frame contrast.
    [Fact]
    public void Css_SidebarTextReadableOnPattern()
    {
        string css = AppCss();
        int n = PatternMix(css);
        int m = GreyMix(css);
        List<(string Name, IReadOnlyDictionary<string, string> Set)> sets = FrameSets().ToList();
        Assert.True(sets.Count >= 4);
        foreach ((string name, IReadOnlyDictionary<string, string> set) in sets)
        {
            string pattern = Mix(set["text"], n, set["frame"]);
            string grey = Mix(set["text"], m, set["grey"]);
            double text = ThemeColours.Contrast(set["text"], pattern);
            double sidebarGrey = ThemeColours.Contrast(grey, pattern);
            double today = ThemeColours.Contrast(set["grey"], set["frame"]);
            Assert.True(text >= 7, $"{name}: text on pattern {text:F2}");
            Assert.True(sidebarGrey >= 4.5, $"{name}: sidebar grey on pattern {sidebarGrey:F2}");
            Assert.True(sidebarGrey >= today, $"{name}: sidebar grey on pattern {sidebarGrey:F2} < grey on frame {today:F2}");
        }
    }

    // ---- AC-8: the reference pictures ----

    // The width and height in a JPEG's first start-of-frame segment.
    private static (int Width, int Height) JpegSize(byte[] bytes)
    {
        Assert.True(bytes.Length > 4 && bytes[0] == 0xFF && bytes[1] == 0xD8, "a JPEG");
        int i = 2;
        while (i + 9 < bytes.Length)
        {
            Assert.Equal(0xFF, bytes[i]);
            while (bytes[i] == 0xFF)
            {
                i++;
            }

            byte marker = bytes[i];
            i++;
            int length = (bytes[i] << 8) | bytes[i + 1];
            bool frame = marker >= 0xC0 && marker <= 0xCF && marker != 0xC4 && marker != 0xC8 && marker != 0xCC;
            if (frame)
            {
                int height = (bytes[i + 3] << 8) | bytes[i + 4];
                int width = (bytes[i + 5] << 8) | bytes[i + 6];
                return (width, height);
            }

            i += length;
        }

        Assert.Fail("No start-of-frame segment.");
        return (0, 0);
    }

    // AC-8: both references are in Assets, at most 512 px on their longest side, and not build content.
    [Theory]
    [InlineData("sidebar-pattern-light.jpg")]
    [InlineData("sidebar-pattern-dark.jpg")]
    public void ReferencePicture_InAssets_Small_NotContent(string file)
    {
        string path = DesktopFile("Assets", file);
        Assert.True(File.Exists(path), path);
        (int width, int height) = JpegSize(File.ReadAllBytes(path));
        Assert.True(width > 0 && height > 0);
        Assert.True(Math.Max(width, height) <= 512, $"{file}: {width}x{height}");

        string project = File.ReadAllText(DesktopFile("Context.Desktop.csproj"));
        foreach (Match include in Regex.Matches(project, @"<Content\s+Include=""([^""]*)"""))
        {
            Assert.DoesNotContain("sidebar-pattern", include.Groups[1].Value, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Contains(@"<Content Remove=""Assets\**"" />", project, StringComparison.Ordinal);
    }
}
