using System.Globalization;
using System.Text;

namespace Context;

/// <summary>A part of a changed line: its raw text, and whether it is missing in the line it was compared with.</summary>
internal sealed record WordPiece
{
    public WordPiece(string text, bool changed)
    {
        Text = text;
        Changed = changed;
    }

    public string Text { get; }

    public bool Changed { get; }

    public override string ToString() => nameof(WordPiece);
}

/// <summary>
/// Finds the changed words inside the changed lines of a <see cref="TextDiff"/>. In each run of changed lines the
/// first removed line is compared with the first added one, the second with the second, and so on. Words are runs of
/// letters and digits, runs of whitespace, and every other text element on its own; a text element (a surrogate pair,
/// a letter with its combining marks, a joined emoji) is never cut. Two lines that have less than half in common are
/// not marked, and neither are lines over the limits below, which bound the time and memory of one comparison.
/// </summary>
internal static class WordDiff
{
    /// <summary>The longest line, in UTF-16 characters, that is compared by word.</summary>
    public const int MaxLineLength = 10_000;

    /// <summary>The most added plus removed words of two lines that are marked.</summary>
    public const int MaxChangedWords = 1000;

    /// <summary>
    /// The most UTF-16 characters one comparison compares by word: both lines of every compared pair count, also when
    /// the pair gets no marks. From the first pair that would pass it, no further pair is compared.
    /// </summary>
    public const int MaxComparedLength = 200_000;

    /// <summary>
    /// For each of <paramref name="lines"/> its text cut into pieces (joined together they are the line's text), or
    /// null for a line without word marks.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<WordPiece>?> Pieces(IReadOnlyList<DiffLine> lines) =>
        Pieces(lines, out _);

    /// <summary>
    /// As <see cref="Pieces(IReadOnlyList{DiffLine})"/>, with the <paramref name="steps"/> the word comparisons took
    /// (one per visited diagonal and per equal word on it), so a test can count the work instead of timing it.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<WordPiece>?> Pieces(IReadOnlyList<DiffLine> lines, out long steps)
    {
        steps = 0;
        IReadOnlyList<WordPiece>?[] pieces = new IReadOnlyList<WordPiece>?[lines.Count];
        List<int> removed = [];
        List<int> added = [];
        int compared = 0;
        int next = 0;
        while (next < lines.Count)
        {
            removed.Clear();
            added.Clear();
            while (next < lines.Count && lines[next].Kind != DiffKind.Same)
            {
                (lines[next].Kind == DiffKind.Removed ? removed : added).Add(next);
                next++;
            }

            for (int i = 0; i < removed.Count && i < added.Count; i++)
            {
                string old = lines[removed[i]].Text;
                string current = lines[added[i]].Text;
                if (old.Length > MaxLineLength || current.Length > MaxLineLength)
                {
                    continue;
                }

                compared += old.Length + current.Length;
                if (compared > MaxComparedLength)
                {
                    return pieces;
                }

                if (Compare(old, current, ref steps) is { } pair)
                {
                    pieces[removed[i]] = pair.Old;
                    pieces[added[i]] = pair.Current;
                }
            }

            next++;
        }

        return pieces;
    }

    private static (IReadOnlyList<WordPiece> Old, IReadOnlyList<WordPiece> Current)? Compare(
        string old, string current, ref long steps)
    {
        int total = VisibleLength(old) + VisibleLength(current);
        if (total == 0)
        {
            return null;
        }

        List<int> oldStarts = WordStarts(old);
        List<int> currentStarts = WordStarts(current);
        Dictionary<string, int> ids = new Dictionary<string, int>(StringComparer.Ordinal);
        int[] a = Ids(old, oldStarts, ids);
        int[] b = Ids(current, currentStarts, ids);
        if (!CanMatch(a, b, current, currentStarts, ids.Count, total))
        {
            return null;
        }

        // When half is in common, at most half of the visible characters changed, so at most that many words that have
        // one, plus every word of whitespace.
        int blank = BlankWords(old, oldStarts) + BlankWords(current, currentStarts);
        int most = Math.Min(MaxChangedWords, (total / 2) + blank);
        bool[] changedA = new bool[a.Length];
        bool[] changedB = new bool[b.Length];
        if (!MarkChanges(a, b, most, changedA, changedB, ref steps))
        {
            return null;
        }

        int common = 0;
        for (int i = 0; i < a.Length; i++)
        {
            if (!changedA[i])
            {
                common += VisibleLength(Word(old, oldStarts, i));
            }
        }

        return HalfInCommon(common, total) ? (Cut(old, oldStarts, changedA), Cut(current, currentStarts, changedB)) : null;
    }

    // Twice the common characters are at least half of both lines' characters (whitespace left out).
    private static bool HalfInCommon(int common, int total) => 4 * common >= total;

    private static int VisibleLength(ReadOnlySpan<char> text)
    {
        int count = 0;
        foreach (char c in text)
        {
            if (!char.IsWhiteSpace(c))
            {
                count++;
            }
        }

        return count;
    }

    private static int BlankWords(string text, List<int> starts)
    {
        int count = 0;
        for (int i = 0; i < starts.Count - 1; i++)
        {
            if (VisibleLength(Word(text, starts, i)) == 0)
            {
                count++;
            }
        }

        return count;
    }

