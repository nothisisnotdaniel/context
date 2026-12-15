using System.Globalization;

namespace Context;

/// <summary>
/// One sub-bullet under an open global note todo (job 675), as <see cref="NoteTodoParser.Parse"/> finds it: its nesting
/// <see cref="Depth"/> (1 for a bullet right under the todo, at most <see cref="NoteTodoParser.MaxChildDepth"/>) and its
/// raw text.
/// </summary>
internal sealed record NoteTodoChild
{
    public NoteTodoChild(int depth, string text)
    {
        Depth = depth;
        Text = text;
    }

    /// <summary>Returns only the type name: the text is raw outside text, so formatting this record must never print it.</summary>
    public override string ToString() => nameof(NoteTodoChild);

    /// <summary>The nesting level: 1 right under the todo, 2 under such a child, and so on.</summary>
    public int Depth { get; }

    /// <summary>The text after the bullet marker as written (keywords kept), trimmed and collapsed (raw), never empty.</summary>
    public string Text { get; }
}

/// <summary>An open <c>- GLATER ...</c> or <c>- GNOW ...</c> line found by <see cref="NoteTodoParser.Parse"/>.</summary>
internal sealed record ParsedNoteTodo
{
    public ParsedNoteTodo(int line, string text, DateOnly? due, string raw, bool now = false)
        : this(line, text, due, raw, now, [])
    {
    }

    public ParsedNoteTodo(int line, string text, DateOnly? due, string raw, bool now, IReadOnlyList<NoteTodoChild> children)
    {
        Line = line;
        Text = text;
        Due = due;
        Raw = raw;
        Now = now;
        Children = children;
    }

    /// <summary>
    /// Returns only the type name: the text is raw outside text, so formatting this record must never print it.
    /// </summary>
    public override string ToString() => nameof(ParsedNoteTodo);

    /// <summary>The 1-based number of the line in the note.</summary>
    public int Line { get; }

    /// <summary>The text after the marker, the due token removed, trimmed and collapsed (raw), never empty.</summary>
    public string Text { get; }

    /// <summary>The date of the first valid <c>due:yyyy-MM-dd</c> token, or <c>null</c>.</summary>
    public DateOnly? Due { get; }

    /// <summary>The whole line as written (without its line end).</summary>
    public string Raw { get; }

    /// <summary>True for a todo in progress (<c>GNOW</c> / <c>NOW</c>), false for a later one.</summary>
    public bool Now { get; }

    /// <summary>
    /// The sub-bullets under the todo in line order (job 675); only <see cref="NoteTodoParser.Parse(string)"/> fills
    /// them, every other parse leaves this empty.
    /// </summary>
    public IReadOnlyList<NoteTodoChild> Children { get; }

    /// <summary>Equal when every value is equal, <see cref="Children"/> compared element by element.</summary>
    public bool Equals(ParsedNoteTodo? other) =>
        other is not null
        && Line == other.Line
        && string.Equals(Text, other.Text, StringComparison.Ordinal)
        && Due == other.Due
        && string.Equals(Raw, other.Raw, StringComparison.Ordinal)
        && Now == other.Now
        && Children.SequenceEqual(other.Children);

    /// <summary>A hash over every value, <see cref="Children"/> element by element.</summary>
    public override int GetHashCode()
    {
        HashCode hash = new();
        hash.Add(Line);
        hash.Add(Text, StringComparer.Ordinal);
        hash.Add(Due);
        hash.Add(Raw, StringComparer.Ordinal);
        hash.Add(Now);
        foreach (NoteTodoChild child in Children)
        {
            hash.Add(child);
        }

        return hash.ToHashCode();
    }
}

/// <summary>
/// Finds todos in a note's text, written in Logseq's keywords (job 602): <c>- GLATER text</c> / <c>- GNOW text</c> is
/// an open global note todo that the todo views list, <c>- GDONE text</c> a done one; <c>- LATER text</c> /
/// <c>- NOW text</c> is a checkbox that stays in its note, <c>- DONE text</c> a ticked one. The keywords are upper case
/// and matched ordinally. <c>- [&gt;] text</c> (job 330) has no Logseq keyword and stays a box.
/// </summary>
internal static class NoteTodoParser
{
    /// <summary>The most characters a note todo's text keeps; a longer one is cut (never inside a surrogate pair).</summary>
    public const int MaxTextLength = 1000;

