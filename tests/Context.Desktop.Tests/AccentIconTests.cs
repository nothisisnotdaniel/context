using System.Globalization;
using System.Text.RegularExpressions;

namespace Context.Tests;

// Job 663: the running app's icon layers and the accent bookmark painted from them. Everything stays in memory: the
// committed assets are read and decoded, nothing is written. Job 687: the tilted book's bookmark.
public sealed class AccentIconTests
{
    // 687 AC-6: a point inside the bookmark of the 512 px layers, read off the render (the 16x16 block it lies in is
    // fully covered, so the 32 px .ico entry's pixel BookmarkProbe / 16 is all bookmark).
    internal static readonly (int X, int Y) BookmarkProbe = (288, 112);

    private const string AssetsFolder = "src/Context.Desktop/Assets";

    // 687 AC-6: a point in the white page block, right of the cover on row 256.
    private static readonly (int X, int Y) PageProbe = (402, 256);

    // 687 AC-7: the pixels where sips' scaling overshot past the bookmark's pink, so fuchsia over a base without pink
    // can't give Context.png back within 8 (at most 3, each within 16). The job 687 render has none.
    private static readonly (int X, int Y)[] Overshoot = [];

    private static readonly IReadOnlyDictionary<string, string> NoColours = new Dictionary<string, string>();

    // AC-2 (670 AC-5, 687 AC-6): both layers are 512x512; the bookmark covers at least 1500 pixels fully, all in the top
    // half and right of the middle on average, BookmarkProbe among them, and neither the transparent corner area nor
    // the page block; the base has no pink pixel.
    [Fact]
    public void Layers_AreTheBookWithoutTheBookmark_AndTheBookmarkAlone()
    {
        TestPng under = TestPng.Decode(ReadAsset("Context-base.png"));
        TestPng bookmark = TestPng.Decode(ReadAsset("Context-bookmark.png"));

        Assert.Equal((512, 512), (under.Width, under.Height));
        Assert.Equal((512, 512), (bookmark.Width, bookmark.Height));
        List<(int X, int Y)> full = [.. Pixels(bookmark).Where(p => p.Colour.A == 255).Select(p => (p.X, p.Y))];
        Assert.True(full.Count >= 1500, "the bookmark covers only " + full.Count + " pixels fully");
        Assert.All(full, p => Assert.True(p.Y < 256, $"bookmark pixel ({p.X},{p.Y}) in the bottom half"));
        Assert.True((full.Min(p => p.X) + full.Max(p => p.X)) / 2.0 > 256, "the bookmark's box is not right of the middle");
        Assert.Equal(255, bookmark.Pixel(BookmarkProbe.X, BookmarkProbe.Y).A);
        Assert.Equal(0, bookmark.Pixel(40, 40).A);
        Assert.Equal(0, bookmark.Pixel(PageProbe.X, PageProbe.Y).A);
        Assert.DoesNotContain(Pixels(under), p => IsPink(p.Colour));
    }

    // 687 AC-7: the V notch. The bookmark turns with the book, so the layer (alpha >= 128) is first turned back upright
    // by the icon's angle (from context-icon.svg); there the lowest covered pixel in the box's centre column lies at least
    // 8 px above the lowest one in each of the columns 3 px inside the box's left and right edges.
    [Fact]
    public void Bookmark_HasAVNotch()
    {
        TestPng bookmark = TestPng.Decode(ReadAsset("Context-bookmark.png"));
        string svg = File.ReadAllText(Path.Combine(RepoFiles.Root(), AssetsFolder, "context-icon.svg"));
        Match turn = Regex.Match(svg, @"rotate\((-?\d+(?:\.\d+)?) 512 512\)");
        Assert.True(turn.Success, "no rotate( in context-icon.svg");
        double angle = double.Parse(turn.Groups[1].Value, CultureInfo.InvariantCulture) * Math.PI / 180;

        // Upright pixel (u,v) shows at the rendered point turned by the icon's angle about the centre.
        Dictionary<int, int> lowest = [];
        for (int v = 0; v < bookmark.Height; v++)
        {
            for (int u = 0; u < bookmark.Width; u++)
            {
                double dx = u + 0.5 - 256;
                double dy = v + 0.5 - 256;
                int x = (int)Math.Floor((dx * Math.Cos(angle)) - (dy * Math.Sin(angle)) + 256);
                int y = (int)Math.Floor((dx * Math.Sin(angle)) + (dy * Math.Cos(angle)) + 256);
                if (x >= 0 && x < bookmark.Width && y >= 0 && y < bookmark.Height && bookmark.Pixel(x, y).A >= 128)
                {
                    lowest[u] = v;
                }
            }
        }

        int left = lowest.Keys.Min();
        int right = lowest.Keys.Max();
        int centre = lowest[(left + right) / 2];
        string seen = $"box columns {left}-{right}: centre {centre}, left {lowest[left + 3]}, right {lowest[right - 3]}";
        Assert.True(lowest[left + 3] - centre >= 8, seen);
        Assert.True(lowest[right - 3] - centre >= 8, seen);
    }

