namespace Context.Tests;

// 957: the escape inside [[..]] links (NoteLinkText).
public sealed class NoteLinkTextTests
{
    // AC-7: names without '[' or ']' are written as before, byte for byte, backslashes included.
    [Theory]
    [InlineData("Plan")]
    [InlineData("")]
    [InlineData(@"a\b")]
    [InlineData("C# notes")]
    [InlineData("Meetings/Weekly/2026-11-12")]
    public void Escape_NoBracket_Unchanged(string name)
    {
        Assert.Same(name, NoteLinkText.Escape(name));
    }

    [Theory]
    [InlineData("Plan [draft]", @"Plan \[draft\]")]
    [InlineData("a]b", @"a\]b")]
    [InlineData(@"a\[b", @"a\\\[b")]
    [InlineData("[[x]]", @"\[\[x\]\]")]
    public void Escape_Bracket_Escaped(string name, string written)
    {
        Assert.Equal(written, NoteLinkText.Escape(name));
        Assert.Equal(name, NoteLinkText.Unescape(written));
    }

    // AC-7, AC-2: Format wraps the escaped name, and every formatted link parses back to the name.
    [Theory]
    [InlineData("Plan", "[[Plan]]")]
    [InlineData("Plan [draft]", @"[[Plan \[draft\]]]")]
    [InlineData(@"x\]y", @"[[x\\\]y]]")]
    public void Format_ParsesBack(string name, string link)
    {
        Assert.Equal(link, NoteLinkText.Format(name));
        Assert.Equal([name], NoteLinkParser.Parse(link));
    }

    // AC-8: a backslash before anything but '[', ']' or '\' stays literal.
    [Theory]
    [InlineData(@"a\b", @"a\b")]
    [InlineData(@"a\\b", @"a\b")]
    [InlineData(@"\[x\]", "[x]")]
    [InlineData(@"end\", @"end\")]
    [InlineData(@"\\\", @"\\")]
    public void Unescape_OnlyBracketsAndBackslash(string written, string text)
    {
        Assert.Equal(text, NoteLinkText.Unescape(written));
    }
}