    /// <summary>The most sub-bullets one todo keeps (job 675); later ones are dropped.</summary>
    public const int MaxChildren = 50;

    /// <summary>The deepest <see cref="NoteTodoChild.Depth"/>; a deeper sub-bullet gets this depth.</summary>
    public const int MaxChildDepth = 6;

    /// <summary>An open note-local checkbox (also the open form of a <see cref="TopicParser"/> topic line).</summary>
    public const string Later = "LATER";

    /// <summary>A note-local checkbox in progress (also an open topic form).</summary>
    public const string Now = "NOW";

    /// <summary>A ticked note-local checkbox (also the done form of a topic line).</summary>
    public const string Done = "DONE";

    /// <summary>An open global note todo; <see cref="NoteTodos.Complete"/> turns it into <see cref="GlobalDone"/>.</summary>
    public const string GlobalLater = "GLATER";

    /// <summary>A global note todo in progress; <see cref="NoteTodos.Complete"/> turns it into <see cref="GlobalDone"/>.</summary>
    public const string GlobalNow = "GNOW";

    /// <summary>A done global note todo.</summary>
    public const string GlobalDone = "GDONE";

    /// <summary>
    /// The box of a note-local checkbox carried to the next meeting (job 330): <see cref="MeetingCarryOver"/> copies it
    /// as an open checkbox (<see cref="Later"/>); never a note todo.
    /// </summary>
    public const string CarryBox = "[>]";

    private const string DuePrefix = "due:";
    private const string Fence = "```";
    private const string DayFormat = "yyyy-MM-dd";

    /// <summary>
    /// The open global todos in <paramref name="markdown"/>, in line order. A line outside fenced code blocks
    /// (<see cref="TagParser.NumberedLinesOutsideFences"/>) is one when it is optional spaces or tabs, <c>-</c>,
    /// <c>*</c> or <c>+</c>, one space, <see cref="GlobalLater"/> or <see cref="GlobalNow"/>
    /// (<see cref="ParsedNoteTodo.Now"/>), one space, then text. The first whitespace-delimited token
    /// <c>due:yyyy-MM-dd</c> (ASCII digits, a real date, not inside a code span) sets <see cref="ParsedNoteTodo.Due"/>
    /// and is removed from the text; the text is then trimmed and collapsed (<see cref="TagParser.Collapse"/>) and cut
    /// to <see cref="MaxTextLength"/>. An empty text is no todo, and a line <see cref="TopicParser"/> reads as a
    /// topic is no todo.
    /// Each todo's <see cref="ParsedNoteTodo.Children"/> (job 675) are the bullet lines of its block: the lines after
    /// it up to the first non-blank line whose indent width (tab = 4, space = 1) is not greater than the todo's, or a
    /// fence line. A block line that is <c>-</c>, <c>*</c> or <c>+</c>, one space, then text is a child (its text
    /// trimmed, collapsed and cut like a todo's, an empty one skipped); other lines are skipped. A child's depth is 1
    /// plus the number of earlier children of the block with a smaller indent still open, capped at
    /// <see cref="MaxChildDepth"/>; at most <see cref="MaxChildren"/> are kept.
    /// </summary>
    public static IReadOnlyList<ParsedNoteTodo> Parse(string markdown)
    {
        List<(int Number, string Line)> lines = TagParser.NumberedLinesOutsideFences(markdown).ToList();
        List<ParsedNoteTodo> found = [];
        for (int i = 0; i < lines.Count; i++)
        {
            (int number, string line) = lines[i];
            ParsedNoteTodo? todo = ParseLine(number, line, GlobalLater, false) ?? ParseLine(number, line, GlobalNow, true);
            if (todo is null)
            {
                continue;
            }

            IReadOnlyList<NoteTodoChild> children = Children(lines, i);
            found.Add(children.Count == 0
                ? todo
                : new ParsedNoteTodo(todo.Line, todo.Text, todo.Due, todo.Raw, todo.Now, children));
        }

        return found;
    }

