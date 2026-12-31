namespace Context;

/// <summary>Finds <c>#tags</c> and <c>#[tags with spaces]</c> in Markdown text.</summary>
internal static class TagParser
{
    /// <summary>The longest tag name (without the <c>#</c>). A longer run is not a tag at all.</summary>
    public const int MaxTagLength = 50;

    /// <summary>
    /// The distinct tags in <paramref name="markdown"/>, lower-cased (invariant), in order of first
    /// appearance. A tag is <c>#</c> at the start of a line or after whitespace, then a letter
    /// (<see cref="char.IsLetter(char)"/>), then letters, digits, <c>-</c> or <c>_</c>; it ends at the
    /// first other character. Names longer than <see cref="MaxTagLength"/> are not tags. Lines inside
    /// fenced code blocks (<c>```</c> or <c>~~~</c>, see <see cref="IndexedLinesOutsideFences"/>) and text inside inline
    /// backtick spans are skipped. A bracket tag is <c>#[</c> at the start of a line or after whitespace, then text up
    /// to the first <c>]</c> on the same line (not directly followed by <c>(</c>); see <see cref="NormalizeBracket"/>.
    /// A backtick run that opens a matched code span between <c>#[</c> and that <c>]</c> means no bracket tag (a
    /// backtick with no match is plain text), as in <see cref="NoteLinkParser"/>.
    /// Both forms give the same tag: <c>#work</c> and <c>#[Work]</c> are one tag.
    /// </summary>
    public static IReadOnlyList<string> Parse(string markdown)
    {
        List<string> tags = [];
        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach (string line in LinesOutsideFences(markdown))
        {
            ParseLine(line, tags, seen);
        }

        return tags;
    }

    /// <summary>
    /// The lines of <paramref name="markdown"/> (split on <c>\n</c>, trailing <c>\r</c> removed) that are not
    /// inside a fenced code block (see <see cref="IndexedLinesOutsideFences"/>). The fence lines themselves are left out
    /// too. Shared with
    /// <see cref="NoteLinkParser"/>.
    /// </summary>
    internal static IEnumerable<string> LinesOutsideFences(string markdown) =>
        NumberedLinesOutsideFences(markdown).Select(l => l.Line);

    /// <summary>
    /// The lines of <see cref="LinesOutsideFences"/>, each with its 1-based number in <paramref name="markdown"/>
    /// (fence lines and fenced lines still count). Used by <see cref="DecisionParser"/>.
    /// </summary>
    internal static IEnumerable<(int Number, string Line)> NumberedLinesOutsideFences(string markdown) =>
        IndexedLinesOutsideFences(markdown).Select(l => (l.Number, l.Line));

    /// <summary>
    /// The lines of <see cref="NumberedLinesOutsideFences"/>, each also with the index in <paramref name="markdown"/> of
    /// its first character, so a position in the line maps back to the text. Used by <see cref="NoteLinkParser.FindSpans"/>.
    /// A fence opens on a line whose start, after leading whitespace, is a run of 3 or more <c>`</c> or 3 or more
    /// <c>~</c> (an info string may follow), and closes only on a line whose trimmed text is a run of that same
    /// character at least as long as the opener: <c>````</c> is not closed by <c>```</c>, and <c>```</c> or
    /// <c>```js</c> inside a <c>~~~</c> block is fenced text. A fence that is never closed runs to the end.
    /// </summary>
    internal static IEnumerable<(int Number, int Start, string Line)> IndexedLinesOutsideFences(string markdown)
    {
        char fence = '\0';
        int fenceLength = 0;
        int number = 0;
        int start = 0;
        foreach (string rawLine in markdown.Split('\n'))
        {
            number++;
            int lineStart = start;
            start += rawLine.Length + 1;
            string line = rawLine.TrimEnd('\r');
            if (fenceLength > 0)
            {
                if (IsFenceClose(line, fence, fenceLength))
                {
                    fenceLength = 0;
                }

                continue;
            }

            if (FenceOpen(line, out fence, out fenceLength))
            {
                continue;
            }

            yield return (number, lineStart, line);
        }
    }

    // True when the line, after leading whitespace, starts with 3 or more '`' or 3 or more '~': the character and the
    // run's length.
    private static bool FenceOpen(string line, out char fence, out int length)
    {
        string trimmed = line.TrimStart();
        fence = trimmed.Length > 0 ? trimmed[0] : '\0';
        length = 0;
        if (fence is not ('`' or '~'))
        {
            return false;
        }

        while (length < trimmed.Length && trimmed[length] == fence)
        {
            length++;
        }

        if (length < 3)
        {
            length = 0;
            return false;
        }

        return true;
    }

