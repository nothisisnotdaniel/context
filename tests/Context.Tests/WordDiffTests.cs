using System.Globalization;
using System.Text;

namespace Context.Tests;

// 1172: the changed words inside the changed lines of a TextDiff. In the expected texts [ and ] stand around a
// changed piece.
public sealed class WordDiffTests
{
    // AC-1: one changed word in a long paragraph is marked in both lines, the rest isn't.
    [Fact]
    public void Pieces_OneWordInALongParagraph_IsTheOnlyMark()
    {
        string before = string.Join(' ', Enumerable.Range(0, 200).Select(i => "word" + i)) + ", then ";
        string after = " and " + string.Join(' ', Enumerable.Range(200, 200).Select(i => "word" + i)) + ".";

        Assert.Equal(
            [before + "[old]" + after, before + "[new]" + after],
            Marked(WordDiff.Pieces(Pair(before + "old" + after, before + "new" + after))));
    }

    // AC-1: neighbouring changed words are one piece; a word only one line has is marked there alone.
    [Theory]
    [InlineData("one two three four", "one two and a half three four", "one two three four", "one two [and a half ]three four")]
    [InlineData("keep this, please", "keep this. please", "keep this[,] please", "keep this[.] please")]
    [InlineData("version 10 is out now", "version 11 is out now", "version [10] is out now", "version [11] is out now")]
    [InlineData("same Case here", "same case here", "same [Case] here", "same [case] here")]
    public void Pieces_Words(string old, string current, string markedOld, string markedCurrent)
    {
        Assert.Equal([markedOld, markedCurrent], Marked(WordDiff.Pieces(Pair(old, current))));
    }

    // AC-2: exactly half in common is marked, one character less isn't. Whitespace doesn't count.
    [Theory]
    [InlineData("aaaa bbbb", "aaaa cccc", true)]
    [InlineData("aaaa bbbb", "aaaa ccccc", false)]
    [InlineData("aaaa            bbbb", "aaaa            ccccc", false)]
    [InlineData("nothing alike", "totally different", false)]
    public void Pieces_HalfInCommon(string old, string current, bool marked)
    {
        Assert.All(WordDiff.Pieces(Pair(old, current)), p => Assert.Equal(marked, p is not null));
    }

    // AC-7: two lines that differ only in whitespace have just that marked; without any other character, nothing is.
    [Fact]
    public void Pieces_WhitespaceOnly()
    {
        Assert.Equal(
            ["a[ ]b c", "a[  ]b c"], Marked(WordDiff.Pieces(Pair("a b c", "a  b c"))));
        Assert.Equal(["a b", "[\t]a b"], Marked(WordDiff.Pieces(Pair("a b", "\ta b"))));
        Assert.Equal([null, null], WordDiff.Pieces(Pair("  ", "\t")));
        Assert.Equal([null, null], WordDiff.Pieces(Pair("", "  ")));
    }

    // AC-7: pairs go by position within each run of changed lines; leftover and unchanged lines have no marks.
    [Fact]
    public void Pieces_UnequalRun_PairsByPosition()
    {
        DiffLine[] lines =
        [
            new DiffLine(DiffKind.Removed, "first line old"),
            new DiffLine(DiffKind.Added, "first line new"),
            new DiffLine(DiffKind.Removed, "second line old"),
            new DiffLine(DiffKind.Removed, "third line old"),
            new DiffLine(DiffKind.Added, "second line new"),
            new DiffLine(DiffKind.Same, "between"),
            new DiffLine(DiffKind.Added, "shared words here third"),
            new DiffLine(DiffKind.Added, "shared words here last"),
            new DiffLine(DiffKind.Removed, "shared words here old"),
        ];

        Assert.Equal(
            [
                "first line [old]", "first line [new]", "second line [old]", null, "second line [new]", null,
                "shared words here [third]", null, "shared words here [old]",
            ],
            Marked(WordDiff.Pieces(lines)));
    }

