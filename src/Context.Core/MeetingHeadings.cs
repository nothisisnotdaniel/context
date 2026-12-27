using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Context;

/// <summary>What <see cref="MeetingHeadings.Scan"/> found; the names are raw note names.</summary>
internal sealed record MeetingHeadingsScan
{
    public MeetingHeadingsScan(IReadOnlyList<string> notes, int linkNotes, IReadOnlyList<string> unreadable)
    {
        Notes = notes;
        LinkNotes = linkNotes;
        Unreadable = unreadable;
    }

    /// <summary>The meeting notes whose heading is still only their date.</summary>
    public IReadOnlyList<string> Notes { get; }

    /// <summary>How many notes hold a link to one of those headings.</summary>
    public int LinkNotes { get; }

    /// <summary>The notes that could not be read.</summary>
    public IReadOnlyList<string> Unreadable { get; }

    /// <summary>Only the type name, so note names never leak through formatting.</summary>
    public override string ToString() => nameof(MeetingHeadingsScan);
}

/// <summary>What <see cref="MeetingHeadings.ChangeHeadings"/> did; the names are raw note names.</summary>
internal sealed record MeetingHeadingsReport
{
    public MeetingHeadingsReport(int notes, int linkNotes, IReadOnlyList<string> skipped)
    {
        Notes = notes;
        LinkNotes = linkNotes;
        Skipped = skipped;
    }

    /// <summary>How many meeting notes got a new heading.</summary>
    public int Notes { get; }

    /// <summary>How many notes had links updated.</summary>
    public int LinkNotes { get; }

    /// <summary>Every note that could not be read, written or have its links updated, each once.</summary>
    public IReadOnlyList<string> Skipped { get; }

    /// <summary>Only the type name, so note names never leak through formatting.</summary>
    public override string ToString() => nameof(MeetingHeadingsReport);
}

/// <summary>
/// The one-time change of old meeting notes (job 1070): a first heading that is only the note's date
/// (<c># 2026-12-01</c>) becomes title and date (<see cref="MeetingNote.ShownTitle"/>), and links to the old heading
/// follow. Runs only when the user asks for it. Sealed notes are never opened.
/// </summary>
internal static class MeetingHeadings
{
    private const RegexOptions Options = RegexOptions.CultureInvariant;

    // An ATX heading of any level (a list or quote marker before it allowed), its text with any closing #s.
    private static readonly Regex Atx = new(@"^ {0,3}(?:>[ \t]*|(?:[-*+]|[0-9]{1,9}[.)])[ \t]+)*#{1,6}(?:[ \t]+(.*))?$", Options);

    // The line under a setext heading's text.
    private static readonly Regex Underline = new(@"^ {0,3}(?:=+|-+)[ \t]*$", Options);

    // AttributeParser's key directly followed by "::", as the editor's attribute block takes it (any value).
    private static readonly Regex AttributeLine = new(@"^\p{L}[\p{L}\p{Nd}_-]{0,49}::", Options);

    // [text](target) in a heading: the outline shows only the text.
    private static readonly Regex TextLink = new(@"\[([^\[\]]*)\]\([^()]*\)", Options);

    /// <summary>
    /// Finds the notes to change in <paramref name="store"/> and counts the notes with a link to their old heading. Only
    /// reads. A note that can't be read is named, not thrown for; an <see cref="IOException"/> or
    /// <see cref="UnauthorizedAccessException"/> of the note list itself propagates.
    /// </summary>
    public static MeetingHeadingsScan Scan(NoteStore store)
    {
        (List<Item> items, NameLookup names, List<string> unreadable) = Load(store, null);
        Dictionary<string, Item> moving = Moving(items);
        int linkNotes = moving.Count == 0 ? 0 : items.Count(i => LinkTargets(i.Opened.Text, i.Name, names, moving).Count > 0);
        return new MeetingHeadingsScan(items.Where(i => i.Changes).Select(i => i.Name).ToList(), linkNotes, unreadable);
    }