    // True when the trimmed line is only the fence character, a run at least as long as the opener.
    private static bool IsFenceClose(string line, char fence, int length)
    {
        string trimmed = line.Trim();
        return trimmed.Length >= length && trimmed.All(c => c == fence);
    }

    private static void ParseLine(string line, List<string> tags, HashSet<string> seen) =>
        ScanLine(line, (_, _, tag) => Add(tag, tags, seen));

    /// <summary>
    /// True when <see cref="Parse"/> finds the tag <paramref name="tag"/> (lower-case) on the one line
    /// <paramref name="line"/>, outside its code spans. Used by <see cref="NoteHtml"/> to leave out <c>#private</c> lines.
    /// </summary>
    internal static bool LineHasTag(string line, string tag)
    {
        bool found = false;
        ScanLine(line, (_, _, t) => found |= string.Equals(t, tag, StringComparison.Ordinal));
        return found;
    }

    /// <summary>
    /// Calls <paramref name="found"/> with the start, the end (exclusive) and the lower-cased tag of every tag on the one
    /// line <paramref name="line"/>, in order, by the rules of <see cref="Parse"/> (repeats too): <c>line[start..end]</c>
    /// is <c>#tag</c> or <c>#[..]</c>.
    /// </summary>
    internal static void ScanLine(string line, Action<int, int, string> found)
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

            bool tagStart = c == '#' && (i == 0 || char.IsWhiteSpace(line[i - 1]));
            if (tagStart && i + 1 < line.Length && line[i + 1] == '[')
            {
                // The first ']' at or after i + 2; remembered so a line full of "#[" is still scanned once.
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
                    // A code span opens inside the brackets: no tag; carry on at that span, so it is skipped.
                    i = nextSpan;
                    continue;
                }

                if (nextClose < line.Length && (nextClose + 1 >= line.Length || line[nextClose + 1] != '('))
                {
                    string? bracketTag = NormalizeBracket(line.AsSpan(i + 2, nextClose - i - 2));
                    if (bracketTag is not null)
                    {
                        found(i, nextClose + 1, bracketTag);
                        i = nextClose + 1;
                        continue;
                    }
                }

                // Not a tag: carry on just after "#[", so code spans inside are still seen.
                i += 2;
                continue;
            }

            if (tagStart && i + 1 < line.Length && char.IsLetter(line[i + 1]))
            {
                int end = i + 2;
                while (end < line.Length && IsTagChar(line[end]))
                {
                    end++;
                }

                int length = end - i - 1;
                if (length <= MaxTagLength)
                {
                    found(i, end, line.Substring(i + 1, length).ToLowerInvariant());
                }

                i = end;
                continue;
            }

            i++;
        }
    }

    /// <summary>
    /// How <paramref name="tag"/> is written in a note: <c>#tag</c>, or <c>#[tag]</c> when it contains a
    /// space.
    /// </summary>
    public static string Format(string tag) => tag.Contains(' ', StringComparison.Ordinal) ? $"#[{tag}]" : "#" + tag;

    /// <summary>
    /// Trims <paramref name="text"/>, turns each whitespace run into one space and lower-cases it
    /// (invariant). Returns <c>null</c> when the result doesn't start with a letter, contains anything
    /// other than letters, digits, <c>-</c>, <c>_</c> and spaces, or is longer than
    /// <see cref="MaxTagLength"/>.
    /// </summary>
    internal static string? NormalizeBracket(ReadOnlySpan<char> text)
    {
        // Stops at the first character that can't be in a tag, or once the name is too long, so the work
        // per "#[" is bounded by the next '#' or by MaxTagLength, not by the distance to the next ']'.
        System.Text.StringBuilder builder = new(MaxTagLength + 1);
        if (!Collapse(text, builder, MaxTagLength, static (c, length) => length == 0 ? char.IsLetter(c) : IsTagChar(c)))
        {
            return null;
        }

        return builder.Length == 0 ? null : builder.ToString().ToLowerInvariant();
    }

    /// <summary>Trims <paramref name="text"/> and turns each whitespace run into one space.</summary>
    internal static string CollapseWhitespace(ReadOnlySpan<char> text)
    {
        System.Text.StringBuilder builder = new(text.Length);
        Collapse(text, builder, int.MaxValue, null);
        return builder.ToString();
    }

    /// <summary>
    /// The one whitespace-collapsing loop: appends <paramref name="text"/> to the empty <paramref name="builder"/>,
    /// trimmed, with each whitespace run turned into one space. Stops and returns <c>false</c> at the first
    /// non-whitespace character that <paramref name="valid"/> refuses (called with the character and the length
    /// collapsed so far), or once the result is longer than <paramref name="maxLength"/>. Shared with
    /// <see cref="PersonParser"/>.
    /// </summary>
    internal static bool Collapse(
        ReadOnlySpan<char> text,
        System.Text.StringBuilder builder,
        int maxLength,
        Func<char, int, bool>? valid)
    {
        bool pendingSpace = false;
        foreach (char c in text)
        {
            if (char.IsWhiteSpace(c))
            {
                pendingSpace = builder.Length > 0;
                continue;
            }

            if (valid is not null && !valid(c, builder.Length))
            {
                return false;
            }

            if (pendingSpace)
            {
                builder.Append(' ');
                pendingSpace = false;
            }

            builder.Append(c);
            if (builder.Length > maxLength)
            {
                return false;
            }
        }

        return true;
    }

    private static void Add(string tag, List<string> tags, HashSet<string> seen)
    {
        if (seen.Add(tag))
        {
            tags.Add(tag);
        }
    }

    private static bool IsTagChar(char c) => char.IsLetterOrDigit(c) || c is '-' or '_';
}

