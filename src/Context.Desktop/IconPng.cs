using System.Buffers.Binary;
using System.IO.Compression;

namespace Context;

/// <summary>
/// An image of <see cref="Width"/> x <see cref="Height"/> pixels (job 663), four bytes per pixel in the order red,
/// green, blue, alpha (straight, not premultiplied), row after row from the top.
/// </summary>
internal sealed class IconImage
{
    public IconImage(int width, int height, byte[] rgba)
    {
        if (width < 1 || height < 1 || rgba.Length != width * height * 4)
        {
            throw new ArgumentException("The pixels don't fit the size.", nameof(rgba));
        }

        Width = width;
        Height = height;
        Rgba = rgba;
    }

    public int Width { get; }

    public int Height { get; }

    /// <summary>The pixels; see the class summary for the layout.</summary>
    public byte[] Rgba { get; }

    /// <summary>The pixel at (<paramref name="x"/>, <paramref name="y"/>).</summary>
    public (byte R, byte G, byte B, byte A) Pixel(int x, int y)
    {
        int at = ((y * Width) + x) * 4;
        return (Rgba[at], Rgba[at + 1], Rgba[at + 2], Rgba[at + 3]);
    }

    public override string ToString() => nameof(IconImage);
}

/// <summary>
/// The PNG files of the running app's icon (job 663), without a package. <see cref="Read"/> takes 8-bit RGB or RGBA,
/// not interlaced, with any of the five row filters, at most <see cref="MaxSide"/> px per side, and gives <c>null</c>
/// for anything else (a broken or foreign file). <see cref="Write"/> writes RGBA rows with filter 0, compressed by
/// <see cref="ZLibStream"/>, with this class's own CRC-32.
/// </summary>
internal static class IconPng
{
    /// <summary>The largest side <see cref="Read"/> accepts; the icon layers are 512 px.</summary>
    public const int MaxSide = 1024;

