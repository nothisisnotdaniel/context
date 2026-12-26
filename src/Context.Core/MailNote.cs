using System.Globalization;
using System.Text;

namespace Context;

/// <summary>
/// The note made from a dropped mail (job 1002), built from a <see cref="MailContent"/> alone, so every mail parser
/// (<see cref="EmlParser"/>, later <c>.msg</c>) gives the same note. The note is <c>mail/&lt;yyyy-MM-dd&gt;
/// &lt;subject&gt;</c>; its header lines are one line each, cleaned (<see cref="SafeText.Clean"/>) and made inert, and
/// the body sits in a <c>text</c> fence, so mail text never becomes a tag, link, mention or image. No mail address
/// reaches the note: every address-like text becomes <see cref="AddressText"/>.
/// </summary>
internal static class MailNote
{
    /// <summary>The top-level note whose subpages are the mail notes.</summary>
    public const string FolderName = "mail";

    /// <summary>The title's subject part, and the Subject line, when the mail has no subject.</summary>
    public const string NoSubject = "No subject";

    /// <summary>The From line of a sender without a usable name.</summary>
    public const string NoName = "(no name)";

    /// <summary>What every mail address in the note's text becomes.</summary>
    public const string AddressText = "(address)";

    /// <summary>The line after the fence when the body was cut.</summary>
    public const string BodyCutText = "The body was cut.";

    /// <summary>The most people mentioned (and given a people page) for one mail.</summary>
    public const int MaxMentions = 50;

    /// <summary>The most attachments kept for one mail; the rest are listed as not kept.</summary>
    public const int MaxKept = 20;

    /// <summary>The longest body, in characters, the note holds.</summary>
    public const int MaxBodyLength = 1_000_000;

    private const string DayFormat = "yyyy-MM-dd";
    private const string DateFormat = "yyyy-MM-dd HH:mm";

    // The day, a space: the subject part gets the rest of the title.
    private const int MaxSubjectPart = NoteStore.MaxTitleLength - 11;

