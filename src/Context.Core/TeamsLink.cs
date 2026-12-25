namespace Context;

/// <summary>
/// Whether calendar text holds a Microsoft Teams join link (job 986). The text is untrusted: at most
/// <see cref="MaxScan"/> characters are scanned, once, with no regexes, and only the answer is kept; the link itself
/// is never stored or shown.
/// </summary>
internal static class TeamsLink
{
    /// <summary>The most characters of one text that are scanned.</summary>
    public const int MaxScan = 65536;

    private static readonly string[] Prefixes =
    [
        "https://teams.microsoft.com/l/meetup-join/",
        "https://teams.microsoft.com/meet/",
        "https://teams.live.com/meet/",
    ];

    /// <summary>
    /// True when the first <see cref="MaxScan"/> characters of <paramref name="text"/> hold one of the Teams join
    /// link starts in full (ignoring case); false for <c>null</c> or empty text.
    /// </summary>
    public static bool Has(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        ReadOnlySpan<char> scanned = text.AsSpan(0, Math.Min(text.Length, MaxScan));
        for (int i = 0; i < scanned.Length; i++)
        {
            if (scanned[i] != 'h' && scanned[i] != 'H')
            {
                continue;
            }

            ReadOnlySpan<char> rest = scanned[i..];
            foreach (string prefix in Prefixes)
            {
                if (rest.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }
}
