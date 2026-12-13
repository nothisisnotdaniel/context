using System.Text;

namespace Context;

/// <summary>
/// One inline image reference <c>![alt](dest)</c> found by <see cref="ImportImages.Find"/>: the byte range of its
/// destination (<c>&lt;dest&gt;</c> with its brackets) and the destination text (backslash escapes removed, then
/// percent-decoded as UTF-8; kept as written when that decoding fails).
/// </summary>
internal sealed record ImportImageReference
{
    public ImportImageReference(int start, int length, string destination)
    {
        Start = start;
        Length = length;
        Destination = destination;
    }

    /// <summary>The first byte of the destination in the content.</summary>
    public int Start { get; }

    /// <summary>The destination's length in bytes (angle brackets included).</summary>
    public int Length { get; }

    /// <summary>The destination as a path.</summary>
    public string Destination { get; }

    public override string ToString() => nameof(ImportImageReference);
}

/// <summary>
/// The image references of an imported Markdown file (job 597). Pure: reads no file. <see cref="Find"/> returns every
/// inline image <c>![alt](dest)</c>, <c>![alt](dest "title")</c> and <c>![alt](&lt;dest&gt;)</c> outside fenced code
/// blocks (<c>```</c>, <c>~~~</c>) and code spans whose destination has no URL scheme (<c>http:</c>, <c>data:</c>,
/// <c>file:</c>, any <c>scheme:</c> of two or more characters; a drive letter <c>C:</c> is a path).
/// Reference-style images, HTML <c>&lt;img&gt;</c> and Obsidian <c>![[x]]</c> are not inline images.
/// <see cref="Rewrite"/> replaces only the given destination ranges; every other byte stays as it was.
/// </summary>
internal static class ImportImages
{
    /// <summary>
    /// The longest alt text, destination and title one reference may have, in bytes; a longer one is no image. They
    /// bound the work of each <c>![</c>, so a crafted file is scanned in linear time.
    /// </summary>
    public const int MaxAltBytes = 1000;

    /// <summary>The longest destination, in bytes (see <see cref="MaxAltBytes"/>).</summary>
    public const int MaxDestinationBytes = 4096;

    /// <summary>The longest title, in bytes (see <see cref="MaxAltBytes"/>).</summary>
    public const int MaxTitleBytes = 1000;

    /// <summary>
    /// The scan budget of <see cref="Find"/>: this many bytes looked at per byte of content, plus
    /// <see cref="ScanBudgetBase"/>.
    /// </summary>
    public const long ScanBudgetFactor = 16;

    /// <summary>The fixed part of the scan budget (1 MB).</summary>
    public const long ScanBudgetBase = 1024 * 1024;

    private const string AsciiPunctuation = "!\"#$%&'()*+,-./:;<=>?@[\\]^_`{|}~";

    private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

    /// <summary>The local image references of <paramref name="content"/>, in text order.</summary>
    public static IReadOnlyList<ImportImageReference> Find(byte[] content) => Find(content, links: false);