    // AC-6: the pieces give back the raw text, and no piece starts or ends inside a text element.
    [Theory]
    [InlineData("go \U0001F469\u200D\U0001F4BB now", "go \U0001F469\u200D\U0001F52C now")]
    [InlineData("caf\u00E9 cafe\u0301 is open", "caf\u00E9 cafe\u0300 is open")]
    [InlineData("flag \U0001F1E9\U0001F1EA here it is", "flag \U0001F1E9\U0001F1F0 here it is")]
    [InlineData("a\tb\u0007c d\u0001 e f", "a\tb\u0008c  d\u0001 e f")]
    [InlineData("old \U0001F600\U0001F601 two smiles", "old \U0001F600\U0001F602 two smiles")]
    [InlineData("\U0001D400\U0001D401 math words", "\U0001D400\U0001D402 math words")]
    public void Pieces_JoinToTheRawText_AtElementBoundaries(string old, string current)
    {
        IReadOnlyList<IReadOnlyList<WordPiece>?> result = WordDiff.Pieces(Pair(old, current));

        AssertWhole(old, result[0]);
        AssertWhole(current, result[1]);
        Assert.Contains(result[0]!, p => p.Changed);
        Assert.Contains(result[1]!, p => p.Changed);
    }

    // AC-6: the same with lone surrogates (not in the theory above: a test's arguments can't carry them).
    [Fact]
    public void Pieces_LoneSurrogates_Stay()
    {
        const string Old = "lone \uD83D half x y";
        const string Current = "lone \uDE00 half x y";

        IReadOnlyList<IReadOnlyList<WordPiece>?> result = WordDiff.Pieces(Pair(Old, Current));

        AssertWhole(Old, result[0]);
        AssertWhole(Current, result[1]);
        Assert.Equal("\uD83D", Assert.Single(result[0]!, p => p.Changed).Text);
        Assert.Equal("\uDE00", Assert.Single(result[1]!, p => p.Changed).Text);
    }

    // AC-8: a line at the length limit is compared, one character more isn't.
    [Fact]
    public void Pieces_LineLength_HoldsAtTheLimit()
    {
        string words = new string('x', WordDiff.MaxLineLength - 2);

        Assert.All(WordDiff.Pieces(Pair(words + " a", words + " b")), Assert.NotNull);
        Assert.All(WordDiff.Pieces(Pair(words + " aa", words + " b")), Assert.Null);
        Assert.All(WordDiff.Pieces(Pair(words + " a", words + " bb")), Assert.Null);
    }

    // AC-8: 1000 removed plus added words are marked, 1001 aren't, though most of the lines is in common.
    [Fact]
    public void Pieces_ChangedWords_HoldAtTheLimit()
    {
        string common = new string('x', 5000);
        string old = common + string.Concat(Enumerable.Repeat("-x", WordDiff.MaxChangedWords / 2));
        string current = common + string.Concat(Enumerable.Repeat("+x", WordDiff.MaxChangedWords / 2));

        IReadOnlyList<IReadOnlyList<WordPiece>?> at = WordDiff.Pieces(Pair(old, current));
        Assert.Equal(WordDiff.MaxChangedWords, at.Sum(p => p!.Count(w => w.Changed)));
        Assert.All(WordDiff.Pieces(Pair(old, current + "!")), Assert.Null);
    }

    // AC-8: the same limit when both lines hold the same words in another order, which only the comparison finds out.
    [Fact]
    public void Pieces_ChangedWords_Moved_HoldAtTheLimit()
    {
        string common = new string('x', 5000);
        string moved = new string('!', WordDiff.MaxChangedWords / 2);
        string middle = "-" + new string('y', 2000) + string.Concat(Enumerable.Repeat("-y", 600));

        Assert.All(WordDiff.Pieces(Pair(common + moved + middle, common + middle + moved)), Assert.NotNull);
        Assert.All(WordDiff.Pieces(Pair(common + moved + "!" + middle, common + middle + moved + "!")), Assert.Null);
    }

