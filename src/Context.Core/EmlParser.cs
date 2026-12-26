using System.Globalization;
using System.Text;

namespace Context;

/// <summary>
/// Reads an <c>.eml</c> mail (RFC 5322 with MIME) into a <see cref="MailContent"/> (job 1002). Pure and in memory: the
/// bytes are only read, never changed, and nothing outside them is opened or loaded. Headers are unfolded; RFC 2047
/// encoded words (B and Q) are decoded in the subject, the display names and file names, RFC 2231 parameters
/// (<c>filename*=utf-8''…</c>, also in sections) in file names; bodies are decoded from <c>7bit</c>, <c>8bit</c>,
/// <c>binary</c>, <c>quoted-printable</c> and <c>base64</c> and their <c>charset</c>. A multipart mail is walked to
/// <see cref="MaxDepth"/> levels and <see cref="MaxParts"/> parts. The body is the first <c>text/plain</c> part, else
/// the first <c>text/html</c> one; a part with a file name or <c>Content-Disposition: attachment</c> is an attachment,
/// and a <c>message/rfc822</c> part is one named <c>&lt;subject&gt;.eml</c>. A broken base64 part is skipped. A mail
/// address is never kept: a person is its display name only.
/// </summary>
internal static class EmlParser
{
    /// <summary>The deepest multipart nesting walked (the mail itself is level 0).</summary>
    public const int MaxDepth = 10;

    /// <summary>The most parts read, the mail itself included.</summary>
    public const int MaxParts = 100;

    /// <summary>The name of a <c>message/rfc822</c> attachment whose mail has no subject (before <c>.eml</c>).</summary>
    public const string NoSubjectName = "mail";

    /// <summary>The name of an attachment that gives no file name.</summary>
    public const string NoFileName = "attachment";

    // How far an encoded word (=?charset?X?text?=) is looked for, so a header full of "=?" is still read in one pass.
    private const int MaxEncodedWord = 200;

    // The most sections (name*0, name*1, ...) of one RFC 2231 parameter.
    private const int MaxSections = 100;

    // At least one of these makes a header block a mail's.
    private static readonly string[] MailHeaders =
        ["from", "to", "cc", "subject", "date", "message-id", "mime-version", "content-type", "received", "sender", "reply-to"];

    private static readonly string[] Months =
        ["jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec"];

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>The mail in <paramref name="bytes"/>; <c>null</c> when the bytes don't start with a mail's headers.</summary>
    public static MailContent? Parse(byte[] bytes)
    {
        List<KeyValuePair<string, string>>? headers = ReadHeaders(bytes, 0, bytes.Length, mail: true, out int bodyStart);
        if (headers is null || !headers.Any(h => MailHeaders.Contains(h.Key, StringComparer.Ordinal)))
        {
            return null;
        }

        Walker walker = new Walker(bytes);
        walker.Walk(new MailPart(headers, bodyStart, bytes.Length), 0);
        string? from = Get(headers, "from");
        MailPerson? sender = from is null ? null : People(from).FirstOrDefault() ?? new MailPerson(null);
        string? date = Get(headers, "date");
        return new MailContent(
            DecodeWords(Get(headers, "subject") ?? string.Empty).Trim(),
            sender,
            People(Get(headers, "to") ?? string.Empty),
            People(Get(headers, "cc") ?? string.Empty),
            date is null ? null : ParseDate(date),
            walker.Plain ?? walker.Html ?? string.Empty,
            walker.Plain is null && walker.Html is not null,
            walker.Attachments);
    }