    /// <summary>
    /// Like <see cref="Find(byte[])"/>; with <paramref name="links"/> also every inline link <c>[text](dest)</c> by the
    /// same rules (job 662, the LogSeq import's assets), in text order.
    /// </summary>
    public static IReadOnlyList<ImportImageReference> Find(byte[] content, bool links)
    {
        List<ImportImageReference> found = [];
        int n = content.Length;
        int i = content.Length >= 3 && content[0] == 0xEF && content[1] == 0xBB && content[2] == 0xBF ? 3 : 0;
        bool lineStart = true;
        byte fence = 0;
        int fenceLength = 0;

        // Backtick runs of a given length that have no closer up to the given position (the paragraph's end): an
        // opener of that length before that position is plain text, so no run is searched twice (linear time).
        Dictionary<int, int> noCloserBefore = [];

        // Each "![" that is no image may look ahead up to the caps; the bytes looked at add up to at most this budget,
        // so a crafted file costs linear time. Real files stay far below it; past it the rest is left as written.
        long budget = ScanBudgetFactor * (long)n + ScanBudgetBase;
        while (i < n)
        {
            if (lineStart)
            {
                lineStart = false;
                int lineEnd = LineEnd(content, i);
                if (fence != 0)
                {
                    if (IsFenceClose(content, i, lineEnd, fence, fenceLength))
                    {
                        fence = 0;
                    }

                    i = NextLine(content, lineEnd);
                    lineStart = true;
                    continue;
                }

                if (IsFenceOpen(content, i, lineEnd, out byte opened, out int openedLength))
                {
                    fence = opened;
                    fenceLength = openedLength;
                    i = NextLine(content, lineEnd);
                    lineStart = true;
                    continue;
                }
            }

            byte b = content[i];
            if (b == (byte)'\n')
            {
                lineStart = true;
                i++;
                continue;
            }

            if (b == (byte)'\\')
            {
                i += i + 1 < n && content[i + 1] != (byte)'\n' ? 2 : 1;
                continue;
            }

            if (b == (byte)'`')
            {
                int run = RunLength(content, i, (byte)'`');
                int after = i + run;
                if (noCloserBefore.TryGetValue(run, out int limit) && i < limit)
                {
                    i = after;
                    continue;
                }

                int close = FindCloser(content, after, run, out int paragraphEnd);
                if (close < 0)
                {
                    noCloserBefore[run] = paragraphEnd;
                    i = after;
                    continue;
                }

                // A code span may span lines; whatever follows it continues the same line.
                i = close + run;
                continue;
            }

            if (b == (byte)'!' && i + 1 < n && content[i + 1] == (byte)'[')
            {
                bool isImage = TryImage(content, i, 2, out ImportImageReference? image, out int end);
                budget -= end - i;
                if (budget < 0)
                {
                    break;
                }

                if (isImage)
                {
                    if (image is not null)
                    {
                        found.Add(image);
                    }

                    i = end;
                    continue;
                }

                i += 2;
                continue;
            }

            if (links && b == (byte)'[')
            {
                bool isLink = TryImage(content, i, 1, out ImportImageReference? link, out int end);
                budget -= end - i;
                if (budget < 0)
                {
                    break;
                }

                if (isLink)
                {
                    if (link is not null)
                    {
                        found.Add(link);
                    }

                    i = end;
                    continue;
                }

                i++;
                continue;
            }

            i++;
        }

        return found;
    }

    /// <summary>
    /// <paramref name="content"/> with each destination in <paramref name="map"/> replaced by its UTF-8 text (an angle
    /// bracket destination loses its brackets); ranges that overlap an earlier one are skipped. Every other byte (BOM,
    /// CRLF, invalid UTF-8, the title) is kept.
    /// </summary>
    public static byte[] Rewrite(byte[] content, IReadOnlyDictionary<ImportImageReference, string> map)
    {
        using MemoryStream output = new MemoryStream(content.Length);
        int at = 0;
        foreach (KeyValuePair<ImportImageReference, string> entry in map.OrderBy(e => e.Key.Start))
        {
            ImportImageReference reference = entry.Key;
            if (reference.Start < at || reference.Start + reference.Length > content.Length)
            {
                continue;
            }

            output.Write(content, at, reference.Start - at);
            output.Write(Encoding.UTF8.GetBytes(entry.Value));
            at = reference.Start + reference.Length;
        }

        output.Write(content, at, content.Length - at);
        return output.ToArray();
    }

