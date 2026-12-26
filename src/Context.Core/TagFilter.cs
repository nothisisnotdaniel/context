namespace Context;

/// <summary>
/// A tag filter such as <c>#1234 and not #done</c>: <c>term (and term)*</c>, where a term is an optional <c>not</c>
/// and either one tag written as in a note (<c>#tag</c> or <c>#[tag with spaces]</c>) or one work item number
/// (<c>#&lt;n&gt;</c> or <c>AB#&lt;n&gt;</c>, <see cref="WorkItemParser.TryParseReference"/>). A tag starts with a letter,
/// so a number is never a tag. <c>and</c>, <c>not</c> and <c>AB</c> ignore case; at least one term has no <c>not</c>.
/// There is no <c>or</c> and there are no parentheses.
/// </summary>
internal static class TagFilter
{
    private const string And = "and";
    private const string Not = "not";
    private const string ItemPrefix = "AB#";

    /// <summary>
    /// True when the trimmed <paramref name="text"/> is meant as a tag filter: after an optional <c>not</c> (ignoring
    /// case) and whitespace it starts with <c>#</c>, or with <c>AB#</c> (<c>AB</c> in any case) and an ASCII digit. Says
    /// nothing about whether it parses.
    /// </summary>
    public static bool IsTagFilter(string text)
    {
        string first = AfterNot(text);
        return first.StartsWith('#')
            || (first.Length > ItemPrefix.Length
                && first.StartsWith(ItemPrefix, StringComparison.OrdinalIgnoreCase)
                && char.IsAsciiDigit(first[ItemPrefix.Length]));
    }

    /// <summary>
    /// True when <see cref="IsTagFilter"/> holds because of a <c>#</c>, not an <c>AB#</c>: such a text was never a
    /// full-text query (<see cref="SavedSearches.IsValidQuery"/>).
    /// </summary>
    public static bool StartsWithHash(string text) => AfterNot(text).StartsWith('#');

    // The trimmed text without a leading not and the whitespace after it.
    private static string AfterNot(string text)
    {
        string trimmed = text.Trim();
        return trimmed.Length > Not.Length
            && trimmed.StartsWith(Not, StringComparison.OrdinalIgnoreCase)
            && char.IsWhiteSpace(trimmed[Not.Length])
                ? trimmed[Not.Length..].TrimStart()
                : trimmed;
    }

    /// <summary>
    /// Like <see cref="TryParse(string, out IReadOnlyList{string}, out IReadOnlyList{string}, out IReadOnlyList{int}, out IReadOnlyList{int})"/>,
    /// giving only the tags: the work item terms are checked but not returned, so both lists can be empty on success.
    /// </summary>
    public static bool TryParse(string text, out IReadOnlyList<string> include, out IReadOnlyList<string> exclude) =>
        TryParse(text, out include, out exclude, out _, out _);

    /// <summary>
    /// Parses the trimmed <paramref name="text"/> as a tag filter. On success <paramref name="include"/> holds the
    /// tags every matching note must have and <paramref name="exclude"/> those it must not have, both normalized by
    /// <see cref="TagIndex.NormalizeTag"/>; <paramref name="includeItems"/> and <paramref name="excludeItems"/> hold
    /// the work items it must and must not reference. Each list is distinct, in the order written. Anything else
    /// (<c>or</c>, parentheses, a bare word, an empty or invalid tag or number, a dangling <c>and</c> or <c>not</c>,
    /// only <c>not</c> terms) gives <c>false</c> and four empty lists. Checks no length; reads nothing.
    /// </summary>
    public static bool TryParse(
        string text,
        out IReadOnlyList<string> include,
        out IReadOnlyList<string> exclude,
        out IReadOnlyList<int> includeItems,
        out IReadOnlyList<int> excludeItems)
    {
        include = [];
        exclude = [];
        includeItems = [];
        excludeItems = [];
        List<Token>? tokens = Tokenize(text.Trim());
        if (tokens is null || tokens.Count == 0)
        {
            return false;
        }

        List<string> wanted = [];
        List<string> unwanted = [];
        List<int> wantedItems = [];
        List<int> unwantedItems = [];
        int i = 0;
        while (true)
        {
            bool negated = false;
            if (i < tokens.Count && tokens[i].Word == Not)
            {
                negated = true;
                i++;
            }

            if (i >= tokens.Count)
            {
                return false;
            }

            if (tokens[i].Item is { } item)
            {
                List<int> items = negated ? unwantedItems : wantedItems;
                if (!items.Contains(item))
                {
                    items.Add(item);
                }
            }
            else if (tokens[i].Tag is { } tag)
            {
                List<string> tags = negated ? unwanted : wanted;
                if (!tags.Contains(tag, StringComparer.Ordinal))
                {
                    tags.Add(tag);
                }
            }
            else
            {
                return false;
            }

            i++;
            if (i == tokens.Count)
            {
                break;
            }

            if (tokens[i].Word != And)
            {
                return false;
            }

            i++;
        }

        if (wanted.Count == 0 && wantedItems.Count == 0)
        {
            return false;
        }

        include = wanted;
        exclude = unwanted;
        includeItems = wantedItems;
        excludeItems = unwantedItems;
        return true;
    }

