using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace Context.Tests;

// Job 663: the PNG reader and writer of the running icon, and the .ico made from the accent icon. In memory only.
public sealed class IconPngTests
{
    private const string AssetsFolder = "src/Context.Desktop/Assets";

    // AC-6: what the writer writes reads back to the same pixels, also through the independent test decoder.
    [Fact]
    public void Write_ThenRead_GivesTheSamePixels()
    {
        byte[] rgba = new byte[5 * 3 * 4];
        for (int i = 0; i < rgba.Length; i++)
        {
            rgba[i] = (byte)((i * 37) + 11);
        }

        IconImage image = new IconImage(5, 3, rgba);

        byte[] png = IconPng.Write(image);
        IconImage? back = IconPng.Read(png);

        Assert.NotNull(back);
        Assert.Equal((5, 3), (back.Width, back.Height));
        Assert.Equal(rgba, back.Rgba);
        TestPng other = TestPng.Decode(png);
        Assert.Equal(image.Pixel(4, 2), other.Pixel(4, 2));
    }

    // AC-6: the committed layers (sips' RGBA with filters) read to the same pixels as the test decoder gives.
    [Theory]
    [InlineData("Context.png")]
    [InlineData("Context-base.png")]
    [InlineData("Context-bookmark.png")]
    public void Read_CommittedPngs_LikeTheTestDecoder(string asset)
    {
        byte[] png = File.ReadAllBytes(Path.Combine(RepoFiles.Root(), AssetsFolder, asset));

        IconImage image = IconPng.Read(png)!;
        TestPng expected = TestPng.Decode(png);

        Assert.Equal((expected.Width, expected.Height), (image.Width, image.Height));
        for (int y = 0; y < image.Height; y += 7)
        {
            for (int x = 0; x < image.Width; x += 5)
            {
                Assert.Equal(expected.Pixel(x, y), image.Pixel(x, y));
            }
        }
    }

    // AC-6: an RGB file (colour type 2) with every row filter reads, every pixel opaque.
    [Fact]
    public void Read_RgbWithEveryFilter()
    {
        byte[] raw = new byte[5 * (1 + (2 * 3))];
        for (int y = 0; y < 5; y++)
        {
            raw[y * 7] = (byte)y;
        }

        IconImage? image = IconPng.Read(Png(2, 5, 8, 2, 0, raw));

        Assert.NotNull(image);
        Assert.Equal((2, 5), (image.Width, image.Height));
        Assert.All(Enumerable.Range(0, 10), i => Assert.Equal(((byte)0, (byte)0, (byte)0, (byte)255), image.Pixel(i % 2, i / 2)));
    }

    // AC-6: empty bytes, a bad signature, a side over 1024, 16-bit depth, interlace, an unknown filter and short data
    // all give null.
    [Fact]
    public void Read_RefusesWhatItDoesNotTake()
    {
        byte[] good = Png(1, 1, 8, 6, 0, new byte[5]);
        Assert.NotNull(IconPng.Read(good));

        byte[] badSignature = (byte[])good.Clone();
        badSignature[1] = (byte)'Q';

        Assert.Null(IconPng.Read([]));
        Assert.Null(IconPng.Read(badSignature));
        Assert.Null(IconPng.Read(Png(1025, 1, 8, 6, 0, new byte[1 + (1025 * 4)])));
        Assert.Null(IconPng.Read(Png(1, 1025, 8, 6, 0, new byte[1025 * 5])));
        Assert.Null(IconPng.Read(Png(1, 1, 16, 6, 0, new byte[9])));
        Assert.Null(IconPng.Read(Png(1, 1, 8, 6, 1, new byte[5])));
        Assert.Null(IconPng.Read(Png(1, 1, 8, 6, 0, [5, 0, 0, 0, 0])));
        Assert.Null(IconPng.Read(Png(2, 2, 8, 6, 0, new byte[5])));
    }

    // AC-6: the writer's CRC-32 is the standard one ("123456789" gives cbf43926).
    [Fact]
    public void Crc32_IsTheStandardCheckValue()
    {
        Assert.Equal(0xCBF43926u, IconPng.Crc32(Encoding.ASCII.GetBytes("123456789")));
    }