    /// <summary>
    /// True when <paramref name="destination"/> starts with a URL scheme: an ASCII letter, then at least one more
    /// letter, digit, <c>+</c>, <c>-</c> or <c>.</c>, then <c>:</c>. A single letter and <c>:</c> is a drive.
    /// </summary>
    public static bool HasScheme(string destination)
    {
        int colon = destination.IndexOf(':');
        if (colon < 2 || !char.IsAsciiLetter(destination[0]))
        {
            return false;
        }

        for (int k = 1; k < colon; k++)
        {
            char c = destination[k];
            if (!(char.IsAsciiLetterOrDigit(c) || c is '+' or '-' or '.'))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// The full path of <paramref name="destination"/>: a fully qualified path as is, else relative to
    /// <paramref name="folder"/> (<c>..</c> and <c>./</c> resolved). Only string work happens here, never a file-system
    /// call. The result is an allow-list (<see cref="IsAllowedPath"/>): a local path (Windows <c>C:\…</c>; elsewhere a
    /// single leading <c>/</c>, not under <c>/net</c> or <c>/Network</c>, any case), or a file on the very share or
    /// autofs host <paramref name="folder"/> itself is on. Everything else is <c>null</c>: UNC, <c>//host</c>,
    /// <c>\\?\</c>, <c>\\.\</c>, <c>\??\</c>, a rooted path that is not fully qualified (<c>\x</c>, <c>C:x</c>), and a
    /// path that is not valid.
    /// </summary>
    public static string? ResolvePath(string folder, string destination)
    {
        try
        {
            // As written, two leading slashes in any mix (UNC, //host, \\?\, \\.\) or \??\ are refused on every OS,
            // before GetFullPath could fold them into something that looks local.
            string slashed = destination.Replace('\\', '/');
            if (slashed.StartsWith("//", StringComparison.Ordinal) || IsDevicePrefix(destination))
            {
                return null;
            }

            string full;
            if (Path.IsPathFullyQualified(destination))
            {
                full = Path.GetFullPath(destination);
            }
            else if (Path.IsPathRooted(destination))
            {
                return null;
            }
            else
            {
                full = Path.GetFullPath(Path.Combine(folder, destination));
            }

            return IsAllowedPath(full, folder, OperatingSystem.IsWindows()) ? full : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// True when the full path <paramref name="full"/> may be looked at for an import from <paramref name="folder"/>:
    /// <see cref="IsLocalPath"/>, or a share file (<see cref="ShareRoot"/>) on the same share or autofs host as
    /// <paramref name="folder"/> (ignoring case). <paramref name="windows"/> picks the rules, so both are tested on
    /// every OS.
    /// </summary>
    public static bool IsAllowedPath(string full, string folder, bool windows)
    {
        if (IsLocalPath(full, windows))
        {
            return true;
        }

        string? root = ShareRoot(full, windows);
        return root is not null
            && string.Equals(root, ShareRoot(folder, windows), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// True for a local full path: on Windows a drive letter, <c>:</c> and a separator (<c>C:\</c>, <c>C:/</c>) and no
    /// <c>\??\</c>-style prefix; elsewhere one leading <c>/</c> (not <c>//</c>) and not <c>/net</c> or
    /// <c>/Network</c> or below them, in any case (macOS autofs mounts the named host there on first access).
    /// </summary>
    public static bool IsLocalPath(string full, bool windows)
    {
        if (windows)
        {
            return full.Length >= 3 && char.IsAsciiLetter(full[0]) && full[1] == ':' && full[2] is ('\\' or '/');
        }

        return full.StartsWith('/') && !full.StartsWith("//", StringComparison.Ordinal) && AutofsHost(full) is null;
    }

    // Any device or NT prefix (\\?\, \\.\, \??\) in any mix of slashes: never resolved at all.
    private static bool IsDevicePrefix(string path)
    {
        string slashed = path.Replace('\\', '/');
        return slashed.StartsWith("//?/", StringComparison.Ordinal)
            || slashed.StartsWith("//./", StringComparison.Ordinal)
            || slashed.StartsWith("/??/", StringComparison.Ordinal);
    }

    // The share a full path is on, as "//host/share" (Windows UNC, not \\?\ or \\.\) or "/net/host" (autofs, any
    // case, also /Network/...); null for anything else.
    private static string? ShareRoot(string full, bool windows)
    {
        if (windows)
        {
            if (!full.StartsWith(@"\\", StringComparison.Ordinal) || IsDevicePrefix(full))
            {
                return null;
            }

            string[] parts = full[2..].Split('\\', '/');
            return parts.Length >= 2 && parts[0].Length > 0 && parts[1].Length > 0
                ? "//" + parts[0] + "/" + parts[1]
                : null;
        }

        return AutofsHost(full);
    }

    // "<prefix>/<host>" (lower-cased prefix) for a path under /net or /Network in any case, also under the data
    // volume's /System/Volumes/Data/net and /System/Volumes/Data/Network (macOS 10.15+ keeps the autofs triggers
    // there); the prefix itself counts too (host empty). Null for any other path.
    private static string? AutofsHost(string full)
    {
        foreach (string prefix in new[] { "/net", "/network", "/system/volumes/data/net", "/system/volumes/data/network" })
        {
            if (full.Equals(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return prefix + "/";
            }

            if (full.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase))
            {
                string rest = full[(prefix.Length + 1)..];
                int slash = rest.IndexOf('/');
                return prefix + "/" + (slash < 0 ? rest : rest[..slash]);
            }
        }

        return null;
    }

    // Parses an image at start ("![", opener 2) or a link ("[", opener 1). True when it is one; image is null when its
    // destination has a scheme or is empty. end is the byte after the closing ")", or, when it is none, the byte after
    // the farthest one looked at.
    private static bool TryImage(byte[] content, int start, int opener, out ImportImageReference? image, out int end)
    {
        image = null;
        end = start;
        int n = content.Length;
        int i = start + opener;
        int depth = 0;
        while (true)
        {
            if (i >= n || content[i] == (byte)'\n' || content[i] == (byte)'\r' || i - start > MaxAltBytes)
            {
                end = Math.Min(i + 1, n);
                return false;
            }

            byte b = content[i];
            if (b == (byte)'\\' && i + 1 < n)
            {
                i += 2;
                continue;
            }

            if (b == (byte)'[')
            {
                depth++;
            }
            else if (b == (byte)']')
            {
                if (depth == 0)
                {
                    break;
                }

                depth--;
            }

            i++;
        }

        i++;
        if (i >= n || content[i] != (byte)'(')
        {
            end = Math.Min(i + 1, n);
            return false;
        }

        i++;
        i = SkipSpaces(content, i, allowNewline: true);
        if (i >= n)
        {
            end = Math.Min(i + 1, n);
            return false;
        }

        int destStart = i;
        string raw;
        if (content[i] == (byte)'<')
        {
            i++;
            int inner = i;
            while (i < n && content[i] != (byte)'>')
            {
                if (content[i] == (byte)'\n' || content[i] == (byte)'\r' || content[i] == (byte)'<'
                    || i - inner > MaxDestinationBytes)
                {
                    end = Math.Min(i + 1, n);
                    return false;
                }

                i += content[i] == (byte)'\\' && i + 1 < n ? 2 : 1;
            }

            if (i >= n)
            {
                end = Math.Min(i + 1, n);
                return false;
            }

            raw = Decode(content, inner, i - inner);
            i++;
        }
        else
        {
            int parens = 0;
            while (i < n)
            {
                byte b = content[i];
                if (b <= 0x20 || b == 0x7F)
                {
                    break;
                }

                if (i - destStart > MaxDestinationBytes)
                {
                    end = Math.Min(i + 1, n);
                    return false;
                }

                if (b == (byte)'\\' && i + 1 < n && content[i + 1] > 0x20)
                {
                    i += 2;
                    continue;
                }

                if (b == (byte)'(')
                {
                    parens++;
                }
                else if (b == (byte)')')
                {
                    if (parens == 0)
                    {
                        break;
                    }

                    parens--;
                }

                i++;
            }

            if (parens != 0)
            {
                end = Math.Min(i + 1, n);
                return false;
            }

            raw = Decode(content, destStart, i - destStart);
        }

        int destEnd = i;
        int afterDest = SkipSpaces(content, i, allowNewline: true);
        if (afterDest < n && afterDest > destEnd && content[afterDest] is (byte)'"' or (byte)'\'' or (byte)'(')
        {
            byte closer = content[afterDest] == (byte)'(' ? (byte)')' : content[afterDest];
            int t = afterDest + 1;
            while (t < n && content[t] != closer)
            {
                if (t - afterDest > MaxTitleBytes)
                {
                    end = Math.Min(t + 1, n);
                    return false;
                }

                t += content[t] == (byte)'\\' && t + 1 < n ? 2 : 1;
            }

            if (t >= n)
            {
                end = Math.Min(t + 1, n);
                return false;
            }

            afterDest = SkipSpaces(content, t + 1, allowNewline: true);
        }

        if (afterDest >= n || content[afterDest] != (byte)')')
        {
            end = Math.Min(afterDest + 1, n);
            return false;
        }

        end = afterDest + 1;
        string destination = PercentDecode(Unescape(raw));
        if (destination.Length > 0 && !HasScheme(destination))
        {
            image = new ImportImageReference(destStart, destEnd - destStart, destination);
        }

        return true;
    }

    private static string Decode(byte[] content, int start, int length) => Encoding.UTF8.GetString(content, start, length);

    // Removes the backslash before ASCII punctuation (CommonMark escapes); a Windows "\" before a letter stays.
    private static string Unescape(string text)
    {
        if (!text.Contains('\\'))
        {
            return text;
        }

        StringBuilder result = new StringBuilder(text.Length);
        for (int k = 0; k < text.Length; k++)
        {
            if (text[k] == '\\' && k + 1 < text.Length && AsciiPunctuation.Contains(text[k + 1], StringComparison.Ordinal))
            {
                k++;
            }

            result.Append(text[k]);
        }

        return result.ToString();
    }

    // %XX sequences as UTF-8; the text as written when a sequence is malformed or the bytes aren't valid UTF-8.
    private static string PercentDecode(string text)
    {
        if (!text.Contains('%'))
        {
            return text;
        }

        List<byte> bytes = [];
        for (int k = 0; k < text.Length; k++)
        {
            char c = text[k];
            if (c == '%')
            {
                if (k + 2 >= text.Length || !char.IsAsciiHexDigit(text[k + 1]) || !char.IsAsciiHexDigit(text[k + 2]))
                {
                    return text;
                }

                bytes.Add(Convert.ToByte(text.Substring(k + 1, 2), 16));
                k += 2;
                continue;
            }

            bytes.AddRange(Encoding.UTF8.GetBytes(c.ToString()));
        }

        try
        {
            return StrictUtf8.GetString(bytes.ToArray());
        }
        catch (DecoderFallbackException)
        {
            return text;
        }
    }

    private static int SkipSpaces(byte[] content, int i, bool allowNewline)
    {
        bool newline = false;
        while (i < content.Length)
        {
            byte b = content[i];
            if (b == (byte)' ' || b == (byte)'\t')
            {
                i++;
            }
            else if (allowNewline && !newline && (b == (byte)'\n' || b == (byte)'\r'))
            {
                if (b == (byte)'\n')
                {
                    newline = true;
                }

                i++;
            }
            else
            {
                break;
            }
        }

        return i;
    }

    private static int RunLength(byte[] content, int i, byte b)
    {
        int start = i;
        while (i < content.Length && content[i] == b)
        {
            i++;
        }

        return i - start;
    }

    // The start of the next backtick run of exactly run backticks before the paragraph ends (a blank line), else -1
    // with paragraphEnd set to where the search stopped.
    private static int FindCloser(byte[] content, int i, int run, out int paragraphEnd)
    {
        int n = content.Length;
        while (i < n)
        {
            byte b = content[i];
            if (b == (byte)'\n' && IsBlankLine(content, i + 1))
            {
                paragraphEnd = i + 1;
                return -1;
            }

            if (b == (byte)'`')
            {
                int length = RunLength(content, i, (byte)'`');
                if (length == run)
                {
                    paragraphEnd = n;
                    return i;
                }

                i += length;
                continue;
            }

            i++;
        }

        paragraphEnd = n;
        return -1;
    }

    private static bool IsBlankLine(byte[] content, int i)
    {
        while (i < content.Length && content[i] is (byte)' ' or (byte)'\t' or (byte)'\r')
        {
            i++;
        }

        return i >= content.Length || content[i] == (byte)'\n';
    }

    private static int LineEnd(byte[] content, int i)
    {
        int newline = Array.IndexOf(content, (byte)'\n', i);
        return newline < 0 ? content.Length : newline;
    }

    private static int NextLine(byte[] content, int lineEnd) => lineEnd < content.Length ? lineEnd + 1 : lineEnd;

    // A fence opens with up to 3 spaces, then at least 3 backticks or tildes; a backtick fence's info has no backtick.
    private static bool IsFenceOpen(byte[] content, int i, int lineEnd, out byte fence, out int length)
    {
        fence = 0;
        length = 0;
        int at = Indent(content, i, lineEnd);
        if (at < 0 || at >= lineEnd || content[at] is not ((byte)'`' or (byte)'~'))
        {
            return false;
        }

        byte b = content[at];
        int run = RunLength(content, at, b);
        if (run < 3)
        {
            return false;
        }

        if (b == (byte)'`' && Array.IndexOf(content, (byte)'`', at + run, Math.Max(0, lineEnd - at - run)) >= 0)
        {
            return false;
        }

        fence = b;
        length = run;
        return true;
    }

    // A fence closes with up to 3 spaces, at least as many of its character, then only spaces.
    private static bool IsFenceClose(byte[] content, int i, int lineEnd, byte fence, int length)
    {
        int at = Indent(content, i, lineEnd);
        if (at < 0)
        {
            return false;
        }

        int run = RunLength(content, at, fence);
        if (run < length || at + run > lineEnd)
        {
            return false;
        }

        for (int k = at + run; k < lineEnd; k++)
        {
            if (content[k] is not ((byte)' ' or (byte)'\t' or (byte)'\r'))
            {
                return false;
            }
        }

        return true;
    }

    // The first byte after at most 3 spaces of indent, or -1 for a deeper indent.
    private static int Indent(byte[] content, int i, int lineEnd)
    {
        int spaces = 0;
        while (i < lineEnd && content[i] == (byte)' ')
        {
            spaces++;
            i++;
        }

        return spaces > 3 ? -1 : i;
    }
}
