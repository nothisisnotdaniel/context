namespace Context;

/// <summary>
/// A piece of a one-line text (<see cref="PersonParser.Segments"/>): plain text, or a mention with its raw text (for
/// example <c>@[Anna]</c>) and its normalized name in <see cref="Name"/>. Both are raw outside text.
/// </summary>
/// <param name="Text">The exact characters of the input this segment covers.</param>
/// <param name="Name">The mention's normalized name (<see cref="PersonParser.Normalize"/>); <c>null</c> for plain text.</param>
internal sealed record PersonSegment(string Text, string? Name)
{
    /// <summary>True when this segment is a mention.</summary>
    public bool IsMention => Name is not null;
}

/// <summary>
/// Finds <c>@[Person name]</c> mentions in Markdown text. A person's page is the note
/// <see cref="People.PersonNote"/>, and the mention's name only ever becomes a file name through
/// <see cref="NoteStore.ValidateTitle"/> and <see cref="NoteStore.CreateChild"/>.
/// </summary>
internal static class PersonParser
{
    // Refused on every OS (Windows refuses them in file names), so a mention means the same on every machine and the
    // editor bundle finds the same mentions as this parser. '[' keeps "@[[x]]" from being a mention and a link.
    private const string RefusedChars = "[<>\"|?*";

    // The longest collapsed text Normalize reads: "Surname , Firstname" loses two characters in the swap.
    private const int MaxCollapsedLength = NoteStore.MaxTitleLength + 2;

    /// <summary>
    /// The distinct mentions in <paramref name="markdown"/>, in order of first appearance. A mention is <c>@[</c> at the
    /// start of a line or after whitespace, then text up to the first <c>]</c> on the same line, not directly followed
    /// by <c>(</c>. The name is that text trimmed with each whitespace run turned into one space, and
    /// <c>Surname, Firstname</c> turned into <c>Firstname Surname</c> (<see cref="Normalize"/>); a name that is empty,
    /// fails <see cref="NoteStore.ValidateTitle"/> (an invisible character too) or holds one of <c>[ &lt; &gt; " | ? *</c>
    /// is no mention. Mentions are
    /// distinct by <see cref="Key"/> (ignoring case); the first spelling is kept. Lines inside fenced code blocks
    /// (<c>```</c> or <c>~~~</c>) and text inside inline backtick spans are skipped, as in <see cref="TagParser"/>; a
    /// backtick run that opens a matched code span between <c>@[</c> and that <c>]</c> means no mention (a backtick
    /// with no match is plain text in the name), as in <see cref="NoteLinkParser"/>. <c>#[tag]</c> and
    /// <c>[[link]]</c> are never mentions.
    /// </summary>
    public static IReadOnlyList<string> Parse(string markdown)
    {
        List<string> names = [];
        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach (string line in TagParser.LinesOutsideFences(markdown))
        {
            ParseLine(line, names, seen);
        }

        return names;
    }

    /// <summary>
    /// Splits the one-line text <paramref name="line"/> into plain and mention segments, in order, by the rules of
    /// <see cref="Parse"/> for one line: every occurrence of a mention is its own segment (repeats too), everything else
    /// (code spans, <c>#[..]</c>, <c>[[..]]</c>, invalid names, a mention followed by <c>(</c>) is plain. The segments'
    /// texts, joined, give <paramref name="line"/> exactly; a text without mentions is one plain segment (none for an
    /// empty text).
    /// </summary>
    public static IReadOnlyList<PersonSegment> Segments(string line)
    {
        List<PersonSegment> segments = [];
        int plainFrom = 0;
        ScanLine(line, (start, end, name) =>
        {
            if (start > plainFrom)
            {
                segments.Add(new PersonSegment(line[plainFrom..start], null));
            }

            segments.Add(new PersonSegment(line[start..end], name));
            plainFrom = end;
        });
        if (plainFrom < line.Length)
        {
            segments.Add(new PersonSegment(line[plainFrom..], null));
        }

        return segments;
    }

    /// <summary>The key a person is stored and matched by: the name lower-cased (invariant).</summary>
    public static string Key(string name) => name.ToLowerInvariant();

    /// <summary>
    /// The person a user typed: <c>Anna Schmidt</c> or <c>@[Anna Schmidt]</c>, normalized like a mention
    /// (<see cref="Normalize"/>, so <c>@[Schmidt, Anna]</c> gives <c>Anna Schmidt</c>). <c>null</c> when it is no
    /// valid name.
    /// </summary>
    public static string? NormalizeTyped(string typed)
    {
        string trimmed = typed.Trim();
        if (trimmed.Length >= 3 && trimmed.StartsWith("@[", StringComparison.Ordinal) && trimmed.EndsWith(']'))
        {
            trimmed = trimmed[2..^1];
        }

        return Normalize(trimmed);
    }

    /// <summary>
    /// Trims <paramref name="text"/> and turns each whitespace run into one space, then turns a
    /// <c>Surname, Firstname</c> name into <c>Firstname Surname</c> (<see cref="SwapSurname"/>). Returns <c>null</c>
    /// when the result is empty, fails <see cref="NoteStore.ValidateTitle"/> (which also refuses an invisible character,
    /// <see cref="SafeText.IsInvisible"/>) or holds one of <c>[ &lt; &gt; " | ? *</c>.
    /// </summary>
    internal static string? Normalize(ReadOnlySpan<char> text)
    {
        // Stops at the first refused character, or once the name is too long, so the work per "@[" is bounded by the
        // next '[' or by the title length, not by the distance to the next ']'. The bound is two over the title length:
        // the swap can drop up to two characters (" , " becomes " "), and ValidateTitle checks the swapped length.
        System.Text.StringBuilder builder = new(MaxCollapsedLength + 1);
        if (!TagParser.Collapse(text, builder, MaxCollapsedLength, static (c, _) => !RefusedChars.Contains(c, StringComparison.Ordinal)))
        {
            return null;
        }

        // The swap only reorders the checked characters (the comma becomes a space), and the swapped name goes
        // through ValidateTitle, length included.
        string name = SwapSurname(builder.ToString());
        return name.Length == 0 || NoteStore.ValidateTitle(name) is not null ? null : name;
    }