    // The words, tags and work item numbers of the text, split at whitespace (a bracket tag may hold spaces); null for
    // anything that is neither and/not nor a valid tag or number.
    private static List<Token>? Tokenize(string text)
    {
        List<Token> tokens = [];
        int i = 0;
        while (i < text.Length)
        {
            if (char.IsWhiteSpace(text[i]))
            {
                i++;
                continue;
            }

            int end;
            if (text[i] == '#' && i + 1 < text.Length && text[i + 1] == '[')
            {
                int close = text.IndexOf(']', i + 2);
                if (close < 0)
                {
                    return null;
                }

                end = close + 1;
                if (TagParser.NormalizeBracket(text.AsSpan(i + 2, close - i - 2)) is null)
                {
                    return null;
                }
            }
            else
            {
                end = i + 1;
                while (end < text.Length && !char.IsWhiteSpace(text[end]))
                {
                    end++;
                }

                if (WorkItemParser.TryParseReference(text[i..end], out int item))
                {
                    tokens.Add(new Token(null, null, item));
                    i = end;
                    continue;
                }

                if (text[i] == '#')
                {
                    // A plain tag holds no whitespace, so the bracket rules (letter first, tag characters, at most
                    // MaxTagLength) are exactly a note's #tag rules here.
                    if (TagParser.NormalizeBracket(text.AsSpan(i + 1, end - i - 1)) is null)
                    {
                        return null;
                    }
                }
            }

            if (end < text.Length && !char.IsWhiteSpace(text[end]))
            {
                return null;
            }

            string raw = text[i..end];
            if (raw.StartsWith('#'))
            {
                tokens.Add(new Token(TagIndex.NormalizeTag(raw), null, null));
            }
            else if (string.Equals(raw, And, StringComparison.OrdinalIgnoreCase))
            {
                tokens.Add(new Token(null, And, null));
            }
            else if (string.Equals(raw, Not, StringComparison.OrdinalIgnoreCase))
            {
                tokens.Add(new Token(null, Not, null));
            }
            else
            {
                return null;
            }

            i = end;
        }

        return tokens;
    }

    private readonly struct Token
    {
        public Token(string? tag, string? word, int? item)
        {
            Tag = tag;
            Word = word;
            Item = item;
        }

        public string? Tag { get; }

        public string? Word { get; }

        public int? Item { get; }
    }
}

/// <summary>What <see cref="TagFilterView.Build"/> found.</summary>
internal enum TagFilterViewKind
{
    /// <summary><see cref="TagFilterView.Notes"/> holds the matching notes (never empty then).</summary>
    Found,

    /// <summary>No note matches the filter.</summary>
    NoMatches,

    /// <summary>The text is not a valid tag filter (<see cref="TagFilter.TryParse"/>): nothing was read.</summary>
    Invalid,

    /// <summary>The text is longer than <see cref="TagFilterView.MaxQueryLength"/>: nothing was read.</summary>
    TooLong,

    /// <summary><c>context.db</c> can't be read.</summary>
    IndexUnreadable,
}

