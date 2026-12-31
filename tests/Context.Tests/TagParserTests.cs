namespace Context.Tests;

public sealed class TagParserTests
{
    // AC-1
    [Fact]
    public void Parse_DistinctLowerCase_InOrderOfFirstAppearance()
    {
        Assert.Equal(["work", "home-2"], TagParser.Parse("a #Work, b #work #home-2"));
    }

    // AC-1
    [Theory]
    [InlineData("#work", "work")]
    [InlineData("  #work", "work")]
    [InlineData("x\t#work.", "work")]
    [InlineData("#a_b-1x", "a_b-1x")]
    [InlineData("#Über", "über")]
    [InlineData("line one\n#second", "second")]
    [InlineData("line one\r\n#second\r\n", "second")]
    [InlineData("#work)", "work")]
    [InlineData("#work#home", "work")]
    public void Parse_FindsTag(string markdown, string tag)
    {
        Assert.Equal([tag], TagParser.Parse(markdown));
    }

    // AC-1
    [Theory]
    [InlineData("# Title")]
    [InlineData("## Sub")]
    [InlineData("#12")]
    [InlineData("#_x")]
    [InlineData("#-x")]
    [InlineData("a#b")]
    [InlineData("http://x/#frag")]
    [InlineData("(#paren)")]
    [InlineData("#")]
    [InlineData("")]
    public void Parse_NoTag(string markdown)
    {
        Assert.Empty(TagParser.Parse(markdown));
    }

    // 048 AC-2: a [[note link]] is never a tag.
    [Theory]
    [InlineData("[[a b]]")]
    [InlineData("[[work]]")]
    [InlineData("x [[a]]")]
    public void Parse_NoteLink_IsNoTag(string markdown)
    {
        Assert.Empty(TagParser.Parse(markdown));
    }

    // AC-2
    [Fact]
    public void Parse_IgnoresFencedCodeBlocks()
    {
        string markdown = "#before\n```\n#inside\n```\n#after\n   ```csharp\n#code\n   ```\n#end";

        Assert.Equal(["before", "after", "end"], TagParser.Parse(markdown));
    }

    // AC-2
    [Fact]
    public void Parse_UnclosedFence_IgnoresRest()
    {
        Assert.Equal(["a"], TagParser.Parse("#a\n```\n#b\n#c"));
    }

    // 943 AC-1, AC-8: ~~~ fences too; a fence closes only on a line that is a run of its own character at least as long
    // as the opener, so a shorter run, the other character or an info string is fenced text; unclosed runs to the end.
    [Theory]
    [InlineData("#a\n~~~\n#in\n~~~\n#out")]
    [InlineData("#a\n~~~\n#in\n```\n#in2\n~~~\n#out")]
    [InlineData("#a\n~~~~\n#in\n~~~\n#in2\n~~~~\n#out")]
    [InlineData("#a\n~~~\n#in\n~~~~~\n#out")]
    [InlineData("#a\n````\n#in\n```\n#in2\n````\n#out")]
    [InlineData("#a\n```\n#in\n`````\n#out")]
    [InlineData("#a\n~~~\n#in\n~~~js\n#in2\n~~~\n#out")]
    [InlineData("#a\n```\n#in\n```js\n#in2\n```\n#out")]
    [InlineData("#a\n  ~~~ text\n#in\n  ~~~  \n#out")]
    [InlineData("#a\r\n~~~\r\n#in\r\n~~~\r\n#out")]
    [InlineData("#a\n~~\n#out")]
    public void Parse_FenceRule_BothCharacters(string markdown)
    {
        Assert.Equal(["a", "out"], TagParser.Parse(markdown));
    }

    // 943 AC-8: text after an unclosed ~~~ or ```` fence stays fenced to the end.
    [Theory]
    [InlineData("#a\n~~~\n#in\n```\n#in2")]
    [InlineData("#a\n~~~~\n#in\n~~~\n#in2")]
    [InlineData("#a\n````\n#in\n```\n#in2")]
    public void Parse_UnclosedFence_BothCharacters(string markdown)
    {
        Assert.Equal(["a"], TagParser.Parse(markdown));
    }

