namespace Context.Tests;

// Job 1004: the inbox line of a flagged mail; sender and subject are outside text and must stay inert.
public sealed class FlaggedMailLineTests
{
    private static readonly DateOnly Received = new(2026, 10, 28);

    // AC-6: the exact text (Inbox.Capture puts "- yyyy-MM-dd HH:mm " before it).
    [Fact]
    public void Text_IsTheExactLine()
    {
        Assert.Equal(
            "Mail from Ada Lovelace: Budget review (received 2026-10-28) [Open in Outlook](outlook:00AB12)",
            FlaggedMailLine.Text("Ada Lovelace", "Budget review", Received, "00AB12"));
    }

    // AC-6: empty fields get their fixed words.
    [Fact]
    public void Text_EmptyFields_UnknownSenderAndNoSubject()
    {
        Assert.Equal(
            "Mail from unknown sender: (no subject) (received 2026-10-28) [Open in Outlook](outlook:00AB)",
            FlaggedMailLine.Text("  ", "\t\r\n", Received, "00AB"));
    }

    // AC-6: a mail address, tag, note link, mention, link, autolink, control or invisible character in the sender or
    // subject gives no @-word, tag, note link, mention or second link.
    [Theory]
    [InlineData("ada@example.com", "Hi ada@example.com there")]
    [InlineData("#boss", "Re: #budget and #[[big plan]]")]
    [InlineData("[[Secret]]", "See [[Other note]] now")]
    [InlineData("@[Ada]", "ask @[Bob Smith] today")]
    [InlineData("[x](https://evil.example)", "click [here](https://evil.example) now")]
    [InlineData("<https://evil.example>", "go <https://evil.example> and <a@b.c>")]
    [InlineData("Ada\nLovelace", "two\r\nlines\tand\u0007bell\u202Eflip")]
    [InlineData("Ada](outlook:00AB) [x", "x](outlook:00CD) ![i](https://e.example/i.png)")]
    public void Text_OutsideText_StaysInert(string sender, string subject)
    {
        string line = "- 2026-10-29 10:05 " + FlaggedMailLine.Text(sender, subject, Received, "00AB12");

        Assert.Empty(TagParser.Parse(line));
        Assert.Empty(NoteLinkParser.Parse(line));
        Assert.Empty(PersonParser.Parse(line));
        Assert.DoesNotContain('@', line);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(line, @"\]\("));
        Assert.DoesNotContain("[[", line, StringComparison.Ordinal);
        Assert.DoesNotContain("<", line, StringComparison.Ordinal);
        Assert.DoesNotContain("\n", line, StringComparison.Ordinal);
        Assert.DoesNotContain("\r", line, StringComparison.Ordinal);
        Assert.DoesNotContain("\t", line, StringComparison.Ordinal);
        Assert.DoesNotContain("\u202E", line, StringComparison.Ordinal);
        Assert.EndsWith(" (received 2026-10-28) [Open in Outlook](outlook:00AB12)", line, StringComparison.Ordinal);
        Assert.Equal(1, line.Split('[').Length - 1);
    }

    // AC-6: an over-long sender is cut to 100 and an over-long subject to 200 characters.
    [Fact]
    public void Text_LongFields_AreCut()
    {
        string text = FlaggedMailLine.Text(new string('s', 150), new string('t', 300), Received, "00AB");

        Assert.Equal("Mail from " + new string('s', 100) + ": " + new string('t', 200) + " (received 2026-10-28) [Open in Outlook](outlook:00AB)", text);
    }

    // AC-6: a cut never splits a surrogate pair.
    [Fact]
    public void Text_CutNeverSplitsASurrogatePair()
    {
        string sender = new string('s', 99) + "\U0001F600" + "tail";

        string text = FlaggedMailLine.Text(sender, "x", Received, "00AB");

        Assert.StartsWith("Mail from " + new string('s', 99) + ": x", text, StringComparison.Ordinal);
    }

    // AC-7: an EntryID is 2 to 512 hex digits, an even count; anything else is refused.
    [Theory]
    [InlineData("00", true)]
    [InlineData("00ab12EF", true)]
    [InlineData("0", false)]
    [InlineData("0AB", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("zz", false)]
    [InlineData("00 AB", false)]
    [InlineData("００", false)]
    public void IsEntryId_AcceptsOnlyHex(string? id, bool expected)
    {
        Assert.Equal(expected, FlaggedMailLine.IsEntryId(id));
    }

    // AC-7: the length bounds.
    [Fact]
    public void IsEntryId_LengthBounds()
    {
        Assert.True(FlaggedMailLine.IsEntryId(new string('A', 512)));
        Assert.False(FlaggedMailLine.IsEntryId(new string('A', 514)));
        Assert.Throws<ArgumentException>(() => FlaggedMailLine.Text("a", "b", Received, "xyz"));
    }

    // AC-4: only outlook: (any case) with an EntryID is a mail link.
    [Theory]
    [InlineData("outlook:00AB", true, "00AB")]
    [InlineData("OUTLOOK:00ab", true, "00ab")]
    [InlineData("outlook:xyz", false, "")]
    [InlineData("outlook:0AB", false, "")]
    [InlineData("outlook:", false, "")]
    [InlineData("https://example.com", false, "")]
    [InlineData(null, false, "")]
    public void TryParseLink_AcceptsOnlyOutlookEntryIds(string? href, bool expected, string id)
    {
        Assert.Equal(expected, FlaggedMailLine.TryParseLink(href, out string found));
        Assert.Equal(id, found);
    }
}
