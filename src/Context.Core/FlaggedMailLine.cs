using System.Globalization;
using System.Text;

namespace Context;

/// <summary>
/// The inbox line of one flagged Outlook mail (job 1004), pure:
/// <c>Mail from &lt;sender&gt;: &lt;subject&gt; (received yyyy-MM-dd) [Open in Outlook](outlook:&lt;EntryID&gt;)</c>.
/// The sender and subject are outside text, so each is made inert first: no mail address, tag, note link, mention,
/// link or autolink can come out of them, and they are cut to <see cref="MaxSenderLength"/> and
/// <see cref="MaxSubjectLength"/>. The EntryID is only ever a checked hex string (<see cref="IsEntryId"/>).
/// </summary>
internal static class FlaggedMailLine
{
    /// <summary>The longest sender name kept in the line.</summary>
    public const int MaxSenderLength = 100;

    /// <summary>The longest subject kept in the line.</summary>
    public const int MaxSubjectLength = 200;

    /// <summary>The shortest EntryID accepted.</summary>
    public const int MinIdLength = 2;

    /// <summary>The longest EntryID accepted.</summary>
    public const int MaxIdLength = 512;

    /// <summary>The link scheme of the line's Open in Outlook link.</summary>
    public const string Scheme = "outlook:";

    /// <summary>The line's text for an empty sender.</summary>
    public const string UnknownSender = "unknown sender";

    /// <summary>The line's text for an empty subject.</summary>
    public const string NoSubject = "(no subject)";

    /// <summary>
    /// The inbox text of one flagged mail, without the capture's date prefix. <paramref name="entryId"/> must pass
    /// <see cref="IsEntryId"/>, else <see cref="ArgumentException"/>.
    /// </summary>
    public static string Text(string sender, string subject, DateOnly receivedLocalDate, string entryId)
    {
        if (!IsEntryId(entryId))
        {
            throw new ArgumentException("Not an EntryID.", nameof(entryId));
        }

        string from = Field(sender, MaxSenderLength);
        string about = Field(subject, MaxSubjectLength);
        return "Mail from " + (from.Length == 0 ? UnknownSender : from)
            + ": " + (about.Length == 0 ? NoSubject : about)
            + " (received " + receivedLocalDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ")"
            + " [Open in Outlook](" + Scheme + entryId + ")";
    }

    /// <summary>True for an EntryID as Outlook gives it: 2 to 512 characters, an even count, only <c>[0-9A-Fa-f]</c>.</summary>
    public static bool IsEntryId(string? id)
    {
        if (id is null || id.Length < MinIdLength || id.Length > MaxIdLength || id.Length % 2 != 0)
        {
            return false;
        }

        foreach (char c in id)
        {
            if (!char.IsAsciiHexDigit(c))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// True when <paramref name="href"/> is <c>outlook:</c> (any case) followed by an <see cref="IsEntryId"/> id;
    /// <paramref name="id"/> is that id, else empty.
    /// </summary>
    public static bool TryParseLink(string? href, out string id)
    {
        id = string.Empty;
        if (href is null || !href.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string rest = href[Scheme.Length..];
        if (!IsEntryId(rest))
        {
            return false;
        }

        id = rest;
        return true;
    }

    // One outside field made inert: SafeText.Clean, every control (line breaks) to a space, every word holding an "@"
    // to "…", MailDigest.Inert (tags, "[[", "@["), the link and autolink brackets to their full-width lookalikes,
    // spaces collapsed, trimmed and cut to max (never inside a surrogate pair).
    private static string Field(string? text, int max)
    {
        string cleaned = SafeText.Clean(text ?? string.Empty);
        StringBuilder spaced = new StringBuilder(cleaned.Length);
        foreach (char c in cleaned)
        {
            spaced.Append(char.IsControl(c) || char.IsWhiteSpace(c) ? ' ' : c);
        }

        string[] words = spaced.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < words.Length; i++)
        {
            if (words[i].Contains('@', StringComparison.Ordinal))
            {
                words[i] = "…";
            }
        }

        string inert = MailDigest.Inert(string.Join(' ', words));
        StringBuilder swapped = new StringBuilder(inert.Length);
        foreach (char c in inert)
        {
            swapped.Append(c switch
            {
                '[' => '\uFF3B',
                ']' => '\uFF3D',
                '<' => '\uFF1C',
                '>' => '\uFF1E',
                _ => c,
            });
        }

        string result = swapped.ToString().Trim();
        if (result.Length > max)
        {
            int keep = char.IsHighSurrogate(result[max - 1]) ? max - 1 : max;
            result = result[..keep].TrimEnd();
        }

        return result;
    }
}
