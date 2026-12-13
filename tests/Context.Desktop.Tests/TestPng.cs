using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace Context.Tests;

// Job 653: a small PNG decoder for the icon tests: 8-bit RGB or RGBA, not interlaced, the five row filters.
// It reads bytes only (no file writes) and returns the pixels as RGBA.
internal sealed class TestPng
{
    // The largest side it decodes; the icons are at most 1024 px, so a bigger header is a broken file.
    private const int MaxSide = 4096;

    private readonly byte[] rgba;

    private TestPng(int width, int height, byte[] rgba)
    {
        Width = width;
        Height = height;
        this.rgba = rgba;
    }

    public int Width { get; }

    public int Height { get; }

    public (byte R, byte G, byte B, byte A) Pixel(int x, int y)
    {
        int at = ((y * Width) + x) * 4;
        return (rgba[at], rgba[at + 1], rgba[at + 2], rgba[at + 3]);
    }

    public static TestPng Decode(byte[] png)
    {
        byte[] signature = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];
        if (png.Length < 8 || !png.AsSpan(0, 8).SequenceEqual(signature))
        {
            throw new InvalidDataException("not a PNG");
        }

        int width = 0;
        int height = 0;
        int channels = 0;
        using MemoryStream compressed = new MemoryStream();
        int at = 8;
        while (at + 8 <= png.Length)
        {
            int length = (int)BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(at));
            string type = Encoding.ASCII.GetString(png, at + 4, 4);
            if (length < 0 || at + 12 + length > png.Length)
            {
                throw new InvalidDataException("chunk " + type + " runs past the end");
            }

            ReadOnlySpan<byte> data = png.AsSpan(at + 8, length);
            if (type == "IHDR")
            {
                width = (int)BinaryPrimitives.ReadUInt32BigEndian(data);
                height = (int)BinaryPrimitives.ReadUInt32BigEndian(data[4..]);
                byte depth = data[8];
                byte colour = data[9];
                byte interlace = data[12];
                if (depth != 8 || (colour != 2 && colour != 6) || interlace != 0)
                {
                    throw new InvalidDataException("only 8-bit RGB/RGBA, not interlaced");
                }

                if (width <= 0 || height <= 0 || width > MaxSide || height > MaxSide)
                {
                    throw new InvalidDataException("image size " + width + "x" + height + " is out of range");
                }

                channels = colour == 6 ? 4 : 3;
            }
            else if (type == "IDAT")
            {
                compressed.Write(data);
            }
            else if (type == "IEND")
            {
                break;
            }

            at += 12 + length;
        }

        if (channels == 0)
        {
            throw new InvalidDataException("no IHDR");
        }

        compressed.Position = 0;
        using ZLibStream zlib = new ZLibStream(compressed, CompressionMode.Decompress);
        using MemoryStream raw = new MemoryStream();
        zlib.CopyTo(raw);
        byte[] bytes = raw.ToArray();

        int stride = width * channels;
        if (bytes.Length < height * (stride + 1))
        {
            throw new InvalidDataException("image data too short");
        }

        byte[] current = new byte[stride];
        byte[] previous = new byte[stride];
        byte[] rgba = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        {
            int row = y * (stride + 1);
            byte filter = bytes[row];
            for (int i = 0; i < stride; i++)
            {
                int left = i >= channels ? current[i - channels] : 0;
                int up = previous[i];
                int upLeft = i >= channels ? previous[i - channels] : 0;
                int value = bytes[row + 1 + i];
                int predictor = filter switch
                {
                    0 => 0,
                    1 => left,
                    2 => up,
                    3 => (left + up) / 2,
                    4 => Paeth(left, up, upLeft),
                    _ => throw new InvalidDataException("unknown filter " + filter),
                };
                current[i] = (byte)(value + predictor);
            }

            for (int x = 0; x < width; x++)
            {
                int to = ((y * width) + x) * 4;
                int from = x * channels;
                rgba[to] = current[from];
                rgba[to + 1] = current[from + 1];
                rgba[to + 2] = current[from + 2];
                rgba[to + 3] = channels == 4 ? current[from + 3] : (byte)255;
            }

            (previous, current) = (current, previous);
        }

        return new TestPng(width, height, rgba);
    }

    private static int Paeth(int a, int b, int c)
    {
        int p = a + b - c;
        int pa = Math.Abs(p - a);
        int pb = Math.Abs(p - b);
        int pc = Math.Abs(p - c);
        if (pa <= pb && pa <= pc)
        {
            return a;
        }

        return pb <= pc ? b : c;
    }
}