    // AC-6: the accent icon's .ico has exactly the 16, 32, 48 and 256 px PNG entries, all inside the file, and its
    // 32 px entry shows the accent at AccentIconTests.BookmarkProbe / 16 (687 AC-6).
    [Fact]
    public void Ico_HoldsTheFourSizes_WithTheAccentBookmark()
    {
        IconImage under = IconPng.Read(File.ReadAllBytes(Path.Combine(RepoFiles.Root(), AssetsFolder, "Context-base.png")))!;
        IconImage bookmark = IconPng.Read(File.ReadAllBytes(Path.Combine(RepoFiles.Root(), AssetsFolder, "Context-bookmark.png")))!;

        byte[] ico = AccentIcon.Ico(AccentIcon.Compose(under, bookmark, "#63b8ff"));

        Assert.Equal(0, BinaryPrimitives.ReadUInt16LittleEndian(ico.AsSpan(0)));
        Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(ico.AsSpan(2)));
        int count = BinaryPrimitives.ReadUInt16LittleEndian(ico.AsSpan(4));
        Assert.True(6 + (16 * count) <= ico.Length, "the directory runs past the end");
        List<int> sizes = [];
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
            TestPng png = TestPng.Decode(ico.AsSpan((int)offset, (int)length).ToArray());
            Assert.Equal((width, width), (png.Width, png.Height));
            sizes.Add(width);
        }

        Assert.Equal([16, 32, 48, 256], sizes);
        Assert.Superset(new HashSet<int> { 16, 32, 48, 256 }, sizes.ToHashSet());
        (byte r, byte g, byte b, byte a) = TestPng.Decode(Entry(ico, 32)).Pixel(AccentIconTests.BookmarkProbe.X / 16, AccentIconTests.BookmarkProbe.Y / 16);
        Assert.True(Math.Abs(r - 0x63) <= 40 && Math.Abs(g - 0xb8) <= 40 && Math.Abs(b - 0xff) <= 40 && a == 255, $"({r},{g},{b},{a})");
    }

    // AC-6: the area average: a 2x2 block halves to its mean, an alpha-0 pixel adds no colour, and 3 px into 2 counts
    // the middle pixel half for each side.
    [Fact]
    public void Scale_AveragesByAreaAndAlpha()
    {
        IconImage block = new IconImage(2, 2, [200, 0, 0, 255, 0, 0, 0, 0, 100, 0, 0, 255, 0, 0, 0, 0]);
        Assert.Equal(((byte)150, (byte)0, (byte)0, (byte)128), AccentIcon.Scale(block, 1).Pixel(0, 0));

        IconImage row = new IconImage(3, 3, [.. Enumerable.Range(0, 9).SelectMany(i => new byte[] { (byte)(i % 3 * 90), 0, 0, 255 })]);
        IconImage scaled = AccentIcon.Scale(row, 2);
        Assert.Equal(((byte)30, (byte)0, (byte)0, (byte)255), scaled.Pixel(0, 0));
        Assert.Equal(((byte)150, (byte)0, (byte)0, (byte)255), scaled.Pixel(1, 1));
    }

    // A PNG of the given header fields whose IDAT holds raw (already filtered) rows.
    private static byte[] Png(int width, int height, byte depth, byte colour, byte interlace, byte[] raw)
    {
        byte[] header = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(header, (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), (uint)height);
        header[8] = depth;
        header[9] = colour;
        header[12] = interlace;
        using MemoryStream packed = new MemoryStream();
        using (ZLibStream zlib = new ZLibStream(packed, CompressionLevel.Fastest, leaveOpen: true))
        {
            zlib.Write(raw);
        }

        using MemoryStream file = new MemoryStream();
        file.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]);
        Chunk(file, "IHDR", header);
        Chunk(file, "IDAT", packed.ToArray());
        Chunk(file, "IEND", []);
        return file.ToArray();
    }

    private static void Chunk(Stream file, string type, byte[] body)
    {
        byte[] length = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(length, (uint)body.Length);
        byte[] typed = [.. Encoding.ASCII.GetBytes(type), .. body];
        byte[] crc = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crc, IconPng.Crc32(typed));
        file.Write(length);
        file.Write(typed);
        file.Write(crc);
    }

    private static byte[] Entry(byte[] ico, int size)
    {
        int count = BinaryPrimitives.ReadUInt16LittleEndian(ico.AsSpan(4));
        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<byte> entry = ico.AsSpan(6 + (16 * i), 16);
            if ((entry[0] == 0 ? 256 : entry[0]) == size)
            {
                return ico.AsSpan((int)BinaryPrimitives.ReadUInt32LittleEndian(entry[12..]), (int)BinaryPrimitives.ReadUInt32LittleEndian(entry[8..])).ToArray();
            }
        }

        throw new InvalidDataException("no " + size + " px entry");
    }
}
