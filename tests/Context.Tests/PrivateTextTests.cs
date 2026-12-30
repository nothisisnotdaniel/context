namespace Context.Tests;

/// <summary>
/// Job 933: <see cref="PrivateText"/>'s name rule (a note is private when it or a note above it is) and its link
/// replacer (a <c>[[link]]</c> to a private note becomes <see cref="PrivateText.LinkPlaceholder"/>). Pure functions
/// over fixed names: no files.
/// </summary>
public sealed class PrivateTextTests
{
    private static readonly HashSet<string> PrivateNotes = new(["Hidden"], StringComparer.Ordinal);

    private static readonly NameLookup Names = new NameLookup(
        ["Hidden", "Hidden/Child", "Hidden/Child/Grand", "Hiddenness", "Open", "Open/Child"]);

    private static bool IsPrivateName(string name) => PrivateText.IsPrivateName(name, PrivateNotes);

    private static string Replace(string text) => PrivateText.ReplaceLinks(text, Names, IsPrivateName);

    // AC-5: every note below a private note is private, at any depth; a name that only starts the same is not.
    [Theory]
    [InlineData("Hidden", true)]
    [InlineData("Hidden/Child", true)]
    [InlineData("Hidden/Child/Grand", true)]
    [InlineData("Hiddenness", false)]
    [InlineData("Hiddenness/Child", false)]
    [InlineData("Open", false)]
    [InlineData("Open/Child", false)]
    [InlineData("hidden/Child", false)]
    public void IsPrivateName_CountsEveryAncestor(string name, bool expected) =>
        Assert.Equal(expected, IsPrivateName(name));

    // AC-6: each spelling of a link to a private note (heading, case, .md, a subpage, a label) is replaced whole.
    [Theory]
    [InlineData("see [[Hidden#Intro]] now")]
    [InlineData("see [[hidden]] now")]
    [InlineData("see [[Hidden.md]] now")]
    [InlineData("see [[Hidden/Child]] now")]
    [InlineData("see [[Hidden|Label]] now")]
    [InlineData("see [[Hidden/Child/Grand#Part|Label]] now")]
    [InlineData("see [[ Hidden ]] now")]
    public void ReplaceLinks_EverySpelling_BecomesThePlaceholder(string line) =>
        Assert.Equal("see [[private note]] now", Replace(line));

    // AC-6: two private links on one line are both replaced; a fenced line too; lines, endings and the rest stay.
    [Fact]
    public void ReplaceLinks_KeepsLinesAndEveryOtherCharacter()
    {
        string text = "# Title\r\n[[Hidden]] and [[Hidden/Child]] end\r\n```\ncode [[Hidden]] here\n```\n\nlast [[Open]]";

        string replaced = Replace(text);

        Assert.Equal(
            "# Title\r\n[[private note]] and [[private note]] end\r\n```\ncode [[private note]] here\n```\n\nlast [[Open]]",
            replaced);
        Assert.Equal(text.Split('\n').Length, replaced.Split('\n').Length);
    }

    // AC-3: links to a public note and to no note, and a text with no private link, come back as written.
    [Theory]
    [InlineData("[[Open]] and [[Nowhere]] and [[Hiddenness]]")]
    [InlineData("[[Open/Child#Intro|x]] and [[Open/Missing]]")]
    [InlineData("no links here\nat all\r\n")]
    [InlineData("")]
    public void ReplaceLinks_NoPrivateLink_ReturnsTheTextUnchanged(string text) =>
        Assert.Equal(text, Replace(text));

    // Job 1115 AC-6: a link to a missing note under a private one is replaced whole, in every spelling.
    [Theory]
    [InlineData("[[Hidden/Missing]]")]
    [InlineData("[[hidden/Missing]]")]
    [InlineData("[[Hidden/Missing#Intro]]")]
    [InlineData("[[Hidden/Missing|Label]]")]
    [InlineData("[[Hidden/Missing.md]]")]
    [InlineData("[[Hidden/Child/Missing]]")]
    [InlineData("[[Hidden/No/Missing]]")]
    [InlineData("[[ Hidden / Missing ]]")]
    [InlineData("[[/Hidden/Missing]]")]
    [InlineData("[[Hidden//Missing]]")]
    public void ReplaceLinks_MissingNoteUnderPrivate_BecomesThePlaceholder(string link) =>
        Assert.Equal("see [[private note]] now, [[Open]]", Replace($"see {link} now, [[Open]]"));

