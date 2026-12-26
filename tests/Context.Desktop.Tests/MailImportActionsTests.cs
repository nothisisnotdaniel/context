using System.Text;

namespace Context.Tests;

// 1002: DesktopActions.ImportMail makes a note from a dropped .eml, against real files.
public sealed class MailImportActionsTests : IDisposable
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];
    private static readonly byte[] Pdf = Encoding.ASCII.GetBytes("%PDF-1.7\n%...");

    private readonly DesktopFixture data = new();

    public void Dispose() => data.Dispose();

    /// <summary>A mail from Anna Schmidt to Ben Ott, sent 2026-12-25 10:30 +01:00, with a PDF, a PNG and an .exe.</summary>
    internal static byte[] SampleMail(string subject = "Hello") => Encoding.UTF8.GetBytes(string.Join("\r\n",
        "From: Anna Schmidt <anna@example.com>",
        "To: Ben Ott <ben@example.com>, carl@example.com",
        "Cc: \"dora@example.com\" <dora@example.com>",
        "Subject: " + subject,
        "Date: Fri, 25 Dec 2026 10:30:00 +0100",
        "MIME-Version: 1.0",
        "Content-Type: multipart/mixed; boundary=\"b1\"",
        "",
        "--b1",
        "Content-Type: text/plain; charset=utf-8",
        "",
        "Hi Ben, write to anna@example.com.",
        "--b1",
        "Content-Type: application/pdf",
        "Content-Disposition: attachment; filename=\"plan.pdf\"",
        "Content-Transfer-Encoding: base64",
        "",
        Convert.ToBase64String(Pdf),
        "--b1",
        "Content-Type: image/png",
        "Content-Disposition: attachment; filename=\"shot.png\"",
        "Content-Transfer-Encoding: base64",
        "",
        Convert.ToBase64String(Png),
        "--b1",
        "Content-Type: application/octet-stream",
        "Content-Disposition: attachment; filename=\"tool.exe\"",
        "",
        "MZ",
        "--b1--",
        ""));

    private static DroppedFiles Drop(params DroppedFile[] files) => new(files.Length, files);

    private static DroppedFile Eml(byte[] bytes, string name = "a.eml") => new(name, bytes.Length, bytes);

    // AC-3, AC-4, AC-5, AC-6: the note mail/2026-12-25 Hello is made with the mail folder, its attachments and people.
    [Fact]
    public async Task ImportMail_CreatesNoteAttachmentsAndPeople()
    {
        await data.RefreshAsync();

        ActionResult result = await data.Actions!.ImportMail(Drop(Eml(SampleMail())));

        Assert.Equal((ActionKind.Done, "mail/2026-12-25 Hello"), (result.Kind, result.Text));
        Assert.Equal("# mail\n", Read("mail.md"));
        Assert.Equal(
            "# 2026-12-25 Hello\n\n" +
            "- From: @[Anna Schmidt]\n" +
            "- To: @[Ben Ott]\n" +
            "- Date: 2026-12-25 10:30\n" +
            "- Subject: Hello\n" +
            "- Attachments: [plan.pdf](.attachments/plan.pdf), ![shot.png](.attachments/shot.png)\n" +
            "- Not kept: tool.exe\n" +
            "\n```text\nHi Ben, write to (address).\n```\n",
            Read(Path.Combine("mail", "2026-12-25 Hello.md")));
        Assert.Equal(["plan.pdf", "shot.png"],
            Directory.GetFiles(Path.Combine(data.Root, "mail", ".attachments")).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Equal(Pdf, File.ReadAllBytes(Path.Combine(data.Root, "mail", ".attachments", "plan.pdf")));
        Assert.Equal("# Anna Schmidt\n\naliases::\naffiliation::\nrole::\n", Read(Path.Combine("people", "Anna Schmidt.md")));
        Assert.Equal("# Ben Ott\n\naliases::\naffiliation::\nrole::\n", Read(Path.Combine("people", "Ben Ott.md")));
        Assert.Equal(["Anna Schmidt.md", "Ben Ott.md"],
            Directory.GetFiles(Path.Combine(data.Root, "people")).Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    // AC-3: the same mail a second time gets a number; the existing mail note is unchanged.
    [Fact]
    public async Task ImportMail_NameClash_GetsNumber()
    {
        await data.RefreshAsync();
        await data.Actions!.ImportMail(Drop(Eml(SampleMail())));
        string first = Read(Path.Combine("mail", "2026-12-25 Hello.md"));

        ActionResult again = await data.Actions.ImportMail(Drop(Eml(SampleMail())));

        Assert.Equal((ActionKind.Done, "mail/2026-12-25 Hello 2"), (again.Kind, again.Text));
        Assert.StartsWith("# 2026-12-25 Hello 2\n", Read(Path.Combine("mail", "2026-12-25 Hello 2.md")));
        Assert.Equal(first, Read(Path.Combine("mail", "2026-12-25 Hello.md")));
    }

    // AC-5: an existing person page and an alias are reused unchanged.
    [Fact]
    public async Task ImportMail_ExistingPeople_Reused()
    {
        data.WriteNote("people", "# people\n");
        Directory.CreateDirectory(Path.Combine(data.Root, "people"));
        File.WriteAllText(Path.Combine(data.Root, "people", "Anna Schmidt.md"), "# Anna Schmidt\n\nMy notes.\n");
        File.WriteAllText(Path.Combine(data.Root, "people", "Benjamin Ott.md"), "# Benjamin Ott\n\naliases:: Ben Ott\n");
        await data.RefreshAsync();

        ActionResult result = await data.Actions!.ImportMail(Drop(Eml(SampleMail())));

        Assert.Equal(ActionKind.Done, result.Kind);
        Assert.Equal("# Anna Schmidt\n\nMy notes.\n", Read(Path.Combine("people", "Anna Schmidt.md")));
        Assert.Equal("# Benjamin Ott\n\naliases:: Ben Ott\n", Read(Path.Combine("people", "Benjamin Ott.md")));
        Assert.Equal(["Anna Schmidt.md", "Benjamin Ott.md"],
            Directory.GetFiles(Path.Combine(data.Root, "people")).Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    // AC-7: no created file holds an address or an '@' other than a mention start.
    [Fact]
    public async Task ImportMail_NoAddressInAnyFile()
    {
        await data.RefreshAsync();
        SortedDictionary<string, string> before = Files();

        byte[] mail = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(SampleMail("Re: from anna@example.com"))
            .Replace("filename=\"plan.pdf\"", "filename=\"anna@example.com.pdf\"", StringComparison.Ordinal));
        await data.Actions!.ImportMail(Drop(Eml(mail)));

        // Round 2: a kept attachment's stored name (and so its link) hides the address in its file name too.
        string[] added = [.. Files().Keys.Where(k => !before.ContainsKey(k))];
        Assert.Contains(added, k => k.EndsWith(".pdf", StringComparison.Ordinal));
        Assert.DoesNotContain(added, k => k.Contains("example", StringComparison.OrdinalIgnoreCase));
        foreach ((string path, string _) in Files().Where(f => !before.ContainsKey(f.Key) && f.Key.EndsWith(".md", StringComparison.Ordinal)))
        {
            string text = File.ReadAllText(Path.Combine(data.Root, path));
            Assert.DoesNotContain("example.com", text);
            Assert.Equal(text.Split("@[").Length - 1, text.Count(c => c == '@'));
        }
    }

    // AC-8: the dropped bytes are equal before and after the import.
    [Fact]
    public async Task ImportMail_BytesUnchanged()
    {
        await data.RefreshAsync();
        byte[] bytes = SampleMail();
        byte[] copy = [.. bytes];

        await data.Actions!.ImportMail(Drop(Eml(bytes)));

        Assert.Equal(copy, bytes);
    }

    // AC-3: a file over 10 MiB is refused and nothing is written.
    [Fact]
    public async Task ImportMail_TooLarge_Refused()
    {
        await data.RefreshAsync();
        SortedDictionary<string, string> before = Files();

        ActionResult result = await data.Actions!.ImportMail(Drop(new DroppedFile("big.eml", NoteAttachments.MaxBytes + 1, null)));

        Assert.Equal((ActionKind.Refused, DesktopActions.MailTooLargeText), (result.Kind, result.Text));
        Assert.Equal(before, Files());
    }

    // AC-10: an .eml with another file, or a count that is not one, is refused and nothing is written.
    [Fact]
    public async Task ImportMail_WithOtherFiles_RefusedNothingWritten()
    {
        await data.RefreshAsync();
        SortedDictionary<string, string> before = Files();

        ActionResult mixed = await data.Actions!.ImportMail(
            new DroppedFiles(2, [Eml(SampleMail()), new DroppedFile("b.pdf", Pdf.Length, Pdf)]));
        ActionResult counted = await data.Actions.ImportMail(new DroppedFiles(2, [Eml(SampleMail())]));

        Assert.Equal((ActionKind.Refused, DesktopActions.MailOneFileText), (mixed.Kind, mixed.Text));
        Assert.Equal((ActionKind.Refused, DesktopActions.MailOneFileText), (counted.Kind, counted.Text));
        Assert.Equal(before, Files());
        Assert.False(Directory.Exists(Path.Combine(data.Root, "mail")));
        Assert.False(Directory.Exists(Path.Combine(data.Root, "people")));
    }

    // AC-10: bytes that are no mail are refused as unreadable and nothing is written.
    [Theory]
    [InlineData("a.eml", false)]
    [InlineData("a.eml", true)]
    [InlineData("a.txt", false)]
    public async Task ImportMail_Unreadable_Refused(string name, bool nullBytes)
    {
        await data.RefreshAsync();
        SortedDictionary<string, string> before = Files();
        byte[]? bytes = name.EndsWith(".txt", StringComparison.Ordinal) ? SampleMail() : nullBytes ? null : Png;

        ActionResult result = await data.Actions!.ImportMail(Drop(new DroppedFile(name, bytes?.Length ?? 5, bytes)));

        Assert.Equal((ActionKind.Refused, DesktopActions.MailUnreadableText), (result.Kind, result.Text));
        Assert.Equal(before, Files());
    }

    // AC-9: a sensitive top-level mail note is refused, nothing written, no key-store call.
    [Fact]
    public async Task ImportMail_SensitiveMailNote_Refused()
    {
        data.Keys = FakeKeyStore.Ready();
        data.WriteSensitive("mail", "# mail\n");
        await data.RefreshAsync();
        SortedDictionary<string, string> before = Files();

        ActionResult result = await data.Actions!.ImportMail(Drop(Eml(SampleMail())));

        Assert.Equal((ActionKind.Refused, DesktopActions.MailSealedText), (result.Kind, result.Text));
        Assert.Equal(before, Files());
        Assert.Equal(0, data.Keys.Agrees);
    }

    // AC-9: a sensitive people note leaves the mentions in place and creates no page.
    [Fact]
    public async Task ImportMail_SensitivePeople_MentionsNoPages()
    {
        data.Keys = FakeKeyStore.Ready();
        data.WriteSensitive("people", "# people\n");
        await data.RefreshAsync();

        ActionResult result = await data.Actions!.ImportMail(Drop(Eml(SampleMail())));

        Assert.Equal(ActionKind.Done, result.Kind);
        Assert.Contains("- From: @[Anna Schmidt]\n", Read(Path.Combine("mail", "2026-12-25 Hello.md")));
        Assert.False(Directory.Exists(Path.Combine(data.Root, "people")));
        Assert.Equal(0, data.Keys.Agrees);
    }

    // AC-4: past 20 attachments the rest are listed as not kept.
    [Fact]
    public async Task ImportMail_OverTwentyAttachments_RestNotKept()
    {
        await data.RefreshAsync();
        StringBuilder mail = new StringBuilder("From: Anna <a@example.com>\r\nSubject: Many\r\nDate: Fri, 25 Dec 2026 10:30:00 +0100\r\n");
        mail.Append("Content-Type: multipart/mixed; boundary=m\r\n\r\n");
        for (int i = 1; i <= 22; i++)
        {
            mail.Append("--m\r\nContent-Type: application/pdf\r\nContent-Disposition: attachment; filename=f")
                .Append(i).Append(".pdf\r\n\r\n%PDF-\r\n");
        }

        mail.Append("--m--\r\n");

        ActionResult result = await data.Actions!.ImportMail(Drop(Eml(Encoding.UTF8.GetBytes(mail.ToString()))));

        Assert.Equal(ActionKind.Done, result.Kind);
        Assert.Contains("- Not kept: f21.pdf, f22.pdf\n", Read(Path.Combine("mail", "2026-12-25 Many.md")));
        Assert.Equal(MailNote.MaxKept, Directory.GetFiles(Path.Combine(data.Root, "mail", ".attachments")).Length);
    }

    private string Read(string relative) => File.ReadAllText(Path.Combine(data.Root, relative));

    private SortedDictionary<string, string> Files() => FileSnapshot.Take(data.Root, "context.db");
}
