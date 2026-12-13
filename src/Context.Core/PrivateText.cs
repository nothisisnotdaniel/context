namespace Context;

/// <summary>
/// The <c>#private</c> rules of the MCP server (job 668): a note is private when <see cref="TagParser.Parse"/> of its
/// text holds <c>private</c>, and a line is private when <see cref="TagParser.LineHasTag"/> holds on it (inside a
/// fenced code block too, so nothing that looks like <c>#private</c> leaves). Plain text in, plain text out: no
/// cleaning here.
/// </summary>
internal static class PrivateText
{
    /// <summary>The tag that keeps a note or a line from the MCP client.</summary>
    public const string Tag = "private";

    private const string Fence = "```";

    /// <summary>True when the note text <paramref name="text"/> has the tag <c>#private</c>.</summary>
    public static bool IsPrivateNote(string text) => TagParser.Parse(text).Contains(Tag);

    /// <summary>True when the one line <paramref name="line"/> holds <c>#private</c> outside its code spans.</summary>
    public static bool IsPrivateLine(string line) => TagParser.LineHasTag(line, Tag);

    /// <summary>True when any line of <paramref name="text"/> (split at <c>\n</c>, a trailing <c>\r</c> dropped) is private.</summary>
    public static bool HasPrivateLine(string text) => text.Split('\n').Any(l => IsPrivateLine(l.TrimEnd('\r')));

    /// <summary>
    /// <paramref name="text"/> with every private line made empty, so line numbers stay the same; a private fence
    /// line becomes a bare <c>```</c>, so the fences around the other lines stay as they were.
    /// </summary>
    public static string BlankLines(string text) => Replace(text, keepLines: true);

    /// <summary>
    /// <paramref name="text"/> without its private lines; a private fence line becomes a bare <c>```</c>, so the
    /// fences around the other lines stay as they were.
    /// </summary>
    public static string LeaveOutLines(string text) => Replace(text, keepLines: false);

    private static string Replace(string text, bool keepLines)
    {
        if (!HasPrivateLine(text))
        {
            return text;
        }

        List<string> kept = [];
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.TrimEnd('\r');
            if (!IsPrivateLine(line))
            {
                kept.Add(raw);
            }
            else if (line.TrimStart().StartsWith(Fence, StringComparison.Ordinal))
            {
                kept.Add(Fence);
            }
            else if (keepLines)
            {
                kept.Add(string.Empty);
            }
        }

        return string.Join('\n', kept);
    }
}
