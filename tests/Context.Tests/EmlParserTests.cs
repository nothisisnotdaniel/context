using System.Diagnostics;
using System.Text;

namespace Context.Tests;

// 1002 AC-1: EmlParser reads sample .eml files (plain, HTML-only, multipart with attachments, encoded headers and
// bodies) into MailContent, and keeps no address.
public sealed class EmlParserTests
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];

    private static byte[] Eml(params string[] lines) => Encoding.UTF8.GetBytes(string.Join("\r\n", lines));

    private static MailContent Parse(byte[] bytes) => EmlParser.Parse(bytes) ?? throw new InvalidOperationException("No mail.");

    // AC-1: a plain mail gives its subject, people (names only), date and body.
    [Fact]
    public void Plain_GivesHeadersAndBody()
    {
        MailContent mail = Parse(Eml(
            "From: Anna Schmidt <anna@example.com>",
            "To: \"Ott, Ben\" <ben@example.com>, carl@example.com",
            "Cc: Dora Lind <dora@example.com>",
            "Subject: Hello",
            "Date: Fri, 25 Dec 2026 10:30:00 +0100",
            "",
            "Hi Ben,",
            "see you.",
            ""));

        Assert.Equal("Hello", mail.Subject);
        Assert.Equal("Anna Schmidt", mail.Sender!.Name);
        Assert.Equal(["Ott, Ben", null], mail.To.Select(p => p.Name));
        Assert.Equal(["Dora Lind"], mail.Cc.Select(p => p.Name));
        Assert.Equal(new DateTimeOffset(2026, 12, 25, 10, 30, 0, TimeSpan.FromHours(1)), mail.Sent);
        Assert.Equal("Hi Ben,\nsee you.\n", mail.Body);
        Assert.False(mail.BodyIsHtml);
        Assert.Empty(mail.Attachments);
    }

    // AC-1: an HTML-only mail gives its HTML as the body, marked as HTML.
    [Fact]
    public void HtmlOnly_BodyIsHtml()
    {
        MailContent mail = Parse(Eml(
            "From: Anna <anna@example.com>",
            "Subject: News",
            "Content-Type: text/html; charset=utf-8",
            "",
            "<p>Hello <b>world</b></p>"));

        Assert.True(mail.BodyIsHtml);
        Assert.Equal("<p>Hello <b>world</b></p>", mail.Body);
    }

    // AC-1: multipart/mixed with a PDF, a PNG and an .exe gives three attachments in order, decoded.
    [Fact]
    public void MultipartMixed_GivesAttachments()
    {
        MailContent mail = Parse(Eml(
            "From: Anna <anna@example.com>",
            "Subject: Files",
            "MIME-Version: 1.0",
            "Content-Type: multipart/mixed; boundary=\"b1\"",
            "",
            "preamble",
            "--b1",
            "Content-Type: text/plain; charset=utf-8",
            "",
            "Body text",
            "--b1",
            "Content-Type: application/pdf; name=\"plan.pdf\"",
            "Content-Disposition: attachment; filename=\"plan.pdf\"",
            "Content-Transfer-Encoding: base64",
            "",
            Convert.ToBase64String(Encoding.ASCII.GetBytes("%PDF-1.7\n%...")),
            "--b1",
            "Content-Type: image/png",
            "Content-Disposition: inline; filename=shot.png",
            "Content-Transfer-Encoding: base64",
            "",
            Convert.ToBase64String(Png),
            "--b1",
            "Content-Type: application/octet-stream",
            "Content-Disposition: attachment; filename=\"tool.exe\"",
            "",
            "MZ",
            "--b1--",
            "epilogue"));

        Assert.Equal("Body text", mail.Body);
        Assert.Equal(["plan.pdf", "shot.png", "tool.exe"], mail.Attachments.Select(a => a.FileName));
        Assert.Equal(Encoding.ASCII.GetBytes("%PDF-1.7\n%..."), mail.Attachments[0].Bytes);
        Assert.Equal(Png, mail.Attachments[1].Bytes);
        Assert.Equal("MZ"u8.ToArray(), mail.Attachments[2].Bytes);
    }

    // AC-1: in multipart/alternative the text/plain part is the body, else the text/html one.
    [Theory]
    [InlineData(true, "Plain text", false)]
    [InlineData(false, "<p>Rich</p>", true)]
    public void MultipartAlternative_PrefersPlain(bool withPlain, string body, bool html)
    {
        List<string> lines =
        [
            "From: Anna <anna@example.com>",
            "Subject: Alt",
            "Content-Type: multipart/alternative; boundary=alt",
            "",
            "--alt",
            "Content-Type: text/html; charset=utf-8",
            "",
            "<p>Rich</p>",
        ];
        if (withPlain)
        {
            lines.AddRange(["--alt", "Content-Type: text/plain; charset=utf-8", "", "Plain text"]);
        }

        lines.Add("--alt--");
        MailContent mail = Parse(Eml([.. lines]));

        Assert.Equal((body, html), (mail.Body, mail.BodyIsHtml));
    }

    // AC-1: a quoted-printable body in windows-1252 decodes through the code pages (=80 is the euro sign).
    [Fact]
    public void QuotedPrintable_Windows1252()
    {
        MailContent mail = Parse(Eml(
            "From: Anna <anna@example.com>",
            "Subject: Preis",
            "Content-Type: text/plain; charset=windows-1252",
            "Content-Transfer-Encoding: quoted-printable",
            "",
            "Preis: 5 =80, Gr=FC=DFe und ein sehr langer Satz, der wei=",
            "ter geht."));

        Assert.Equal("Preis: 5 \u20AC, Grüße und ein sehr langer Satz, der weiter geht.", mail.Body);
    }

    // AC-1: a base64 body in UTF-8.
    [Fact]
    public void Base64_Body()
    {
        string encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes("Grüße aus Köln\n"));
        MailContent mail = Parse(Eml(
            "From: Anna <anna@example.com>",
            "Subject: B",
            "Content-Type: text/plain; charset=\"UTF-8\"",
            "Content-Transfer-Encoding: base64",
            "",
            encoded[..8],
            encoded[8..]));

        Assert.Equal("Grüße aus Köln\n", mail.Body);
    }

    // AC-1: RFC 2047 B and Q words in Subject, From and a file name, and an RFC 2231 file name.
    [Fact]
    public void EncodedWords_SubjectFromAndFileNames()
    {
        MailContent mail = Parse(Eml(
            "From: =?utf-8?Q?J=C3=BCrgen_M=C3=BCller?= <jm@example.com>",
            "To: =?iso-8859-1?B?" + Convert.ToBase64String(Encoding.Latin1.GetBytes("Zoë Ünal")) + "?= <z@example.com>",
            "Subject: =?utf-8?B?" + Convert.ToBase64String(Encoding.UTF8.GetBytes("Grüße ")) + "?=",
            " =?utf-8?Q?und_mehr?= today",
            "Content-Type: multipart/mixed; boundary=x",
            "",
            "--x",
            "Content-Type: application/pdf; name=\"=?utf-8?Q?Pl=C3=A4ne.pdf?=\"",
            "",
            "%PDF-",
            "--x",
            "Content-Type: application/pdf",
            "Content-Disposition: attachment; filename*=utf-8''Gr%C3%BC%C3%9Fe%20neu.pdf",
            "",
            "%PDF-",
            "--x",
            "Content-Type: application/pdf",
            "Content-Disposition: attachment; filename*0*=utf-8''Teil%C3%A9;",
            " filename*1=\" zwei.pdf\"",
            "",
            "%PDF-",
            "--x--"));

        Assert.Equal("Grüße und mehr today", mail.Subject);
        Assert.Equal("Jürgen Müller", mail.Sender!.Name);
        Assert.Equal("Zoë Ünal", mail.To[0].Name);
        Assert.Equal(["Pläne.pdf", "Grüße neu.pdf", "Teilé zwei.pdf"], mail.Attachments.Select(a => a.FileName));
    }

    // AC-1: folded headers are unfolded, a group name is no person, and a name with '@' is kept as no name.
    [Fact]
    public void FoldedHeaders_AndGroups()
    {
        MailContent mail = Parse(Eml(
            "From: \"anna@example.com\" <anna@example.com>",
            "To: Team: Ben Ott <ben@example.com>,",
            "\tCarl Weber <carl@example.com>;",
            "Subject: A long",
            "  subject",
            "",
            "x"));

        Assert.Equal("A long  subject", mail.Subject);
        Assert.Null(mail.Sender!.Name);
        Assert.Equal(["Ben Ott", "Carl Weber"], mail.To.Select(p => p.Name));
    }

    // AC-1: a message/rfc822 part is an attachment named <subject>.eml; a broken base64 part is skipped.
    [Fact]
    public void AttachedMail_AndBrokenBase64()
    {
        MailContent mail = Parse(Eml(
            "From: Anna <anna@example.com>",
            "Subject: Fwd",
            "Content-Type: multipart/mixed; boundary=m",
            "",
            "--m",
            "Content-Type: message/rfc822",
            "",
            "From: Ben <ben@example.com>",
            "Subject: Inner",
            "",
            "inner body",
            "--m",
            "Content-Type: application/pdf; name=bad.pdf",
            "Content-Transfer-Encoding: base64",
            "",
            "!!not base64!!",
            "--m--"));

        MailAttachment inner = Assert.Single(mail.Attachments);
        Assert.Equal("Inner.eml", inner.FileName);
        Assert.Equal(string.Empty, mail.Body);
    }

    // AC-1: parts nested deeper than MaxDepth and parts past MaxParts are not read.
    [Fact]
    public void DepthAndPartCaps()
    {
        StringBuilder deep = new StringBuilder("From: A <a@example.com>\r\nSubject: Deep\r\n");
        for (int level = 0; level <= EmlParser.MaxDepth + 1; level++)
        {
            deep.Append("Content-Type: multipart/mixed; boundary=d").Append(level).Append("x\r\n\r\n--d").Append(level).Append("x\r\n");
        }

        deep.Append("Content-Type: text/plain\r\n\r\ntoo deep\r\n");
        Assert.Equal(string.Empty, Parse(Encoding.UTF8.GetBytes(deep.ToString())).Body);

        StringBuilder wide = new StringBuilder("From: A <a@example.com>\r\nSubject: Wide\r\nContent-Type: multipart/mixed; boundary=w\r\n\r\n");
        for (int part = 0; part < EmlParser.MaxParts + 10; part++)
        {
            wide.Append("--w\r\nContent-Type: application/pdf; name=f").Append(part).Append(".pdf\r\n\r\n%PDF-\r\n");
        }

        wide.Append("--w--\r\n");
        Assert.Equal(EmlParser.MaxParts - 1, Parse(Encoding.UTF8.GetBytes(wide.ToString())).Attachments.Count);
    }

    // AC-1: bytes that are no mail give null.
    [Theory]
    [InlineData(new byte[0])]
    [InlineData(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13 })]
    [InlineData(new byte[] { 0x25, 0x50, 0x44, 0x46, 0x2D, 0x31, 0x2E, 0x37, 0x0A })]
    public void Garbage_GivesNull(byte[] bytes)
    {
        Assert.Null(EmlParser.Parse(bytes));
    }

    // AC-1: a header block with none of a mail's headers is no mail; an unknown charset reads as UTF-8.
    [Fact]
    public void NoMailHeaders_Null_UnknownCharset_Utf8()
    {
        Assert.Null(EmlParser.Parse(Eml("X-Thing: 1", "", "body")));
        MailContent mail = Parse(Eml("Subject: s", "Content-Type: text/plain; charset=x-nothing", "", "caf\u00e9"));
        Assert.Equal("caf\u00e9", mail.Body);
    }

    // AC-1: the date's zone forms and an unreadable date.
    [Theory]
    [InlineData("25 Dec 2026 10:30 GMT", 10, 0)]
    [InlineData("Fri, 25 Dec 26 10:30:15 -0500 (EST)", 10, -5)]
    [InlineData("Fri, 25 Dec 2026 10:30:00 PST", 10, -8)]
    public void Dates(string value, int hour, int offset)
    {
        DateTimeOffset? date = EmlParser.ParseDate(value);
        Assert.Equal((2026, 12, 25, hour, 30, TimeSpan.FromHours(offset)),
            (date!.Value.Year, date.Value.Month, date.Value.Day, date.Value.Hour, date.Value.Minute, date.Value.Offset));
        Assert.Null(EmlParser.ParseDate("tomorrow"));
    }

    // AC-8: parsing never changes the bytes.
    [Fact]
    public void Parse_DoesNotChangeTheBytes()
    {
        byte[] bytes = Eml("From: A <a@example.com>", "Subject: s", "Content-Transfer-Encoding: base64", "", "SGk=");
        byte[] copy = [.. bytes];

        Assert.Equal("Hi", Parse(bytes).Body);
        Assert.Equal(copy, bytes);
    }

    // Round 2 (review-security 1): a header folded over millions of lines, in the mail and in a part, is joined in
    // linear time, so a crafted mail within the 10 MiB limit cannot hang the import.
    [Fact]
    public void HugeFoldedHeaders_Complete()
    {
        const int Lines = 1_700_000;
        StringBuilder mail = new StringBuilder("From: A <a@example.com>\r\nSubject: s\r\n");
        mail.Insert(mail.Length, "\t\r\n", Lines);
        mail.Append("Content-Type: multipart/mixed; boundary=b\r\n\r\n--b\r\nX-Long: v\r\n");
        mail.Insert(mail.Length, "\t\r\n", Lines);
        mail.Append("Content-Type: text/plain\r\n\r\nHello\r\n--b--\r\n");
        byte[] bytes = Encoding.UTF8.GetBytes(mail.ToString());
        Assert.InRange(bytes.Length, 9_000_000, 10 * 1024 * 1024);

        Stopwatch watch = Stopwatch.StartNew();
        MailContent content = Parse(bytes);
        watch.Stop();

        Assert.StartsWith("s", content.Subject);
        Assert.Equal("Hello", content.Body.Trim());
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), $"Took {watch.Elapsed}.");
    }
}