    /// <summary>
    /// Changes the heading of each note in <paramref name="scanned"/> (<see cref="MeetingHeadingsScan.Notes"/>) that
    /// still qualifies by its current text, and the links to it. Links in other notes are saved first, then each heading
    /// together with the note's links to itself, all through
    /// <see cref="NoteStore.SaveIfUnchanged(EditableNote, string, out EditableNote?, NoteHistory?)"/>, so the old bytes
    /// are a version in <paramref name="history"/>. When a link in a readable note can't be updated (the save or the
    /// history fails, the note changed on disk, or the new link would read back differently) that note is named and the
    /// note it links to keeps its old heading, so a later run finds it again. <paramref name="beforeSave"/> (tests only)
    /// runs with the note's name just before each save. Throws only when the note list can't be read, before any write.
    /// </summary>
    public static MeetingHeadingsReport ChangeHeadings(
        NoteStore store, IReadOnlyCollection<string> scanned, NoteHistory? history, Action<string>? beforeSave = null)
    {
        (List<Item> items, NameLookup names, List<string> skipped) = Load(store, scanned);
        foreach (Item item in items.Where(i => i.Changes))
        {
            if (!SavesExactly(item.Opened))
            {
                item.Changes = false;
                skipped.Add(item.Name);
            }
        }

        // Drops every note whose links can't all follow; what is left then changes together. Dropping one changes the
        // other texts, so this repeats until nothing more is dropped.
        Dictionary<string, Item> moving;
        bool dropped;
        do
        {
            dropped = false;
            moving = Moving(items);
            foreach (Item item in items)
            {
                IReadOnlyList<string> targets = LinkTargets(item.Opened.Text, item.Name, names, moving);
                if (targets.Count == 0)
                {
                    continue;
                }

                bool exact = SavesExactly(item.Opened);
                string text = item.Opened.Text;
                foreach (string target in targets)
                {
                    if (!exact || !TryRewriteLinks(text, item.Name, names, target, out text))
                    {
                        moving[target].Changes = false;
                        skipped.Add(item.Name);
                        dropped = true;
                    }
                }
            }
        }
        while (dropped);

        HashSet<string> linked = new(StringComparer.Ordinal);
        foreach (Item item in items)
        {
            List<string> targets = LinkTargets(item.Opened.Text, item.Name, names, moving).Where(t => t != item.Name).ToList();
            string text = item.Opened.Text;
            bool rewritten = true;
            foreach (string target in targets)
            {
                rewritten &= TryRewriteLinks(text, item.Name, names, target, out text);
            }

            if (targets.Count == 0)
            {
                continue;
            }

            NoteSaveResult? result = rewritten ? Save(store, item, text, history, beforeSave) : null;
            if (result == NoteSaveResult.Saved)
            {
                linked.Add(item.Name);
            }
            else if (result != NoteSaveResult.Missing)
            {
                // A deleted note has no links any more; any other one still names the old heading.
                skipped.Add(item.Name);
                foreach (string target in targets)
                {
                    moving[target].Changes = false;
                }
            }
        }

        int changed = 0;
        foreach (Item item in items)
        {
            if (!item.Changes)
            {
                continue;
            }

            string text = item.Opened.Text;
            bool selfLinked = LinkTargets(text, item.Name, names, moving).Contains(item.Name);
            bool rewritten = !selfLinked || TryRewriteLinks(text, item.Name, names, item.Name, out text);

            string? withHeading = rewritten ? WithNewHeading(text, item.Name) : null;
            NoteSaveResult? result = withHeading is null ? null : Save(store, item, withHeading, history, beforeSave);
            if (result == NoteSaveResult.Saved)
            {
                changed++;
                if (selfLinked)
                {
                    linked.Add(item.Name);
                }
            }
            else if (result != NoteSaveResult.Missing)
            {
                skipped.Add(item.Name);
            }
        }

        return new MeetingHeadingsReport(changed, linked.Count, skipped.Distinct(StringComparer.Ordinal).ToList());
    }

    /// <summary>
    /// The index in <paramref name="text"/> (<c>\n</c> line ends, no BOM) of the heading of the meeting note
    /// <paramref name="name"/> when it is its first heading outside code fences and exactly <c># &lt;date&gt;</c> with
    /// the date of the name; else <c>null</c>, also for any other note.
    /// </summary>
    internal static int? OldHeading(string text, string name)
    {
        if (MeetingNote.DayOf(name) is null)
        {
            return null;
        }

        foreach ((_, int start, string line) in TagParser.IndexedLinesOutsideFences(text))
        {
            if (Atx.IsMatch(line))
            {
                return string.Equals(line, "# " + DateOf(name), StringComparison.Ordinal) ? start : null;
            }
        }

        return null;
    }

    /// <summary>
    /// <paramref name="text"/> with its old heading (<see cref="OldHeading"/>) as title and date and every other
    /// character unchanged; <c>null</c> when it has none.
    /// </summary>
    internal static string? WithNewHeading(string text, string name) =>
        OldHeading(text, name) is int at
            ? string.Concat(text.AsSpan(0, at + 2), MeetingNote.ShownTitle(name), text.AsSpan(at + 2 + DateOf(name).Length))
            : null;

    /// <summary>
    /// Whether a link to the date in the note <paramref name="name"/> means its old heading, and not another heading with
    /// the same text. The editor jumps to the first heading it shows and never shows a title on the first line, so
    /// another one wins when it comes first or when the old heading is that hidden title.
    /// </summary>
    internal static bool LinksFollow(string text, string name)
    {
        if (OldHeading(text, name) is not int at)
        {
            return false;
        }

        string date = DateOf(name);
        return !Headings(text).Any(h => h.Start != at && (at == 0 || h.Start < at) && string.Equals(h.Text, date, StringComparison.Ordinal));
    }