    // 943 AC-8: the line numbers of the lines outside fences still count every line.
    [Fact]
    public void NumberedLinesOutsideFences_TildeFence_KeepsNumbers()
    {
        Assert.Equal(
            [(1, "a"), (6, "b")],
            TagParser.NumberedLinesOutsideFences("a\n~~~\nx\n```\n~~~\nb").ToList());
    }

    // 943 AC-5: a #[..] that runs into a matched code span is no tag, and that span is code (its text no tag); the tags
    // after it still count.
    [Theory]
    [InlineData("#[a `b] c` #real")]
    [InlineData("#[a `b] #x c` #real")]
    [InlineData("#[a ``b] c`` #[real]")]
    public void Parse_BracketTagRunsIntoCode_NoTag(string markdown)
    {
        Assert.Equal(["real"], TagParser.Parse(markdown));
    }

    // 943 AC-11: a tag keeps U+0130 (C#'s invariant lower case of it is itself) and lower-cases the rest.
    [Fact]
    public void Parse_DottedCapitalI_Kept()
    {
        Assert.Equal(["\u0130stanbul", "\u0130stanbul x"], TagParser.Parse("#\u0130STANBUL #[\u0130stanbul X]"));
    }

    // AC-2
    [Theory]
    [InlineData("see `#code` and #real", "real")]
    [InlineData("see `` a #code ` b `` and #real", "real")]
    [InlineData("`#a` #real `#b`", "real")]
    [InlineData("an unclosed ` #real", "real")]
    public void Parse_IgnoresInlineCodeSpans(string markdown, string tag)
    {
        Assert.Equal([tag], TagParser.Parse(markdown));
    }

    // AC-2
    [Fact]
    public void Parse_TagOfFiftyCharacters_IsKept_LongerIsNot()
    {
        string fifty = "a" + new string('b', 49);
        string fiftyOne = "a" + new string('b', 50);

        Assert.Equal([fifty], TagParser.Parse("#" + fifty));
        Assert.Empty(TagParser.Parse("#" + fiftyOne));
        Assert.Equal(["ok"], TagParser.Parse("#" + fiftyOne + " #ok"));
    }

    // 024 AC-1
    [Fact]
    public void Parse_BracketTag_TrimmedCollapsedLowerCase()
    {
        Assert.Equal(["project alpha"], TagParser.Parse("#[Project  Alpha] x"));
    }

    // 024 AC-1
    [Theory]
    [InlineData("#[work]", "work")]
    [InlineData("  #[ a b ]", "a b")]
    [InlineData("x\t#[a\t\tb].", "a b")]
    [InlineData("#[a_b-1 x2]", "a_b-1 x2")]
    [InlineData("#[Über Straße]", "über straße")]
    [InlineData("line one\r\n#[two words]\r\n", "two words")]
    [InlineData("#[a b] and ] later", "a b")]
    [InlineData("#[a b]c", "a b")]
    [InlineData("#[1st] #[ok go]", "ok go")]
    [InlineData("#[a, b] #[ok go]", "ok go")]
    public void Parse_FindsBracketTag(string markdown, string tag)
    {
        Assert.Equal([tag], TagParser.Parse(markdown));
    }

    // 024 AC-2
    [Theory]
    [InlineData("#[]")]
    [InlineData("#[   ]")]
    [InlineData("#[1st]")]
    [InlineData("#[a, b]")]
    [InlineData("#[a")]
    [InlineData("#[a\nb]")]
    [InlineData("a#[b c]")]
    [InlineData("#[label](http://x)")]
    [InlineData("#[-x]")]
    [InlineData("#[_x]")]
    [InlineData("#[a.b]")]
    [InlineData("##[a b]")]
    [InlineData("#[a #[b")]
    public void Parse_NoBracketTag(string markdown)
    {
        Assert.Empty(TagParser.Parse(markdown));
    }

