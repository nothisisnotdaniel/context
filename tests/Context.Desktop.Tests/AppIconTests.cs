using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Context.Tests;

// Job 284: the committed icon files, their place in the build output, the window icon lookup and its use in Program.cs;
// job 653: the rendered book colours; job 655: the book artwork (light and dark SVG) and its rendered colours; job 663:
// the folded book redrawn as filled shapes that share their outlines (no stacked strokes, no stray corner), with the
// front cover's outline curving round its top-left corner and running on down its left side, parting it from the spine.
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

    // AC-5: the csproj names the exe icon, and the build output holds the three icon files but not the SVG.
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
        Assert.Equal(["Context.icns", "Context.ico", "Context.png"], files);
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

    // 655 AC-1: the light book icon: XML with an <svg> root, a 1024 viewBox, one white rounded tile; plain shapes only.
    [Fact]
    public void Svg_IsTheBookOnAWhiteTile_WithPlainShapesOnly()
    {
        AssertPlainBookSvg(LoadSvg("context-icon.svg"), "#ffffff");
    }

    // 663 AC-1: the tile and exactly the seven filled shapes of the folded book, in order: the black outer edge, the
    // white gap and the black back (folded top and cover in one shape), the white page, then the front cover's top
    // outline (black band, and the white gap that also runs down its left side) and the bookmark; each path has only an id, a d and a fill (no stroke,
    // transform, class or style).
    [Fact]
    public void Svg_HasTheTileAndTheFilledBookShapes()
    {
        XElement root = LoadSvg("context-icon.svg");

        Assert.Equal(["rect", .. Enumerable.Repeat("path", 7)], root.Elements().Select(e => e.Name.LocalName));
        Assert.Equal(8, root.Descendants().Count());
        AssertFilledPaths(
            Paths(root),
            ["edge", "gap", "back", "page", "cover-edge", "cover-gap", "bookmark"],
            ["#111111", "#ffffff", "#111111", "#ffffff", "#111111", "#ffffff", "#e6007e"]);
    }

    // 655 AC-2, 663: the magenta bookmark and a #111111 book; no path has a stroke; none of the old marks' colours.
    [Fact]
    public void Svg_UsesTheBookColours_AndNoneOfTheOldMarks()
    {
        XElement root = LoadSvg("context-icon.svg");
        List<XElement> paths = Paths(root);

        Assert.Contains(paths, p => Is(p, "fill", "#e6007e"));
        Assert.Contains(paths, p => Is(p, "fill", "#111111"));
        Assert.DoesNotContain(paths, p => p.Attribute("stroke") is not null);
        string[] old = ["#3d74f2", "#1d3a9c", "#ffb627", "#F5F5F7"];
        foreach (XAttribute attribute in root.DescendantsAndSelf().SelectMany(e => e.Attributes()))
        {
            foreach (string colour in old)
            {
                Assert.DoesNotContain(colour, attribute.Value, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    // 655 AC-3, 663 AC-3: the dark variant: the same plain structure on a #1c1c1e tile, then the white outline shape
    // (filled, no stroke), the back and page, the front cover's white outline and the bookmark.
    [Fact]
    public void DarkSvg_IsTheBookOnADarkTile_WithAWhiteOutline()
    {
        XElement root = LoadSvg("context-icon-dark.svg");
        AssertPlainBookSvg(root, "#1c1c1e");

        Assert.Equal(["rect", .. Enumerable.Repeat("path", 5)], root.Elements().Select(e => e.Name.LocalName));
        Assert.Equal(6, root.Descendants().Count());
        AssertFilledPaths(
            Paths(root),
            ["outline", "back", "page", "cover-outline", "bookmark"],
            ["#ffffff", "#111111", "#ffffff", "#ffffff", "#e6007e"]);
    }

    // 655 AC-4, 663 AC-3: both variants share the back, page and bookmark in every attribute.
    [Theory]
    [InlineData("back")]
    [InlineData("page")]
    [InlineData("bookmark")]
    public void Svgs_ShareTheBackPageAndBookmark(string id)
    {
        XElement light = Assert.Single(Paths(LoadSvg("context-icon.svg")), p => (string?)p.Attribute("id") == id);
        XElement dark = Assert.Single(Paths(LoadSvg("context-icon-dark.svg")), p => (string?)p.Attribute("id") == id);

        Assert.Equal(Attributes(light), Attributes(dark));
    }

    // 663 AC-2: every d holds only path commands, whole numbers, spaces and commas. The outlines are the book grown
    // evenly: the back's left, right and bottom lie at x 256, x 768 and y 824, the edge 48 further out, the gap 22 and
    // the dark outline 26. The front cover's outline bands run at the same distances above the cover's top (y 360):
    // black from 312, white from 338 (dark: white from 334); on the right they reach the book's own bands. The black
    // band stops at y 416; the white one runs on down the cover's left side and closes inside the book's bottom white
    // gap (x 250 at the left, y 832 at the bottom).
    [Theory]
    [InlineData("context-icon.svg", "back", 256, 768, -1, 824)]
    [InlineData("context-icon.svg", "edge", 208, 816, -1, 872)]
    [InlineData("context-icon.svg", "gap", 234, 790, -1, 846)]
    [InlineData("context-icon.svg", "cover-edge", 256, 816, 312, 416)]
    [InlineData("context-icon.svg", "cover-gap", 250, 790, 338, 832)]
    [InlineData("context-icon-dark.svg", "back", 256, 768, -1, 824)]
    [InlineData("context-icon-dark.svg", "outline", 230, 794, -1, 850)]
    [InlineData("context-icon-dark.svg", "cover-outline", 250, 794, 334, 832)]
    public void Svg_PathDataIsWholeNumbers_AndTheOutlinesAreTheBookGrownEvenly(
        string name,
        string id,
        int left,
        int right,
        int top,
        int bottom)
    {
        List<XElement> paths = Paths(LoadSvg(name));
        foreach (XElement path in paths)
        {
            Assert.Matches(@"^[MmLlHhVvCcSsQqTtAaZz0-9 ,]+$", (string)path.Attribute("d")!);
        }

        XElement shape = Assert.Single(paths, p => (string?)p.Attribute("id") == id);
        (int minX, int maxX, int minY, int maxY) = Extents((string)shape.Attribute("d")!);
        Assert.Equal((left, right, bottom), (minX, maxX, maxY));

        // A cover band's top is a straight side that ends on such points; the back's top is the slanted fold, whose
        // arcs reach above their end points (-1: not checked).
        if (top >= 0)
        {
            Assert.Equal(top, minY);
        }
    }

    // 663 AC-4, AC-5: in the 512 px PNG the black edge's left side is one straight line from the folded top down to
    // the bottom corner (no stray step at the cover's top-left corner, as the job 655 icon had), the black lies inside
    // the edge shape at half scale, and 3 px inside each corner of its bounding box is light (rounded corners).
    [Fact]
    public void Png_TheBookHasAStraightLeftEdge_AndRoundedCorners()
    {
        TestPng image = TestPng.Decode(ReadAsset("Context.png"));
        (int left, int top, int right, int bottom) = NearBlackBox(image);

        Assert.InRange(left, 102, 106);
        Assert.InRange(right, 406, 410);
        Assert.InRange(bottom, 430, 434);
        Assert.InRange(top, 70, 82);
        for (int y = 150; y <= 375; y++)
        {
            int first = 0;
            while (first < image.Width && !IsNearBlack(image.Pixel(first, y)))
            {
                first++;
            }

            Assert.True(Math.Abs(first - left) <= 1, "row " + y + " starts its black at x " + first + ", not " + left);
        }

        (int X, int Y)[] corners = [(left + 3, top + 3), (right - 3, top + 3), (left + 3, bottom - 3), (right - 3, bottom - 3)];
        foreach ((int x, int y) in corners)
        {
            (byte r, byte g, byte b, byte _) = image.Pixel(x, y);
            Assert.True(r >= 200 && g >= 200 && b >= 200, "the corner at " + x + "," + y + " is " + r + "/" + g + "/" + b);
        }
    }

    // 663 (rounds 1c, 1e): in the 512 px PNG, going down at x 175 (left of the bookmark), the white page is followed
    // by the front cover's black band and curved white gap before the black cover, so it is set apart from the page.
    [Fact]
    public void Png_TheFrontCoverIsOutlinedAboveAsWell()
    {
        TestPng image = TestPng.Decode(ReadAsset("Context.png"));

        Assert.True(IsLight(image.Pixel(175, 150)), "no white page at 175,150");
        Assert.True(IsNearBlack(image.Pixel(175, 162)), "no black band above the cover at 175,162");
        Assert.True(IsLight(image.Pixel(175, 174)), "no white gap above the cover at 175,174");
        Assert.True(IsNearBlack(image.Pixel(175, 190)), "no black cover at 175,190");
    }

    // 663 (round 1f): the front cover's white outline curves round its rounded top-left corner (centre 360,416) and runs
    // on down its left side (x 282-304, dark 278-304) to the book's bottom white gap, parting the cover from the spine
    // (the black strip from x 256). The spine ends in a half circle where the book's bottom-left corner starts (y 768),
    // and the cover's bottom-left corner is rounded like its others. The black band stops at y 416 on the book's black.
    [Theory]
    [InlineData("context-icon.svg", "cover-edge", "M 256,416 A 104 104 0 0 1 360,312 L", "A 78 78 0 0 0 282,416 Z")]
    [InlineData("context-icon.svg", "cover-gap", "M 256,768 A 13 13 0 0 0 282,768 L 282,416 A 78 78 0 0 1 360,338 L",
        "A 56 56 0 0 0 304,416 L 304,768 A 56 56 0 0 0 360,824 L 360,832 L 304,832 L 262,812 L 250,780 Z")]
    [InlineData("context-icon-dark.svg", "cover-outline", "M 256,768 A 11 11 0 0 0 278,768 L 278,416 A 82 82 0 0 1 360,334 L",
        "A 56 56 0 0 0 304,416 L 304,768 A 56 56 0 0 0 360,824 L 360,832 L 304,832 L 262,812 L 250,780 Z")]
    public void Svg_TheCoverOutline_CurvesRoundTheCorner_AndRunsDownToTheSpine(string name, string id, string start, string end)
    {
        XElement shape = Assert.Single(Paths(LoadSvg(name)), p => (string?)p.Attribute("id") == id);
        string d = (string)shape.Attribute("d")!;

        Assert.StartsWith(start, d, StringComparison.Ordinal);
        Assert.EndsWith(end, d, StringComparison.Ordinal);
    }

    // 663 (round 1f): in the 512 px PNG the cover's white gap runs round the top-left corner and on down the cover's
    // left side, with the black spine between it and the book's left white gap; the spine ends in a round end and the
    // cover's bottom-left corner is rounded.
    [Fact]
    public void Png_TheCoverOutline_RunsDownToTheSpine()
    {
        TestPng image = TestPng.Decode(ReadAsset("Context.png"));

        Assert.True(IsLight(image.Pixel(156, 184)), "no curved white gap at the corner, 156,184");
        Assert.True(IsLight(image.Pixel(146, 300)), "the white gap does not run down the cover's left side at 146,300");
        Assert.True(IsNearBlack(image.Pixel(134, 300)), "no black spine at 134,300");
        Assert.True(IsLight(image.Pixel(122, 300)), "no left white band at 122,300");
        Assert.True(IsNearBlack(image.Pixel(134, 378)), "the spine ends too early at 134,378");
        Assert.True(IsLight(image.Pixel(134, 395)), "the spine does not end at 134,395");
        Assert.True(IsLight(image.Pixel(155, 409)), "the cover's bottom-left corner is not rounded at 155,409");
        Assert.True(IsNearBlack(image.Pixel(170, 400)), "no black cover at 170,400");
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

    // 653 AC-4, 663 AC-6: the 512 px PNG shows the white page and gap inside the book's bounding box (of the
    // near-black pixels).
    [Fact]
    public void Png_HasAWhitePageSlotInsideTheBook()
    {
        TestPng image = TestPng.Decode(ReadAsset("Context.png"));
        (int left, int top, int right, int bottom) = NearBlackBox(image);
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

    private static byte[] ReadAsset(string name) => File.ReadAllBytes(Path.Combine(RepoFiles.Root(), AssetsFolder, name));

    private static XElement LoadSvg(string name)
    {
        string path = Path.Combine(RepoFiles.Root(), AssetsFolder, name);
        XmlReaderSettings settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
        using XmlReader reader = XmlReader.Create(path, settings);
        return XDocument.Load(reader).Root!;
    }

    // An <svg> root with the 1024 viewBox, exactly one rect (the tile, rx 200, the given fill), no gradient, text,
    // defs, image or style element and no class attribute.
    private static void AssertPlainBookSvg(XElement root, string tileFill)
    {
        Assert.Equal("svg", root.Name.LocalName);
        Assert.Equal("0 0 1024 1024", (string?)root.Attribute("viewBox"));
        XElement tile = Assert.Single(root.Descendants(), e => e.Name.LocalName == "rect");
        Assert.True(Is(tile, "fill", tileFill), "the tile fill is " + (string?)tile.Attribute("fill"));
        Assert.Equal("200", (string?)tile.Attribute("rx"));
        Assert.DoesNotContain(
            root.Descendants(),
            e => e.Name.LocalName is "linearGradient" or "radialGradient" or "text" or "defs" or "image" or "style");
        Assert.DoesNotContain(root.DescendantsAndSelf(), e => e.Attribute("class") is not null);
    }

    // The paths in order with the given ids and fills, each with only an id, a d and a fill.
    private static void AssertFilledPaths(List<XElement> paths, string[] ids, string[] fills)
    {
        Assert.Equal(ids, paths.Select(p => (string?)p.Attribute("id")));
        for (int i = 0; i < ids.Length; i++)
        {
            Assert.True(Is(paths[i], "fill", fills[i]), ids[i] + " fills " + (string?)paths[i].Attribute("fill"));
            Assert.Equal(["id", "d", "fill"], paths[i].Attributes().Select(a => a.Name.LocalName));
        }
    }

    // The x and y extents of the end points of a path written with absolute M, L, A and Z only: each end point is an
    // x,y pair with a comma, and an arc's radii and flags are written with spaces only, so they are not read as pairs.
    // The book's straight left, right and bottom sides end on such points, so these extents are the shape's there.
    private static (int MinX, int MaxX, int MinY, int MaxY) Extents(string d)
    {
        Assert.DoesNotMatch("[a-zHhVvCcSsQqTt]", d);
        List<(int X, int Y)> points =
        [
            .. Regex.Matches(d, @"(\d+),(\d+)").Select(m => (
                int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture),
                int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture))),
        ];
        Assert.NotEmpty(points);
        return (points.Min(p => p.X), points.Max(p => p.X), points.Min(p => p.Y), points.Max(p => p.Y));
    }

    // The bounding box of the near-black pixels (alpha >= 128, r, g and b <= 40).
    private static (int Left, int Top, int Right, int Bottom) NearBlackBox(TestPng image)
    {
        int left = int.MaxValue;
        int top = int.MaxValue;
        int right = -1;
        int bottom = -1;
        for (int y = 0; y < image.Height; y++)
        {
            for (int x = 0; x < image.Width; x++)
            {
                if (IsNearBlack(image.Pixel(x, y)))
                {
                    left = Math.Min(left, x);
                    top = Math.Min(top, y);
                    right = Math.Max(right, x);
                    bottom = Math.Max(bottom, y);
                }
            }
        }

        Assert.True(right >= 0, "the image has no near-black pixel");
        return (left, top, right, bottom);
    }

    private static bool IsNearBlack((byte R, byte G, byte B, byte A) pixel) =>
        pixel.A >= 128 && pixel.R <= 40 && pixel.G <= 40 && pixel.B <= 40;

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
