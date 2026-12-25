namespace Context;

/// <summary>
/// A <c>[[link]]</c> target split into the note part and the heading after the first <c>#</c> (both raw, trimmed);
/// <see cref="Heading"/> is <c>null</c> when there is no <c>#</c> or nothing after it. From
/// <see cref="NameLookup.ResolveLink"/>, <see cref="Note"/> is the resolved note's name.
/// </summary>
internal sealed record NoteLinkTarget
{
    public NoteLinkTarget(string note, string? heading)
    {
        Note = note;
        Heading = heading;
    }

    /// <summary>The note part (raw): the text before the first <c>#</c>, trimmed; may be empty.</summary>
    public string Note { get; }

    /// <summary>The heading part (raw): the text after the first <c>#</c>, trimmed; <c>null</c> when empty or absent.</summary>
    public string? Heading { get; }

    /// <summary>Returns only the type name: both parts are raw note text, so formatting this record must never print them.</summary>
    public override string ToString() => nameof(NoteLinkTarget);
}

/// <summary>
/// One <c>[[link]]</c> found by <see cref="NoteLinkParser.FindSpans"/>: its 1-based <see cref="Line"/>, the index in
/// the text of the trimmed target's first character (<see cref="Offset"/>) and the raw <see cref="Target"/> as written.
/// </summary>
internal sealed record NoteLinkSpan
{
    public NoteLinkSpan(int line, int offset, string target)
    {
        Line = line;
        Offset = offset;
        Target = target;
    }

    /// <summary>The 1-based line number in the text (fence lines and fenced lines count).</summary>
    public int Line { get; }

    /// <summary>The index in the text of the target's first character.</summary>
    public int Offset { get; }

    /// <summary>The target as written, trimmed (raw note text, escapes such as <c>\[</c> not decoded).</summary>
    public string Target { get; }

    /// <summary>Returns only the type name: the target is raw note text, so formatting this record must never print it.</summary>
    public override string ToString() => nameof(NoteLinkSpan);
}

/// <summary>Finds <c>[[Note name]]</c> links (the wiki-link syntax of Obsidian, Logseq and Foam) in Markdown text.</summary>
internal static class NoteLinkParser
{
    /// <summary>
    /// The longest link target: a note's full name (<see cref="NoteStore.MaxNameLength"/>, so a subpage's
    /// <c>Parent/Title</c> fits) plus <c>.md</c>. A longer target is not a link at all.
    /// </summary>
    public const int MaxTargetLength = NoteStore.MaxNameLength + 3;

    /// <summary>
    /// The distinct link targets in <paramref name="markdown"/>, in order of first appearance. A link is
    /// <c>[[</c> anywhere in a line, then text with no unescaped <c>[</c> up to the first unescaped <c>]</c> on the
    /// same line, and that <c>]</c> directly followed by a second <c>]</c>. Inside it <c>\[</c>, <c>\]</c> and
    /// <c>\\</c> are escapes for <c>[</c>, <c>]</c> and <c>\</c> (<see cref="NoteLinkText"/>), so
    /// <c>[[Plan \[draft\]]]</c> links <c>Plan [draft]</c>; every other backslash is literal. The target is that
    /// text, trimmed (inner spaces kept as written) and decoded (<see cref="NoteLinkText.Unescape"/>); an empty target or
    /// one whose decoded form is longer than <see cref="MaxTargetLength"/> is not a link. Targets are distinct
    /// ignoring case (ordinal); the first spelling is kept. Lines inside fenced code blocks and text
    /// inside inline backtick spans are skipped, as in <see cref="TagParser"/>; a backtick run that opens a matched code
    /// span between <c>[[</c> and that <c>]</c> means no link (a backtick with no match is plain text in the target).
    /// <c>#[tag]</c> and <c>@[person]</c> are never links.
    /// Targets are raw text: they are only compared with note names, never turned into a path.
    /// </summary>
    public static IReadOnlyList<string> Parse(string markdown)
    {
        List<string> targets = [];
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        List<(int Start, int Length, int From, int To)> found = [];
        foreach (string line in TagParser.LinesOutsideFences(markdown))
        {
            found.Clear();
            ParseLine(line, found);
            foreach ((int start, int length, _, _) in found)
            {
                string text = NoteLinkText.Unescape(line.Substring(start, length));
                if (seen.Add(text))
                {
                    targets.Add(text);
                }
            }
        }

        return targets;
    }