    // 024 AC-2
    [Fact]
    public void Parse_BracketTagOfFiftyCharacters_IsKept_LongerIsNot()
    {
        string fifty = "ab " + new string('c', 47);
        string fiftyOne = "ab " + new string('c', 48);

        Assert.Equal(50, fifty.Length);
        Assert.Equal([fifty], TagParser.Parse("#[" + fifty + "]"));
        Assert.Equal([fifty], TagParser.Parse("#[  AB   " + new string('C', 47) + "  ]"));
        Assert.Empty(TagParser.Parse("#[" + fiftyOne + "]"));
        Assert.Equal(["ok"], TagParser.Parse("#[" + fiftyOne + "] #ok"));
    }

    // 024 AC-2
    [Fact]
    public void Parse_IgnoresBracketTagsInFencedCodeBlocks()
    {
        string markdown = "#[before x]\n```\n#[inside x]\n```\n#[after x]";

        Assert.Equal(["before x", "after x"], TagParser.Parse(markdown));
    }

    // 024 AC-2
    [Theory]
    [InlineData("see `#[code x]` and #[real x]", "real x")]
    [InlineData("see `` a #[code x] ` b `` and #[real x]", "real x")]
    [InlineData("#[a `b] c` #[real x]", "real x")]
    [InlineData("an unclosed ` #[real x]", "real x")]
    public void Parse_IgnoresBracketTagsInInlineCodeSpans(string markdown, string tag)
    {
        Assert.Equal([tag], TagParser.Parse(markdown));
    }

    // 024 AC-3
    [Fact]
    public void Parse_BothForms_AreOneTag_InOrderOfFirstAppearance()
    {
        Assert.Equal(["work"], TagParser.Parse("#Work #[work] #[ WORK ]"));
        Assert.Equal(["a b", "c"], TagParser.Parse("#[a b] #c"));
        Assert.Equal(["c", "a b"], TagParser.Parse("#c #[A  b] #[a b]"));
    }

    // 024 Security: many "#[" with no "]" on a long line stays fast (one scan for "]").
    [Fact]
    public void Parse_ManyOpenBrackets_NoClose_FindsNothing()
    {
        string line = string.Concat(Enumerable.Repeat("#[a ", 50_000));

        Assert.Empty(TagParser.Parse(line));
        Assert.Equal(["x y"], TagParser.Parse(line + "#[x y]"));
    }

    // 024 AC-7
    [Theory]
    [InlineData("work", "#work")]
    [InlineData("project alpha", "#[project alpha]")]
    public void Format_UsesBracketsOnlyForSpaces(string tag, string shown)
    {
        Assert.Equal(shown, TagParser.Format(tag));
    }

    // 156 AC-2: a mention is no tag, and a tag is no mention.
    [Fact]
    public void Parse_Mention_IsNoTag()
    {
        Assert.Empty(TagParser.Parse("@[Anna] @[anna schmidt]"));
        Assert.Empty(PersonParser.Parse("#[anna] #anna"));
    }

    // 163 AC-1: nested and mixed run lengths.
    [Theory]
    [InlineData("`` a ` #code `` #real", "real")]
    [InlineData("` `` ` #real ``", "real")]
    [InlineData("x ``` #a `` #b ` ``` #real", "real")]
    public void Parse_MixedRunLengths_SkipsSpans(string markdown, string tag)
    {
        Assert.Equal([tag], TagParser.Parse(markdown));
    }

    // 163 AC-2: many unmatched backtick runs of different lengths are parsed in linear time.
    [Fact]
    public void Parse_ManyUnmatchedRuns_IsFast()
    {
        string line = string.Concat(Enumerable.Range(1, 3000).Select(k => new string('`', k) + "a #t [[x]] @[P] "));
        IReadOnlyList<string> tags = TagParser.Parse(line);

        ScaledTiming.AssertWithin(
            ScaledTiming.HostileBound, ScaledTiming.HostileLimit, line, () => TagParser.Parse(line));
        Assert.Equal(["t"], tags);
    }

