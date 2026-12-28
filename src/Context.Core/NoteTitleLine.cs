namespace Context;

/// <summary>
/// The first-line title of a note (job 353): the line the editor hides (<c>titleSplit</c> in
/// <c>editor/src/markdown.js</c>, job 202) when it is <c># </c> and then text that, trimmed, equals the note's full
/// name, its last segment or its shown title (<see cref="MeetingNote.ShownTitle"/>, job 1065) ignoring case. Pure
/// strings, no files.
/// </summary>
internal static class NoteTitleLine
{
    private const char Bom = '﻿';

    /// <summary>
    /// <paramref name="text"/> with its title line rewritten from <paramref name="oldName"/> to
    /// <paramref name="newName"/> (full note names). The first line (after a leading U+FEFF, which is kept) must start
    /// with exactly <c>"# "</c>, and the rest of that line, trimmed, must be non-empty and equal the old full name, the
    /// old last segment or the old shown title, ignoring case (invariant). The text after <c>"# "</c> up to the line end
    /// (a <c>\r</c> before the <c>\n</c> is kept) then becomes the new name's matching form: full name, last segment or
    /// shown title. Everything else stays the same. Returns the same instance when nothing changes, including a
    /// case-only rename.
    /// </summary>
    public static string Rewrite(string text, string oldName, string newName)
    {
        if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(oldName) || string.IsNullOrEmpty(newName)
            || string.Equals(oldName, newName, StringComparison.InvariantCultureIgnoreCase))
        {
            return text;
        }

        if (Find(text) is not { } line)
        {
            return text;
        }

        newName = newName.Trim();
        return Match(text[line.From..line.End], oldName) switch
        {
            Form.Full => Replace(text, line, newName),
            Form.Last => Replace(text, line, LastSegment(newName)),
            Form.Shown => Replace(text, line, MeetingNote.ShownTitle(newName)),
            _ => text,
        };
    }

    /// <summary>
    /// <paramref name="text"/> with the title line of the meeting note <paramref name="name"/> (in any of the forms
    /// <see cref="Rewrite"/> knows) showing its <see cref="MeetingNote.ShownTitle"/>, for a copy that leaves the app
    /// (job 1065). The same instance for any other note, without a title line or when nothing changes.
    /// </summary>
    public static string WithShownTitle(string text, string name) =>
        text.Length > 0 && MeetingNote.DayOf(name) is not null && Find(text) is { } line
            && Match(text[line.From..line.End], name) != Form.None
            ? Replace(text, line, MeetingNote.ShownTitle(name))
            : text;

    /// <summary>
    /// Whether <paramref name="title"/>, the text after <c>"# "</c> of a first line, names the note
    /// <paramref name="name"/>: trimmed and ignoring case (invariant) its full name, last segment or shown title.
    /// </summary>
    public static bool Names(string title, string name) => Match(title, name) != Form.None;

    /// <summary>
    /// Whether the note <paramref name="name"/> with the text <paramref name="text"/> says nothing: it is blank, or
    /// has nothing but its title line.
    /// </summary>
    public static bool IsAll(string text, string name)
    {
        string whole = text.TrimStart(Bom);
        int end = whole.IndexOf('\n', StringComparison.Ordinal);
        string first = end < 0 ? whole : whole[..end];
        bool titled = first.StartsWith("# ", StringComparison.Ordinal) && Names(first[2..], name);
        return string.IsNullOrWhiteSpace(titled ? whole[first.Length..] : whole);
    }

    // What of the note's name a title line holds.
    private enum Form
    {
        None,
        Full,
        Last,
        Shown,
    }

    private static Form Match(string title, string name)
    {
        title = title.Trim().ToLowerInvariant();
        string full = name.Trim().ToLowerInvariant();
        if (title.Length == 0)
        {
            return Form.None;
        }

        if (string.Equals(title, full, StringComparison.Ordinal))
        {
            return Form.Full;
        }

        if (string.Equals(title, LastSegment(full), StringComparison.Ordinal))
        {
            return Form.Last;
        }

        return string.Equals(title, MeetingNote.ShownTitle(full), StringComparison.Ordinal) ? Form.Shown : Form.None;
    }

    // Where the text after a first line's "# " starts and ends (before "\r\n" or "\n"); null without such a line.
    private static (int From, int End)? Find(string text)
    {
        int start = text[0] == Bom ? 1 : 0;
        if (!text.AsSpan(start).StartsWith("# ", StringComparison.Ordinal))
        {
            return null;
        }

        int from = start + 2;
        int end = text.IndexOf('\n', from);
        if (end < 0)
        {
            end = text.Length;
        }

        if (end > from && text[end - 1] == '\r')
        {
            end--;
        }

        return (from, end);
    }

    private static string Replace(string text, (int From, int End) line, string title) =>
        text.AsSpan(line.From, line.End - line.From).SequenceEqual(title)
            ? text
            : string.Concat(text.AsSpan(0, line.From), title, text.AsSpan(line.End));

    private static string LastSegment(string name) => name[(name.LastIndexOf('/') + 1)..].Trim();
}
