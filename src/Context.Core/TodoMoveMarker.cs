namespace Context;

/// <summary>Where a <see cref="TodoMoveMarker"/> sends its todo (job 599).</summary>
internal enum TodoMoveKind
{
    /// <summary><c>[=&gt;PageName]</c>: the end of the named page.</summary>
    Page,

    /// <summary><c>[=&gt;@next]</c>: the note of the next instance of the meeting whose note holds the todo.</summary>
    CurrentMeeting,

    /// <summary><c>[=&gt;MeetingName@next]</c>: the note of the next instance of the named meeting.</summary>
    NamedMeeting,
}

/// <summary>
/// A parsed move marker: its kind, the name it holds (the page, or the meeting without <c>@next</c>; empty for
/// <see cref="TodoMoveKind.CurrentMeeting"/>), and where the marker starts in the parsed text, so the text before it
/// is the todo. The name is raw note text.
/// </summary>
internal sealed record TodoMoveTarget
{
    public TodoMoveTarget(TodoMoveKind kind, string name, int start)
    {
        Kind = kind;
        Name = name;
        Start = start;
    }

    public TodoMoveKind Kind { get; }

    public string Name { get; }

    /// <summary>The index of <c>[=&gt;</c> in the parsed text.</summary>
    public int Start { get; }

    /// <summary>Only the type name: the name is raw note text.</summary>
    public override string ToString() => nameof(TodoMoveTarget);
}

/// <summary>
/// The move marker at the end of a todo's text (job 599): <c>[=&gt;T]</c>, read from the raw text after the box, so
/// any box notation can reuse it.
/// </summary>
internal static class TodoMoveMarker
{
    /// <summary>What opens a marker.</summary>
    public const string Open = "[=>";

    /// <summary>The suffix that names the next instance of a meeting.</summary>
    public const string Next = "@next";

    /// <summary>The longest marker name <c>T</c>, trimmed.</summary>
    public const int MaxNameLength = 200;

    /// <summary>
    /// Reads the marker of <paramref name="text"/> (the raw text after the box): the last <c>[=&gt;</c> ... <c>]</c>
    /// span, preceded by whitespace and followed only by spaces. Its <c>T</c> (trimmed, 1 to
    /// <see cref="MaxNameLength"/> chars, no <c>[</c>, <c>]</c> or control char, spaces allowed) must not be inside a
    /// code span. <c>@next</c> (any case) is <see cref="TodoMoveKind.CurrentMeeting"/>, <c>&lt;name&gt;@next</c>
    /// <see cref="TodoMoveKind.NamedMeeting"/>, anything else <see cref="TodoMoveKind.Page"/>. A trailing <c>\r</c>
    /// is ignored.
    /// </summary>
    public static bool TryParse(string text, out TodoMoveTarget? target)
    {
        target = null;
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        string line = text.EndsWith('\r') ? text[..^1] : text;
        int end = line.Length;
        while (end > 0 && line[end - 1] == ' ')
        {
            end--;
        }

        if (end == 0 || line[end - 1] != ']')
        {
            return false;
        }

        int start = line.LastIndexOf(Open, end - 1, StringComparison.Ordinal);
        if (start <= 0 || !char.IsWhiteSpace(line[start - 1]))
        {
            return false;
        }

        string inner = line[(start + Open.Length)..(end - 1)];
        if (inner.Contains('[', StringComparison.Ordinal) || inner.Contains(']', StringComparison.Ordinal)
            || inner.Any(char.IsControl))
        {
            return false;
        }

        string name = inner.Trim();
        if (name.Length == 0 || name.Length > MaxNameLength || InCode(line, start))
        {
            return false;
        }

        if (string.Equals(name, Next, StringComparison.OrdinalIgnoreCase))
        {
            target = new TodoMoveTarget(TodoMoveKind.CurrentMeeting, string.Empty, start);
        }
        else if (name.EndsWith(Next, StringComparison.OrdinalIgnoreCase)
            && name[..^Next.Length].TrimEnd() is { Length: > 0 } meeting)
        {
            target = new TodoMoveTarget(TodoMoveKind.NamedMeeting, meeting, start);
        }
        else
        {
            target = new TodoMoveTarget(TodoMoveKind.Page, name, start);
        }

        return true;
    }

    /// <summary>
    /// <paramref name="line"/> without its marker: the text before <c>[=&gt;</c>, trailing whitespace removed; the
    /// line itself (trailing whitespace and <c>\r</c> removed) when it holds no marker. Only the text after the list
    /// marker and box is read for the marker.
    /// </summary>
    public static string Unmarked(string line)
    {
        string trimmed = line.TrimEnd('\r', ' ', '\t');
        int box = BoxEnd(trimmed);
        if (box > 0 && TryParse(trimmed[box..], out TodoMoveTarget? target) && target is not null)
        {
            return trimmed[..(box + target.Start)].TrimEnd();
        }

        return trimmed;
    }

    // The index after "- [ ] " (any list marker, any one-char box) or "- LATER " (any Logseq keyword, job 602) on the
    // line, or -1.
    private static int BoxEnd(string line)
    {
        int keyword = NoteTodoParser.MarkerStart(
            line,
            out int length,
            NoteTodoParser.GlobalLater,
            NoteTodoParser.GlobalNow,
            NoteTodoParser.GlobalDone,
            NoteTodoParser.Later,
            NoteTodoParser.Now,
            NoteTodoParser.Done);
        if (keyword >= 0)
        {
            return keyword + length + 1;
        }

        int i = 0;
        while (i < line.Length && (line[i] == ' ' || line[i] == '\t'))
        {
            i++;
        }

        return line.Length - i >= 6 && line[i] is '-' or '*' or '+' && line[i + 1] == ' '
            && line[i + 2] is '[' or '{' && line[i + 4] is ']' or '}' && line[i + 5] == ' '
            ? i + 6
            : -1;
    }

    // Whether index lies inside a matched code span of line.
    private static bool InCode(string line, int index)
    {
        CodeSpans? spans = CodeSpans.For(line);
        if (spans is null)
        {
            return false;
        }

        int i = 0;
        while (i < line.Length && i <= index)
        {
            if (line[i] != '`')
            {
                i++;
                continue;
            }

            int after = spans.Skip(i);
            if (index < after)
            {
                return true;
            }

            i = after;
        }

        return false;
    }
}
