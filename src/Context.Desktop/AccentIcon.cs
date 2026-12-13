using System.Buffers.Binary;
using System.Globalization;

namespace Context;

/// <summary>
/// The running app's icon with the bookmark in the theme's accent (job 663): pure image work, no files. The layers are
/// <c>Assets/Context-base.png</c> (the book without the bookmark) and <c>Assets/Context-bookmark.png</c> (the
/// bookmark's coverage in its alpha), both made by <c>make-icons.sh</c>; <see cref="AppIcon.Layers"/> reads them.
/// </summary>
internal static class AccentIcon
{
    /// <summary>The square sizes of <see cref="Ico"/>'s PNG entries.</summary>
    public static readonly IReadOnlyList<int> IcoSizes = [16, 32, 48, 256];

    private const string AccentKey = "accent";

    /// <summary>
    /// The bookmark's colour for a theme: the checked custom <c>accent</c> of <paramref name="colours"/> (lower-case
    /// <c>#rrggbb</c>) when it has one, else that of <paramref name="cardColours"/> (a Cream theme such as the Dim Cream
    /// preset that sets its accent only for the cards), else <paramref name="baseTheme"/>'s built-in accent (Cream's
    /// frame set).
    /// </summary>
    public static string Accent(
        AppTheme baseTheme, IReadOnlyDictionary<string, string> colours, IReadOnlyDictionary<string, string> cardColours)
    {
        if (ThemeColours.Checked(colours).TryGetValue(AccentKey, out string? own))
        {
            return own;
        }

        if (ThemeColours.Checked(cardColours).TryGetValue(AccentKey, out string? cards))
        {
            return cards;
        }

        return ThemeColours.BuiltIn(baseTheme)[AccentKey];
    }