    /// <summary>
    /// <paramref name="text"/> of the note <paramref name="name"/> with every link to the old heading of
    /// <paramref name="target"/> naming the new one; only the heading part of a link changes. False, with
    /// <paramref name="rewritten"/> the same text, when a changed link would not read back as the same note and the new
    /// heading, or another link would change with it.
    /// </summary>
    internal static bool TryRewriteLinks(string text, string name, NameLookup names, string target, out string rewritten)
    {
        rewritten = text;
        string heading = MeetingNote.ShownTitle(target);
        string written = NoteLinkText.Escape(heading);
        IReadOnlyList<NoteLinkSpan> before = NoteLinkParser.FindSpans(text);
        List<string> expected = [];
        List<bool> changed = [];
        StringBuilder builder = new StringBuilder(text.Length + 64);
        int copied = 0;
        foreach (NoteLinkSpan span in before)
        {
            bool change = Heading(span.Target, name, names) is { } link && link.Note == target && link.Heading == DateOf(target);
            changed.Add(change);
            if (!change)
            {
                expected.Add(span.Target);
                continue;
            }

            // '#' is never escaped, so the first one of the written part starts the heading.
            string part = NotePart(span.Target);
            int from = part.IndexOf('#', StringComparison.Ordinal) + 1;
            from += part.Length - from - part[from..].TrimStart().Length;
            builder.Append(text, copied, span.Offset + from - copied).Append(written);
            copied = span.Offset + part.Length;
            expected.Add(span.Target[..from] + written + span.Target[part.Length..]);
        }

        if (copied == 0)
        {
            return true;
        }

        string result = builder.Append(text, copied, text.Length - copied).ToString();
        IReadOnlyList<NoteLinkSpan> after = NoteLinkParser.FindSpans(result);
        if (after.Count != before.Count)
        {
            return false;
        }

        int shift = 0;
        for (int i = 0; i < before.Count; i++)
        {
            if (after[i].Offset != before[i].Offset + shift || !string.Equals(after[i].Target, expected[i], StringComparison.Ordinal))
            {
                return false;
            }

            if (changed[i] && (Heading(after[i].Target, name, names) is not { } link || link.Note != target || link.Heading != heading))
            {
                return false;
            }

            shift += expected[i].Length - before[i].Target.Length;
        }

        rewritten = result;
        return true;
    }

    // Reads every plain note. Kept are the notes to change (of scanned when it is given) and those that may link to one.
    private static (List<Item> Items, NameLookup Names, List<string> Unreadable) Load(
        NoteStore store, IReadOnlyCollection<string>? scanned)
    {
        IReadOnlyList<NoteInfo> notes = store.List();
        // A sealed note is only a name a link can resolve to.
        NameLookup names = new NameLookup(notes.Concat(store.ListSensitive()).Select(n => n.Name));
        HashSet<string>? wanted = scanned?.ToHashSet(StringComparer.Ordinal);
        List<Item> items = [];
        List<string> unreadable = [];
        foreach (NoteInfo note in notes)
        {
            EditableNote opened;
            try
            {
                opened = store.ReadForEdit(note);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                // Deleted since the list was made.
                continue;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                unreadable.Add(note.Name);
                continue;
            }

            bool changes = (wanted is null || wanted.Contains(note.Name)) && OldHeading(opened.Text, note.Name) is not null;
            if (changes || opened.Text.Contains("[[", StringComparison.Ordinal))
            {
                items.Add(new Item(note.Name, opened, changes));
            }
        }

        return (items, names, unreadable);
    }

    // The notes that change and whose old heading links mean, by name.
    private static Dictionary<string, Item> Moving(List<Item> items)
    {
        Dictionary<string, Item> moving = new(StringComparer.Ordinal);
        foreach (Item item in items)
        {
            if (item.Changes && LinksFollow(item.Opened.Text, item.Name))
            {
                moving.TryAdd(item.Name, item);
            }
        }

        return moving;
    }

    // The distinct notes of moving, still to be changed, whose old heading a link in text names.
    private static IReadOnlyList<string> LinkTargets(string text, string name, NameLookup names, Dictionary<string, Item> moving)
    {
        List<string> targets = [];
        foreach (NoteLinkSpan span in NoteLinkParser.FindSpans(text))
        {
            if (Heading(span.Target, name, names) is { } link && link.Heading == DateOf(link.Note)
                && moving.TryGetValue(link.Note, out Item? item) && item.Changes && !targets.Contains(link.Note))
            {
                targets.Add(link.Note);
            }
        }

        return targets;
    }

