namespace Context;

/// <summary>
/// The CRC-32 of ISO 3309, as PNG and ZIP use it (job 1088: shared by the icon writer and <see cref="GraphRestore"/>).
/// Bytes can come in pieces through <see cref="Append"/>.
/// </summary>
internal struct Crc32
{
    private static readonly uint[] Table = MakeTable();

    // The finished value so far; 0, the struct's default, is the CRC-32 of no bytes.
    private uint value;

    /// <summary>The CRC-32 of the bytes appended so far.</summary>
    public readonly uint Value => value;

    /// <summary>The CRC-32 of <paramref name="bytes"/>.</summary>
    public static uint Of(ReadOnlySpan<byte> bytes)
    {
        Crc32 crc = default;
        crc.Append(bytes);
        return crc.Value;
    }

    /// <summary>Adds <paramref name="bytes"/>.</summary>
    public void Append(ReadOnlySpan<byte> bytes)
    {
        uint crc = ~value;
        foreach (byte b in bytes)
        {
            crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        }

        value = ~crc;
    }

    private static uint[] MakeTable()
    {
        uint[] table = new uint[256];
        for (uint n = 0; n < table.Length; n++)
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