    // Where each word starts, and the text's length as the last entry.
    private static List<int> WordStarts(string text)
    {
        List<int> starts = [];
        WordKind last = WordKind.Other;
        int at = 0;
        while (at < text.Length)
        {
            WordKind kind = KindAt(text, at);
            if (kind == WordKind.Other || kind != last)
            {
                starts.Add(at);
            }

            last = kind;
            at += StringInfo.GetNextTextElementLength(text, at);
        }

        starts.Add(text.Length);
        return starts;
    }

    private static WordKind KindAt(string text, int at)
    {
        if (!Rune.TryGetRuneAt(text, at, out Rune rune))
        {
            return WordKind.Other;
        }

        return Rune.IsLetterOrDigit(rune) ? WordKind.Letters
            : Rune.IsWhiteSpace(rune) ? WordKind.Space : WordKind.Other;
    }

    private static ReadOnlySpan<char> Word(string text, List<int> starts, int index) =>
        text.AsSpan(starts[index], starts[index + 1] - starts[index]);

    // One number per word, the same for equal words, so comparing two words is comparing two numbers.
    private static int[] Ids(string text, List<int> starts, Dictionary<string, int> ids)
    {
        int[] words = new int[starts.Count - 1];
        for (int i = 0; i < words.Length; i++)
        {
            string word = Word(text, starts, i).ToString();
            if (!ids.TryGetValue(word, out int id))
            {
                id = ids.Count;
                ids.Add(word, id);
            }

            words[i] = id;
        }

        return words;
    }

    // False when the words the lines share in any order already rule marks out, so no time goes into comparing them.
    private static bool CanMatch(int[] a, int[] b, string current, List<int> currentStarts, int idCount, int total)
    {
        int[] left = new int[idCount];
        foreach (int id in a)
        {
            left[id]++;
        }

        int words = 0;
        int common = 0;
        for (int i = 0; i < b.Length; i++)
        {
            if (left[b[i]] > 0)
            {
                left[b[i]]--;
                words++;
                common += VisibleLength(Word(current, currentStarts, i));
            }
        }

        return a.Length + b.Length - (2 * words) <= MaxChangedWords && HalfInCommon(common, total);
    }

    // Sets the flag of every word that only one of the lines has: the common start and end are matched first, then
    // Myers' algorithm runs on the rest. False when it needs more than most removed plus added words.
    private static bool MarkChanges(int[] a, int[] b, int most, bool[] changedA, bool[] changedB, ref long steps)
    {
        int start = 0;
        while (start < a.Length && start < b.Length && a[start] == b[start])
        {
            start++;
        }

        int endA = a.Length;
        int endB = b.Length;
        while (endA > start && endB > start && a[endA - 1] == b[endB - 1])
        {
            endA--;
            endB--;
        }

        int[] restA = a[start..endA];
        int[] restB = b[start..endB];
        int n = restA.Length;
        int m = restB.Length;
        int goal = n - m;
        int max = Math.Min(n + m, most);
        int offset = max + 1;
        int[] v = new int[(2 * max) + 3];

        // For step d and diagonal k, whether the path came from the diagonal above (an added word) or the one below.
        List<bool[]> fromAbove = [];
        for (int d = 0; d <= max; d++)
        {
            bool[] above = new bool[d + 1];
            fromAbove.Add(above);

            // Each step moves one diagonal, so those too far from the goal for the steps that are left are skipped.
            int low = Math.Max(-d, goal - (max - d));
            int high = Math.Min(d, goal + (max - d));
            low += (low + d) & 1;
            for (int k = low; k <= high; k += 2)
            {
                bool down = k == -d || (k != d && v[k - 1 + offset] < v[k + 1 + offset]);
                int x = down ? v[k + 1 + offset] : v[k - 1 + offset] + 1;
                int y = x - k;
                steps++;
                while (x < n && y < m && restA[x] == restB[y])
                {
                    x++;
                    y++;
                    steps++;
                }

                v[k + offset] = x;
                above[(k + d) / 2] = down;
                if (x >= n && y >= m)
                {
                    Replay(fromAbove, goal, restA, restB, changedA.AsSpan(start), changedB.AsSpan(start));
                    return true;
                }
            }
        }

        return false;
    }

    // Finds the diagonals of the path from its end back to its start, then walks it from the start. Each step took all
    // the equal words it could, so walking does the same and the lengths need not be kept.
    private static void Replay(
        List<bool[]> fromAbove, int goal, int[] a, int[] b, Span<bool> changedA, Span<bool> changedB)
    {
        bool[] down = new bool[fromAbove.Count];
        int k = goal;
        for (int d = fromAbove.Count - 1; d > 0; d--)
        {
            down[d] = fromAbove[d][(k + d) / 2];
            k += down[d] ? 1 : -1;
        }

        int x = 0;
        int y = 0;
        for (int d = 0; d < down.Length; d++)
        {
            if (d > 0 && down[d])
            {
                changedB[y] = true;
                y++;
            }
            else if (d > 0)
            {
                changedA[x] = true;
                x++;
            }

            while (x < a.Length && y < b.Length && a[x] == b[y])
            {
                x++;
                y++;
            }
        }
    }

    // Neighbouring words with the same flag become one piece.
    private static List<WordPiece> Cut(string text, List<int> starts, bool[] changed)
    {
        List<WordPiece> pieces = [];
        int from = 0;
        for (int i = 1; i <= changed.Length; i++)
        {
            if (i == changed.Length || changed[i] != changed[from])
            {
                pieces.Add(new WordPiece(text[starts[from]..starts[i]], changed[from]));
                from = i;
            }
        }

        return pieces;
    }

    private enum WordKind
    {
        Other,
        Letters,
        Space,
    }
}