    // The note and heading a written link target names; [[#heading]] names the note it is in. Null without a heading.
    private static NoteLinkTarget? Heading(string target, string name, NameLookup names)
    {
        string part = NoteLinkText.Unescape(NotePart(target));
        if (!part.Contains('#', StringComparison.Ordinal))
        {
            return null;
        }

        NoteLinkTarget? link = names.ResolveLink(part);
        if (link is null && NoteLinkParser.Split(part) is { Note.Length: 0 } own)
        {
            link = new NoteLinkTarget(name, own.Heading);
        }

        return link?.Heading is null ? null : link;
    }

    // The text before the first '|' (the alias), trimmed at its end; a target starts trimmed.
    private static string NotePart(string target)
    {
        int pipe = target.IndexOf('|', StringComparison.Ordinal);
        return (pipe < 0 ? target : target[..pipe]).TrimEnd();
    }

    private static string DateOf(string name) => name[(name.LastIndexOf('/') + 1)..];

    // The headings of text as the outline shows them (OutlineHeading.IndexOf folds whitespace): "#" lines and lines
    // underlined with = or -, each with the index of its first line.
    private static IEnumerable<(int Start, string Text)> Headings(string text)
    {
        List<string> paragraph = [];
        int paragraphStart = 0;
        int previous = 0;
        bool top = true;
        foreach ((int number, int start, string line) in TagParser.IndexedLinesOutsideFences(text))
        {
            if (number != previous + 1)
            {
                // A code fence in between ends the paragraph.
                paragraph.Clear();
                top = false;
            }

            previous = number;
            Match atx = Atx.Match(line);
            if (atx.Success)
            {
                paragraph.Clear();
                top = start == 0;
                yield return (start, Shown(WithoutClosingHashes(atx.Groups[1].Value)));
            }
            else if (string.IsNullOrWhiteSpace(line) || (top && AttributeLine.IsMatch(line)))
            {
                // The attribute lines at the top are not part of the text the editor shows.
                paragraph.Clear();
            }
            else if (paragraph.Count > 0 && Underline.IsMatch(line))
            {
                yield return (paragraphStart, Shown(string.Join(' ', paragraph)));
                paragraph.Clear();
            }
            else
            {
                top = false;
                if (paragraph.Count == 0)
                {
                    paragraphStart = start;
                }

                paragraph.Add(line);
            }
        }
    }

    // A heading's text without its marks, whitespace folded.
    // Without the closing #s of an ATX heading (at the start or after a space or tab) and the blanks around them. Scans
    // backwards, so a long run of blanks costs linear time.
    private static string WithoutClosingHashes(string text)
    {
        int end = text.TrimEnd(' ', '\t').Length;
        int start = end;
        while (start > 0 && text[start - 1] == '#')
        {
            start--;
        }

        bool closing = start < end && (start == 0 || text[start - 1] is ' ' or '\t');
        return closing ? text[..start].TrimEnd(' ', '\t') : text;
    }

    private static string Shown(string raw)
    {
        string text = TextLink.Replace(raw, "$1");
        StringBuilder shown = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            if (c is not ('*' or '_' or '`' or '~' or '=' or '\\'))
            {
                shown.Append(c);
            }
        }

        return TagParser.CollapseWhitespace(shown.ToString());
    }

    // Saves text over the item's note; the item then holds the note as saved. Null when the save failed.
    private static NoteSaveResult? Save(NoteStore store, Item item, string text, NoteHistory? history, Action<string>? beforeSave)
    {
        try
        {
            beforeSave?.Invoke(item.Name);
            NoteSaveResult result = store.SaveIfUnchanged(item.Opened, text, out EditableNote? saved, history, inLines: true);
            if (saved is not null)
            {
                item.Opened = saved;
            }

            return result;
        }
        catch (Exception)
        {
            // The write or the history failed: the note keeps its bytes and is named in the report.
            return null;
        }
    }

    // True when saving the note's own text would write exactly the bytes it has, so a change alters nothing else: false
    // for bytes that are invalid in its encoding. Also false when the note changed or went away since it was read.
    private static bool SavesExactly(EditableNote opened)
    {
        try
        {
            byte[] raw = opened.Target.ReadBytes(opened.Path, NoteStore.MaxEditBytes);
            Encoding encoding = NoteStore.TextEncoding(raw);
            string text = LineEndings.ApplyInLines(opened, opened.Text.Replace("\r\n", "\n", StringComparison.Ordinal));
            byte[] written = [.. encoding.Preamble, .. encoding.GetBytes(text)];
            return written.AsSpan().SequenceEqual(raw);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    // A note read for this run: as last read or saved, and whether its heading is still to be changed.
    private sealed class Item
    {
        public Item(string name, EditableNote opened, bool changes)
        {
            Name = name;
            Opened = opened;
            Changes = changes;
        }

        public string Name { get; }

        public EditableNote Opened { get; set; }

        public bool Changes { get; set; }
    }
}
