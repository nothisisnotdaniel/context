namespace Context.Tests;

// 970: the check that the old escape cleanup only removes backslashes (OldEscapes.IsEscapeRemoval).
public sealed class OldEscapesTests
{
    // AC-11: cleaned text that is the note with some escape backslashes removed.
    [Theory]
    [InlineData(@"a \* b", "a * b")]
    [InlineData(@"\*a\*", @"*a\*")]
    [InlineData(@"use \`x\` here \_ \#", @"use \`x` here _ #")]
    [InlineData(@"\\\*", @"\\*")]
    [InlineData(@"\\x", @"\x")]
    [InlineData("x \\*\r\ny \\~\r\n", "x *\r\ny ~\r\n")]
    public void IsEscapeRemoval_OnlyEscapesRemoved_True(string before, string after)
    {
        Assert.True(OldEscapes.IsEscapeRemoval(before, after));
    }

    // AC-11: anything else is refused: an unchanged text, an added or changed character, a removed character that is
    // not a backslash, a removed backslash before a letter, a space, | or the end, and missing text.
    [Theory]
    [InlineData(@"a \* b", @"a \* b")]
    [InlineData(@"a \* b", @"a * bc")]
    [InlineData(@"a \* b", @"a * c")]
    [InlineData(@"a \* b", @"a \*b")]
    [InlineData(@"a \* b", @"a  b")]
    [InlineData(@"a \x b", "a x b")]
    [InlineData(@"a\|b", "a|b")]
    [InlineData(@"a\ b", "a b")]
    [InlineData(@"end\", "end")]
    [InlineData(@"\*", @"\\*")]
    [InlineData("", "")]
    public void IsEscapeRemoval_OtherChange_False(string before, string after)
    {
        Assert.False(OldEscapes.IsEscapeRemoval(before, after));
    }

    [Fact]
    public void IsEscapeRemoval_Null_False()
    {
        Assert.False(OldEscapes.IsEscapeRemoval(null, "x"));
        Assert.False(OldEscapes.IsEscapeRemoval(@"\*", null));
    }
}