    // 163 AC-6: CollapseWhitespace trims and turns each whitespace run into one space.
    [Theory]
    [InlineData("  a \t\n b  ", "a b")]
    [InlineData("", "")]
    [InlineData("   ", "")]
    [InlineData("a", "a")]
    [InlineData("A  B\u00a0C", "A B C")]
    public void CollapseWhitespace_TrimsAndCollapses(string text, string expected)
    {
        Assert.Equal(expected, TagParser.CollapseWhitespace(text));
    }

    // 163 AC-6: NormalizeBracket gives the collapsed, lower-cased text when it passes the tag rules, else null.
    [Theory]
    [InlineData("  Deep   Work ", "deep work")]
    [InlineData("Über-Plan_2", "über-plan_2")]
    [InlineData("a\t \nb", "a b")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", null)]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaa  aaaaaaaaaaaaaaaaaaaaaaaaa", null)]
    [InlineData("2work", null)]
    [InlineData(" 2 work", null)]
    [InlineData("a/b", null)]
    [InlineData("a `b", null)]
    [InlineData("   ", null)]
    [InlineData("", null)]
    public void NormalizeBracket_FollowsTagRules(string text, string? expected)
    {
        Assert.Equal(expected, TagParser.NormalizeBracket(text));
    }

    // 163 AC-6: TagParser.cs holds one whitespace-collapsing loop.
    [Fact]
    public void Source_DeclaresCollapsingStateOnce()
    {
        string path = Path.Combine(RepoRoot(), "src", "Context.Core", "TagParser.cs");
        Assert.True(File.Exists(path), "TagParser.cs not found");

        string source = File.ReadAllText(path);
        int count = source.Split("bool pendingSpace").Length - 1;

        Assert.Equal(1, count);
    }

    private static string RepoRoot()
    {
        DirectoryInfo? dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Context.slnx")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException("Context.slnx not found");
    }

    // 1122 AC-9: a backtick after an odd number of backslashes opens no code span (the rest of its run still can); inside
    // a span a backslash is literal.
    [Theory]
    [InlineData("\\` #tag `x`", "tag")]
    [InlineData("\\\\\\` #tag `x`", "tag")]
    [InlineData("`C:\\` #tag `x`", "tag")]
    [InlineData("\\``#code` #tag", "tag")]
    [InlineData("\\``` #code `` #tag", "tag")]
    [InlineData("\\` #tag ` #code `", "tag")]
    public void Parse_EscapedBacktick_OpensNoSpan(string markdown, string tag)
    {
        Assert.Equal([tag], TagParser.Parse(markdown));
    }

    // 1122 AC-9: after an even number of backslashes the backtick opens a span as before.
    [Fact]
    public void Parse_BacktickAfterTwoBackslashes_OpensSpan()
    {
        Assert.Equal(["tag"], TagParser.Parse("\\\\` #code ` #tag"));
    }

    // 1122 AC-3, AC-9: a link beside an escaped backtick is found, one inside the code is not.
    [Fact]
    public void LinksAndPeople_BesideEscapedBacktick_Found()
    {
        const string Text = "\\` #tag [[Note]] @[Anna] `[[No]] @[No] #no`";

        Assert.Equal(["tag"], TagParser.Parse(Text));
        Assert.Equal(["Note"], NoteLinkParser.Parse(Text));
        Assert.Equal(["Anna"], PersonParser.Parse(Text));
    }

    // 1122 AC-13: code spans of one long line are found in linear time (bounded by the suite's hang timeout).
    [Fact]
    public void Parse_ManyLoneBackticks_IsLinear()
    {
        string escaped = string.Concat(Enumerable.Repeat("a \\` ", 20_000));

        Assert.Equal(["tag"], TagParser.Parse(escaped + "#tag `#no`"));
        Assert.Equal(["tag"], TagParser.Parse(string.Concat(Enumerable.Repeat("a ` ", 20_000)) + "#tag ``#no``"));
    }
}
