namespace Context.Tests;

// Job 663: the running app's icon layers and the accent bookmark painted from them. Everything stays in memory: the
// committed assets are read and decoded, nothing is written.
public sealed class AccentIconTests
{
    private const string AssetsFolder = "src/Context.Desktop/Assets";

    // AC-2: both layers are 512x512; the bookmark covers its middle fully, and neither the tile's corner area nor the
    // page block left of it; the base has no pink pixel.
    [Fact]
    public void Layers_AreTheBookWithoutTheBookmark_AndTheBookmarkAlone()
    {
        TestPng under = TestPng.Decode(ReadAsset("Context-base.png"));
        TestPng bookmark = TestPng.Decode(ReadAsset("Context-bookmark.png"));

        Assert.Equal((512, 512), (under.Width, under.Height));
        Assert.Equal((512, 512), (bookmark.Width, bookmark.Height));
        Assert.Equal(255, bookmark.Pixel(255, 200).A);
        Assert.Equal(0, bookmark.Pixel(40, 40).A);
        Assert.Equal(0, bookmark.Pixel(200, 124).A);
        Assert.DoesNotContain(Pixels(under), p => IsPink(p.Colour));
    }

    // AC-3: the fuchsia accent gives the committed Context.png back. sips' scaling overshoots along the bookmark's
    // edges in Context.png (red up to 248 next to the bookmark's 230), which no base without pink can give, so a pixel
    // next to a partly covered one may differ by up to 20; every other pixel is within 8.
    [Fact]
    public void Compose_Fuchsia_IsTheStaticIcon()
    {
        IconImage under = Asset("Context-base.png");
        IconImage bookmark = Asset("Context-bookmark.png");
        TestPng expected = TestPng.Decode(ReadAsset("Context.png"));

        IconImage composed = AccentIcon.Compose(under, bookmark, "#e6007e");

        Assert.Equal((expected.Width, expected.Height), (composed.Width, composed.Height));
        List<string> off = [];
        for (int y = 0; y < composed.Height; y++)
        {
            for (int x = 0; x < composed.Width; x++)
            {
                int limit = NextToAnEdge(bookmark, x, y) ? 20 : 8;
                int difference = Difference(composed.Pixel(x, y), expected.Pixel(x, y));
                if (difference > limit)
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

        Assert.Equal(((byte)0x63, (byte)0xb8, (byte)0xff, (byte)255), composed.Pixel(255, 200));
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
        Assert.Equal(expected, AccentIcon.Accent(Enum.Parse<AppTheme>(theme), new Dictionary<string, string>()));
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
        Assert.Equal(expected, AccentIcon.Accent(Enum.Parse<AppTheme>(theme), new Dictionary<string, string> { ["accent"] = accent }));
    }

    // AC-5: a custom theme without an accent keeps the base's, whatever else it changes.
    [Fact]
    public void Accent_CustomThemeWithoutAccent_IsTheBases()
    {
        Assert.Equal("#ff6a5c", AccentIcon.Accent(AppTheme.Cream, new Dictionary<string, string> { ["text"] = "#101010" }));
    }

    // AC-5: the Dim Cream preset changes only its cards' colours (its card accent is #9f362d), so its frame set, and
    // with it the bookmark, keeps Cream's accent.
    [Fact]
    public void Accent_DimCreamPreset()
    {
        CustomTheme preset = ThemePresets.Find(ThemePresets.DimCream)!;

        Assert.Equal("#9f362d", preset.CardColours["accent"]);
        Assert.Equal("#ff6a5c", AccentIcon.Accent(preset.Base, preset.Colours));
    }

    private static byte[] ReadAsset(string name) => File.ReadAllBytes(Path.Combine(RepoFiles.Root(), AssetsFolder, name));

    private static IconImage Asset(string name) => IconPng.Read(ReadAsset(name)) ?? throw new InvalidDataException(name);

    // Whether the bookmark covers this pixel or one of its eight neighbours only in part.
    private static bool NextToAnEdge(IconImage bookmark, int x, int y)
    {
        for (int dy = -1; dy <= 1; dy++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                int nx = x + dx;
                int ny = y + dy;
                if (nx < 0 || ny < 0 || nx >= bookmark.Width || ny >= bookmark.Height)
                {
                    continue;
                }

                byte a = bookmark.Pixel(nx, ny).A;
                if (a is > 0 and < 255)
                {
                    return true;
                }
            }
        }

        return false;
    }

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