    /// <summary>
    /// <paramref name="text"/> with every RFC 2047 encoded word (<c>=?charset?B?…?=</c> or <c>=?charset?Q?…?=</c>)
    /// decoded; whitespace between two encoded words goes, and adjacent words in one charset are decoded together.
    /// A malformed word stays as it is.
    /// </summary>
    internal static string DecodeWords(string text)
    {
        if (!text.Contains("=?", StringComparison.Ordinal))
        {
            return text;
        }

        StringBuilder result = new StringBuilder(text.Length);
        List<byte> pending = [];
        string? pendingCharset = null;
        int i = 0;
        while (i < text.Length)
        {
            int at = text.IndexOf("=?", i, StringComparison.Ordinal);
            if (at < 0)
            {
                break;
            }

            if (!TryWord(text, at, out string charset, out byte[] decoded, out int end))
            {
                Flush(result, pending, ref pendingCharset);
                result.Append(text, i, at + 2 - i);
                i = at + 2;
                continue;
            }

            bool joined = pendingCharset is not null && string.IsNullOrWhiteSpace(text[i..at]);
            if (!joined || !string.Equals(pendingCharset, charset, StringComparison.OrdinalIgnoreCase))
            {
                Flush(result, pending, ref pendingCharset);
                if (!joined)
                {
                    result.Append(text, i, at - i);
                }

                pendingCharset = charset;
            }

            pending.AddRange(decoded);
            i = end;
        }

        Flush(result, pending, ref pendingCharset);
        result.Append(text, i, text.Length - i);
        return result.ToString();
    }

    /// <summary>
    /// The people of an address header (<c>From</c>, <c>To</c>, <c>Cc</c>): one per mailbox, in order. A mailbox
    /// <c>Name &lt;addr&gt;</c> gives its display name (quotes and comments removed, encoded words decoded, whitespace
    /// collapsed); a bare address or a name holding <c>@</c> gives a person without a name. Group names are dropped.
    /// </summary>
    internal static IReadOnlyList<MailPerson> People(string value)
    {
        List<MailPerson> people = [];
        StringBuilder segment = new StringBuilder();
        bool quoted = false;
        int angle = 0;
        int paren = 0;
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (quoted)
            {
                segment.Append(c);
                if (c == '\\' && i + 1 < value.Length)
                {
                    segment.Append(value[++i]);
                }
                else if (c == '"')
                {
                    quoted = false;
                }

                continue;
            }

            if (paren > 0)
            {
                segment.Append(c);
                if (c == '\\' && i + 1 < value.Length)
                {
                    segment.Append(value[++i]);
                }
                else if (c == '(')
                {
                    paren++;
                }
                else if (c == ')')
                {
                    paren--;
                }

                continue;
            }

            switch (c)
            {
                case '"' when angle == 0:
                    quoted = true;
                    segment.Append(c);
                    break;
                case '(':
                    paren++;
                    segment.Append(c);
                    break;
                case '<':
                    angle++;
                    segment.Append(c);
                    break;
                case '>' when angle > 0:
                    angle--;
                    segment.Append(c);
                    break;
                case ':' when angle == 0:
                    // A group's name ("Team: a@x, b@y;") is no person.
                    segment.Clear();
                    break;
                case ',' or ';' when angle == 0:
                    AddPerson(people, segment.ToString());
                    segment.Clear();
                    break;
                default:
                    segment.Append(c);
                    break;
            }
        }