    // AC-3 (670 AC-5, 687 AC-7): the fuchsia accent gives the committed Context.png back within 8 per channel. The only
    // exceptions (the user's decision in job 663) are the Overshoot pixels, where sips' scaling overshot past the
    // bookmark's pink, which fuchsia over a base without pink (AC-2) can't reach; each lies on the bookmark's edge
    // (alpha 1-254) and may be off by up to 16.
    [Fact]
    public void Compose_Fuchsia_IsTheStaticIcon()
    {
        IconImage under = Asset("Context-base.png");
        IconImage bookmark = Asset("Context-bookmark.png");
        TestPng expected = TestPng.Decode(ReadAsset("Context.png"));

        Assert.True(Overshoot.Length <= 3, "more than 3 overshoot pixels");
        Assert.All(Overshoot, p => Assert.InRange(bookmark.Pixel(p.X, p.Y).A, 1, 254));
        IconImage composed = AccentIcon.Compose(under, bookmark, "#e6007e");

        Assert.Equal((expected.Width, expected.Height), (composed.Width, composed.Height));
        List<string> off = [];
        for (int y = 0; y < composed.Height; y++)
        {
            for (int x = 0; x < composed.Width; x++)
            {
                bool overshot = Overshoot.Contains((x, y));
                int difference = Difference(composed.Pixel(x, y), expected.Pixel(x, y));
                if (difference > (overshot ? 16 : 8))
                {
                    off.Add($"({x},{y}) {difference}");
                }
            }
        }

        Assert.True(off.Count == 0, "pixels off: " + string.Join(", ", off.Take(20)));
    }

    // AC-4: a blue accent fills the bookmark with exactly that colour, leaves no pink and keeps every pixel the bookmark
    // doesn't reach.
    [Fact]
    public void Compose_Blue_PaintsOnlyTheBookmark()
    {
        IconImage under = Asset("Context-base.png");
        IconImage bookmark = Asset("Context-bookmark.png");

        IconImage composed = AccentIcon.Compose(under, bookmark, "#63b8ff");

        Assert.Equal(((byte)0x63, (byte)0xb8, (byte)0xff, (byte)255), composed.Pixel(BookmarkProbe.X, BookmarkProbe.Y));
        int kept = 0;
        for (int y = 0; y < composed.Height; y++)
        {
            for (int x = 0; x < composed.Width; x++)
            {
                (byte R, byte G, byte B, byte A) pixel = composed.Pixel(x, y);
                Assert.False(IsPink(pixel), $"pink at ({x},{y})");
                if (bookmark.Pixel(x, y).A == 0)
                {
                    Assert.Equal(under.Pixel(x, y), pixel);
                    kept++;
                }
            }
        }

        Assert.True(kept > 200_000, "only " + kept + " pixels lie outside the bookmark");
    }

    // AC-4: the layers must match in size and the accent must be #rrggbb.
    [Fact]
    public void Compose_RefusesMismatchedLayersAndBadAccents()
    {
        IconImage one = new IconImage(2, 2, new byte[16]);
        IconImage other = new IconImage(3, 3, new byte[36]);

        Assert.Throws<ArgumentException>(() => AccentIcon.Compose(one, other, "#63b8ff"));
        Assert.Throws<ArgumentException>(() => AccentIcon.Compose(one, one, "63b8ff"));
        Assert.Throws<ArgumentException>(() => AccentIcon.Compose(one, one, "#63b8fg"));
    }

