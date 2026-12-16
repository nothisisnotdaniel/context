using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Context.Tests;

// Job 284: the committed icon files, their place in the build output, the window icon lookup and its use in Program.cs;
// job 653: the rendered book colours; job 655: the book artwork (light and dark SVG) and its rendered colours; job 663:
// the closed book with page lines; job 687: the tilted book redrawn from the Gemini reference.
public sealed class AppIconTests
{
    private const string AssetsFolder = "src/Context.Desktop/Assets";

    private static readonly byte[] PngSignature = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];

    // AC-1: a valid PNG, square and at least 256x256.
    [Fact]
    public void Png_IsASquarePngOfAtLeast256Pixels()
    {
        byte[] png = ReadAsset("Context.png");

        (int width, int height) = PngSize(png);
        Assert.Equal(width, height);
        Assert.True(width >= 256, "Context.png is " + width + " px wide");
    }

    // AC-2: an ICO header, the sizes 16, 32, 48 and 256 (stored as 0), every entry inside the file.
    [Fact]
    public void Ico_HoldsTheWindowsSizes_AndEveryEntryLiesInsideTheFile()
    {
        byte[] ico = ReadAsset("Context.ico");

        Assert.True(ico.Length >= 6, "Context.ico is too short for a header");
        Assert.Equal(0, BinaryPrimitives.ReadUInt16LittleEndian(ico.AsSpan(0)));
        Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(ico.AsSpan(2)));
        int count = BinaryPrimitives.ReadUInt16LittleEndian(ico.AsSpan(4));
        Assert.True(count > 0, "Context.ico has no images");
        Assert.True(6 + (16 * count) <= ico.Length, "the directory runs past the end of Context.ico");

        HashSet<int> sizes = [];
        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<byte> entry = ico.AsSpan(6 + (16 * i), 16);
            int width = entry[0] == 0 ? 256 : entry[0];
            int height = entry[1] == 0 ? 256 : entry[1];
            Assert.Equal(width, height);
            long length = BinaryPrimitives.ReadUInt32LittleEndian(entry[8..]);
            long offset = BinaryPrimitives.ReadUInt32LittleEndian(entry[12..]);
            Assert.True(length > 0, "entry " + i + " is empty");
            Assert.True(offset >= 6 + (16 * count) && offset + length <= ico.Length, "entry " + i + " lies outside the file");
            sizes.Add(width);
        }

        Assert.Superset(new HashSet<int> { 16, 32, 48, 256 }, sizes);
    }

    // AC-3: the icns header length equals the file size, the chunks walk exactly to the end, a 1024 or 512 px chunk
    // and a 32 px chunk.
    [Fact]
    public void Icns_ChunksWalkToTheEnd_AndHoldTheLargeAndSmallSizes()
    {
        byte[] icns = ReadAsset("Context.icns");

        Assert.True(icns.Length >= 8, "Context.icns is too short for a header");
        Assert.Equal("icns", Encoding.ASCII.GetString(icns, 0, 4));
        Assert.Equal((uint)icns.Length, BinaryPrimitives.ReadUInt32BigEndian(icns.AsSpan(4)));

        List<string> types = [];
        int at = 8;
        while (at < icns.Length)
        {
            Assert.True(at + 8 <= icns.Length, "a chunk header runs past the end at " + at);
            string type = Encoding.ASCII.GetString(icns, at, 4);
            uint length = BinaryPrimitives.ReadUInt32BigEndian(icns.AsSpan(at + 4));
            Assert.True(length >= 8 && at + length <= icns.Length, "chunk " + type + " runs past the end");
            types.Add(type);
            at += (int)length;
        }

        Assert.Equal(icns.Length, at);
        Assert.True(types.Contains("ic10") || types.Contains("ic09"), "no 1024 or 512 px chunk: " + string.Join(",", types));
        Assert.True(
            types.Contains("ic05") || types.Contains("ic11") || types.Contains("il32"),
            "no 32 px chunk: " + string.Join(",", types));
    }

    // AC-4: the source artwork is XML with an <svg> root.
    [Fact]
    public void Svg_IsXmlWithAnSvgRoot()
    {
        string path = Path.Combine(RepoFiles.Root(), AssetsFolder, "context-icon.svg");
        XmlReaderSettings settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
        using XmlReader reader = XmlReader.Create(path, settings);
        XElement root = XDocument.Load(reader).Root!;

        Assert.Equal("svg", root.Name.LocalName);
    }

    // AC-5: the csproj names the exe icon, and the build output holds the three icon files and (job 663) the two layers
    // of the running icon, but not the SVG.
    [Fact]
    public void Build_NamesTheExeIcon_AndCopiesTheIconFilesButNotTheSvg()
    {
        string root = RepoFiles.Root();
        string project = File.ReadAllText(Path.Combine(root, RepoFiles.DesktopFolder, "Context.Desktop.csproj"));
        Assert.Contains("<ApplicationIcon>Assets\\Context.ico</ApplicationIcon>", project, StringComparison.Ordinal);

        // This test project's output is tests/Context.Desktop.Tests/bin/<config>/net10.0/; the app's is built in the
        // same configuration.
        DirectoryInfo testOutput = new DirectoryInfo(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory));
        string configuration = testOutput.Parent!.Name;
        string assets = Path.Combine(root, RepoFiles.DesktopFolder, "bin", configuration, testOutput.Name, "Assets");

        Assert.True(Directory.Exists(assets), "no Assets folder in " + assets);
        List<string> files = [.. Directory.GetFiles(assets).Select(path => Path.GetFileName(path)).Order(StringComparer.Ordinal)];
        Assert.Equal(["Context-base.png", "Context-bookmark.png", "Context.icns", "Context.ico", "Context.png"], files);
        foreach (string file in files)
        {
            Assert.Equal(ReadAsset(file), File.ReadAllBytes(Path.Combine(assets, file)));
        }
    }

    // AC-6: the .ico on Windows, the .png elsewhere, null when that file is missing.
    [Theory]
    [InlineData(true, "Context.ico", "Context.png")]
    [InlineData(false, "Context.png", "Context.ico")]
    public void File_IsThePlatformsIcon_OrNullWhenItIsMissing(bool windows, string own, string other)
    {
        string folder = Path.Combine(Path.GetTempPath(), "context-icon-" + Guid.NewGuid().ToString("N"));
        try
        {
            string assets = Path.Combine(folder, "Assets");
            Directory.CreateDirectory(assets);
            File.WriteAllBytes(Path.Combine(assets, other), [1]);
            Assert.Null(AppIcon.File(folder, windows));

            File.WriteAllBytes(Path.Combine(assets, own), [1]);
            Assert.Equal(Path.Combine(folder, "Assets", own), AppIcon.File(folder, windows));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // Job 663: the running icon's layers read from a copy of the committed ones; a layer over MaxLayerBytes, a folder in
    // its place or a missing one gives no layers.
    [Fact]
    public void Layers_ReadTheCopies_ButNotAnOversizedFileOrAFolder()
    {
        string folder = Path.Combine(Path.GetTempPath(), "context-icon-" + Guid.NewGuid().ToString("N"));
        try
        {
            string assets = Path.Combine(folder, "Assets");
            Directory.CreateDirectory(assets);
            string under = Path.Combine(assets, "Context-base.png");
            string bookmark = Path.Combine(assets, "Context-bookmark.png");
            File.WriteAllBytes(under, ReadAsset("Context-base.png"));
            Assert.Null(AppIcon.Layers(folder));

            File.WriteAllBytes(bookmark, ReadAsset("Context-bookmark.png"));
            Assert.NotNull(AppIcon.Layers(folder));

            using (FileStream big = new FileStream(bookmark, FileMode.Append))
            {
                big.SetLength(AppIcon.MaxLayerBytes + 1);
            }

            Assert.Null(AppIcon.Layers(folder));

            File.Delete(bookmark);
            Directory.CreateDirectory(bookmark);
            Assert.Null(AppIcon.Layers(folder));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // AC-6: no Assets folder at all is no icon.
    [Fact]
    public void File_IsNullWithoutAnAssetsFolder()
    {
        string folder = Path.Combine(Path.GetTempPath(), "context-icon-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            Assert.Null(AppIcon.File(folder, windows: true));
            Assert.Null(AppIcon.File(folder, windows: false));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // AC-7: Program.cs sets the icon only from AppIcon.File(AppContext.BaseDirectory, OperatingSystem.IsWindows()),
    // after a null check and inside a try whose catch keeps start-up going.
    [Fact]
    public void Program_SetsTheWindowIconOnlyThroughAppIcon_GuardedAndCaught()
    {
        string program = File.ReadAllText(Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "Program.cs"))
            .Replace("\r\n", "\n", StringComparison.Ordinal);

        Assert.Single(Regex.Matches(program, @"\bSetIcon\w*\s*\("));
        Assert.DoesNotContain("SetIconFile(\"", program, StringComparison.Ordinal);
        Assert.Matches(
            @"string\? (\w+) = AppIcon\.File\(AppContext\.BaseDirectory, OperatingSystem\.IsWindows\(\)\);\s*"
                + @"if \(\1 is not null\)\s*\{\s*try\s*\{\s*app\.MainWindow\.SetIconFile\(\1\);\s*\}\s*"
                + @"catch \(Exception\)\s*\{[^{}]*\}\s*\}",
            program);
    }

    // 655 AC-1, 670 AC-1: the light book icon: XML with an <svg> root, a 1024 viewBox, no tile (no rect); plain shapes
    // only.
    [Fact]
    public void Svg_IsTheBookWithoutATile_WithPlainShapesOnly()
    {
        AssertPlainBookSvg(LoadSvg("context-icon.svg"));
    }

    // 655 AC-2, 687 AC-1: the magenta bookmark, a #222222 cover with a #111111 outline; the only colours are #ffffff,
    // #111111, #222222 and #e6007e, so none of the old marks' colours.
    [Fact]
    public void Svg_UsesTheBookColours_AndNoneOfTheOldMarks()
    {
        XElement root = LoadSvg("context-icon.svg");
        List<XElement> paths = Paths(root);

        Assert.Contains(paths, p => Is(p, "fill", "#e6007e"));
        Assert.Contains(paths, p => Is(p, "fill", "#111111"));
        Assert.Contains(paths, p => Is(p, "fill", "#222222"));
        Assert.Contains(paths, p => Is(p, "stroke", "#111111"));
        string text = File.ReadAllText(Path.Combine(RepoFiles.Root(), AssetsFolder, "context-icon.svg"));
        string[] colours = [.. Regex.Matches(text, "#[0-9A-Fa-f]{3,8}\\b").Select(m => m.Value.ToLowerInvariant()).Distinct().Order(StringComparer.Ordinal)];
        Assert.Equal(["#111111", "#222222", "#e6007e", "#ffffff"], colours);
        string[] old = ["#3d74f2", "#1d3a9c", "#ffb627", "#F5F5F7"];
        foreach (XAttribute attribute in root.DescendantsAndSelf().SelectMany(e => e.Attributes()))
        {
            foreach (string colour in old)
            {
                Assert.DoesNotContain(colour, attribute.Value, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    // 655 AC-3, 670 AC-1: the dark variant: the same plain structure without a tile, the bookmark and a white outline.
    [Fact]
    public void DarkSvg_IsTheBookWithoutATile_WithAWhiteOutline()
    {
        XElement root = LoadSvg("context-icon-dark.svg");
        AssertPlainBookSvg(root);

        List<XElement> paths = Paths(root);
        Assert.Contains(paths, p => Is(p, "fill", "#e6007e"));
        Assert.Contains(paths, p => Is(p, "stroke", "#ffffff"));
    }

    // 655 AC-4, 663, 670 AC-1, 687 AC-1: both variants are equal path for path, eight paths in one turned group: the
    // silhouette twice (the white ring, then the black outline with a smaller stroke), the white page block, the
    // #222222 cover and spine, two black page lines and the bookmark.
    [Fact]
    public void Svgs_ShareTheBookPageLinesAndBookmark()
    {
        List<XElement> light = Paths(LoadSvg("context-icon.svg"));
        List<XElement> dark = Paths(LoadSvg("context-icon-dark.svg"));

        Assert.Equal(8, light.Count);
        Assert.Equal(light.Count, dark.Count);
        for (int i = 0; i < light.Count; i++)
        {
            Assert.Equal(Attributes(light[i]), Attributes(dark[i]));
        }

        Assert.Equal((string?)light[0].Attribute("d"), (string?)light[1].Attribute("d"));
        Assert.True(Is(light[0], "fill", "#ffffff") && Is(light[0], "stroke", "#ffffff"), "the white ring");
        Assert.True(Is(light[1], "fill", "#111111") && Is(light[1], "stroke", "#111111"), "the black outline");
        Assert.True(StrokeWidth(light[0]) > StrokeWidth(light[1]), "the ring's stroke is not wider than the outline's");
        Assert.True(Is(light[2], "fill", "#ffffff"), "the page block");
        Assert.True(Is(light[3], "fill", "#222222") && Is(light[3], "stroke", "#111111"), "the cover");
        Assert.True(Is(light[4], "fill", "#222222") && Is(light[4], "stroke", "#111111"), "the spine");
        Assert.All(light[5..7], p => Assert.True(p.Parent!.Attribute("stroke")?.Value == "#111111", "a page line"));
        Assert.True(Is(light[7], "fill", "#e6007e") && light[7].Attribute("stroke") is null, "the bookmark");
        Assert.Single(light, p => Is(p, "fill", "#e6007e"));

        XElement group = Assert.Single(light.Select(p => p.Ancestors().First(a => a.Name.LocalName == "g" && a.Attribute("transform") is not null)).Distinct());
        Match turn = Regex.Match((string)group.Attribute("transform")!, @"rotate\((-?\d+(?:\.\d+)?) 512 512\)");
        Assert.True(turn.Success, "the group is not turned about the centre: " + group.Attribute("transform"));
        double angle = double.Parse(turn.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        Assert.InRange(angle, -12, -6);
    }

    // 687 AC-3: in the 512 px PNG on row 256, read from the right edge inwards: the ring and the black outline, then the
    // white page block with exactly two thin black page lines (white on both sides of each), then the cover.
    [Fact]
    public void Png_ThePageBlockShowsTwoLines()
    {
        TestPng image = TestPng.Decode(ReadAsset("Context.png"));
        int x = 511;
        while (image.Pixel(x, 256).A < 128)
        {
            x--;
        }

        while (!IsNearBlack(image.Pixel(x, 256)))
        {
            x--;
        }

        while (!IsLight(image.Pixel(x, 256)))
        {
            x--;
        }

        // Runs of near-black pixels from the first white page pixel on, until the first run of 20 or more (the cover);
        // a gap counts as white when it holds a light pixel.
        List<int> lines = [];
        List<bool> whiteBefore = [];
        bool white = false;
        int cover = 0;
        while (x > 0 && cover == 0)
        {
            int run = 0;
            while (x > 0 && IsNearBlack(image.Pixel(x, 256)))
            {
                run++;
                x--;
            }

            if (run >= 20)
            {
                cover = run;
            }
            else if (run > 0)
            {
                lines.Add(run);
                whiteBefore.Add(white);
                white = false;
            }
            else
            {
                white |= IsLight(image.Pixel(x, 256));
                x--;
            }
        }

        whiteBefore.Add(white);
        Assert.True(cover >= 20, "no cover after the page block on row 256");
        Assert.Equal(2, lines.Count);
        Assert.All(lines, run => Assert.True(run <= 4, "a page line is " + run + " px wide"));
        Assert.All(whiteBefore, w => Assert.True(w, "a page line without white on both sides: " + string.Join(",", whiteBefore)));
    }

    // 687 AC-5: the book is turned counter-clockwise: the topmost pixel in the right quarter of the book's box lies at
    // least 20 px higher than the topmost one in its left quarter.
    [Fact]
    public void Png_TheBookIsTilted()
    {
        TestPng image = TestPng.Decode(ReadAsset("Context.png"));
        (int left, int top, int right, int bottom) = OpaqueBox(image);
        int quarter = (right - left + 1) / 4;

        int leftTop = TopIn(image, left, left + quarter - 1);
        int rightTop = TopIn(image, right - quarter + 1, right);

        Assert.True(leftTop - rightTop >= 20, $"left quarter's top {leftTop}, right quarter's top {rightTop}; box {left},{top}-{right},{bottom}");
    }

    // 687 AC-9: the reference picture is kept next to the artwork as a PNG of at most 512 px a side; it stays out of the
    // build output (Build_NamesTheExeIcon_AndCopiesTheIconFilesButNotTheSvg lists the output exactly).
    [Fact]
    public void Reference_IsASmallPng_OutsideTheBuildOutput()
    {
        byte[] png = ReadAsset("book-icon-reference.png");

        (int width, int height) = PngSize(png);
        Assert.InRange(width, 1, 512);
        Assert.InRange(height, 1, 512);
        string project = File.ReadAllText(Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "Context.Desktop.csproj"));
        Assert.DoesNotContain("book-icon-reference", project, StringComparison.Ordinal);
    }

    // 653 AC-3, 655 AC-5, 663 AC-6: the 512 px PNG and the 16 and 32 px .ico entries were made from the book: pink
    // bookmark and black body, no old blue.
    [Theory]
    [InlineData("Context.png", 512)]
    [InlineData("Context.ico", 16)]
    [InlineData("Context.ico", 32)]
    public void Rendered_HasPinkAndBlack_AndNoBlue(string asset, int size)
    {
        TestPng image = TestPng.Decode(asset == "Context.ico" ? IcoEntry(ReadAsset(asset), size) : ReadAsset(asset));
        Assert.Equal(size, image.Width);

        int pink = 0;
        int black = 0;
        int blue = 0;
        for (int y = 0; y < image.Height; y++)
        {
            for (int x = 0; x < image.Width; x++)
            {
                (byte r, byte g, byte b, byte a) = image.Pixel(x, y);
                if (a == 0)
                {
                    continue;
                }

                if (a >= 128 && r >= 180 && g <= 90 && b >= 70 && b <= 180)
                {
                    pink++;
                }

                if (a >= 128 && r <= 40 && g <= 40 && b <= 40)
                {
                    black++;
                }

                if (b >= 150 && b - r >= 80)
                {
                    blue++;
                }
            }
        }

        Assert.True(pink >= 1, asset + " has no pink pixel");
        Assert.True(black >= 1, asset + " has no black pixel");
        Assert.Equal(0, blue);
    }

    // 653 AC-4, 655 AC-5: the 512 px PNG shows the white page slot and gap inside the book's bounding box (of the
    // near-black pixels).
    [Fact]
    public void Png_HasAWhitePageSlotInsideTheBook()
    {
        TestPng image = TestPng.Decode(ReadAsset("Context.png"));
        int left = int.MaxValue;
        int top = int.MaxValue;
        int right = -1;
        int bottom = -1;
        for (int y = 0; y < image.Height; y++)
        {
            for (int x = 0; x < image.Width; x++)
            {
                (byte r, byte g, byte b, byte a) = image.Pixel(x, y);
                if (a >= 128 && r <= 40 && g <= 40 && b <= 40)
                {
                    left = Math.Min(left, x);
                    top = Math.Min(top, y);
                    right = Math.Max(right, x);
                    bottom = Math.Max(bottom, y);
                }
            }
        }

        Assert.True(right >= 0, "Context.png has no near-black pixel");
        int white = 0;
        for (int y = top; y <= bottom; y++)
        {
            for (int x = left; x <= right; x++)
            {
                (byte r, byte g, byte b, byte a) = image.Pixel(x, y);
                if (a >= 128 && r >= 250 && g >= 250 && b >= 250)
                {
                    white++;
                }
            }
        }

        Assert.True(white >= 50, "only " + white + " white pixels inside the book");
    }

    // 670 AC-2: no tile: the corners and the edges' middles of the 512 px PNG are transparent, and so are the corner
    // pixels of the 16, 32 and 256 px .ico entries.
    [Fact]
    public void Rendered_HasATransparentBackground()
    {
        TestPng image = TestPng.Decode(ReadAsset("Context.png"));
        (int X, int Y)[] points = [(0, 0), (511, 0), (0, 511), (511, 511), (40, 40), (471, 471), (20, 256), (491, 256)];
        foreach ((int x, int y) in points)
        {
            Assert.True(image.Pixel(x, y).A == 0, $"Context.png ({x},{y}) has alpha {image.Pixel(x, y).A}");
        }

        foreach (int size in new[] { 16, 32, 256 })
        {
            TestPng entry = TestPng.Decode(IcoEntry(ReadAsset("Context.ico"), size));
            int last = size - 1;
            foreach ((int x, int y) in new[] { (0, 0), (last, 0), (0, last), (last, last) })
            {
                Assert.True(entry.Pixel(x, y).A == 0, $"the {size} px entry's ({x},{y}) has alpha {entry.Pixel(x, y).A}");
            }
        }
    }

    // 670 AC-3, 687 AC-4: the book fills the icon: the box of its pixels with alpha >= 128 is at least 420 px tall,
    // lies within 24..488 and is centred within 6 px of (256,256).
    [Fact]
    public void Png_TheBookFillsTheIcon_Centred()
    {
        TestPng image = TestPng.Decode(ReadAsset("Context.png"));
        (int left, int top, int right, int bottom) = OpaqueBox(image);

        string box = $"({left},{top})-({right},{bottom})";
        int height = bottom - top + 1;
        Assert.True(height >= 420, "the book is " + height + " px tall: " + box);
        Assert.True(left >= 24 && top >= 24 && right <= 488 && bottom <= 488, "the book leaves 24..488: " + box);
        Assert.True(Math.Abs(((left + right) / 2.0) - 256) <= 6 && Math.Abs(((top + bottom) / 2.0) - 256) <= 6, "off centre: " + box);
    }

    // 670 AC-4: a thin white ring round the black edge: from outside along row 256 (from the left and from the right)
    // and up column 256 from the bottom, the first pixel with alpha >= 128 is light and starts a run of 4-10 light
    // pixels, then the black edge (one anti-aliased pixel between the two allowed).
    [Theory]
    [InlineData(0, 256, 1, 0)]
    [InlineData(511, 256, -1, 0)]
    [InlineData(256, 511, 0, -1)]
    public void Png_AWhiteRingRoundTheBlackEdge(int startX, int startY, int stepX, int stepY)
    {
        TestPng image = TestPng.Decode(ReadAsset("Context.png"));
        int x = startX;
        int y = startY;
        while (image.Pixel(x, y).A < 128)
        {
            x += stepX;
            y += stepY;
        }

        string from = $"from ({startX},{startY}): first opaque pixel ({x},{y})";
        int light = 0;
        while (IsRing(image.Pixel(x, y)))
        {
            light++;
            x += stepX;
            y += stepY;
        }

        Assert.True(light is >= 4 and <= 10, from + " starts a run of " + light + " light pixels");
        bool black = IsNearBlack(image.Pixel(x, y)) || IsNearBlack(image.Pixel(x + stepX, y + stepY));
        Assert.True(black, from + ": no near-black pixel after the light run at (" + x + "," + y + ")");
    }

    // The box of the pixels with alpha >= 128.
    private static (int Left, int Top, int Right, int Bottom) OpaqueBox(TestPng image)
    {
        int left = int.MaxValue;
        int top = int.MaxValue;
        int right = -1;
        int bottom = -1;
        for (int y = 0; y < image.Height; y++)
        {
            for (int x = 0; x < image.Width; x++)
            {
                if (image.Pixel(x, y).A >= 128)
                {
                    left = Math.Min(left, x);
                    top = Math.Min(top, y);
                    right = Math.Max(right, x);
                    bottom = Math.Max(bottom, y);
                }
            }
        }

        Assert.True(right >= 0, "no pixel with alpha >= 128");
        return (left, top, right, bottom);
    }

    // The smallest y with alpha >= 128 in the columns from..to.
    private static int TopIn(TestPng image, int from, int to)
    {
        for (int y = 0; y < image.Height; y++)
        {
            for (int x = from; x <= to; x++)
            {
                if (image.Pixel(x, y).A >= 128)
                {
                    return y;
                }
            }
        }

        return image.Height;
    }

    private static double StrokeWidth(XElement path) =>
        double.Parse((string)path.Attribute("stroke-width")!, System.Globalization.CultureInfo.InvariantCulture);

    private static byte[] ReadAsset(string name) => File.ReadAllBytes(Path.Combine(RepoFiles.Root(), AssetsFolder, name));

    private static XElement LoadSvg(string name)
    {
        string path = Path.Combine(RepoFiles.Root(), AssetsFolder, name);
        XmlReaderSettings settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
        using XmlReader reader = XmlReader.Create(path, settings);
        return XDocument.Load(reader).Root!;
    }

    // An <svg> root with the 1024 viewBox, no rect (job 670 dropped the tile), no gradient, text, defs, image or style
    // element and no class attribute.
    private static void AssertPlainBookSvg(XElement root)
    {
        Assert.Equal("svg", root.Name.LocalName);
        Assert.Equal("0 0 1024 1024", (string?)root.Attribute("viewBox"));
        Assert.DoesNotContain(
            root.Descendants(),
            e => e.Name.LocalName is "rect" or "linearGradient" or "radialGradient" or "text" or "defs" or "image" or "style");
        Assert.DoesNotContain(root.DescendantsAndSelf(), e => e.Attribute("class") is not null);
    }

    private static bool IsNearBlack((byte R, byte G, byte B, byte A) pixel) =>
        pixel.A >= 128 && pixel.R <= 40 && pixel.G <= 40 && pixel.B <= 40;

    private static bool IsRing((byte R, byte G, byte B, byte A) pixel) =>
        pixel.A >= 128 && pixel.R >= 230 && pixel.G >= 230 && pixel.B >= 230;

    private static bool IsLight((byte R, byte G, byte B, byte A) pixel) =>
        pixel.A >= 128 && pixel.R >= 200 && pixel.G >= 200 && pixel.B >= 200;

    private static List<XElement> Paths(XElement root) => [.. root.Descendants().Where(e => e.Name.LocalName == "path")];

    private static bool Is(XElement element, string attribute, string colour) =>
        string.Equals((string?)element.Attribute(attribute), colour, StringComparison.OrdinalIgnoreCase);

    private static List<string> Attributes(XElement element) =>
        [.. element.Attributes().Select(a => a.Name.LocalName + "=" + a.Value)];

    // The PNG bytes of the .ico entry of the given size (make-icons.sh stores every entry as PNG).
    private static byte[] IcoEntry(byte[] ico, int size)
    {
        int count = BinaryPrimitives.ReadUInt16LittleEndian(ico.AsSpan(4));
        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<byte> entry = ico.AsSpan(6 + (16 * i), 16);
            int width = entry[0] == 0 ? 256 : entry[0];
            if (width == size)
            {
                int length = (int)BinaryPrimitives.ReadUInt32LittleEndian(entry[8..]);
                int offset = (int)BinaryPrimitives.ReadUInt32LittleEndian(entry[12..]);
                return ico.AsSpan(offset, length).ToArray();
            }
        }

        throw new InvalidDataException("no " + size + " px entry in the .ico");
    }

    private static (int Width, int Height) PngSize(byte[] png)
    {
        Assert.True(png.Length >= 33, "too short for a PNG header");
        Assert.Equal(PngSignature, png[..8]);
        Assert.Equal(13u, BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(8)));
        Assert.Equal("IHDR", Encoding.ASCII.GetString(png, 12, 4));
        return ((int)BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(16)), (int)BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(20)));
    }
}
