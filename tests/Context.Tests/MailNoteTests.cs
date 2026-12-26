namespace Context.Tests;

// 1002 AC-3, AC-5, AC-6, AC-7: the mail note's title, mentions and text, built from MailContent alone.
public sealed class MailNoteTests
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.CreateCustomTimeZone("Test+01", TimeSpan.FromHours(1), "Test+01", "Test+01");
    private static readonly DateOnly Fallback = new(2026, 10, 29);
    private static readonly DateTimeOffset Sent = new(2026, 12, 25, 9, 30, 0, TimeSpan.Zero);

    private static MailContent Mail(
        string subject = "Hello", string? sender = "Anna Schmidt", string[]? to = null, string[]? cc = null,
        DateTimeOffset? sent = null, string body = "Hi.", bool html = false) =>
        new(subject, sender is null ? null : new MailPerson(sender),
            (to ?? ["Ben Ott"]).Select(n => new MailPerson(n)).ToList(),
            (cc ?? []).Select(n => new MailPerson(n)).ToList(),
            sent ?? Sent, body, html, []);

    private static string Format(MailContent mail, IReadOnlyList<string>? kept = null, IReadOnlyList<string>? notKept = null) =>
        MailNote.Format(MailNote.TitleFor(mail, Fallback, Zone), mail, MailNote.Mentions(mail), kept ?? [], notKept ?? [], Zone);

    // AC-3: the title is the local day and the cleaned subject; the fallback day and "No subject" without them.
    [Fact]
    public void TitleFor_DayAndSubject()
    {
        Assert.Equal("2026-12-25 Hello", MailNote.TitleFor(Mail(), Fallback, Zone));
        Assert.Equal("2026-12-26 Late", MailNote.TitleFor(Mail("Late", sent: new DateTimeOffset(2026, 12, 25, 23, 30, 0, TimeSpan.Zero)), Fallback, Zone));
        Assert.Equal("2026-10-29 No subject", MailNote.TitleFor(new MailContent(" /:* ", null, [], [], null, "", false, []), Fallback, Zone));
        Assert.Equal("2026-12-25 Re Plan a b", MailNote.TitleFor(Mail("Re: Plan a/b"), Fallback, Zone));
        Assert.Equal("2026-12-25 Mail from (address)", MailNote.TitleFor(Mail("Mail from anna@example.com"), Fallback, Zone));
    }

    // AC-3: every title passes ValidateTitle, a long subject included, and Numbered stays within the limit.
    [Fact]
    public void TitleFor_Valid_NumberedFits()
    {
        string title = MailNote.TitleFor(Mail(new string('x', 300) + " [[a]] #tag"), Fallback, Zone);
        Assert.Null(NoteStore.ValidateTitle(title));
        Assert.True(title.Length <= NoteStore.MaxTitleLength);

        string numbered = MailNote.Numbered(title, 12);
        Assert.Null(NoteStore.ValidateTitle(numbered));
        Assert.EndsWith(" 12", numbered);
        Assert.True(numbered.Length <= NoteStore.MaxTitleLength);
        Assert.Equal("2026-12-25 Hello 2", MailNote.Numbered("2026-12-25 Hello", 2));
    }

    // AC-5, AC-7: the sender, then To, then Cc, once per key; a name with '@' or no name gives no mention.
    [Fact]
    public void Mentions_OrderDedupeAndNoAddresses()
    {
        MailContent mail = Mail(to: ["Ben Ott", "anna schmidt", "x@example.com"], cc: ["Dora Lind", "Ben  Ott"]);
        mail = new MailContent(mail.Subject, mail.Sender, [.. mail.To, new MailPerson(null)], mail.Cc, mail.Sent, mail.Body, false, []);

        Assert.Equal(["Anna Schmidt", "Ben Ott", "Dora Lind"], MailNote.Mentions(mail));
    }

    // AC-5: at most 50 mentions.
    [Fact]
    public void Mentions_CappedAtFifty()
    {
        string[] to = Enumerable.Range(1, 60).Select(i => $"Person {i}").ToArray();

        IReadOnlyList<string> mentions = MailNote.Mentions(Mail(to: to));

        Assert.Equal(MailNote.MaxMentions, mentions.Count);
        Assert.Equal("Anna Schmidt", mentions[0]);
        Assert.Equal("Person 49", mentions[^1]);
    }

    // AC-6: the exact text of a full sample.
    [Fact]
    public void Format_FullSample()
    {
        MailContent mail = Mail(to: ["Ben Ott", "Carl Weber"], cc: ["Dora Lind"], body: "Hi Ben,\r\nsee you.\r\n");

        string text = Format(mail, ["[plan.pdf](.attachments/plan.pdf)"], ["a.exe", "b.docx"]);

        Assert.Equal(
            "# 2026-12-25 Hello\n\n" +
            "- From: @[Anna Schmidt]\n" +
            "- To: @[Ben Ott], @[Carl Weber]\n" +
            "- Cc: @[Dora Lind]\n" +
            "- Date: 2026-12-25 10:30\n" +
            "- Subject: Hello\n" +
            "- Attachments: [plan.pdf](.attachments/plan.pdf)\n" +
            "- Not kept: a.exe, b.docx\n" +
            "\n```text\nHi Ben,\nsee you.\n```\n",
            text);
    }

    // AC-6: no sender name, no recipients, no date, no subject, no attachments.
    [Fact]
    public void Format_Minimal()
    {
        MailContent mail = new MailContent("", new MailPerson(null), [], [], null, "", false, []);

        Assert.Equal(
            "# 2026-10-29 No subject\n\n- From: (no name)\n- Subject: No subject\n\n```text\n```\n",
            Format(mail));
    }

    // AC-6: names past the 50 cap are counted as "and N more".
    [Fact]
    public void Format_AndMore()
    {
        string[] to = Enumerable.Range(1, 55).Select(i => $"Person {i}").ToArray();

        string text = Format(Mail(to: to));

        Assert.Contains("@[Person 49] and 6 more\n", text);
        Assert.DoesNotContain("@[Person 50]", text);
    }

    // AC-6: Markdown in the body stays inert in a fence longer than its backtick runs; headers are made inert.
    [Fact]
    public void Format_InertBodyAndHeaders()
    {
        string body = "```\ncode\n```\n#tag @[x] [[Note]] ![](https://t.example/p.png)";
        MailContent mail = Mail("See #tag [[Note]] ![](https://t.example/p.png) <b>", body: body);

        string text = Format(mail);

        Assert.Contains("\n````text\n" + body + "\n````\n", text);
        string subject = text.Split('\n').Single(l => l.StartsWith("- Subject: ", StringComparison.Ordinal));
        Assert.Equal("- Subject: See \uFF03tag \uFF3B\uFF3BNote]] !\uFF3B](https://t.example/p.png) \uFF1Cb>", subject);
    }

    // AC-6: a body over 1,000,000 characters is cut, never inside a surrogate pair, with the cut line after the fence.
    [Fact]
    public void Format_CutBody()
    {
        string body = new string('a', MailNote.MaxBodyLength - 1) + "\U0001F600" + "tail";

        string text = Format(Mail(body: body));

        Assert.EndsWith("\n```\n" + MailNote.BodyCutText + "\n", text);
        Assert.Contains("\n```text\n" + new string('a', MailNote.MaxBodyLength - 1) + "\n```", text);
        Assert.DoesNotContain("tail", text);
    }

    // AC-6: header text is cleaned and one line; an HTML body becomes text.
    [Fact]
    public void Format_CleanHeadersAndHtmlBody()
    {
        MailContent mail = Mail("Two\nlines\u0007", body: "<p>Hi</p><script>alert(1)</script>", html: true);

        string text = Format(mail);

        Assert.Contains("- Subject: Two lines\uFFFD\n", text);
        Assert.Contains("```text\nHi\n```", text);
        Assert.DoesNotContain("alert", text);
    }

    // AC-7: with addresses in every header, file name and the body, the text holds no '@' but mention starts.
    [Fact]
    public void Format_NoAddressAnywhere()
    {
        MailContent mail = new MailContent(
            "Re: anna@example.com wrote", new MailPerson("Anna Schmidt"),
            [new MailPerson("ben@example.com"), new MailPerson(null), new MailPerson("Ben Ott")],
            [new MailPerson("Dora (dora@example.com)")], Sent, "Write to carl.w+x@mail.example.org or a@b.de, thanks.",
            false, []);

        string text = Format(mail, [], ["notes-for-ann@example.com.exe"]);

        Assert.DoesNotContain("example", text);
        Assert.DoesNotContain("b.de", text);
        Assert.Equal(text.Split("@[").Length - 1, text.Count(c => c == '@'));
        Assert.Contains("Write to (address) or (address), thanks.", text);
    }
}