    // Job 1115 AC-6: the private note can itself be a subpage of a public one.
    [Fact]
    public void ReplaceLinks_MissingNoteUnderPrivateSubpage_BecomesThePlaceholder()
    {
        HashSet<string> privateNotes = new(["Open/Secret"], StringComparer.Ordinal);
        NameLookup names = new(["Open", "Open/Secret"]);

        Assert.Equal(
            "[[private note]], [[private note]] and [[Open/Missing]]",
            PrivateText.ReplaceLinks(
                "[[Open/Secret/Missing]], [[Open / Secret/Missing]] and [[Open/Missing]]",
                names,
                n => PrivateText.IsPrivateName(n, privateNotes)));
    }

    // Job 1115 AC-3, AC-7: a missing link that is under no private note stays as written.
    [Theory]
    [InlineData("[[Hiddenness/Missing]]")]
    [InlineData("[[Open/Missing]]")]
    [InlineData("[[Nowhere/Missing]]")]
    [InlineData("[[Nowhere]]")]
    public void ReplaceLinks_MissingNoteElsewhere_StaysAsWritten(string link) =>
        Assert.Equal($"see {link} now", Replace($"see {link} now"));

    // Job 1115 AC-9: targets of the maximum length with as many parts as fit, 1,000 on one line, are all replaced.
    [Fact]
    public void ReplaceLinks_LongestTargetsWithManyParts_AllReplaced()
    {
        string target = "Hidden" + string.Concat(Enumerable.Repeat("/a", NoteLinkParser.MaxTargetLength));
        target = target[..(NoteLinkParser.MaxTargetLength - 1)] + "b";
        string line = string.Concat(Enumerable.Repeat($"[[{target}]] ", 1000));

        Assert.Equal(string.Concat(Enumerable.Repeat("[[private note]] ", 1000)), Replace(line));
    }

    // 957 AC-9: a link written in the escaped form to a private note is replaced; one to a public note stays.
    [Theory]
    [InlineData(@"see [[Secret \[x\]]] now", "see [[private note]] now")]
    [InlineData(@"see [[secret \[X\]#Intro|y]] now", "see [[private note]] now")]
    [InlineData(@"see [[Open \[x\]]] now", @"see [[Open \[x\]]] now")]
    public void ReplaceLinks_EscapedLink(string line, string expected)
    {
        HashSet<string> privateNotes = new(["Secret [x]"], StringComparer.Ordinal);
        NameLookup names = new(["Secret [x]", "Open [x]"]);

        Assert.Equal(expected, PrivateText.ReplaceLinks(line, names, n => PrivateText.IsPrivateName(n, privateNotes)));
    }

    // AC-3: on one line only the private link changes.
    [Fact]
    public void ReplaceLinks_MixedLine_ReplacesOnlyThePrivateLink() =>
        Assert.Equal(
            "[[Open]] and [[Nowhere]] and [[private note]]",
            Replace("[[Open]] and [[Nowhere]] and [[Hidden]]"));

    // Out of scope: plain mentions, tags, bracket tags, @[..] mentions and inline code spans stay as written.
    [Fact]
    public void ReplaceLinks_NoLinkShapes_StayAsWritten()
    {
        string text = "Hidden #Hidden #[[Hidden]] @[[Hidden]] `[[Hidden]]`";

        Assert.Equal(text, Replace(text));
    }

    // Fail closed: when the notes can't be listed (no lookup), every link is replaced.
    [Fact]
    public void ReplaceLinks_NoLookup_ReplacesEveryLink() =>
        Assert.Equal(
            "[[private note]] and [[private note]]",
            PrivateText.ReplaceLinks("[[Open]] and [[Nowhere]]", null, IsPrivateName));
}