    // AC-8: both lines of every compared pair count, also of a pair without marks; the pair that reaches the limit
    // exactly is still marked, and from the first one that would pass it, none is.
    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public void Pieces_ComparedLength_HoldsAtTheLimit(int extra, bool lastMarked)
    {
        int half = WordDiff.MaxLineLength / 2;
        List<DiffLine> lines = [];

        // Nine pairs of two full lines, the first one with nothing in common, then two pairs of two half lines.
        lines.AddRange(Pair(new string('o', WordDiff.MaxLineLength), new string('n', WordDiff.MaxLineLength)));
        for (int i = 0; i < 8; i++)
        {
            lines.Add(new DiffLine(DiffKind.Same, "between"));
            lines.AddRange(Pair(Line(WordDiff.MaxLineLength, 'a'), Line(WordDiff.MaxLineLength, 'b')));
        }

        lines.Add(new DiffLine(DiffKind.Same, "between"));
        lines.AddRange(Pair(Line(half, 'a'), Line(half, 'b') + new string(' ', extra)));
        lines.Add(new DiffLine(DiffKind.Same, "between"));
        lines.AddRange(Pair(Line(half, 'a'), Line(half, 'b')));
        lines.Add(new DiffLine(DiffKind.Same, "between"));
        lines.AddRange(Pair("a b c", "a b d"));

        IReadOnlyList<IReadOnlyList<WordPiece>?> result = WordDiff.Pieces(lines);

        Assert.Null(result[0]);
        Assert.NotNull(result[^8]);
        Assert.NotNull(result[^7]);
        Assert.Equal(lastMarked, result[^5] is not null);
        Assert.Equal(lastMarked, result[^4] is not null);
        Assert.Null(result[^2]);
        Assert.Null(result[^1]);
    }

    // AC-8: an over-long pair is not compared, so it uses up nothing.
    [Fact]
    public void Pieces_OverLongPairs_DoNotCount()
    {
        string tooLong = new string('x', WordDiff.MaxComparedLength);

        IReadOnlyList<IReadOnlyList<WordPiece>?> result = WordDiff.Pieces(
            [.. Pair(tooLong + "a", tooLong + "b"), new DiffLine(DiffKind.Same, ""), .. Pair("a b c", "a b d")]);

        Assert.Equal([null, null, null, "a b [c]", "a b [d]"], Marked(result));
    }

    // AC-8: many words that are nearly all shared, but in another order, so every pair runs up to the word limit.
    [Theory]
    [InlineData(1_000)]
    [InlineData(2_000)]
    [InlineData(10_000)]
    public void Pieces_Hostile_StaysWithinTheTimeBound(int length)
    {
        StringBuilder all = new StringBuilder();
        List<DiffLine> lines = [];
        uint seed = 1172;
        for (int used = 0; used < WordDiff.MaxComparedLength; used += 2 * length)
        {
            string old = Noise(length, ref seed);
            string current = Noise(length, ref seed);
            lines.AddRange(Pair(old, current));
            lines.Add(new DiffLine(DiffKind.Same, ""));
            all.Append(old).Append(current);
        }

        ScaledTiming.AssertWithin(
            ScaledTiming.HostileBound, ScaledTiming.HostileLimit, all.ToString(), () => WordDiff.Pieces(lines));
    }

    [Fact]
    public void Pieces_NoLines_GivesNone() => Assert.Empty(WordDiff.Pieces([]));

    [Fact]
    public void WordPiece_ToString_ShowsNoText() => Assert.Equal(nameof(WordPiece), new WordPiece("secret", true).ToString());

    private static DiffLine[] Pair(string old, string current) =>
        [new DiffLine(DiffKind.Removed, old), new DiffLine(DiffKind.Added, current)];

    // A line of the given length whose last word is the given letter.
    private static string Line(int length, char last) => new string('x', length - 2) + " " + last;

    // Punctuation only, so every character is a word, from a fixed sequence of pseudo-random numbers.
    private static string Noise(int length, ref uint seed)
    {
        char[] chars = new char[length];
        for (int i = 0; i < length; i++)
        {
            seed = (seed * 1664525) + 1013904223;
            chars[i] = "!#%&*+-/"[(int)(seed >> 29)];
        }

        return new string(chars);
    }

    private static IEnumerable<string?> Marked(IReadOnlyList<IReadOnlyList<WordPiece>?> lines) =>
        lines.Select(l => l is null ? null : string.Concat(l.Select(p => p.Changed ? "[" + p.Text + "]" : p.Text)));

    private static void AssertWhole(string text, IReadOnlyList<WordPiece>? pieces)
    {
        Assert.NotNull(pieces);
        Assert.Equal(text, string.Concat(pieces.Select(p => p.Text)));
        int[] elements = StringInfo.ParseCombiningCharacters(text);
        int at = 0;
        foreach (WordPiece piece in pieces)
        {
            Assert.Contains(at, elements);
            at += piece.Text.Length;
        }
    }
}