    // AC-4: half-covered pixels mix source-over, and a transparent base pixel takes the accent with the bookmark's alpha.
    [Fact]
    public void Compose_MixesSourceOver()
    {
        IconImage under = new IconImage(2, 1, [255, 255, 255, 255, 0, 0, 0, 0]);
        IconImage bookmark = new IconImage(2, 1, [0, 0, 0, 128, 0, 0, 0, 128]);

        IconImage composed = AccentIcon.Compose(under, bookmark, "#000000");

        Assert.Equal(((byte)127, (byte)127, (byte)127, (byte)255), composed.Pixel(0, 0));
        Assert.Equal(((byte)0, (byte)0, (byte)0, (byte)128), composed.Pixel(1, 0));
    }

    // AC-5: the built-in accents: System, Light and Dark share #63b8ff, Cream uses its frame set's #ff6a5c.
    [Theory]
    [InlineData("System", "#63b8ff")]
    [InlineData("Light", "#63b8ff")]
    [InlineData("Dark", "#63b8ff")]
    [InlineData("Cream", "#ff6a5c")]
    public void Accent_BuiltInThemes(string theme, string expected)
    {
        Assert.Equal(expected, AccentIcon.Accent(Enum.Parse<AppTheme>(theme), NoColours, NoColours));
    }

    // AC-5: a custom theme's own accent, lower-cased; a missing or invalid one falls back to the base's.
    [Theory]
    [InlineData("Dark", "#123456", "#123456")]
    [InlineData("Dark", "#ABCDEF", "#abcdef")]
    [InlineData("Dark", "#12345", "#63b8ff")]
    [InlineData("Cream", "red", "#ff6a5c")]
    [InlineData("Light", "#12345g", "#63b8ff")]
    public void Accent_CustomTheme_OwnOrTheBases(string theme, string accent, string expected)
    {
        Assert.Equal(expected, AccentIcon.Accent(Enum.Parse<AppTheme>(theme), new Dictionary<string, string> { ["accent"] = accent }, NoColours));
    }

    // AC-5: a custom theme without an accent keeps the base's, whatever else it changes.
    [Fact]
    public void Accent_CustomThemeWithoutAccent_IsTheBases()
    {
        Assert.Equal("#ff6a5c", AccentIcon.Accent(AppTheme.Cream, new Dictionary<string, string> { ["text"] = "#101010" }, NoColours));
    }

    // AC-5: the Dim Cream preset carries its own accent, #9f362d, in its card set (its frame set is Cream's).
    [Fact]
    public void Accent_DimCreamPreset()
    {
        CustomTheme preset = ThemePresets.Find(ThemePresets.DimCream)!;

        Assert.Equal("#9f362d", AccentIcon.Accent(preset.Base, preset.Colours, preset.CardColours));
    }

    // AC-5: a theme's own frame accent wins over its card accent; an invalid card accent falls back to the base's.
    [Fact]
    public void Accent_FrameAccentFirst_ThenCards_ThenTheBases()
    {
        Dictionary<string, string> cards = new Dictionary<string, string> { ["accent"] = "#9F362D" };

        Assert.Equal("#123456", AccentIcon.Accent(AppTheme.Cream, new Dictionary<string, string> { ["accent"] = "#123456" }, cards));
        Assert.Equal("#9f362d", AccentIcon.Accent(AppTheme.Cream, NoColours, cards));
        Assert.Equal("#ff6a5c", AccentIcon.Accent(AppTheme.Cream, NoColours, new Dictionary<string, string> { ["accent"] = "red" }));
    }

    private static byte[] ReadAsset(string name) => File.ReadAllBytes(Path.Combine(RepoFiles.Root(), AssetsFolder, name));

    private static IconImage Asset(string name) => IconPng.Read(ReadAsset(name)) ?? throw new InvalidDataException(name);

    private static int Difference((byte R, byte G, byte B, byte A) one, (byte R, byte G, byte B, byte A) other) =>
        new[] { Math.Abs(one.R - other.R), Math.Abs(one.G - other.G), Math.Abs(one.B - other.B), Math.Abs(one.A - other.A) }.Max();

    private static bool IsPink((byte R, byte G, byte B, byte A) pixel) => pixel.R >= 180 && pixel.G <= 80 && pixel.B >= 80;

    private static IEnumerable<(int X, int Y, (byte R, byte G, byte B, byte A) Colour)> Pixels(TestPng image)
    {
        for (int y = 0; y < image.Height; y++)
        {
            for (int x = 0; x < image.Width; x++)
            {
                yield return (x, y, image.Pixel(x, y));
            }
        }
    }
}
