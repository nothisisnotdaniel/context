namespace Context.Tests;

public class SafeTextTests
{
    // AC-1
    [Theory]
    [InlineData("a\u001b[2Jb", "a�[2Jb")]
    [InlineData("\u001b]0;pwned\u0007", "�]0;pwned�")]
    [InlineData("x\by", "x�y")]
    [InlineData("\u0000\u007F\u0080\u009B\u009D\u009F", "������")]
    public void Clean_ReplacesControlCharacters(string input, string expected)
    {
        Assert.Equal(expected, SafeText.Clean(input));
    }

    // AC-1, AC-2
    [Fact]
    public void Clean_MapsEveryCodePointUpTo009F()
    {
        for (int code = 0; code <= 0x9F; code++)
        {
            string input = "a" + (char)code + "b";
            string expected = code switch
            {
                '\t' => "a    b",
                '\n' => "a\nb",
                <= 0x1F or >= 0x7F => "a�b",
                _ => input,
            };

            Assert.True(expected == SafeText.Clean(input), $"U+{code:X4}");
        }
    }

    // AC-2
    [Theory]
    [InlineData("a\nb", "a\nb")]
    [InlineData("a\r\nb\r\n", "a\nb\n")]
    [InlineData("a\rb", "a�b")]
    [InlineData("a\r\r\nb", "a�\nb")]
    [InlineData("\r", "�")]
    [InlineData("\ta\tb", "    a    b")]
    public void Clean_HandlesLineEndingsAndTabs(string input, string expected)
    {
        Assert.Equal(expected, SafeText.Clean(input));
    }

    // AC-3
    [Theory]
    [InlineData("Grüße — [red]x[/] 日本")]
    [InlineData("")]
    [InlineData("plain text\nsecond line")]
    [InlineData(" ÿ�")]
    public void Clean_LeavesTextWithoutControlsUnchanged(string input)
    {
        Assert.Equal(input, SafeText.Clean(input));
    }

    [Fact]
    public void Placeholder_IsReplacementCharacter()
    {
        Assert.Equal('�', SafeText.Placeholder);
    }

    // Job 897 AC-6: the one rule for invisible characters.
    [Fact]
    public void IsInvisible_FormatSeparatorsAndLoneSurrogates()
    {
        foreach (string text in new[] { "\u200B", "\u202E", "\u2066", "\uFEFF", "\u00AD", "\u2028", "\u2029", "\U000E0041",
            "\uD800", "\uDC00" })
        {
            Assert.True(SafeText.IsInvisible(text, 0), $"U+{(int)text[0]:X4}");
            Assert.True(SafeText.HasInvisible("a" + text + "b"), $"U+{(int)text[0]:X4}");
        }

        Assert.True(SafeText.IsInvisible("a\uD800", 1));
        Assert.True(SafeText.IsInvisible("\uDC00\uD800", 0));
        Assert.True(SafeText.IsInvisible("\uDC00\uD800", 1));
    }

    // Job 897 AC-6
    [Fact]
    public void IsInvisible_FalseForJoinerLettersAndPairs()
    {
        foreach (string text in new[] { "\u200D", "a", "\n", "\uFFFD" })
        {
            Assert.False(SafeText.IsInvisible(text, 0), $"U+{(int)text[0]:X4}");
        }

        string grin = "\U0001F600";
        Assert.False(SafeText.IsInvisible(grin, 0));
        Assert.False(SafeText.IsInvisible(grin, 1));
        Assert.False(SafeText.HasInvisible("\U0001F469\u200D\U0001F4BB Team"));
        Assert.False(SafeText.HasInvisible("plain"));
    }

    // Job 897 AC-2: Clean shows each invisible character as one placeholder (a pair counts once); controls as before.
    [Fact]
    public void Clean_InvisibleCharacters_ShowPlaceholder()
    {
        Assert.Equal("a\uFFFDb\uFFFDc", SafeText.Clean("a\u200Bb\u202Ec"));
        Assert.Equal("a\uFFFDb", SafeText.Clean("a\U000E0041b"));
        Assert.Equal("\uFFFD\uFFFD", SafeText.Clean("\uDC00\uD800"));
        Assert.Equal("a\uFFFD\uFFFD\n", SafeText.Clean("a\u2028\u0007\r\n"));
        Assert.Equal("\U0001F469\u200D\U0001F4BB", SafeText.Clean("\U0001F469\u200D\U0001F4BB"));
    }
}
