using System.Text;
using System.Text.Json;

namespace Context.Tests;

// 970: the old escape cleanup (oldEscapeCleanupJson) of the committed editor bundle, run on the bundle itself in Jint.
// Each case checks that the cleaned text reads the same (escapesReadDocJson, AC-2's render) and, for a kept escape,
// that removing it by hand would change how the note reads.
public sealed class OldEscapeBundleTests : IClassFixture<EditorBundle>
{
    private readonly EditorBundle bundle;

    public OldEscapeBundleTests(EditorBundle bundle)
    {
        this.bundle = bundle;
    }

    // AC-3, AC-6: escapes in prose that the note doesn't need are removed.
    [Theory]
    [InlineData("a \\* b\n", "a * b\n")]
    [InlineData("use \\`x\\` here\n", "use \\`x` here\n")]
    [InlineData("snake\\_case\n", "snake_case\n")]
    [InlineData("a \\# b\n", "a # b\n")]
    [InlineData("- item \\* x\n  more \\_ y\n", "- item * x\n  more _ y\n")]
    [InlineData("> quote \\[a\\] b\n", "> quote [a] b\n")]
    public void Cleanup_UnneededEscape_Removed(string before, string after)
    {
        Answer answer = Clean(before);

        Assert.Equal(after, answer.Text);
        Assert.True(answer.Removed > 0);
        Assert.False(answer.Capped);
        Assert.Equal(Read(before), Read(answer.Text));
    }

    // AC-3, AC-6, AC-7: escapes that change how the note reads, escapes in code, entities, the | escape and the escape
    // inside a [[note link]] stay; removing that backslash by hand would change the escape-reading parse.
    [Theory]
    [InlineData("\\# Heading\n", 0)]
    [InlineData("\\#tag\n", 0)]
    [InlineData("1\\. not a list\n", 1)]
    [InlineData("\\- dash\n", 0)]
    public void Cleanup_NeededEscape_Kept(string before, int at)
    {
        Answer answer = Clean(before);

        Assert.Equal(before, answer.Text);
        Assert.Equal(0, answer.Removed);
        Assert.Empty(answer.Lines);
        Assert.Equal('\\', before[at]);
        Assert.NotEqual(Read(before), Read(before.Remove(at, 1)));
    }

    // AC-3, AC-6, AC-7: a backslash that is no escape the parse reads (code, entity, | and the [[link]] escape) is
    // never a candidate, so it stays even where removing it would read the same.
    [Theory]
    [InlineData("`a\\*b`\n")]
    [InlineData("```\n\\*\n```\n")]
    [InlineData("    indented \\* code\n")]
    [InlineData("&amp;\n")]
    [InlineData("&#42; and &amp;\n")]
    [InlineData("\\&amp;\n")]
    [InlineData("a\\|b\n")]
    [InlineData("[[Plan \\[draft\\]]]\n")]
    [InlineData("<http://x/\\*>\n")]
    [InlineData("line\\\nbreak\n")]
    public void Cleanup_CodeEntityOrLink_Untouched(string before)
    {
        Answer answer = Clean(before);

        Assert.Equal(before, answer.Text);
        Assert.Equal(0, answer.Removed);
        Assert.Equal(Read(before), Read(answer.Text));
    }

    // AC-3, AC-6: for the kept backslashes above, removing one by hand would change how the note reads: code text
    // changes, a removed \& reads &amp; as &, the [[link]] names another note, the autolink another address and the
    // hard break goes. (a\|b is the one exception: | is left alone so a table cell can't change, though a paragraph
    // reads the same either way.)
    [Theory]
    [InlineData("`a\\*b`\n", 2)]
    [InlineData("```\n\\*\n```\n", 4)]
    [InlineData("    indented \\* code\n", 13)]
    [InlineData("\\&amp;\n", 0)]
    [InlineData("[[Plan \\[draft\\]]]\n", 7)]
    [InlineData("<http://x/\\*>\n", 10)]
    [InlineData("line\\\nbreak\n", 4)]
    public void Cleanup_KeptCase_RemovingByHandReadsDifferently(string before, int at)
    {
        Assert.Equal('\\', before[at]);
        Assert.NotEqual(Read(before), Read(before.Remove(at, 1)));
    }

