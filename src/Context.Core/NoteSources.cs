using System.Globalization;

namespace Context;

/// <summary>What a <c>source::</c> line of a note points to (job 660).</summary>
internal enum NoteSourceKind
{
    /// <summary>A work item, <c>#&lt;n&gt;</c> or <c>AB#&lt;n&gt;</c>.</summary>
    WorkItem,

    /// <summary>A mail, <c>mail: &lt;sender&gt;, &lt;yyyy-MM-dd HH:mm&gt;</c>.</summary>
    Mail,

    /// <summary>An <c>https://</c> link.</summary>
    Link,

    /// <summary>Anything else; it can't be opened.</summary>
    Text,
}

/// <summary>
/// One source of a note: its kind, the value as written (raw note text) and, by kind, the work item number, the link,
/// or the mail's sender and received time (wall clock in the note's zone). Never cleaned or escaped.
/// </summary>
internal sealed record NoteSource
{
    public NoteSource(
        NoteSourceKind kind, string text, int? item = null, Uri? url = null, string? sender = null, DateTime? receivedLocal = null)
    {
        Kind = kind;
        Text = text;
        Item = item;
        Url = url;
        Sender = sender;
        ReceivedLocal = receivedLocal;
    }

    public NoteSourceKind Kind { get; }

    /// <summary>The value of the <c>source::</c> line (raw note text).</summary>
    public string Text { get; }

    /// <summary>The work item number for <see cref="NoteSourceKind.WorkItem"/>.</summary>
    public int? Item { get; }

    /// <summary>The checked https link for <see cref="NoteSourceKind.Link"/>.</summary>
    public Uri? Url { get; }

    /// <summary>The sender (trimmed, raw) for <see cref="NoteSourceKind.Mail"/>.</summary>
    public string? Sender { get; }

    /// <summary>The received time as written (wall clock, <see cref="DateTimeKind.Unspecified"/>) for a mail.</summary>
    public DateTime? ReceivedLocal { get; }

    /// <summary>Returns only the type name: the text is raw note text, so formatting this record must never print it.</summary>
    public override string ToString() => nameof(NoteSource);
}

/// <summary>
/// Reads the <c>source::</c> lines of a note (job 660), through <see cref="AttributeParser.Parse"/> (so lines inside
/// fences are skipped and repeated values dropped), in note order. Pure: reads nothing but the text.
/// </summary>
internal static class NoteSources
{
    /// <summary>The attribute key of a source line.</summary>
    public const string Key = "source";

    /// <summary>The longest mail sender.</summary>
    public const int MaxSenderLength = 200;

    /// <summary>The longest link.</summary>
    public const int MaxLinkLength = 2048;

    /// <summary>The format of a mail's received time.</summary>
    public const string MailTimeFormat = "yyyy-MM-dd HH:mm";

    private const string MailPrefix = "mail:";
    private const string ItemPrefix = "AB#";
    private const string LinkPrefix = "https://";

    /// <summary>The sources of <paramref name="markdown"/>, in note order.</summary>
    public static IReadOnlyList<NoteSource> Parse(string markdown) =>
        AttributeParser.Parse(markdown)
            .Where(a => string.Equals(a.Key, Key, StringComparison.Ordinal))
            .Select(a => Classify(a.Value))
            .ToList();

    /// <summary>
    /// One value as a source: the whole value <c>#&lt;n&gt;</c> or <c>AB#&lt;n&gt;</c> (any case) is a work item;
    /// <c>mail: &lt;sender&gt;, &lt;yyyy-MM-dd HH:mm&gt;</c> (split at the last <c>, </c>, sender 1 to
    /// <see cref="MaxSenderLength"/> chars) a mail; a checked <c>https://</c> link a link; anything else text.
    /// </summary>
    public static NoteSource Classify(string value)
    {
        if (TryItem(value, out int item))
        {
            return new NoteSource(NoteSourceKind.WorkItem, value, item: item);
        }

        if (TryMail(value, out string sender, out DateTime received))
        {
            return new NoteSource(NoteSourceKind.Mail, value, sender: sender, receivedLocal: received);
        }

        if (TryLink(value, out Uri? url))
        {
            return new NoteSource(NoteSourceKind.Link, value, url: url);
        }

        return new NoteSource(NoteSourceKind.Text, value);
    }

    /// <summary>The value of a mail source line for <paramref name="sender"/> and the received wall-clock time.</summary>
    public static string MailValue(string sender, DateTime receivedLocal) =>
        MailPrefix + " " + sender + ", " + receivedLocal.ToString(MailTimeFormat, CultureInfo.InvariantCulture);

    private static bool TryItem(string value, out int item)
    {
        item = 0;
        if (value.StartsWith('#'))
        {
            return WorkItemParser.TryParseNumber(value, out item);
        }

        return value.StartsWith(ItemPrefix, StringComparison.OrdinalIgnoreCase)
            && WorkItemParser.TryParseNumber(value[(ItemPrefix.Length - 1)..], out item);
    }

    private static bool TryMail(string value, out string sender, out DateTime received)
    {
        sender = string.Empty;
        received = default;
        if (!value.StartsWith(MailPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string rest = value[MailPrefix.Length..];
        int split = rest.LastIndexOf(", ", StringComparison.Ordinal);
        if (split < 0)
        {
            return false;
        }

        string name = rest[..split].Trim();
        if (name.Length == 0 || name.Length > MaxSenderLength
            || !DateTime.TryParseExact(rest[(split + 2)..], MailTimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime parsed))
        {
            return false;
        }

        sender = name;
        received = DateTime.SpecifyKind(parsed, DateTimeKind.Unspecified);
        return true;
    }

    private static bool TryLink(string value, out Uri? url)
    {
        url = null;
        if (!value.StartsWith(LinkPrefix, StringComparison.OrdinalIgnoreCase) || value.Length > MaxLinkLength)
        {
            return false;
        }

        foreach (char c in value)
        {
            if (char.IsWhiteSpace(c) || char.IsControl(c))
            {
                return false;
            }
        }

        if (!Uri.TryCreate(value, UriKind.Absolute, out Uri? parsed)
            || !string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.Ordinal)
            || string.IsNullOrEmpty(parsed.Host)
            || !string.IsNullOrEmpty(parsed.UserInfo))
        {
            return false;
        }

        url = parsed;
        return true;
    }
}