    /// <summary>
    /// The mail note's title: <c>&lt;yyyy-MM-dd&gt; &lt;subject part&gt;</c>, the day <see cref="MailContent.Sent"/> in
    /// <paramref name="zone"/>, or <paramref name="fallbackDay"/> without one. The subject part has its addresses hidden,
    /// is cleaned like a meeting note's title (<see cref="MeetingNote.Clean"/>, at most 89 characters) and made inert;
    /// <see cref="NoSubject"/> when nothing is left. Always passes <see cref="NoteStore.ValidateTitle"/>.
    /// </summary>
    public static string TitleFor(MailContent content, DateOnly fallbackDay, TimeZoneInfo zone)
    {
        DateOnly day = content.Sent is { } sent ? DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(sent, zone).DateTime) : fallbackDay;
        string part = Inert(MeetingNote.Clean(HideAddresses(content.Subject), MaxSubjectPart));
        string prefix = day.ToString(DayFormat, CultureInfo.InvariantCulture) + " ";
        string title = prefix + (part.Length == 0 ? NoSubject : part);
        return NoteStore.ValidateTitle(title) is null ? title : prefix + NoSubject;
    }

    /// <summary>
    /// <c>&lt;title&gt; &lt;n&gt;</c> for a name clash, the title cut (never inside a surrogate pair, trailing dots and
    /// spaces trimmed) so the result stays within <see cref="NoteStore.MaxTitleLength"/>.
    /// </summary>
    public static string Numbered(string title, int n)
    {
        string suffix = " " + n.ToString(CultureInfo.InvariantCulture);
        return Cut(title, NoteStore.MaxTitleLength - suffix.Length).TrimEnd('.', ' ') + suffix;
    }

    /// <summary>
    /// The people to mention: the sender, then To, then Cc, each with a usable name (<see cref="PersonName"/>), once
    /// per <see cref="PersonParser.Key"/>, at most <see cref="MaxMentions"/>.
    /// </summary>
    public static IReadOnlyList<string> Mentions(MailContent content)
    {
        List<string> names = [];
        HashSet<string> seen = new(StringComparer.Ordinal);
        IEnumerable<MailPerson?> people = new MailPerson?[] { content.Sender }.Concat(content.To).Concat(content.Cc);
        foreach (MailPerson? person in people)
        {
            if (names.Count >= MaxMentions)
            {
                break;
            }

            if (PersonName(person) is { } name && seen.Add(PersonParser.Key(name)))
            {
                names.Add(name);
            }
        }

        return names;
    }

    /// <summary>
    /// The person's name as a mention takes it: cleaned to one line, then <see cref="PersonParser.NormalizeTyped"/>;
    /// <c>null</c> for no name, a name holding <c>@</c>, one <see cref="PersonParser.NormalizeTyped"/> refuses, or one
    /// whose <c>@[name]</c> is not read back as exactly that mention.
    /// </summary>
    public static string? PersonName(MailPerson? person)
    {
        if (person?.Name is not { } raw)
        {
            return null;
        }

        string line = SafeText.Clean(raw).Replace('\n', ' ');
        if (line.Contains('@', StringComparison.Ordinal) || PersonParser.NormalizeTyped(line) is not { } name)
        {
            return null;
        }

        IReadOnlyList<string> parsed = PersonParser.Parse(Mention(name));
        return parsed.Count == 1 && string.Equals(parsed[0], name, StringComparison.Ordinal) ? name : null;
    }

    /// <summary>
    /// The note's text: <c># &lt;title&gt;</c>, an empty line, the list <c>- From:</c> (a mention, else
    /// <see cref="NoName"/>), <c>- To:</c> and <c>- Cc:</c> (the mentions, comma-joined, <c>and N more</c> for named
    /// people past <see cref="MaxMentions"/>; only when there is someone), <c>- Date: yyyy-MM-dd HH:mm</c> (in
    /// <paramref name="zone"/>, only with a date), <c>- Subject:</c>, <c>- Attachments:</c> (the
    /// <paramref name="kept"/> links) and <c>- Not kept:</c> (the <paramref name="notKept"/> file names; each only when
    /// non-empty), an empty line and the body (HTML as <see cref="MailHtmlText.ToText"/>) in a <c>text</c> fence longer
    /// than any backtick run in it, cut to <see cref="MaxBodyLength"/> with <see cref="BodyCutText"/> after the fence.
    /// </summary>
    public static string Format(string title, MailContent content, IReadOnlyList<string> mentions,
        IReadOnlyList<string> kept, IReadOnlyList<string> notKept, TimeZoneInfo zone)
    {
        HashSet<string> mentioned = new(mentions.Select(PersonParser.Key), StringComparer.Ordinal);
        StringBuilder note = new StringBuilder();
        note.Append("# ").Append(title).Append("\n\n");
        string? from = PersonName(content.Sender);
        note.Append("- From: ")
            .Append(from is not null && mentioned.Contains(PersonParser.Key(from)) ? Mention(from) : NoName)
            .Append('\n');
        AppendPeople(note, "To", content.To, mentioned);
        AppendPeople(note, "Cc", content.Cc, mentioned);
        if (content.Sent is { } sent)
        {
            note.Append("- Date: ")
                .Append(TimeZoneInfo.ConvertTime(sent, zone).ToString(DateFormat, CultureInfo.InvariantCulture))
                .Append('\n');
        }

        string subject = HeaderText(content.Subject).Trim();
        note.Append("- Subject: ").Append(subject.Length == 0 ? NoSubject : subject).Append('\n');
        if (kept.Count > 0)
        {
            note.Append("- Attachments: ").Append(string.Join(", ", kept)).Append('\n');
        }

        if (notKept.Count > 0)
        {
            note.Append("- Not kept: ").Append(string.Join(", ", notKept.Select(HeaderText))).Append('\n');
        }

        string body = content.BodyIsHtml ? MailHtmlText.ToText(content.Body) : content.Body;
        body = HideAddresses(SafeText.Clean(body.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n'))).Trim('\n');
        bool cut = body.Length > MaxBodyLength;
        if (cut)
        {
            body = Cut(body, MaxBodyLength);
        }

        string fence = new string('`', Math.Max(3, LongestRun(body, '`') + 1));
        note.Append('\n').Append(fence).Append("text\n");
        if (body.Length > 0)
        {
            note.Append(body).Append('\n');
        }

        note.Append(fence).Append('\n');
        if (cut)
        {
            note.Append(BodyCutText).Append('\n');
        }

        return note.ToString();
    }

    /// <summary>
    /// One header value as the note shows it: <see cref="SafeText.Clean"/>, line breaks as spaces, addresses hidden
    /// (<see cref="HideAddresses"/>), then inert: <see cref="MailDigest.Inert"/>, and every <c>[</c>, <c>&lt;</c> and
    /// <c>@</c> left swapped for its fullwidth form, so no link, image, autolink, mention or address is left.
    /// </summary>
    internal static string HeaderText(string raw) =>
        Inert(HideAddresses(SafeText.Clean(raw).Replace('\n', ' ')));

    /// <summary>
    /// <paramref name="text"/> with every mail address (a run of local-part characters, <c>@</c>, and a domain with a
    /// dot inside) replaced by <see cref="AddressText"/>. One pass, linear in the length.
    /// </summary>
    internal static string HideAddresses(string text)
    {
        if (!text.Contains('@', StringComparison.Ordinal))
        {
            return text;
        }

        StringBuilder result = new StringBuilder(text.Length);
        int copied = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] != '@')
            {
                continue;
            }

            int left = i;
            while (left > copied && IsLocalChar(text[left - 1]))
            {
                left--;
            }

            int right = i + 1;
            while (right < text.Length && (char.IsLetterOrDigit(text[right]) || text[right] is '-' or '.'))
            {
                right++;
            }

            while (right > i + 1 && text[right - 1] is '.' or '-')
            {
                right--;
            }

            int dot = text.IndexOf('.', i + 1, right - i - 1);
            if (left == i || dot <= i + 1 || dot >= right - 1)
            {
                continue;
            }

            result.Append(text, copied, left - copied).Append(AddressText);
            copied = right;
            i = right - 1;
        }

        result.Append(text, copied, text.Length - copied);
        return result.ToString();
    }

    private static bool IsLocalChar(char c) =>
        char.IsLetterOrDigit(c) || "!#$%&'*+/=?^_`{|}~.-".Contains(c, StringComparison.Ordinal);

    private static string Inert(string text) =>
        MailDigest.Inert(text).Replace('[', '\uFF3B').Replace('<', '\uFF1C').Replace('@', '\uFF20');

    private static string Mention(string name) => "@[" + name + "]";

    private static void AppendPeople(StringBuilder note, string label, IReadOnlyList<MailPerson> people, HashSet<string> mentioned)
    {
        List<string> shown = [];
        HashSet<string> seen = new(StringComparer.Ordinal);
        int more = 0;
        foreach (MailPerson person in people)
        {
            if (PersonName(person) is not { } name || !seen.Add(PersonParser.Key(name)))
            {
                continue;
            }

            if (mentioned.Contains(PersonParser.Key(name)))
            {
                shown.Add(Mention(name));
            }
            else
            {
                more++;
            }
        }

        if (shown.Count == 0 && more == 0)
        {
            return;
        }

        note.Append("- ").Append(label).Append(": ").Append(string.Join(", ", shown));
        if (more > 0)
        {
            note.Append(shown.Count > 0 ? " and " : string.Empty)
                .Append(more.ToString(CultureInfo.InvariantCulture)).Append(" more");
        }

        note.Append('\n');
    }

    private static int LongestRun(string text, char c)
    {
        int longest = 0;
        int run = 0;
        foreach (char x in text)
        {
            run = x == c ? run + 1 : 0;
            longest = Math.Max(longest, run);
        }

        return longest;
    }

    // At most max chars, never ending in a lone high surrogate.
    private static string Cut(string text, int max)
    {
        if (text.Length <= max)
        {
            return text;
        }

        int length = char.IsHighSurrogate(text[max - 1]) ? max - 1 : max;
        return text[..length];
    }
}
