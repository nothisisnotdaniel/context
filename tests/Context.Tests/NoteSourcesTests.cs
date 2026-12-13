namespace Context.Tests;

// 660 AC-1: NoteSources.Parse reads the source:: lines and classifies each value.
public sealed class NoteSourcesTests
{
    // AC-1: work items, mails and https links by their rules; everything else is text.
    [Theory]
    [InlineData("#12", "WorkItem")]
    [InlineData("ab#12", "WorkItem")]
    [InlineData("AB#12", "WorkItem")]
    [InlineData("mail: Doe, Jane, 2026-11-02 09:15", "Mail")]
    [InlineData("MAIL: Anna, 2026-11-02 09:15", "Mail")]
    [InlineData("https://ex.com/a", "Link")]
    [InlineData("HTTPS://ex.com/a", "Link")]
    [InlineData("http://ex.com", "Text")]
    [InlineData("https://u:p@ex.com", "Text")]
    [InlineData("https://", "Text")]
    [InlineData("#0", "Text")]
    [InlineData("12", "Text")]
    [InlineData("#12 and more", "Text")]
    [InlineData("#1234567890", "Text")]
    [InlineData("mail: x, 2026-13-01 09:15", "Text")]
    [InlineData("mail: x, 2026-11-02 9:15", "Text")]
    [InlineData("mail: , 2026-11-02 09:15", "Text")]
    [InlineData("mail: x 2026-11-02 09:15", "Text")]
    [InlineData("see ticket", "Text")]
    public void Parse_ClassifiesEachValue(string value, string kind)
    {
        NoteSource source = Assert.Single(NoteSources.Parse("# Note\n\nsource:: " + value + "\n"));

        Assert.Equal(kind, source.Kind.ToString());
        Assert.Equal(value, source.Text);
    }

    // AC-1: the work item's number, both spellings.
    [Theory]
    [InlineData("#12")]
    [InlineData("ab#12")]
    public void Parse_WorkItem_Number(string value)
    {
        NoteSource source = Assert.Single(NoteSources.Parse("source:: " + value));

        Assert.Equal(12, source.Item);
    }

    // AC-1: the mail splits at the last ", ": the sender keeps its comma, the time is the written wall clock.
    [Fact]
    public void Parse_Mail_SenderAndTime()
    {
        NoteSource source = Assert.Single(NoteSources.Parse("source:: mail: Doe, Jane, 2026-11-02 09:15"));

        Assert.Equal("Doe, Jane", source.Sender);
        Assert.Equal(new DateTime(2026, 11, 2, 9, 15, 0, DateTimeKind.Unspecified), source.ReceivedLocal);
        Assert.Equal(DateTimeKind.Unspecified, source.ReceivedLocal!.Value.Kind);
    }

    // AC-1: a sender over 200 chars is text; exactly 200 is a mail.
    [Theory]
    [InlineData(200, "Mail")]
    [InlineData(201, "Text")]
    public void Parse_Mail_SenderLength(int length, string kind)
    {
        NoteSource source = Assert.Single(NoteSources.Parse("source:: mail: " + new string('s', length) + ", 2026-11-02 09:15"));

        Assert.Equal(kind, source.Kind.ToString());
    }

    // AC-1: the link is the checked absolute https Uri.
    [Fact]
    public void Parse_Link_Uri()
    {
        NoteSource source = Assert.Single(NoteSources.Parse("source:: https://ex.com/a"));

        Assert.Equal(new Uri("https://ex.com/a"), source.Url);
    }

    // AC-1: sources in note order; lines inside fences and other keys give nothing; the record never prints its text.
    [Fact]
    public void Parse_OrderFencesAndOtherKeys()
    {
        string text = "# Note\n\nsource:: see ticket\nrole:: #12\n```\nsource:: #99\n```\nsource:: #12\n"
            + "Source:: https://ex.com/a\n  source:: #7\n";

        IReadOnlyList<NoteSource> sources = NoteSources.Parse(text);

        Assert.Equal(["see ticket", "#12", "https://ex.com/a"], sources.Select(s => s.Text).ToArray());
        Assert.Equal("NoteSource", sources[0].ToString());
    }

    // AC-1: a note without source lines has none.
    [Fact]
    public void Parse_NoSources_Empty()
    {
        Assert.Empty(NoteSources.Parse("# Note\n\nJust text.\n"));
    }

    // AC-8: the mail value a new note writes parses back as the same mail.
    [Fact]
    public void MailValue_ParsesBack()
    {
        string value = NoteSources.MailValue("Eve Adams", new DateTime(2026, 10, 28, 0, 30, 0));

        Assert.Equal("mail: Eve Adams, 2026-10-28 00:30", value);
        NoteSource source = NoteSources.Classify(value);
        Assert.Equal((NoteSourceKind.Mail, "Eve Adams"), (source.Kind, source.Sender));
    }
}