        AddPerson(people, segment.ToString());
        return people;
    }

    /// <summary>An RFC 5322 date (<c>Thu, 24 Dec 2026 10:30:00 +0100</c>, the weekday and seconds optional); <c>null</c> when it can't be read.</summary>
    internal static DateTimeOffset? ParseDate(string value)
    {
        string[] tokens = StripComments(value).Split([' ', '\t', ','], StringSplitOptions.RemoveEmptyEntries);
        int t = 0;
        if (t < tokens.Length && tokens[t].All(char.IsAsciiLetter))
        {
            t++;
        }

        if (tokens.Length - t < 4
            || !int.TryParse(tokens[t], NumberStyles.None, CultureInfo.InvariantCulture, out int day)
            || tokens[t + 1].Length < 3
            || !int.TryParse(tokens[t + 2], NumberStyles.None, CultureInfo.InvariantCulture, out int year))
        {
            return null;
        }

        int month = Array.IndexOf(Months, tokens[t + 1][..3].ToLowerInvariant()) + 1;
        string[] clock = tokens[t + 3].Split(':');
        if (month == 0 || clock.Length is < 2 or > 3
            || !int.TryParse(clock[0], NumberStyles.None, CultureInfo.InvariantCulture, out int hour)
            || !int.TryParse(clock[1], NumberStyles.None, CultureInfo.InvariantCulture, out int minute))
        {
            return null;
        }

        int second = 0;
        if (clock.Length == 3 && !int.TryParse(clock[2], NumberStyles.None, CultureInfo.InvariantCulture, out second))
        {
            return null;
        }

        year = tokens[t + 2].Length switch
        {
            2 => year < 50 ? 2000 + year : 1900 + year,
            3 => 1900 + year,
            _ => year,
        };
        TimeSpan offset = tokens.Length > t + 4 ? Zone(tokens[t + 4]) : TimeSpan.Zero;
        try
        {
            return new DateTimeOffset(year, month, day, hour, minute, Math.Min(second, 59), offset);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    // +hhmm / -hhmm, UT/GMT/Z and the US zones of RFC 822; any other zone counts as UTC.
    private static TimeSpan Zone(string zone)
    {
        if (zone.Length == 5 && zone[0] is '+' or '-'
            && int.TryParse(zone.AsSpan(1, 2), NumberStyles.None, CultureInfo.InvariantCulture, out int hours)
            && int.TryParse(zone.AsSpan(3, 2), NumberStyles.None, CultureInfo.InvariantCulture, out int minutes)
            && hours <= 14 && minutes < 60)
        {
            TimeSpan span = new TimeSpan(hours, minutes, 0);
            return zone[0] == '-' ? -span : span;
        }

        int named = zone.ToUpperInvariant() switch
        {
            "EST" => -5,
            "EDT" => -4,
            "CST" => -6,
            "CDT" => -5,
            "MST" => -7,
            "MDT" => -6,
            "PST" => -8,
            "PDT" => -7,
            _ => 0,
        };
        return TimeSpan.FromHours(named);
    }

    private static string StripComments(string value)
    {
        StringBuilder kept = new StringBuilder(value.Length);
        int depth = 0;
        foreach (char c in value)
        {
            if (c == '(')
            {
                depth++;
            }
            else if (c == ')' && depth > 0)
            {
                depth--;
            }
            else if (depth == 0)
            {
                kept.Append(c);
            }
        }

        return kept.ToString();
    }

    private static void AddPerson(List<MailPerson> people, string segment)
    {
        if (segment.Trim().Length == 0)
        {
            return;
        }

        int lt = TopLevelAngle(segment);
        people.Add(new MailPerson(lt < 0 ? null : DisplayName(segment[..lt])));
    }

    // The index of the first '<' outside quotes and comments; -1 when there is none.
    private static int TopLevelAngle(string segment)
    {
        bool quoted = false;
        int paren = 0;
        for (int i = 0; i < segment.Length; i++)
        {
            char c = segment[i];
            if (c == '\\' && (quoted || paren > 0))
            {
                i++;
            }
            else if (quoted)
            {
                quoted = c != '"';
            }
            else if (c == '(')
            {
                paren++;
            }
            else if (c == ')' && paren > 0)
            {
                paren--;
            }
            else if (paren == 0 && c == '"')
            {
                quoted = true;
            }
            else if (paren == 0 && c == '<')
            {
                return i;
            }
        }

        return -1;
    }

    // The display name: quotes and backslashes of quoted text removed, comments dropped, encoded words decoded,
    // whitespace collapsed; null when empty or when it holds '@' (an address is never kept).
    private static string? DisplayName(string raw)
    {
        StringBuilder name = new StringBuilder(raw.Length);
        bool quoted = false;
        int paren = 0;
        for (int i = 0; i < raw.Length; i++)
        {
            char c = raw[i];
            if (paren > 0)
            {
                if (c == '\\')
                {
                    i++;
                }
                else if (c == '(')
                {
                    paren++;
                }
                else if (c == ')')
                {
                    paren--;
                }

                continue;
            }

            if (c == '\\' && quoted && i + 1 < raw.Length)
            {
                name.Append(raw[++i]);
            }
            else if (c == '"')
            {
                quoted = !quoted;
            }
            else if (c == '(' && !quoted)
            {
                paren++;
            }
            else
            {
                name.Append(c);
            }
        }

        string decoded = TagParser.CollapseWhitespace(DecodeWords(name.ToString())).Trim();
        return decoded.Length == 0 || decoded.Contains('@', StringComparison.Ordinal) ? null : decoded;
    }

    private static void Flush(StringBuilder result, List<byte> pending, ref string? charset)
    {
        if (charset is not null)
        {
            result.Append(Decode([.. pending], charset));
        }

        pending.Clear();
        charset = null;
    }

    // One encoded word at text[at] ("=?"): its charset (without a *language), decoded bytes and the index after "?=".
    private static bool TryWord(string text, int at, out string charset, out byte[] decoded, out int end)
    {
        charset = string.Empty;
        decoded = [];
        end = at;
        int limit = Math.Min(text.Length, at + MaxEncodedWord);
        int q1 = text.IndexOf('?', at + 2, limit - at - 2);
        if (q1 < 0 || q1 == at + 2 || q1 + 3 >= limit || text[q1 + 2] != '?')
        {
            return false;
        }

        char kind = char.ToUpperInvariant(text[q1 + 1]);
        int close = text.IndexOf("?=", q1 + 3, limit - q1 - 3, StringComparison.Ordinal);
        if (kind is not ('B' or 'Q') || close < 0)
        {
            return false;
        }

        string name = text[(at + 2)..q1];
        string payload = text[(q1 + 3)..close];
        if (name.Any(char.IsWhiteSpace) || payload.Any(char.IsWhiteSpace))
        {
            return false;
        }

        int star = name.IndexOf('*');
        charset = star < 0 ? name : name[..star];
        byte[]? bytes = kind == 'B' ? Base64(payload) : QWord(payload);
        if (bytes is null)
        {
            return false;
        }

        decoded = bytes;
        end = close + 2;
        return true;
    }

    private static byte[]? Base64(string payload)
    {
        string trimmed = payload.TrimEnd('=');
        if (trimmed.Length % 4 == 1)
        {
            return null;
        }

        string padded = trimmed.PadRight(trimmed.Length + ((4 - (trimmed.Length % 4)) % 4), '=');
        try
        {
            return Convert.FromBase64String(padded);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static byte[] QWord(string payload)
    {
        List<byte> bytes = new List<byte>(payload.Length);
        for (int i = 0; i < payload.Length; i++)
        {
            char c = payload[i];
            if (c == '_')
            {
                bytes.Add(0x20);
            }
            else if (c == '=' && i + 2 < payload.Length && IsHex(payload[i + 1]) && IsHex(payload[i + 2]))
            {
                bytes.Add((byte)((HexValue(payload[i + 1]) << 4) | HexValue(payload[i + 2])));
                i += 2;
            }
            else
            {
                AddChar(bytes, c);
            }
        }

        return [.. bytes];
    }

    private static void AddChar(List<byte> bytes, char c)
    {
        if (c < 0x80)
        {
            bytes.Add((byte)c);
        }
        else
        {
            bytes.AddRange(Encoding.UTF8.GetBytes(c.ToString()));
        }
    }

    private static bool IsHex(char c) => char.IsAsciiHexDigit(c);

    private static int HexValue(char c) => c <= '9' ? c - '0' : (char.ToUpperInvariant(c) - 'A') + 10;

    /// <summary>
    /// <paramref name="bytes"/> decoded in <paramref name="charset"/>: utf-8, us-ascii (read as UTF-8) and latin1 are
    /// built in, other code pages come from <see cref="CodePagesEncodingProvider"/>; an unknown charset is read as UTF-8,
    /// with U+FFFD for each invalid byte.
    /// </summary>
    internal static string Decode(byte[] bytes, string? charset)
    {
        return EncodingFor(charset).GetString(bytes);
    }

    private static Encoding EncodingFor(string? charset)
    {
        string name = (charset ?? string.Empty).Trim().Trim('"').ToLowerInvariant();
        switch (name)
        {
            case "" or "utf-8" or "utf8" or "us-ascii" or "ascii":
                return Encoding.UTF8;
            case "iso-8859-1" or "latin1" or "iso_8859-1" or "l1":
                return Encoding.Latin1;
        }

        try
        {
            return CodePagesEncodingProvider.Instance.GetEncoding(name) ?? Encoding.GetEncoding(name);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException)
        {
            return Encoding.UTF8;
        }
    }

    private static string? Get(List<KeyValuePair<string, string>> headers, string name)
    {
        foreach (KeyValuePair<string, string> header in headers)
        {
            if (string.Equals(header.Key, name, StringComparison.Ordinal))
            {
                return header.Value;
            }
        }

        return null;
    }

    /// <summary>
    /// The unfolded headers of the block at bytes[start..end) (names lower-cased) and where its body starts. A mail's
    /// block (<paramref name="mail"/>) may start with an mbox <c>From </c> line and must then start with a header, else
    /// <c>null</c>; a part's block without headers has its body at <paramref name="start"/>. A line that is no header
    /// ends the block.
    /// </summary>
    private static List<KeyValuePair<string, string>>? ReadHeaders(byte[] bytes, int start, int end, bool mail, out int bodyStart)
    {
        List<KeyValuePair<string, string>> headers = [];
        // The header being read: its folded lines are joined here once, so a long fold costs linear work.
        string? currentName = null;
        StringBuilder current = new StringBuilder();
        int pos = start;
        bodyStart = end;
        bool first = true;
        while (pos < end)
        {
            int lf = Array.IndexOf(bytes, (byte)'\n', pos, end - pos);
            int lineEnd = lf < 0 ? end : lf;
            int next = lf < 0 ? end : lf + 1;
            int contentEnd = lineEnd > pos && bytes[lineEnd - 1] == '\r' ? lineEnd - 1 : lineEnd;
            if (contentEnd == pos)
            {
                bodyStart = next;
                FlushHeader(headers, ref currentName, current);
                return headers;
            }

            string line = HeaderText(bytes, pos, contentEnd - pos);
            if (line[0] is ' ' or '\t' && currentName is not null)
            {
                current.Append(line);
            }
            else if (FieldName(line) is { } name)
            {
                FlushHeader(headers, ref currentName, current);
                currentName = name;
                current.Append(line.AsSpan(name.Length + 1).TrimStart());
            }
            else if (mail && first && line.StartsWith("From ", StringComparison.Ordinal))
            {
                // An mbox separator line before the headers.
            }
            else if (mail && currentName is null)
            {
                return null;
            }
            else
            {
                bodyStart = pos;
                FlushHeader(headers, ref currentName, current);
                return headers;
            }

            first = false;
            pos = next;
        }

        FlushHeader(headers, ref currentName, current);
        return mail && headers.Count == 0 ? null : headers;
    }

    // Adds the header being read (if any) to the list and starts the next one empty.
    private static void FlushHeader(List<KeyValuePair<string, string>> headers, ref string? currentName, StringBuilder current)
    {
        if (currentName is not null)
        {
            headers.Add(new KeyValuePair<string, string>(currentName, current.ToString()));
            currentName = null;
            current.Clear();
        }
    }

    // A header line's text: UTF-8 when the bytes are valid UTF-8, else latin1 (one char per byte).
    private static string HeaderText(byte[] bytes, int start, int length)
    {
        try
        {
            return StrictUtf8.GetString(bytes, start, length);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Latin1.GetString(bytes, start, length);
        }
    }

    // The lower-cased field name of "Name: value" (printable ASCII but ':'), else null.
    private static string? FieldName(string line)
    {
        int colon = line.IndexOf(':');
        if (colon <= 0)
        {
            return null;
        }

        for (int i = 0; i < colon; i++)
        {
            if (line[i] is < '!' or > '~')
            {
                return null;
            }
        }

        return line[..colon].ToLowerInvariant();
    }

    /// <summary>
    /// A header's value split at <c>;</c> (outside quotes): the lower-cased first part (<c>text/plain</c>,
    /// <c>attachment</c>) and the parameters by lower-cased name, unquoted, RFC 2231 values (<c>name*=</c> and
    /// sections <c>name*0*=</c>, <c>name*1=</c>) decoded.
    /// </summary>
    internal static (string Value, Dictionary<string, string> Parameters) ParseParameters(string? header)
    {
        Dictionary<string, string> parameters = new(StringComparer.Ordinal);
        if (header is null)
        {
            return (string.Empty, parameters);
        }

        List<string> pieces = SplitOutsideQuotes(header);
        Dictionary<string, SortedDictionary<int, (string Value, bool Extended)>> sections = new(StringComparer.Ordinal);
        foreach (string piece in pieces.Skip(1))
        {
            int eq = piece.IndexOf('=');
            if (eq <= 0)
            {
                continue;
            }

            string key = piece[..eq].Trim().ToLowerInvariant();
            string value = Unquote(piece[(eq + 1)..].Trim());
            bool extended = key.EndsWith('*');
            string bare = extended ? key[..^1] : key;
            int star = bare.IndexOf('*');
            if (star > 0 && int.TryParse(bare.AsSpan(star + 1), NumberStyles.None, CultureInfo.InvariantCulture, out int section)
                && section < MaxSections)
            {
                string name = bare[..star];
                if (!sections.TryGetValue(name, out SortedDictionary<int, (string, bool)>? parts))
                {
                    parts = [];
                    sections[name] = parts;
                }

                parts[section] = (value, extended);
            }
            else if (extended)
            {
                parameters[bare] = Rfc2231([(value, true)]);
            }
            else
            {
                parameters.TryAdd(bare, value);
            }
        }

        foreach (KeyValuePair<string, SortedDictionary<int, (string Value, bool Extended)>> named in sections)
        {
            parameters[named.Key] = Rfc2231([.. named.Value.Values]);
        }

        return (pieces[0].Trim().ToLowerInvariant(), parameters);
    }

    // RFC 2231 sections joined: the first extended one gives charset'language'; extended text is %-decoded.
    private static string Rfc2231(IReadOnlyList<(string Value, bool Extended)> parts)
    {
        string? charset = null;
        List<byte> bytes = [];
        for (int i = 0; i < parts.Count; i++)
        {
            (string value, bool extended) = parts[i];
            if (extended && i == 0)
            {
                int q1 = value.IndexOf('\'');
                int q2 = q1 < 0 ? -1 : value.IndexOf('\'', q1 + 1);
                if (q2 > 0)
                {
                    charset = value[..q1];
                    value = value[(q2 + 1)..];
                }
            }

            for (int j = 0; j < value.Length; j++)
            {
                char c = value[j];
                if (extended && c == '%' && j + 2 < value.Length && IsHex(value[j + 1]) && IsHex(value[j + 2]))
                {
                    bytes.Add((byte)((HexValue(value[j + 1]) << 4) | HexValue(value[j + 2])));
                    j += 2;
                }
                else
                {
                    AddChar(bytes, c);
                }
            }
        }

        return Decode([.. bytes], charset);
    }

    private static List<string> SplitOutsideQuotes(string header)
    {
        List<string> pieces = [];
        StringBuilder piece = new StringBuilder();
        bool quoted = false;
        for (int i = 0; i < header.Length; i++)
        {
            char c = header[i];
            if (quoted && c == '\\' && i + 1 < header.Length)
            {
                piece.Append(c).Append(header[++i]);
                continue;
            }

            if (c == '"')
            {
                quoted = !quoted;
            }

            if (c == ';' && !quoted)
            {
                pieces.Add(piece.ToString());
                piece.Clear();
                continue;
            }

            piece.Append(c);
        }

        pieces.Add(piece.ToString());
        return pieces;
    }

    private static string Unquote(string value)
    {
        if (value.Length < 2 || value[0] != '"' || value[^1] != '"')
        {
            return value;
        }

        StringBuilder plain = new StringBuilder(value.Length);
        for (int i = 1; i < value.Length - 1; i++)
        {
            if (value[i] == '\\' && i + 1 < value.Length - 1)
            {
                i++;
            }

            plain.Append(value[i]);
        }

        return plain.ToString();
    }

    private static byte[] QuotedPrintable(byte[] bytes, int start, int end)
    {
        List<byte> decoded = new List<byte>(end - start);
        for (int i = start; i < end; i++)
        {
            byte b = bytes[i];
            if (b != '=')
            {
                decoded.Add(b);
                continue;
            }

            if (i + 1 < end && bytes[i + 1] == '\n')
            {
                i += 1;
            }
            else if (i + 2 < end && bytes[i + 1] == '\r' && bytes[i + 2] == '\n')
            {
                i += 2;
            }
            else if (i + 2 < end && IsHex((char)bytes[i + 1]) && IsHex((char)bytes[i + 2]))
            {
                decoded.Add((byte)((HexValue((char)bytes[i + 1]) << 4) | HexValue((char)bytes[i + 2])));
                i += 2;
            }
            else
            {
                decoded.Add(b);
            }
        }

        return [.. decoded];
    }

    // The base64 bytes at bytes[start..end), whitespace skipped; null when any other character is not base64 or the
    // text doesn't decode.
    private static byte[]? Base64Body(byte[] bytes, int start, int end)
    {
        StringBuilder text = new StringBuilder(end - start);
        for (int i = start; i < end; i++)
        {
            char c = (char)bytes[i];
            if (c is ' ' or '\t' or '\r' or '\n')
            {
                continue;
            }

            if (!(char.IsAsciiLetterOrDigit(c) || c is '+' or '/' or '='))
            {
                return null;
            }

            text.Append(c);
        }

        return Base64(text.ToString());
    }

    private static string Lines(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    // One part: its headers and where its content lies in the mail's bytes.
    private sealed class MailPart
    {
        public MailPart(List<KeyValuePair<string, string>> headers, int start, int end)
        {
            Headers = headers;
            Start = start;
            End = end;
        }

        public List<KeyValuePair<string, string>> Headers { get; }

        public int Start { get; }

        public int End { get; }
    }

    // Walks the parts, counting them against MaxParts, and keeps the first plain and HTML body and the attachments.
    private sealed class Walker
    {
        private readonly byte[] bytes;
        private int parts = 1;

        public Walker(byte[] bytes)
        {
            this.bytes = bytes;
        }

        public string? Plain { get; private set; }

        public string? Html { get; private set; }

        public List<MailAttachment> Attachments { get; } = [];

        public void Walk(MailPart part, int depth)
        {
            (string type, Dictionary<string, string> parameters) = ParseParameters(Get(part.Headers, "content-type"));
            if (type.Length == 0)
            {
                type = "text/plain";
            }

            if (type.StartsWith("multipart/", StringComparison.Ordinal))
            {
                if (depth < MaxDepth && parameters.TryGetValue("boundary", out string? boundary) && boundary.Length > 0)
                {
                    foreach (MailPart child in Children(part, boundary))
                    {
                        Walk(child, depth + 1);
                    }
                }

                return;
            }

            (string disposition, Dictionary<string, string> dispositionParameters) =
                ParseParameters(Get(part.Headers, "content-disposition"));
            string? fileName = dispositionParameters.GetValueOrDefault("filename") ?? parameters.GetValueOrDefault("name");
            bool message = type == "message/rfc822";
            bool attachment = message || fileName is not null || disposition == "attachment";
            byte[]? content = Content(part);
            if (content is null)
            {
                return;
            }

            if (attachment)
            {
                string name = message
                    ? InnerSubject(content) + ".eml"
                    : fileName is null ? NoFileName : DecodeWords(fileName);
                Attachments.Add(new MailAttachment(name, content));
            }
            else if (type == "text/plain" && Plain is null)
            {
                Plain = Lines(Decode(content, parameters.GetValueOrDefault("charset")));
            }
            else if (type == "text/html" && Html is null)
            {
                Html = Lines(Decode(content, parameters.GetValueOrDefault("charset")));
            }
        }

        private static string InnerSubject(byte[] mail)
        {
            List<KeyValuePair<string, string>>? headers = ReadHeaders(mail, 0, mail.Length, mail: true, out _);
            string subject = headers is null ? string.Empty : DecodeWords(Get(headers, "subject") ?? string.Empty).Trim();
            return subject.Length == 0 ? NoSubjectName : subject;
        }

        // The part's content with its transfer encoding undone; null for broken base64.
        private byte[]? Content(MailPart part)
        {
            string encoding = (Get(part.Headers, "content-transfer-encoding") ?? string.Empty).Trim().ToLowerInvariant();
            return encoding switch
            {
                "base64" => Base64Body(bytes, part.Start, part.End),
                "quoted-printable" => QuotedPrintable(bytes, part.Start, part.End),
                _ => bytes[part.Start..part.End],
            };
        }

        // The parts between the "--boundary" lines, at most as many as MaxParts leaves.
        private List<MailPart> Children(MailPart part, string boundary)
        {
            byte[] delimiter = Encoding.UTF8.GetBytes("--" + boundary);
            List<MailPart> children = [];
            int contentStart = -1;
            int pos = part.Start;
            while (pos < part.End)
            {
                int found = bytes.AsSpan(pos, part.End - pos).IndexOf(delimiter);
                if (found < 0)
                {
                    break;
                }

                int at = pos + found;
                if (at != part.Start && bytes[at - 1] != '\n')
                {
                    pos = at + 1;
                    continue;
                }

                if (contentStart >= 0 && !AddChild(children, contentStart, LineBreakBefore(at, contentStart)))
                {
                    return children;
                }

                int after = at + delimiter.Length;
                if (after + 1 < part.End && bytes[after] == '-' && bytes[after + 1] == '-')
                {
                    return children;
                }

                int lf = Array.IndexOf(bytes, (byte)'\n', after, part.End - after);
                contentStart = lf < 0 ? part.End : lf + 1;
                pos = contentStart;
            }

            if (contentStart >= 0 && contentStart < part.End)
            {
                AddChild(children, contentStart, part.End);
            }

            return children;
        }

        // The content of a part ends before the line break that precedes its delimiter.
        private int LineBreakBefore(int at, int contentStart)
        {
            int end = at;
            if (end > contentStart && bytes[end - 1] == '\n')
            {
                end--;
                if (end > contentStart && bytes[end - 1] == '\r')
                {
                    end--;
                }
            }

            return end;
        }

        private bool AddChild(List<MailPart> children, int start, int end)
        {
            if (parts >= MaxParts)
            {
                return false;
            }

            parts++;
            List<KeyValuePair<string, string>> headers = ReadHeaders(bytes, start, end, mail: false, out int bodyStart) ?? [];
            children.Add(new MailPart(headers, Math.Min(bodyStart, end), end));
            return true;
        }
    }
}
