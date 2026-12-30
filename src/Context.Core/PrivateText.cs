using System.Text;

namespace Context;

/// <summary>
/// The <c>#private</c> rules of the MCP server (job 668): a note is private when <see cref="TagParser.Parse"/> of its
/// text holds <c>private</c>, and a line is private when <see cref="TagParser.LineHasTag"/> holds on it (inside a
/// fenced code block too, so nothing that looks like <c>#private</c> leaves). A note's name is private when the note
/// or any note above it (the parts of the name before each <c>/</c>) is private, and a <c>[[link]]</c> to such a note
/// becomes <see cref="LinkPlaceholder"/> in returned text (job 933), as does a link to a missing note under one
/// (job 1115). Plain text in, plain text out: no cleaning here.
/// </summary>
internal static class PrivateText
{
    /// <summary>The tag that keeps a note or a line from the MCP client.</summary>
    public const string Tag = "private";

    /// <summary>
    /// What a <c>[[link]]</c> to a private note, or to a missing note under one, becomes (<see cref="ReplaceLinks"/>).
    /// </summary>
    public const string LinkPlaceholder = "[[private note]]";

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

    /// <summary>
    /// True when the note <paramref name="name"/> or a note above it (each part of the name that ends before a
    /// <c>/</c>, so <c>A</c> and <c>A/B</c> for <c>A/B/C</c>) is private by <paramref name="isPrivateNote"/>.
    /// </summary>
    public static bool IsPrivateName(string name, Func<string, bool> isPrivateNote)
    {
        if (isPrivateNote(name))
        {
            return true;
        }

        for (int slash = name.IndexOf('/', StringComparison.Ordinal); slash >= 0;
            slash = name.IndexOf('/', slash + 1))
        {
            if (isPrivateNote(name[..slash]))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Like <see cref="IsPrivateName(string, Func{string, bool})"/> with the names of the private notes
    /// <paramref name="privateNotes"/> (ordinal, for example <see cref="TagIndex.NotesWithTag"/> of <see cref="Tag"/>).
    /// </summary>
    public static bool IsPrivateName(string name, IReadOnlySet<string> privateNotes) =>
        IsPrivateName(name, privateNotes.Contains);

    /// <summary>
    /// A check whether a listed note is tagged <c>#private</c>, read from the note's own text through
    /// <paramref name="store"/> (each note read at most once). A note that can't be read counts as private, so a read
    /// failure never lets a name out; a name that is not in <paramref name="listed"/> is no note and not private.
    /// </summary>
    public static Func<string, bool> TaggedInStore(NoteStore store, IReadOnlyList<NoteInfo> listed)
    {
        Dictionary<string, NoteInfo> byName = new(StringComparer.Ordinal);
        foreach (NoteInfo info in listed)
        {
            byName.TryAdd(info.Name, info);
        }

        Dictionary<string, bool> known = new(StringComparer.Ordinal);
        return name =>
        {
            if (known.TryGetValue(name, out bool cached))
            {
                return cached;
            }

            bool isPrivate;
            if (!byName.TryGetValue(name, out NoteInfo? info))
            {
                isPrivate = false;
            }
            else
            {
                try
                {
                    isPrivate = IsPrivateNote(store.Read(info));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    isPrivate = true;
                }
            }

            known[name] = isPrivate;
            return isPrivate;
        };
    }

    /// <summary>
    /// <paramref name="text"/> with every <c>[[link]]</c> (<see cref="NoteLinkParser.LineLinks"/>, on every line,
    /// fenced lines too) that names a private note replaced by <see cref="LinkPlaceholder"/>, heading and label parts
    /// included. A link's note is <see cref="NameLookup.ResolveLink"/> of its whole target, then, when that names no
    /// note and the target has a <c>|</c>, of the trimmed text before the first <c>|</c>; it is private when
    /// <paramref name="isPrivateName"/> holds for it. A link that names no note is private when a part of its target
    /// before a <c>/</c> names a private note (<c>[[Hidden/Missing]]</c>, job 1115). Every other link to no note,
    /// links to a public note, and every other character and line ending stay as they are. With
    /// <paramref name="names"/> <c>null</c> (the notes can't be listed) every link is replaced.
    /// </summary>
    public static string ReplaceLinks(string text, NameLookup? names, Func<string, bool> isPrivateName)
    {
        if (!text.Contains("[[", StringComparison.Ordinal))
        {
            return text;
        }

        string[] lines = text.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string raw = lines[i];
            bool cr = raw.EndsWith('\r');
            string line = cr ? raw[..^1] : raw;
            IReadOnlyList<(int From, int To, string Target)> links = NoteLinkParser.LineLinks(line);
            if (links.Count == 0)
            {
                continue;
            }

            StringBuilder built = new StringBuilder(line.Length);
            int at = 0;
            foreach ((int from, int to, string target) in links)
            {
                if (!IsPrivateLink(target, names, isPrivateName))
                {
                    continue;
                }

                built.Append(line, at, from - at).Append(LinkPlaceholder);
                at = to;
            }

            if (at > 0)
            {
                built.Append(line, at, line.Length - at);
                lines[i] = cr ? built.Append('\r').ToString() : built.ToString();
            }
        }

        return string.Join('\n', lines);
    }

    private static bool IsPrivateLink(string target, NameLookup? names, Func<string, bool> isPrivateName)
    {
        if (names is null)
        {
            return true;
        }

        NoteLinkTarget? resolved = names.ResolveLink(target);
        int pipe = target.IndexOf('|', StringComparison.Ordinal);
        if (resolved is null && pipe >= 0)
        {
            resolved = names.ResolveLink(target[..pipe].Trim());
        }

        return resolved is not null
            ? isPrivateName(resolved.Note)
            : IsUnderPrivateNote(target, names, isPrivateName);
    }

    // Whether a part of the target before a '/' ("A" and "A/B" for "A/B/C") names a private note, with each segment
    // trimmed and empty ones dropped ("/A/B" and "A /B/C"). The caller found no note for the whole target; a target is
    // at most NoteLinkParser.MaxTargetLength long, which bounds the parts.
    private static bool IsUnderPrivateNote(string target, NameLookup names, Func<string, bool> isPrivateName)
    {
        string prefix = string.Empty;
        int start = 0;
        for (int slash = target.IndexOf('/', StringComparison.Ordinal); slash >= 0;
            slash = target.IndexOf('/', start))
        {
            string segment = target[start..slash].Trim();
            start = slash + 1;
            if (segment.Length == 0)
            {
                continue;
            }

            prefix = prefix.Length == 0 ? segment : prefix + "/" + segment;
            if (names.Resolve(prefix) is { } parent && isPrivateName(parent))
            {
                return true;
            }
        }

        return false;
    }
}