    // AC-6: of \*a\* at least one escape stays, since removing both would make the text emphasis.
    [Fact]
    public void Cleanup_EscapedEmphasis_OneStays()
    {
        const string Before = "\\*a\\*\n";

        Answer answer = Clean(Before);

        Assert.Equal(1, answer.Removed);
        Assert.Contains('\\', answer.Text);
        Assert.Equal(Read(Before), Read(answer.Text));
        Assert.NotEqual(Read(Before), Read("*a*\n"));
    }

    // AC-3, AC-9: a note with nothing to clean.
    [Fact]
    public void Cleanup_PlainText_NothingToClean()
    {
        Answer answer = Clean("plain text\n");

        Assert.Equal("plain text\n", answer.Text);
        Assert.Equal(0, answer.Removed);
        Assert.Empty(answer.Lines);
        Assert.False(answer.Capped);
    }

    // AC-6: lines are 1-based whole source lines, before and after, without a trailing \r; other lines are not listed.
    [Fact]
    public void Cleanup_Lines_OneBasedWholeLines()
    {
        Answer answer = Clean("# Plan\r\n\r\nx \\* y\r\nplain\r\n");

        Assert.Equal("# Plan\r\n\r\nx * y\r\nplain\r\n", answer.Text);
        Line line = Assert.Single(answer.Lines);
        Assert.Equal(3, line.Number);
        Assert.Equal("x \\* y", line.Before);
        Assert.Equal("x * y", line.After);
    }

    // AC-8: at most MaxEscapeChecks (2000) candidates are checked; the rest stay and the answer says capped.
    [Fact]
    public void Cleanup_ManyCandidates_Capped()
    {
        StringBuilder note = new StringBuilder();
        for (int i = 0; i < 2001; i++)
        {
            note.Append("\\&amp;\n\n");
        }

        Answer answer = Clean(note.ToString());

        Assert.True(answer.Capped);
        Assert.Equal(0, answer.Removed);
        Assert.Equal("2000", bundle.Json("ContextEditor.oldEscapeCleanupMax"));
    }

    // AC-8: up to the cap everything is checked.
    [Fact]
    public void Cleanup_AtCap_NotCapped()
    {
        StringBuilder note = new StringBuilder();
        for (int i = 0; i < 2000; i++)
        {
            note.Append("\\&amp;\n\n");
        }

        Assert.False(Clean(note.ToString()).Capped);
    }

    private Answer Clean(string markdown)
    {
        using JsonDocument document = JsonDocument.Parse(bundle.Call("oldEscapeCleanupJson", markdown));
        JsonElement root = document.RootElement;
        List<Line> lines = [];
        foreach (JsonElement line in root.GetProperty("lines").EnumerateArray())
        {
            lines.Add(new Line(line.GetProperty("line").GetInt32(), line.GetProperty("before").GetString()!,
                line.GetProperty("after").GetString()!));
        }

        return new Answer(root.GetProperty("text").GetString()!, root.GetProperty("removed").GetInt32(), lines,
            root.GetProperty("capped").GetBoolean());
    }

    private string Read(string markdown) => bundle.Call("escapesReadDocJson", markdown);

    private sealed record Line
    {
        public Line(int number, string before, string after)
        {
            Number = number;
            Before = before;
            After = after;
        }

        public int Number { get; }

        public string Before { get; }

        public string After { get; }
    }

    private sealed record Answer
    {
        public Answer(string text, int removed, IReadOnlyList<Line> lines, bool capped)
        {
            Text = text;
            Removed = removed;
            Lines = lines;
            Capped = capped;
        }

        public string Text { get; }

        public int Removed { get; }

        public IReadOnlyList<Line> Lines { get; }

        public bool Capped { get; }
    }

    // 1122 AC-12: the backslash the editor adds before a lone backtick is needed, so the cleanup keeps it.
    [Theory]
    [InlineData("a \\` b `x`\n")]
    [InlineData("a \\` b `` a`b ``\n")]
    [InlineData("\\``x`\n")]
    [InlineData("`a`\\` and `b`\n")]
    public void Cleanup_AddedBackslash_Kept(string before)
    {
        Answer answer = Clean(before);

        Assert.Equal(before, answer.Text);
        Assert.Equal(0, answer.Removed);
    }
}