    /// <summary>
    /// Every link in <paramref name="markdown"/>, in order, repeats included: the same scan as <see cref="Parse"/>
    /// (fences, code spans, the same limits), so the distinct decoded targets ignoring case, first spelling kept, are
    /// exactly <see cref="Parse"/>'s. Each span has its 1-based line, the index in <paramref name="markdown"/> of the
    /// trimmed target's first character, and that raw target as written (escapes not decoded, for
    /// <see cref="NoteLinkRewriter"/>); <c>markdown.Substring(Offset, Target.Length)</c> is the target.
    /// </summary>
    public static IReadOnlyList<NoteLinkSpan> FindSpans(string markdown)
    {
        List<NoteLinkSpan> spans = [];
        List<(int Start, int Length, int From, int To)> found = [];
        foreach ((int number, int lineStart, string line) in TagParser.IndexedLinesOutsideFences(markdown))
        {
            found.Clear();
            ParseLine(line, found);
            foreach ((int start, int length, _, _) in found)
            {
                spans.Add(new NoteLinkSpan(number, lineStart + start, line.Substring(start, length)));
            }
        }

        return spans;
    }

    /// <summary>
    /// Splits a (decoded) link target at its first <c>#</c> into the note and the heading (<c>[[Plan#Next steps]]</c>), both
    /// trimmed. With no <c>#</c>, or nothing but spaces after it, the heading is <c>null</c>; the note part may be
    /// empty (<c>[[#Intro]]</c>, a heading of the note the link is in).
    /// </summary>
    public static NoteLinkTarget Split(string target)
    {
        int hash = target.IndexOf('#', StringComparison.Ordinal);
        if (hash < 0)
        {
            return new NoteLinkTarget(target.Trim(), null);
        }

        string heading = target[(hash + 1)..].Trim();
        return new NoteLinkTarget(target[..hash].Trim(), heading.Length == 0 ? null : heading);
    }

    /// <summary>
    /// Every link on the one line <paramref name="line"/>, in order, by the rules of <see cref="Parse"/> (repeats too):
    /// <c>line[From..To]</c> is the whole <c>[[..]]</c> and <c>Target</c> the trimmed raw target, decoded
    /// (<see cref="NoteLinkText.Unescape"/>). Used by <see cref="NoteHtml"/> and <see cref="PrivateText.ReplaceLinks"/>.
    /// </summary>
    internal static IReadOnlyList<(int From, int To, string Target)> LineLinks(string line)
    {
        List<(int Start, int Length, int From, int To)> found = [];
        ParseLine(line, found);
        return found.Select(f => (f.From, f.To, NoteLinkText.Unescape(line.Substring(f.Start, f.Length)))).ToList();
    }

    // Adds the start and length (in the line) of each link's trimmed target, and where its "[[" starts and its "]]"
    // ends, in order.
    private static void ParseLine(string line, List<(int Start, int Length, int From, int To)> found)
    {
        // nextSpan is the first run opening a matched code span at or after the current text start; remembered so a
        // line full of "[[" is still scanned once (each search only moves forward). The bracket scan of a target
        // stops at the first unescaped '[' or ']', which is at the latest the next "[[", so it stays linear too.
        CodeSpans? spans = CodeSpans.For(line);
        int nextSpan = -1;
        int i = 0;
        while (i < line.Length)
        {
            char c = line[i];
            if (c == '`')
            {
                i = spans!.Skip(i);
                continue;
            }

            if (c != '[' || i + 1 >= line.Length || line[i + 1] != '[')
            {
                i++;
                continue;
            }

            // A "#[" bracket tag or an "@[" mention is never a link: skip its '[' so "#[[x]]" and "@[[x]]" are no link.
            if (i > 0 && line[i - 1] is '#' or '@')
            {
                i++;
                continue;
            }

            int textStart = i + 2;
            (int close, int escapes) = FirstBracket(line, textStart);
            if (nextSpan < textStart)
            {
                nextSpan = spans?.NextSpanStart(textStart, line.Length) ?? line.Length;
            }

            bool closed = close < line.Length && line[close] == ']' && close + 1 < line.Length && line[close + 1] == ']';
            if (closed && nextSpan < close)
            {
                // A code span opens inside the target: no link; carry on at that span, so it is skipped.
                i = nextSpan;
                continue;
            }

            if (closed)
            {
                ReadOnlySpan<char> raw = line.AsSpan(textStart, close - textStart);
                ReadOnlySpan<char> target = raw.Trim();
                // Escapes are never whitespace, so all of them are inside the trimmed target.
                if (target.Length > 0 && target.Length - escapes <= MaxTargetLength)
                {
                    found.Add((textStart + (raw.Length - raw.TrimStart().Length), target.Length, i, close + 2));
                }

                i = close + 2;
                continue;
            }

            // Not a link: carry on at the next '[', so "[[[a]]" still finds "[[a]]".
            i++;
        }
    }

    // The index of the first unescaped '[' or ']' at or after start (the line's length when there is none), and how
    // many escapes (\[, \] or \\) come before it.
    private static (int Index, int Escapes) FirstBracket(string line, int start)
    {
        int escapes = 0;
        int j = start;
        while (j < line.Length)
        {
            char c = line[j];
            if (c is '[' or ']')
            {
                return (j, escapes);
            }

            if (c == '\\' && j + 1 < line.Length && NoteLinkText.IsEscapable(line[j + 1]))
            {
                escapes++;
                j += 2;
                continue;
            }

            j++;
        }

        return (line.Length, escapes);
    }
}