    private static readonly byte[] Signature = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];

    private static readonly uint[] CrcTable = MakeCrcTable();

    /// <summary>The image in <paramref name="png"/>, or <c>null</c> when it is not a PNG this reader takes.</summary>
    public static IconImage? Read(byte[] png)
    {
        try
        {
            return Decode(png);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>The PNG file of <paramref name="image"/>: RGBA, 8 bits per channel, filter 0 on every row.</summary>
    public static byte[] Write(IconImage image)
    {
        int stride = image.Width * 4;
        byte[] raw = new byte[image.Height * (stride + 1)];
        for (int y = 0; y < image.Height; y++)
        {
            Buffer.BlockCopy(image.Rgba, y * stride, raw, (y * (stride + 1)) + 1, stride);
        }

        byte[] compressed;
        using (MemoryStream packed = new MemoryStream())
        {
            using (ZLibStream zlib = new ZLibStream(packed, CompressionLevel.Optimal, leaveOpen: true))
            {
                zlib.Write(raw);
            }

            compressed = packed.ToArray();
        }

        byte[] header = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(header, (uint)image.Width);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), (uint)image.Height);
        header[8] = 8;
        header[9] = 6;

        using MemoryStream file = new MemoryStream();
        file.Write(Signature);
        WriteChunk(file, "IHDR", header);
        WriteChunk(file, "IDAT", compressed);
        WriteChunk(file, "IEND", []);
        return file.ToArray();
    }

    /// <summary>The CRC-32 (ISO 3309, as in PNG) of <paramref name="bytes"/>.</summary>
    public static uint Crc32(ReadOnlySpan<byte> bytes)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte b in bytes)
        {
            crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        }

        return crc ^ 0xFFFFFFFF;
    }

    private static IconImage? Decode(byte[] png)
    {
        if (png.Length < Signature.Length || !png.AsSpan(0, Signature.Length).SequenceEqual(Signature))
        {
            return null;
        }

        int width = 0;
        int height = 0;
        int channels = 0;
        bool sawHeader = false;
        using MemoryStream data = new MemoryStream();
        int at = Signature.Length;
        while (at + 12 <= png.Length)
        {
            uint length = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(at));
            if (length > (uint)(png.Length - at - 12))
            {
                return null;
            }

            string type = System.Text.Encoding.ASCII.GetString(png, at + 4, 4);
            ReadOnlySpan<byte> body = png.AsSpan(at + 8, (int)length);
            at += 12 + (int)length;
            if (type == "IHDR")
            {
                if (body.Length != 13)
                {
                    return null;
                }

                uint w = BinaryPrimitives.ReadUInt32BigEndian(body);
                uint h = BinaryPrimitives.ReadUInt32BigEndian(body[4..]);
                byte depth = body[8];
                byte colour = body[9];
                if (w < 1 || h < 1 || w > MaxSide || h > MaxSide || depth != 8 || (colour != 2 && colour != 6)
                    || body[10] != 0 || body[11] != 0 || body[12] != 0)
                {
                    return null;
                }

                width = (int)w;
                height = (int)h;
                channels = colour == 6 ? 4 : 3;
                sawHeader = true;
            }
            else if (type == "IDAT")
            {
                if (!sawHeader)
                {
                    return null;
                }

                data.Write(body);
            }
            else if (type == "IEND")
            {
                break;
            }
        }

        if (!sawHeader)
        {
            return null;
        }

        int stride = width * channels;
        byte[] raw = new byte[height * (stride + 1)];
        data.Position = 0;
        using (ZLibStream zlib = new ZLibStream(data, CompressionMode.Decompress))
        {
            zlib.ReadExactly(raw);
        }

        byte[] rgba = new byte[width * height * 4];
        byte[] previous = new byte[stride];
        byte[] line = new byte[stride];
        for (int y = 0; y < height; y++)
        {
            int start = y * (stride + 1);
            byte filter = raw[start];
            Buffer.BlockCopy(raw, start + 1, line, 0, stride);
            if (!Unfilter(filter, line, previous, channels))
            {
                return null;
            }

            for (int x = 0; x < width; x++)
            {
                int to = ((y * width) + x) * 4;
                int from = x * channels;
                rgba[to] = line[from];
                rgba[to + 1] = line[from + 1];
                rgba[to + 2] = line[from + 2];
                rgba[to + 3] = channels == 4 ? line[from + 3] : (byte)255;
            }

            (previous, line) = (line, previous);
        }

        return new IconImage(width, height, rgba);
    }

    // Undoes the row filter in place; false for an unknown filter.
    private static bool Unfilter(byte filter, byte[] line, byte[] previous, int channels)
    {
        for (int i = 0; i < line.Length; i++)
        {
            int left = i >= channels ? line[i - channels] : 0;
            int up = previous[i];
            int upLeft = i >= channels ? previous[i - channels] : 0;
            int predicted;
            switch (filter)
            {
                case 0:
                    predicted = 0;
                    break;
                case 1:
                    predicted = left;
                    break;
                case 2:
                    predicted = up;
                    break;
                case 3:
                    predicted = (left + up) / 2;
                    break;
                case 4:
                    predicted = Paeth(left, up, upLeft);
                    break;
                default:
                    return false;
            }

            line[i] = (byte)(line[i] + predicted);
        }

        return true;
    }

    private static int Paeth(int left, int up, int upLeft)
    {
        int p = left + up - upLeft;
        int toLeft = Math.Abs(p - left);
        int toUp = Math.Abs(p - up);
        int toUpLeft = Math.Abs(p - upLeft);
        if (toLeft <= toUp && toLeft <= toUpLeft)
        {
            return left;
        }

        return toUp <= toUpLeft ? up : upLeft;
    }

    private static void WriteChunk(Stream file, string type, byte[] body)
    {
        byte[] head = new byte[8];
        BinaryPrimitives.WriteUInt32BigEndian(head, (uint)body.Length);
        System.Text.Encoding.ASCII.GetBytes(type, head.AsSpan(4));
        file.Write(head);
        file.Write(body);
        byte[] typed = new byte[4 + body.Length];
        Buffer.BlockCopy(head, 4, typed, 0, 4);
        Buffer.BlockCopy(body, 0, typed, 4, body.Length);
        byte[] crc = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crc, Crc32(typed));
        file.Write(crc);
    }

    private static uint[] MakeCrcTable()
    {
        uint[] table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            }

            table[n] = c;
        }

        return table;
    }
}
