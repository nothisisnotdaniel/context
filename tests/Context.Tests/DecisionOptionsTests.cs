namespace Context.Tests;

// 1110 AC-4, AC-13, AC-14: the options below a ?d question with their pros and cons, their limits, and hostile input.
public sealed class DecisionOptionsTests
{
    private const string Story =
        "?d ab12-42 Which database do we use?\n\n"
        + "- Postgres\n  - + we know it\n  - + good tools\n  - - needs a server\n"
        + "- SQLite\n  - + no server\n  - - one writer\n\nMore text.\n";

    // The options of the first question.
    private static DecisionOptions Read(string markdown) => DecisionOptions.Read(
        markdown, DecisionParser.Parse(markdown).Where(d => d.Open).Select(d => d.Line).Take(1).ToList())[0];

    // "text|+pro|-con" per option.
    private static string[] Shown(DecisionOptions options) => options.Options
        .Select(o => string.Join('|', [o.Text, .. o.Pros.Select(p => "+" + p), .. o.Cons.Select(c => "-" + c)]))
        .ToArray();

    [Fact]
    public void Read_StoryExample()
    {
        DecisionOptions options = Read(Story);

        Assert.Equal(["Postgres|+we know it|+good tools|-needs a server", "SQLite|+no server|-one writer"], Shown(options));
        Assert.False(options.More);
        Assert.Equal(Shown(options), Shown(DecisionOptions.FromJson(options.ToJson())));
    }

    [Theory]
    // Without a blank line, with several, and between the items; CRLF.
    [InlineData("?d q\n- a\n- b\n", "a", "b")]
    [InlineData("?d q\n\n\n- a\n\n  - + x\n\n- b\n", "a|+x", "b")]
    [InlineData("?d q\r\n\r\n- a\r\n  - - x\r\n", "a|-x")]
    // The question's paragraph may run over several lines.
    [InlineData("?d q\nmore\n- a\n", "a")]
    // The question as a list item: only the items one level below it.
    [InlineData("- ?d q\n  - a\n    - + x\n    - - y\n  - b\n- next\n", "a|+x|-y", "b")]
    [InlineData("- ?d q\n- next\n")]
    // No pros or cons, other sub-items and deeper ones are not read.
    [InlineData("?d q\n- a\n  - plain\n  - +glued\n  - + x\n    - + deeper\n", "a|+x")]
    // Reading ends at the first line that is not part of the list.
    [InlineData("?d q\n\n- a\n\ntext\n\n- b\n", "a")]
    [InlineData("?d q\n\n- a\n# Head\n- b\n", "a")]
    [InlineData("?d q\n\ntext\n\n- a\n")]
    [InlineData("?d q\n")]
    [InlineData("?d q\n\n?d other\n\n- a\n")]
    public void Read_Grammar(string markdown, params string[] expected)
    {
        DecisionOptions options = Read(markdown);

        Assert.Equal(expected, Shown(options));
        Assert.False(options.More);
    }

    // AC-14: exactly at each limit nothing is left out; one over is, and More says so.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void Read_Limits(int over)
    {
        DecisionOptions options = Read("?d q\n" + Items("- o", DecisionOptions.MaxOptions + over));
        Assert.Equal((DecisionOptions.MaxOptions, over > 0), (options.Options.Count, options.More));

        DecisionOptions pros = Read("?d q\n- a\n" + Items("  - + p", DecisionOptions.MaxPoints + over) + "  - - c\n");
        Assert.Equal((DecisionOptions.MaxPoints, 1, over > 0), (pros.Options[0].Pros.Count, pros.Options[0].Cons.Count, pros.More));

        DecisionOptions cons = Read("?d q\n- a\n" + Items("  - - c", DecisionOptions.MaxPoints + over) + "  - + p\n");
        Assert.Equal((1, DecisionOptions.MaxPoints, over > 0), (cons.Options[0].Pros.Count, cons.Options[0].Cons.Count, cons.More));

        string text = new('x', DecisionOptions.MaxTextLength + over);
        foreach (string markdown in new[] { $"?d q\n- {text}\n", $"?d q\n- a\n  - + {text}\n", $"?d q\n- a\n  - - {text}\n" })
        {
            DecisionOptions cut = Read(markdown);
            Assert.Equal(DecisionOptions.MaxTextLength, Texts(cut).Max(t => t.Length));
            Assert.Equal(over > 0, cut.More);
        }
    }

    // A cut never splits a surrogate pair.
    [Fact]
    public void Read_CutText_KeepsSurrogatePairsWhole()
    {
        string text = Read("?d q\n- " + new string('x', DecisionOptions.MaxTextLength - 1) + "\U0001F600\n").Options[0].Text;

        Assert.Equal(new string('x', DecisionOptions.MaxTextLength - 1), text);
    }

    private static IEnumerable<string> Texts(DecisionOptions options) =>
        options.Options.SelectMany(o => o.Pros.Concat(o.Cons).Prepend(o.Text));

    private static string Items(string start, int count) =>
        string.Concat(Enumerable.Range(1, count).Select(i => $"{start}{i}\n"));

    // AC-14: linear for one long line, deep nesting and many questions that share the lines below them.
    [Theory]
    [InlineData("long")]
    [InlineData("nested")]
    [InlineData("questions")]
    [InlineData("nested questions")]
    public void Read_HostileInput_IsFast(string kind)
    {
        string markdown = kind switch
        {
            "long" => "?d q\n- " + string.Concat(Enumerable.Repeat("- + ", 100_000)) + "\n",
            "nested" => "?d q\n" + string.Concat(Enumerable.Range(0, 900).Select(i => new string(' ', 2 * i) + "- + x\n")),
            "questions" => string.Concat(Enumerable.Repeat("?d q\n\n", 40_000)) + Items("- o", 20_000),
            _ => string.Concat(Enumerable.Range(0, 500).Select(i => new string(' ', 2 * i) + "- ?d q\n")) + new string('\n', 50_000),
        };
        List<int> lines = DecisionParser.Parse(markdown).Where(d => d.Open).Select(d => d.Line).ToList();
        Assert.NotEmpty(lines);

        ScaledTiming.AssertWithin(
            ScaledTiming.HostileBound, ScaledTiming.HostileLimit, markdown, () => DecisionOptions.Read(markdown, lines));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("{\"more\":true}")]
    [InlineData("{\"more\":1,\"options\":[]}")]
    [InlineData("{\"more\":false,\"options\":[{\"text\":1}]}")]
    public void FromJson_NothingOrMalformed_None(string? json)
    {
        DecisionOptions options = DecisionOptions.FromJson(json);

        Assert.Empty(options.Options);
        Assert.False(options.More);
        Assert.Null(options.ToJson());
        Assert.Equal(nameof(DecisionOptions), options.ToString());
    }
}
