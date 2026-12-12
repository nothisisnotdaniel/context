using System.Text;

namespace Context;

/// <summary>
/// Job 602: the todo markers of a note in Logseq's keywords. <see cref="ConvertLine"/> turns an old box into its
/// keyword (for <see cref="TodoNotationMigration"/>); <see cref="ToGlobal(string)"/> makes every todo of an imported file
/// a global one. Both touch only bullet lines outside fenced code blocks and only the marker: every other character,
/// the line ends and a BOM stay.
/// </summary>
internal static class TodoNotation
{
    private static readonly byte[] Utf8Bom = [0xEF, 0xBB, 0xBF];

    private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, throwOnInvalidBytes: true);

    // The old boxes and their keywords (the migration).
    private static readonly (string Box, string Keyword)[] OldBoxes =
    [
        ("[ ]", NoteTodoParser.Later),
        ("[x]", NoteTodoParser.Done),
        ("[X]", NoteTodoParser.Done),
        ("{ }", NoteTodoParser.GlobalLater),
        ("{x}", NoteTodoParser.GlobalDone),
        ("{X}", NoteTodoParser.GlobalDone),
    ];

    // Every todo marker an imported file may use and the global keyword it becomes.
    private static readonly (string Marker, string Keyword)[] ImportMarkers =
    [
        (NoteTodoParser.GlobalLater, NoteTodoParser.GlobalLater),
        (NoteTodoParser.GlobalDone, NoteTodoParser.GlobalDone),
        (NoteTodoParser.GlobalNow, NoteTodoParser.GlobalNow),
        (NoteTodoParser.Later, NoteTodoParser.GlobalLater),
        (NoteTodoParser.Done, NoteTodoParser.GlobalDone),
        (NoteTodoParser.Now, NoteTodoParser.GlobalNow),
        ("TODO", NoteTodoParser.GlobalLater),
        ("DOING", NoteTodoParser.GlobalNow),
        ("[ ]", NoteTodoParser.GlobalLater),
        (NoteTodoParser.CarryBox, NoteTodoParser.GlobalLater),
        ("{ }", NoteTodoParser.GlobalLater),
        ("[x]", NoteTodoParser.GlobalDone),
        ("[X]", NoteTodoParser.GlobalDone),
        ("{x}", NoteTodoParser.GlobalDone),
        ("{X}", NoteTodoParser.GlobalDone),
    ];

    /// <summary>
    /// The <paramref name="line"/> (one line, no line end) with its old box replaced by its keyword, or <c>null</c>
    /// when it has none: optional spaces or tabs, <c>-</c>, <c>*</c> or <c>+</c>, one space, then <c>[ ]</c>
    /// (<c>LATER</c>), <c>[x]</c> / <c>[X]</c> (<c>DONE</c>), <c>{ }</c> (<c>GLATER</c>) or <c>{x}</c> / <c>{X}</c>
    /// (<c>GDONE</c>), followed by a space or the line's end. A topic line is converted like any other (it becomes
    /// <c>- LATER next:</c>). <c>[&gt;]</c> has no keyword and stays.
    /// </summary>
    public static string? ConvertLine(string line)
    {
        int at = BoxStart(line);
        if (at < 0)
        {
            return null;
        }

        foreach ((string box, string keyword) in OldBoxes)
        {
            if (MarkerAt(line, at, box))
            {
                return string.Concat(line.AsSpan(0, at), keyword, line.AsSpan(at + box.Length));
            }
        }

        return null;
    }

    /// <summary>
    /// <paramref name="text"/> with <see cref="ConvertLine"/> applied to every line outside fenced code blocks, and how
    /// many lines changed. Line ends (<c>\n</c> or <c>\r\n</c>) stay.
    /// </summary>
    public static string Convert(string text, out int changed) => Rewrite(text, ConvertLine, out changed);

    /// <summary>
    /// The import rule: <paramref name="markdown"/> with every todo line outside fenced code blocks made a global todo.
    /// A bullet line (optional spaces or tabs, <c>-</c>, <c>*</c> or <c>+</c>, one space) whose marker, followed by a
    /// space or the line's end, is <c>[ ]</c>, <c>{ }</c>, <c>[&gt;]</c>, <c>TODO</c>, <c>LATER</c> or <c>GLATER</c>
    /// gets <c>GLATER</c>; <c>DOING</c>, <c>NOW</c> or <c>GNOW</c> gets <c>GNOW</c>; <c>[x]</c>, <c>[X]</c>,
    /// <c>{x}</c>, <c>{X}</c>, <c>DONE</c> or <c>GDONE</c> gets <c>GDONE</c>. A topic line (<see cref="TopicParser"/>,
    /// topics are no todos) gets <c>LATER</c> when open and <c>DONE</c> when done. Every other character and the line
    /// ends stay.
    /// </summary>
    public static string ToGlobal(string markdown) => Rewrite(markdown, GlobalLine, out _);

    /// <summary>
    /// <see cref="ToGlobal(string)"/> on the bytes of an imported file: only when they are strict UTF-8 (an optional
    /// UTF-8 BOM, which is kept, then no invalid byte); any other file comes back as it is, byte for byte. Throws
    /// <see cref="ImportGrowsTooLargeException"/> when the rewritten bytes are over
    /// <see cref="NoteStore.MaxEditBytes"/> (a keyword is longer than the box it replaces).
    /// </summary>
    public static byte[] ToGlobal(byte[] content)
    {
        ReadOnlySpan<byte> body = content.AsSpan();
        bool bom = body.StartsWith(Utf8Bom);
        if (bom)
        {
            body = body[Utf8Bom.Length..];
        }

        string text;
        try
        {
            text = StrictUtf8.GetString(body);
        }
        catch (DecoderFallbackException)
        {
            return content;
        }

        string global = ToGlobal(text);
        if (string.Equals(global, text, StringComparison.Ordinal))
        {
            return content;
        }

        byte[] encoded = StrictUtf8.GetBytes(global);
        if ((bom ? Utf8Bom.Length : 0) + (long)encoded.Length > NoteStore.MaxEditBytes)
        {
            throw new ImportGrowsTooLargeException();
        }

        return bom ? [.. Utf8Bom, .. encoded] : encoded;
    }

    // The line of an imported file as a global todo, or null when it is no todo line.
    private static string? GlobalLine(string line)
    {
        int at = BoxStart(line);
        if (at < 0)
        {
            return null;
        }

        foreach ((string marker, string keyword) in ImportMarkers)
        {
            if (!MarkerAt(line, at, marker))
            {
                continue;
            }

            string rest = line[(at + marker.Length)..];
            string open = string.Concat(line.AsSpan(0, at), NoteTodoParser.Later, rest);
            if (TopicParser.ParseLine(1, open) is not null)
            {
                bool done = keyword == NoteTodoParser.GlobalDone;
                return string.Concat(line.AsSpan(0, at), done ? NoteTodoParser.Done : NoteTodoParser.Later, rest);
            }

            return string.Concat(line.AsSpan(0, at), keyword, rest);
        }

        return null;
    }

    // The index after a line's indent, list marker and its space, or -1 when the line is no bullet line.
    private static int BoxStart(string line)
    {
        int i = 0;
        while (i < line.Length && (line[i] == ' ' || line[i] == '\t'))
        {
            i++;
        }

        return line.Length - i >= 3 && line[i] is '-' or '*' or '+' && line[i + 1] == ' ' ? i + 2 : -1;
    }

    // True when marker is at index at of line, followed by a space or the line's end.
    private static bool MarkerAt(string line, int at, string marker) =>
        line.Length >= at + marker.Length
        && string.CompareOrdinal(line, at, marker, 0, marker.Length) == 0
        && (line.Length == at + marker.Length || line[at + marker.Length] == ' ');

    // The text with each line outside fences that rewrite changes replaced; line ends stay as they were.
    private static string Rewrite(string text, Func<string, string?> rewrite, out int changed)
    {
        changed = 0;
        StringBuilder? result = null;
        int copied = 0;
        foreach ((int _, int start, string line) in TagParser.IndexedLinesOutsideFences(text))
        {
            string? replaced = rewrite(line);
            if (replaced is null || string.Equals(replaced, line, StringComparison.Ordinal))
            {
                continue;
            }

            result ??= new StringBuilder(text.Length + 16);
            result.Append(text, copied, start - copied).Append(replaced);
            copied = start + line.Length;
            changed++;
        }

        if (result is null)
        {
            return text;
        }

        result.Append(text, copied, text.Length - copied);
        return result.ToString();
    }
}

/// <summary>
/// Thrown by <see cref="TodoNotation.ToGlobal(byte[])"/> when an imported file under the import cap grows past
/// <see cref="NoteStore.MaxEditBytes"/> once its todos are rewritten (job 602). The message is fixed.
/// </summary>
internal sealed class ImportGrowsTooLargeException : Exception
{
    public ImportGrowsTooLargeException()
        : base("Too large after the todo rewrite.")
    {
    }
}