    /// <summary>
    /// The open note-local checkboxes (<c>- LATER text</c> and <c>- NOW text</c>) in <paramref name="markdown"/>, in
    /// line order, by the same rules as <see cref="Parse(string)"/> with <see cref="Later"/> and <see cref="Now"/> in
    /// place of the global keywords (a topic line is none). Only the meeting carry-over reads them; they are never note
    /// todos.
    /// </summary>
    public static IReadOnlyList<ParsedNoteTodo> ParseCheckboxes(string markdown) => Parse(markdown, Later, Now);

    /// <summary>
    /// The checkboxes marked for the next meeting (<c>- [&gt;] text</c>, job 330) in <paramref name="markdown"/>, in
    /// line order, by the same rules as <see cref="ParseCheckboxes(string)"/> with <see cref="CarryBox"/> in place of
    /// the keywords. Only the meeting carry-over reads them; they are never note todos.
    /// </summary>
    public static IReadOnlyList<ParsedNoteTodo> ParseCarried(string markdown) => Parse(markdown, CarryBox, null);

    /// <summary>
    /// The done global note todos (<c>- GDONE text</c>, job 578) in <paramref name="markdown"/>, in line order, by the
    /// same rules as <see cref="Parse(string)"/> with <see cref="GlobalDone"/> in place of the open keywords (due token
    /// removed, a topic line is none). Only the index reads them, to hide the older copies a meeting carry-over left
    /// (<see cref="NoteTodos.DropCarriedCopies"/>).
    /// </summary>
    public static IReadOnlyList<ParsedNoteTodo> ParseDone(string markdown) => Parse(markdown, GlobalDone, null);

    /// <summary>The open global todo on the one <paramref name="line"/> (numbered <paramref name="number"/>), or <c>null</c>.</summary>
    internal static ParsedNoteTodo? ParseLine(int number, string line) =>
        ParseLine(number, line, GlobalLater, false) ?? ParseLine(number, line, GlobalNow, true);

    /// <summary>The open checkbox (<c>- LATER text</c> or <c>- NOW text</c>) on the one <paramref name="line"/>, or <c>null</c>.</summary>
    internal static ParsedNoteTodo? ParseCheckboxLine(int number, string line) =>
        ParseLine(number, line, Later, false) ?? ParseLine(number, line, Now, true);

    /// <summary>
    /// The index of the first character of the marker on <paramref name="line"/> (after the indent, the list marker
    /// and its space), with the marker's length, when the line starts with one of <paramref name="markers"/> followed
    /// by a space; else -1. The one- and two-marker forms below do the same without an array per call.
    /// </summary>
    internal static int MarkerStart(string line, out int length, params string[] markers)
    {
        length = 0;
        int at = ContentStart(line);
        if (at < 0)
        {
            return -1;
        }

        foreach (string marker in markers)
        {
            if (HasMarker(line, at, marker))
            {
                length = marker.Length;
                return at;
            }
        }

        return -1;
    }

    /// <summary>
    /// Like <see cref="MarkerStart(string, out int, string[])"/> with the one <paramref name="marker"/>.
    /// </summary>
    internal static int MarkerStart(string line, out int length, string marker) =>
        MarkerStart(line, out length, marker, marker);

    /// <summary>
    /// Like <see cref="MarkerStart(string, out int, string[])"/> with <paramref name="first"/>, then
    /// <paramref name="second"/>.
    /// </summary>
    internal static int MarkerStart(string line, out int length, string first, string second)
    {
        length = 0;
        int at = ContentStart(line);
        if (at < 0)
        {
            return -1;
        }

        if (HasMarker(line, at, first))
        {
            length = first.Length;
            return at;
        }

        if (HasMarker(line, at, second))
        {
            length = second.Length;
            return at;
        }

        return -1;
    }