    /// <summary>
    /// The one <c>Surname, Firstname</c> rule, shared by <see cref="Normalize"/> and <see cref="PersonAliases"/>: a
    /// whitespace-collapsed <paramref name="collapsed"/> with exactly one <c>,</c> whose two parts, each trimmed, are
    /// non-empty gives <c>&lt;second part&gt; &lt;first part&gt;</c>; any other text is returned unchanged. A pure
    /// reorder: it validates nothing.
    /// </summary>
    internal static string SwapSurname(string collapsed)
    {
        int comma = collapsed.IndexOf(',');
        if (comma < 0 || collapsed.IndexOf(',', comma + 1) >= 0)
        {
            return collapsed;
        }

        string surname = collapsed[..comma].Trim();
        string firstname = collapsed[(comma + 1)..].Trim();
        return surname.Length == 0 || firstname.Length == 0 ? collapsed : firstname + " " + surname;
    }

    private static void ParseLine(string line, List<string> names, HashSet<string> seen) =>
        ScanLine(line, (_, _, name) =>
        {
            if (seen.Add(Key(name)))
            {
                names.Add(name);
            }
        });

    // Calls found(start, end, name) for every mention in the line, in order: line[start..end] is "@[...]".
    private static void ScanLine(string line, Action<int, int, string> found)
    {
        CodeSpans? spans = CodeSpans.For(line);
        int i = 0;
        int nextClose = -1;

        // The first run opening a matched code span at or after the bracket text, found the same way as nextClose.
        int nextSpan = -1;
        while (i < line.Length)
        {
            char c = line[i];
            if (c == '`')
            {
                i = spans!.Skip(i);
                continue;
            }

            bool start = c == '@' && (i == 0 || char.IsWhiteSpace(line[i - 1]));
            if (!start || i + 1 >= line.Length || line[i + 1] != '[')
            {
                i++;
                continue;
            }

            // The first ']' at or after i + 2; remembered so a line full of "@[" is still scanned once.
            if (nextClose < i + 2)
            {
                nextClose = line.IndexOf(']', i + 2);
                if (nextClose < 0)
                {
                    nextClose = line.Length;
                }
            }

            if (nextSpan < i + 2)
            {
                nextSpan = spans?.NextSpanStart(i + 2, line.Length) ?? line.Length;
            }

            if (nextClose < line.Length && nextSpan < nextClose)
            {
                // A code span opens inside the brackets: no mention; carry on at that span, so it is skipped.
                i = nextSpan;
                continue;
            }

            if (nextClose < line.Length && (nextClose + 1 >= line.Length || line[nextClose + 1] != '('))
            {
                string? name = Normalize(line.AsSpan(i + 2, nextClose - i - 2));
                if (name is not null)
                {
                    found(i, nextClose + 1, name);
                    i = nextClose + 1;
                    continue;
                }
            }

            // Not a mention: carry on just after "@[", so code spans inside are still seen.
            i += 2;
        }
    }
}

/// <summary>Where person pages live: the subpages of the top-level note <c>people</c>.</summary>
internal static class People
{
    /// <summary>The title of the top-level note whose subpages are the person pages.</summary>
    public const string FolderName = "people";

    /// <summary>The full name of the page of the person <paramref name="name"/>: <c>people/&lt;name&gt;</c>.</summary>
    public static string PersonNote(string name) => FolderName + "/" + name;

    /// <summary>
    /// The name a person page titled <c>Surname, Firstname</c> is mentioned by since job 609 (job 694): the
    /// <see cref="PersonParser.Normalize"/> result of <paramref name="title"/> when that is a valid name whose
    /// <see cref="PersonParser.Key"/> differs from the key of the whitespace-collapsed title, so <c>Schmidt, Anna</c>
    /// gives <c>Anna Schmidt</c>. <c>null</c> for any other title (no comma, more than one, an empty part, or a swapped
    /// name that is no valid title). Pure: reads no files.
    /// </summary>
    public static string? SurnameFirst(string title)
    {
        string? swapped = PersonParser.Normalize(title);
        if (swapped is null)
        {
            return null;
        }

        string collapsed = TagParser.CollapseWhitespace(title);
        return string.Equals(PersonParser.Key(swapped), PersonParser.Key(collapsed), StringComparison.Ordinal) ? null : swapped;
    }

    /// <summary>
    /// The person a note is the page of: its title when its parent is the top-level <c>people</c> note (ignoring case),
    /// else <c>null</c>. A subpage of a person page is no person page.
    /// </summary>
    public static string? PersonOf(string noteName)
    {
        int slash = noteName.IndexOf('/');
        if (slash < 0 || noteName.IndexOf('/', slash + 1) >= 0)
        {
            return null;
        }

        return string.Equals(noteName[..slash], FolderName, StringComparison.OrdinalIgnoreCase) ? noteName[(slash + 1)..] : null;
    }
}