/// <summary>
/// The plain notes that match a tag filter, with no rendering. The query and note names are raw text: every front end
/// must clean them (<see cref="SafeText.Clean"/>) and escape them for its own output.
/// </summary>
internal sealed record TagFilterView
{
    /// <summary>The most characters a filter may have after trimming (as <see cref="SearchView.MaxQueryLength"/>).</summary>
    public const int MaxQueryLength = SearchView.MaxQueryLength;

    public TagFilterView(TagFilterViewKind kind, string query, IReadOnlyList<string> notes)
    {
        Kind = kind;
        Query = query;
        Notes = notes;
    }

    /// <summary>
    /// Returns only the type name: the contents are raw outside text, so formatting this record must never print them.
    /// </summary>
    public override string ToString() => nameof(TagFilterView);

    /// <summary>What was found; read it first.</summary>
    public TagFilterViewKind Kind { get; }

    /// <summary>The filter, trimmed (raw).</summary>
    public string Query { get; }

    /// <summary>The matching note names for <c>Found</c>, sorted ignoring case, then ordinal, each once; else empty.</summary>
    public IReadOnlyList<string> Notes { get; }

    /// <summary>
    /// Trims <paramref name="text"/>; over <see cref="MaxQueryLength"/> is <c>TooLong</c>, then a text that doesn't
    /// parse (<see cref="TagFilter.TryParse"/>) is <c>Invalid</c>, both without opening the index. Else syncs the
    /// index and matches <see cref="TagIndex.NoteTags"/> and <see cref="TagIndex.NotesWithItem"/> in memory: a note
    /// matches when it has every included tag, references every included work item, and has none of the excluded tags
    /// and references none of the excluded items. A note with no tags can match a work item. Sensitive notes are never
    /// indexed, so never listed. Never throws for an unreadable index.
    /// </summary>
    public static TagFilterView Build(TagIndex index, NoteStore store, string text)
    {
        string query = text.Trim();
        if (query.Length > MaxQueryLength)
        {
            return new TagFilterView(TagFilterViewKind.TooLong, query, []);
        }

        if (!TagFilter.TryParse(
            query,
            out IReadOnlyList<string> include,
            out IReadOnlyList<string> exclude,
            out IReadOnlyList<int> includeItems,
            out IReadOnlyList<int> excludeItems))
        {
            return new TagFilterView(TagFilterViewKind.Invalid, query, []);
        }

        try
        {
            index.Sync(store);
            Dictionary<string, HashSet<string>> tagsByNote = new(StringComparer.Ordinal);
            foreach ((string note, string tag) in index.NoteTags())
            {
                if (!tagsByNote.TryGetValue(note, out HashSet<string>? tags))
                {
                    tags = new HashSet<string>(StringComparer.Ordinal);
                    tagsByNote[note] = tags;
                }

                tags.Add(tag);
            }

            List<HashSet<string>> wantedNotes = includeItems.Select(NotesWith).ToList();
            List<HashSet<string>> unwantedNotes = excludeItems.Select(NotesWith).ToList();

            // At least one term has no not, so every match has a tag or is among the first included item's notes.
            IEnumerable<string> candidates = wantedNotes.Count > 0 ? wantedNotes[0] : tagsByNote.Keys;
            HashSet<string> none = [];
            List<string> notes = candidates
                .Where(n =>
                {
                    HashSet<string> tags = tagsByNote.GetValueOrDefault(n, none);
                    return include.All(tags.Contains)
                        && !exclude.Any(tags.Contains)
                        && wantedNotes.All(w => w.Contains(n))
                        && !unwantedNotes.Any(u => u.Contains(n));
                })
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ThenBy(n => n, StringComparer.Ordinal)
                .ToList();
            return new TagFilterView(notes.Count == 0 ? TagFilterViewKind.NoMatches : TagFilterViewKind.Found, query, notes);
        }
        catch (TagIndexException)
        {
            return new TagFilterView(TagFilterViewKind.IndexUnreadable, query, []);
        }

        HashSet<string> NotesWith(int item) => new(index.NotesWithItem(item), StringComparer.Ordinal);
    }
}