    /// <summary>
    /// The length of the block of the todo at <paramref name="lines"/>[<paramref name="at"/>] (job 685): the lines after
    /// it up to (not including) the first non-blank line whose indent width (tab = 4, space = 1) is not greater than the
    /// todo's, a fence line (<c>```</c> after optional spaces or tabs), or the end. Trailing blank lines are not part of
    /// the block. The same end rule as <see cref="ParsedNoteTodo.Children"/>. A line's <c>\r</c> is ignored.
    /// </summary>
    internal static int BlockLength(IReadOnlyList<string> lines, int at)
    {
        int own = IndentWidth(lines[at].TrimEnd('\r'), out _);
        int length = 0;
        for (int j = at + 1; j < lines.Count; j++)
        {
            string line = lines[j].TrimEnd('\r');
            int indent = IndentWidth(line, out int end);
            if (end == line.Length)
            {
                // A blank line doesn't end the block, but only a later block line keeps it.
                continue;
            }

            if (indent <= own || string.CompareOrdinal(line, end, Fence, 0, Fence.Length) == 0)
            {
                break;
            }

            length = j - at;
        }

        return length;
    }

    /// <summary>
    /// <paramref name="line"/> without the todo line's leading whitespace <paramref name="prefix"/> when it starts with
    /// it (job 685); any other line as written.
    /// </summary>
    internal static string Outdented(string line, string prefix) =>
        prefix.Length > 0 && line.StartsWith(prefix, StringComparison.Ordinal) ? line[prefix.Length..] : line;

    /// <summary>The leading spaces and tabs of <paramref name="line"/>.</summary>
    internal static string Indent(string line) => line[..(line.Length - line.TrimStart(' ', '\t').Length)];

    // The sub-bullets of the todo at lines[at] (see Parse(string)). The lines skip fences, so a gap in the numbers is a
    // fence line, which ends the block.
    private static List<NoteTodoChild> Children(List<(int Number, string Line)> lines, int at)
    {
        List<NoteTodoChild> children = [];
        int own = IndentWidth(lines[at].Line, out _);
        Stack<int> open = new();
        for (int j = at + 1; j < lines.Count && children.Count < MaxChildren; j++)
        {
            if (lines[j].Number != lines[j - 1].Number + 1)
            {
                break;
            }

            string line = lines[j].Line;
            int indent = IndentWidth(line, out int end);
            if (end == line.Length)
            {
                // A blank line doesn't end the block.
                continue;
            }

            if (indent <= own)
            {
                break;
            }

            int start = ContentStart(line);
            if (start < 0)
            {
                continue;
            }

            System.Text.StringBuilder builder = new();
            TagParser.Collapse(line.AsSpan(start), builder, int.MaxValue, null);
            if (builder.Length > MaxTextLength)
            {
                int cut = char.IsHighSurrogate(builder[MaxTextLength - 1]) ? MaxTextLength - 1 : MaxTextLength;
                builder.Length = cut;
            }

            string text = builder.ToString().TrimEnd();
            if (text.Length == 0)
            {
                continue;
            }

            while (open.Count > 0 && open.Peek() >= indent)
            {
                open.Pop();
            }

            children.Add(new NoteTodoChild(Math.Min(open.Count + 1, MaxChildDepth), text));
            open.Push(indent);
        }

        return children;
    }

    // The width of the line's leading spaces and tabs (a tab counts 4), with the index of its first other character.
    private static int IndentWidth(string line, out int end)
    {
        int width = 0;
        end = 0;
        while (end < line.Length && (line[end] == ' ' || line[end] == '\t'))
        {
            width += line[end] == '\t' ? 4 : 1;
            end++;
        }

        return width;
    }

    // The index after the indent, the list marker ("-", "*" or "+") and its space on the line, or -1.
    private static int ContentStart(string line)
    {
        int i = 0;
        while (i < line.Length && (line[i] == ' ' || line[i] == '\t'))
        {
            i++;
        }

        if (line.Length - i < 2 || line[i] is not ('-' or '*' or '+') || line[i + 1] != ' ')
        {
            return -1;
        }

        return i + 2;
    }