    /// <summary>
    /// <paramref name="accent"/> (<c>#rrggbb</c>) painted over <paramref name="baseImage"/> through the alpha of
    /// <paramref name="bookmark"/> (source-over); the bookmark's own colours are not used. Both images have the same size.
    /// </summary>
    public static IconImage Compose(IconImage baseImage, IconImage bookmark, string accent)
    {
        if (baseImage.Width != bookmark.Width || baseImage.Height != bookmark.Height)
        {
            throw new ArgumentException("The layers differ in size.", nameof(bookmark));
        }

        if (!ThemeColours.IsColour(accent))
        {
            throw new ArgumentException("The accent is not #rrggbb.", nameof(accent));
        }

        int red = int.Parse(accent.AsSpan(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        int green = int.Parse(accent.AsSpan(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        int blue = int.Parse(accent.AsSpan(5, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        byte[] under = baseImage.Rgba;
        byte[] cover = bookmark.Rgba;
        byte[] result = new byte[under.Length];
        for (int at = 0; at < under.Length; at += 4)
        {
            int a = cover[at + 3];
            if (a == 0)
            {
                Buffer.BlockCopy(under, at, result, at, 4);
                continue;
            }

            // Straight alpha: out = (accent * a + base * baseAlpha * (1 - a)) / outAlpha, all in 0..255.
            int baseAlpha = under[at + 3];
            int keep = baseAlpha * (255 - a);
            int outAlpha255 = (a * 255) + keep;
            result[at] = Mix(red, under[at], a, keep, outAlpha255);
            result[at + 1] = Mix(green, under[at + 1], a, keep, outAlpha255);
            result[at + 2] = Mix(blue, under[at + 2], a, keep, outAlpha255);
            result[at + 3] = (byte)((outAlpha255 + 127) / 255);
        }

        return new IconImage(baseImage.Width, baseImage.Height, result);
    }

    /// <summary>The PNG file of <paramref name="image"/> (the Dock icon, and the window icon off Windows).</summary>
    public static byte[] Png(IconImage image) => IconPng.Write(image);

    /// <summary>
    /// The Windows icon file of <paramref name="image"/>: one PNG entry for each of <see cref="IcoSizes"/>, each scaled
    /// down by an alpha-weighted area average (see <see cref="Scale"/>); 256 is stored as width byte 0.
    /// </summary>
    public static byte[] Ico(IconImage image)
    {
        List<byte[]> entries = [.. IcoSizes.Select(size => IconPng.Write(Scale(image, size)))];
        int directory = 6 + (16 * entries.Count);
        using MemoryStream file = new MemoryStream();
        byte[] header = new byte[6];
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4), (ushort)entries.Count);
        file.Write(header);
        int offset = directory;
        for (int i = 0; i < entries.Count; i++)
        {
            byte[] entry = new byte[16];
            byte side = IcoSizes[i] >= 256 ? (byte)0 : (byte)IcoSizes[i];
            entry[0] = side;
            entry[1] = side;
            BinaryPrimitives.WriteUInt16LittleEndian(entry.AsSpan(4), 1);
            BinaryPrimitives.WriteUInt16LittleEndian(entry.AsSpan(6), 32);
            BinaryPrimitives.WriteUInt32LittleEndian(entry.AsSpan(8), (uint)entries[i].Length);
            BinaryPrimitives.WriteUInt32LittleEndian(entry.AsSpan(12), (uint)offset);
            file.Write(entry);
            offset += entries[i].Length;
        }

        foreach (byte[] entry in entries)
        {
            file.Write(entry);
        }

        return file.ToArray();
    }

    /// <summary>
    /// <paramref name="image"/> scaled to <paramref name="size"/> x <paramref name="size"/> px: each target pixel is the
    /// average of the source pixels it covers, weighted by the share of each one it covers (a source pixel cut by the
    /// target pixel's edge counts in part) and, for the colour, by the source pixel's alpha, so a transparent pixel adds
    /// no colour.
    /// </summary>
    public static IconImage Scale(IconImage image, int size)
    {
        (int First, double[] Weights)[] columns = Spans(image.Width, size);
        (int First, double[] Weights)[] rows = Spans(image.Height, size);
        byte[] result = new byte[size * size * 4];
        byte[] source = image.Rgba;
        for (int ty = 0; ty < size; ty++)
        {
            (int firstRow, double[] rowWeights) = rows[ty];
            for (int tx = 0; tx < size; tx++)
            {
                (int firstColumn, double[] columnWeights) = columns[tx];
                double area = 0;
                double alpha = 0;
                double red = 0;
                double green = 0;
                double blue = 0;
                for (int j = 0; j < rowWeights.Length; j++)
                {
                    for (int i = 0; i < columnWeights.Length; i++)
                    {
                        double weight = rowWeights[j] * columnWeights[i];
                        int at = ((((firstRow + j) * image.Width) + firstColumn + i) * 4);
                        double a = source[at + 3] * weight;
                        area += weight;
                        alpha += a;
                        red += source[at] * a;
                        green += source[at + 1] * a;
                        blue += source[at + 2] * a;
                    }
                }

                int to = ((ty * size) + tx) * 4;
                if (alpha > 0)
                {
                    result[to] = ToByte(red / alpha);
                    result[to + 1] = ToByte(green / alpha);
                    result[to + 2] = ToByte(blue / alpha);
                }

                result[to + 3] = ToByte(alpha / area);
            }
        }

        return new IconImage(size, size, result);
    }

    // For each target pixel along one side: the first source pixel it touches and the share it covers of each source
    // pixel from there on (1 inside, a fraction where its edge cuts one).
    private static (int First, double[] Weights)[] Spans(int sourceSide, int targetSide)
    {
        (int First, double[] Weights)[] spans = new (int, double[])[targetSide];
        double step = (double)sourceSide / targetSide;
        for (int t = 0; t < targetSide; t++)
        {
            double start = t * step;
            double end = Math.Min(sourceSide, (t + 1) * step);
            int first = (int)Math.Floor(start);
            int last = Math.Min(sourceSide - 1, (int)Math.Ceiling(end) - 1);
            double[] weights = new double[last - first + 1];
            for (int s = first; s <= last; s++)
            {
                weights[s - first] = Math.Max(0, Math.Min(end, s + 1) - Math.Max(start, s));
            }

            spans[t] = (first, weights);
        }

        return spans;
    }

    private static byte Mix(int accent, int under, int a, int keep, int outAlpha255)
    {
        if (outAlpha255 == 0)
        {
            return 0;
        }

        return (byte)Math.Clamp(((accent * a * 255) + (under * keep) + (outAlpha255 / 2)) / outAlpha255, 0, 255);
    }

    private static byte ToByte(double value) => (byte)Math.Clamp(Math.Round(value), 0, 255);
}
