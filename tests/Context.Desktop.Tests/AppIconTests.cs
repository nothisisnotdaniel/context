using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Context.Tests;

// Job 284: the committed icon files, their place in the build output, the window icon lookup and its use in Program.cs;
// job 653: the rendered book colours; job 655: the book artwork (light and dark SVG) and its rendered colours; job 663:
// the closed book with page lines.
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

    // 655 AC-1: the light book icon: XML with an <svg> root, a 1024 viewBox, one white rounded tile; plain shapes only.
    [Fact]
    public void Svg_IsTheBookOnAWhiteTile_WithPlainShapesOnly()
    {
        AssertPlainBookSvg(LoadSvg("context-icon.svg"), "#ffffff");
    }

    // 655 AC-2: the magenta bookmark, a #111111 body and outline; none of the old marks' colours.
    [Fact]
    public void Svg_UsesTheBookColours_AndNoneOfTheOldMarks()
    {
        XElement root = LoadSvg("context-icon.svg");
        List<XElement> paths = Paths(root);

        Assert.Contains(paths, p => Is(p, "fill", "#e6007e"));
        Assert.Contains(paths, p => Is(p, "fill", "#111111"));
        Assert.Contains(paths, p => Is(p, "stroke", "#111111"));
        string[] old = ["#3d74f2", "#1d3a9c", "#ffb627", "#F5F5F7"];
        foreach (XAttribute attribute in root.DescendantsAndSelf().SelectMany(e => e.Attributes()))
        {
            foreach (string colour in old)
            {
                Assert.DoesNotContain(colour, attribute.Value, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    // 655 AC-3: the dark variant: the same plain structure on a #1c1c1e tile, the bookmark and a white outline.
    [Fact]
    public void DarkSvg_IsTheBookOnADarkTile_WithAWhiteOutline()
    {
        XElement root = LoadSvg("context-icon-dark.svg");
        AssertPlainBookSvg(root, "#1c1c1e");

        List<XElement> paths = Paths(root);
        Assert.Contains(paths, p => Is(p, "fill", "#e6007e"));
        Assert.Contains(paths, p => Is(p, "stroke", "#ffffff"));
    }

    // 655 AC-4, 663: both variants share the whole book in every attribute: the body three times (black edge, white
    // gap, black fill), the white page block, three black page lines and the bookmark; only the tile differs.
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

        string body = (string)light[0].Attribute("d")!;
        Assert.All(light[..3], p => Assert.Equal(body, (string?)p.Attribute("d")));
        Assert.True(Is(light[0], "fill", "#111111") && Is(light[0], "stroke", "#111111"), "the black edge");
        Assert.True(Is(light[1], "fill", "#111111") && Is(light[1], "stroke", "#ffffff"), "the white gap");
        Assert.True(Is(light[2], "fill", "#111111") && light[2].Attribute("stroke") is null, "the body");
        Assert.True(Is(light[3], "fill", "#ffffff"), "the page block");
        Assert.All(light[4..7], p => Assert.True(p.Parent!.Attribute("stroke")?.Value == "#111111", "a page line"));
        Assert.True(Is(light[7], "fill", "#e6007e"), "the bookmark");
    }

    // 663: in the 512 px PNG, going down at x 200 (left of the bookmark) through the white page block, three black page
    // lines lie between white rows before the black body starts.
    [Fact]
    public void Png_ThePageBlockShowsThreeLines()
    {
        TestPng image = TestPng.Decode(ReadAsset("Context.png"));

        int lines = 0;
        bool dark = false;
        for (int y = 123; y <= 141; y++)
        {
            bool now = IsNearBlack(image.Pixel(200, y));
            if (now && !dark)
            {
                lines++;
            }

            dark = now;
        }

        Assert.True(IsLight(image.Pixel(200, 124)), "no white page above the lines at 200,124");
        Assert.True(IsLight(image.Pixel(200, 140)), "no white page below the lines at 200,140");
        Assert.True(IsNearBlack(image.Pixel(200, 146)), "no black body under the page at 200,146");
        Assert.Equal(3, lines);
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