    // True when marker and a space follow at "at" on the line.
    private static bool HasMarker(string line, int at, string marker) =>
        line.Length > at + marker.Length
        && string.CompareOrdinal(line, at, marker, 0, marker.Length) == 0
        && line[at + marker.Length] == ' ';

    private static List<ParsedNoteTodo> Parse(string markdown, string marker, string? nowMarker)
    {
        List<ParsedNoteTodo> found = [];
        foreach ((int number, string line) in TagParser.NumberedLinesOutsideFences(markdown))
        {
            ParsedNoteTodo? todo = ParseLine(number, line, marker, false);
            if (todo is null && nowMarker is not null)
            {
                todo = ParseLine(number, line, nowMarker, true);
            }

            if (todo is not null)
            {
                found.Add(todo);
            }
        }

        return found;
    }

    // The line with "marker" after the list marker on the one line, or null.
    private static ParsedNoteTodo? ParseLine(int number, string line, string marker, bool now)
    {
        int at = MarkerStart(line, out _, marker);

        // "- MARKER " and at least one more character.
        if (at < 0 || line.Length < at + marker.Length + 2)
        {
            return null;
        }

        // A topic for the next 1:1 (job 253) written as an open task is a topic, not a todo.
        if (TopicParser.ParseLine(number, line) is not null)
        {
            return null;
        }

        int start = at + marker.Length + 1;
        DateOnly? due = null;
        int dueStart = -1;
        int dueEnd = -1;
        bool[]? inCode = CodeMask(line);
        int j = start;
        while (j < line.Length)
        {
            if (char.IsWhiteSpace(line[j]))
            {
                j++;
                continue;
            }

            int end = j;
            while (end < line.Length && !char.IsWhiteSpace(line[end]))
            {
                end++;
            }

            // A due token has no backtick, so it is either wholly inside a code span or wholly outside.
            if ((inCode is null || !inCode[j]) && TryParseDue(line.AsSpan(j, end - j), out DateOnly date))
            {
                due = date;
                dueStart = j;
                dueEnd = end;
                break;
            }

            j = end;
        }

        System.Text.StringBuilder builder = new();
        if (dueStart < 0)
        {
            TagParser.Collapse(line.AsSpan(start), builder, int.MaxValue, null);
        }
        else
        {
            string rest = string.Concat(line.AsSpan(start, dueStart - start), " ", line.AsSpan(dueEnd));
            TagParser.Collapse(rest.AsSpan(), builder, int.MaxValue, null);
        }

        if (builder.Length > MaxTextLength)
        {
            int cut = char.IsHighSurrogate(builder[MaxTextLength - 1]) ? MaxTextLength - 1 : MaxTextLength;
            builder.Length = cut;
        }

        string text = builder.ToString().TrimEnd();
        return text.Length == 0 ? null : new ParsedNoteTodo(number, text, due, line, now);
    }

    // True at every index inside a code span (backticks included); null for a line without a backtick.
    private static bool[]? CodeMask(string line)
    {
        CodeSpans? spans = CodeSpans.For(line);
        if (spans is null)
        {
            return null;
        }

        bool[] mask = new bool[line.Length];
        int i = 0;
        while (i < line.Length)
        {
            if (line[i] != '`')
            {
                i++;
                continue;
            }

            int after = spans.Skip(i);
            for (int k = i; k < after; k++)
            {
                mask[k] = true;
            }

            i = after;
        }

        return mask;
    }

    // Exactly "due:" + yyyy-MM-dd in ASCII digits, a real date.
    private static bool TryParseDue(ReadOnlySpan<char> token, out DateOnly date)
    {
        date = default;
        if (token.Length != DuePrefix.Length + DayFormat.Length || !token.StartsWith(DuePrefix, StringComparison.Ordinal))
        {
            return false;
        }

        ReadOnlySpan<char> day = token[DuePrefix.Length..];
        for (int k = 0; k < day.Length; k++)
        {
            bool dash = k is 4 or 7;
            if (dash ? day[k] != '-' : !char.IsAsciiDigit(day[k]))
            {
                return false;
            }
        }

        return DateOnly.TryParseExact(day, DayFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
    }
}
