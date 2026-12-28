namespace Context.Tests;

public sealed class DesktopTextTests
{
    // AC-5: SafeText.Clean, then every line break becomes a space.
    [Theory]
    [InlineData("plain", "plain")]
    [InlineData("a\nb", "a b")]
    [InlineData("a\r\nb", "a b")]
    [InlineData("a\tb", "a    b")]
    [InlineData("bell\u0007 esc\u001b del\u007f c1\u0085", "bell� esc� del� c1�")]
    [InlineData("<script>alert(1)</script>", "<script>alert(1)</script>")]
    // Job 897 (AC-2, AC-6): each invisible character shows as one placeholder; a whole supplementary pair counts once.
    [InlineData("a\u200Bb", "a\uFFFDb")]
    [InlineData("a\u202Eb", "a\uFFFDb")]
    [InlineData("a\u2066b", "a\uFFFDb")]
    [InlineData("a\uFEFFb", "a\uFFFDb")]
    [InlineData("a\u00ADb", "a\uFFFDb")]
    [InlineData("a\u2028b", "a\uFFFDb")]
    [InlineData("a\u2029b", "a\uFFFDb")]
    [InlineData("a\U000E0041b", "a\uFFFDb")]
    // U+200D joins emoji and stays.
    [InlineData("\U0001F469\u200D\U0001F4BB team", "\U0001F469\u200D\U0001F4BB team")]
    public void OneLine_CleansAndJoinsLines(string raw, string expected)
    {
        Assert.Equal(expected, DesktopText.OneLine(raw));
    }

    // Job 897 (AC-2, AC-6): a lone high or low surrogate shows as one placeholder (a fact, not theory rows, so no test
    // name holds a lone surrogate).
    [Fact]
    public void OneLine_LoneSurrogates_ShowPlaceholder()
    {
        Assert.Equal("a\uFFFDb", DesktopText.OneLine("a\uD800b"));
        Assert.Equal("a\uFFFDb", DesktopText.OneLine("a\uDC00b"));
        Assert.Equal("\uFFFD", DesktopText.OneLine("\uD800"));
    }

    // 235 AC-3: a note's name is cleaned like OneLine, and every bidi control becomes one placeholder.
    [Theory]
    [InlineData("a/b/c", "a/b/c")]
    [InlineData("c\u202Aa\u202Bb\u202Cc\u202Dd\u202Ee", "c\uFFFDa\uFFFDb\uFFFDc\uFFFDd\uFFFDe")]
    [InlineData("\u2066x\u2067y\u2068z\u2069", "\uFFFDx\uFFFDy\uFFFDz\uFFFD")]
    [InlineData("bell\u0007\nnext\u202E", "bell\uFFFD next\uFFFD")]
    // Job 897: U+200F is a Format character, so OneLine shows it as the placeholder; U+2065 (unassigned) and U+2070 (a
    // digit) stay.
    [InlineData("keep \u200F\u2065\u2070", "keep \uFFFD\u2065\u2070")]
    public void NoteName_CleansLikeOneLine_AndReplacesBidiControls(string raw, string expected)
    {
        Assert.Equal(expected, DesktopText.NoteName(raw));
    }

    // Job 1065 AC-12: a meeting's shown title with a control character, a line break or a bidi control is cleaned to one
    // line; the markup stays text, which Blazor encodes.
    [Theory]
    [InlineData("Meetings/<b>x\u0007y/2026-10-29", "<b>x\uFFFDy 2026-10-29")]
    [InlineData("Meetings/a\nb\u2066c\u0085/2026-10-29", "a b\uFFFDc\uFFFD 2026-10-29")]
    public void NoteName_MeetingShownTitle_Cleaned(string name, string expected)
    {
        Assert.Equal(expected, DesktopText.NoteName(MeetingNote.ShownTitle(name)));
    }
}
