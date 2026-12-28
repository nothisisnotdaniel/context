namespace Context.Tests;

// 1087 AC-8: what an AI request's text becomes before it is shown and sent.
public sealed class AiTextTests
{
    [Theory]
    [InlineData("a\r\nb\nc", "a\nb\nc")]
    [InlineData("a\tb", "a    b")]
    [InlineData("a\rb\u0000c\u001b[2Jd\u007Fe\u009Bf", "abc[2Jdef")]
    [InlineData("a\u200Bb\u202Ec\u2066d\uFEFFe", "abcde")]
    [InlineData("a\u200Db\uFE0Fc\uFE00d", "abcd")]
    [InlineData("a\U000E0041b\U000E0100c", "abc")]
    [InlineData("a\u3164b\u115Fc\u034Fd\uFFA0e\u180Bf", "abcdef")]
    [InlineData("a\u2065b\uFFF0c\uFFF8d\u2800e", "abcde")]
    [InlineData("a\U000E0000b\U000E0002c\U000E0080d\U000E01F0e\U000E0FFFf", "abcdef")]
    [InlineData("Grüße, 日本 😀 – ok\n\n- x", "Grüße, 日本 😀 – ok\n\n- x")]
    [InlineData("", "")]
    public void Clean_RemovesWhatAPreviewCantShow(string input, string expected)
    {
        string cleaned = AiText.Clean(input);

        Assert.Equal(expected, cleaned);
        Assert.Equal(cleaned, AiText.Clean(cleaned));
    }

    // The display sanitizer changes nothing any more, so the preview is what is sent: every BMP character and the
    // supplementary ones around the tag and variation blocks.
    [Fact]
    public void Clean_SafeTextLeavesTheResultUnchanged()
    {
        for (int code = 0; code <= 0xE01FF; code = code == 0xD7FF ? 0xE000 : code == 0x1FFFF ? 0xE0000 : code + 1)
        {
            string cleaned = AiText.Clean("a" + char.ConvertFromUtf32(code) + "b");

            Assert.True(cleaned == SafeText.Clean(cleaned), $"U+{code:X4}");
        }
    }

    // Half a surrogate pair can't be shown or sent as text.
    [Theory]
    [InlineData('\uD83D')]
    [InlineData('\uDE00')]
    public void Clean_LoneSurrogate_SafeTextLeavesTheResultUnchanged(char half)
    {
        string cleaned = AiText.Clean("a" + half + "b");

        Assert.Equal(cleaned, SafeText.Clean(cleaned));
        Assert.Equal("ab", cleaned);
    }
}