/// <summary>
/// The inline code spans of one line, found in one pass: a span is a run of backticks up to the next run of the
/// same length on the line; a run with no such match is plain text. The first backtick of a run after an odd number of
/// backslashes is escaped and opens no span, the rest of its run still can; inside a span a backslash is literal, so any
/// run closes (job 1122). Built only for a line that holds a backtick (<see cref="For"/>), so every lookup is a
/// dictionary hit and no path rescans the line per backtick run. Shared by <see cref="TagParser"/>,
/// <see cref="NoteLinkParser"/> and <see cref="PersonParser"/>.
/// </summary>
internal sealed class CodeSpans
{
    private readonly List<int> starts = [];
    private readonly List<int> ends = [];

    // For each run, without its first backtick when that is escaped: the index of the next run (whole) of that length, or
    // -1 when there is none.
    private readonly List<int> matches = [];
    private readonly Dictionary<int, int> runAt = [];
    private int cursor;

    private CodeSpans(string line)
    {
        int i = line.IndexOf('`');
        while (i >= 0)
        {
            int end = i;
            while (end < line.Length && line[end] == '`')
            {
                end++;
            }

            starts.Add(i);
            ends.Add(end);
            matches.Add(-1);
            i = end < line.Length ? line.IndexOf('`', end) : -1;
        }

        Dictionary<int, int> nextOfLength = [];
        for (int run = starts.Count - 1; run >= 0; run--)
        {
            int start = starts[run];
            int open = IsEscaped(line, start) ? start + 1 : start;
            starts[run] = open;
            if (open < ends[run])
            {
                matches[run] = nextOfLength.GetValueOrDefault(ends[run] - open, -1);
                runAt[open] = run;
            }

            nextOfLength[ends[run] - start] = run;
        }
    }

    // True when an odd number of backslashes stands directly before line[at].
    private static bool IsEscaped(string line, int at)
    {
        int from = at;
        while (from > 0 && line[from - 1] == '\\')
        {
            from--;
        }

        return (at - from) % 2 == 1;
    }

    /// <summary>The code spans of <paramref name="line"/>, or <c>null</c> (nothing allocated) when it has no backtick.</summary>
    public static CodeSpans? For(string line) => line.Contains('`', StringComparison.Ordinal) ? new CodeSpans(line) : null;

    /// <summary>
    /// At the backtick run starting at <paramref name="start"/>: the index just after the matching closing run, or just
    /// after the opening run when there is none (then the backticks are plain text). At an escaped backtick: the index after
    /// it, where the rest of its run starts. A <paramref name="start"/> inside a run (the scanners never land there) is
    /// treated as plain text up to the run's end.
    /// </summary>
    public int Skip(int start)
    {
        if (runAt.TryGetValue(start, out int run))
        {
            int match = matches[run];
            return match >= 0 ? ends[match] : ends[run];
        }

        int index = starts.BinarySearch(start);
        int containing = index >= 0 ? index : ~index - 1;
        return containing >= 0 && start < ends[containing] ? ends[containing] : start + 1;
    }

    /// <summary>
    /// The start of the first run at or after <paramref name="from"/> that opens a matched code span, or the line's
    /// length when there is none. Calls must come with <paramref name="from"/> never decreasing: the search only moves
    /// forward, so all calls together cost one pass over the runs.
    /// </summary>
    public int NextSpanStart(int from, int lineLength)
    {
        while (cursor < starts.Count && (starts[cursor] < from || matches[cursor] < 0))
        {
            cursor++;
        }

        return cursor < starts.Count ? starts[cursor] : lineLength;
    }
}
