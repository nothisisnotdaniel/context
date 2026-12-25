namespace Context.Tests;

// 354 AC-8: DesktopActions.OpenWebLink and WebLink.TryParse, with FakeUrlLauncher; the note launcher is never used.
public sealed class WebLinkActionsTests : IDisposable
{
    private readonly DesktopFixture data = new();

    public void Dispose() => data.Dispose();

    public static TheoryData<string> Refused() => new(
        string.Empty,
        "https://example.com/" + new string('a', WebLink.MaxLength),
        "https://example.com/a b",
        "https://example.com/a\tb",
        "https://example.com/a\u0007b",
        "https://example.com/a\u0085b",
        "example.com/page",
        "/etc/passwd",
        "notes/a.md",
        "other.md",
        "javascript:alert(1)",
        "JavaScript:alert(1)",
        "file:///etc/passwd",
        "data:text/html,x",
        "ftp://example.com/a",
        "vbscript:msgbox(1)",
        "https://",
        "https:///path",
        "http:example.com",
        "https://a@b.com",
        "https://user:pass@example.com/",
        ".attachments/x.pdf");

    // AC-8: an http, https or mailto URL is opened once with the parsed Uri, and nothing else happens.
    [Theory]
    [InlineData("https://example.com/a?b=1", "https://example.com/a?b=1")]
    [InlineData("HTTP://Example.com", "http://example.com/")]
    [InlineData("mailto:a@b.c", "mailto:a@b.c")]
    public async Task OpenWebLink_WebUrl_OpensOnce(string href, string absolute)
    {
        data.WriteNote("Plan", "# Plan\n");
        await data.RefreshAsync();
        SortedDictionary<string, string> before = Files();
        int builds = data.State!.Builds;

        ActionResult result = await data.Actions!.OpenWebLink(href);

        Assert.Equal(ActionKind.Done, result.Kind);
        Uri opened = Assert.Single(data.UrlLauncher.Opened);
        Assert.Equal(new Uri(href), opened);
        Assert.Equal(absolute, opened.AbsoluteUri);
        Assert.Empty(data.Launcher.Launched);
        Assert.Equal(before, Files());
        Assert.Equal(builds, data.State.Builds);
    }

    // AC-8: anything else is refused with the fixed text and never launched.
    [Theory]
    [MemberData(nameof(Refused))]
    public async Task OpenWebLink_NotAWebUrl_RefusedNeverLaunched(string href)
    {
        await data.RefreshAsync();
        SortedDictionary<string, string> before = Files();
        int builds = data.State!.Builds;

        ActionResult result = await data.Actions!.OpenWebLink(href);

        Assert.Equal(ActionKind.Refused, result.Kind);
        Assert.Equal("Can't open this link.", result.Text);
        Assert.Empty(data.UrlLauncher.Opened);
        Assert.Empty(data.Launcher.Launched);
        Assert.Equal(before, Files());
        Assert.Equal(builds, data.State.Builds);
    }

    // AC-8: null is refused too.
    [Fact]
    public async Task OpenWebLink_Null_Refused()
    {
        await data.RefreshAsync();

        ActionResult result = await data.Actions!.OpenWebLink(null);

        Assert.Equal(ActionKind.Refused, result.Kind);
        Assert.Equal(DesktopActions.OpenWebLinkText, result.Text);
        Assert.Empty(data.UrlLauncher.Opened);
    }

    // AC-8: a launcher that throws gives Failed with the same fixed text, not the exception's.
    [Fact]
    public async Task OpenWebLink_LauncherThrows_FailedFixedText()
    {
        await data.RefreshAsync();
        data.UrlLauncher.Throws = new InvalidOperationException("secret detail");

        ActionResult result = await data.Actions!.OpenWebLink("https://example.com/");

        Assert.Equal(ActionKind.Failed, result.Kind);
        Assert.Equal("Can't open this link.", result.Text);
        Assert.Single(data.UrlLauncher.Opened);
        Assert.Empty(data.Launcher.Launched);
    }

    // AC-8: the rule itself, at the length limit.
    [Fact]
    public void TryParse_LengthLimit()
    {
        string prefix = "https://example.com/";
        Assert.True(WebLink.TryParse(prefix + new string('a', WebLink.MaxLength - prefix.Length), out _));
        Assert.False(WebLink.TryParse(prefix + new string('a', WebLink.MaxLength - prefix.Length + 1), out _));
        Assert.False(WebLink.TryParse(null, out _));
    }

    // Review nit (code 1): a bare "mailto:" with no address is accepted (the mail app opens an empty message), pinned
    // so a change in Uri.TryCreate shows up here.
    [Fact]
    public void TryParse_BareMailto_Pinned()
    {
        Assert.True(WebLink.TryParse("mailto:", out Uri uri));
        Assert.Equal("mailto", uri.Scheme);
    }

    // Job 897 AC-5/AC-11: a link with an invisible character is refused (C# side), a joined emoji is still accepted.
    [Fact]
    public void TryParse_InvisibleCharacters_Refused()
    {
        Assert.False(WebLink.TryParse("https://exa\u200Bmple.com", out _));
        Assert.False(WebLink.TryParse("https://a.b/\u202Ex", out _));
        Assert.False(WebLink.TryParse("https://a.b/\uD800x", out _));
        Assert.False(WebLink.TryParse("https://a.b/x\uDC00", out _));
        Assert.False(WebLink.TryParse("https://a.b/\U000E0041", out _));
        Assert.True(WebLink.TryParse("https://example.com/\U0001F469\u200D\U0001F4BB", out _));
    }

    // Job 897 AC-5: OpenWebLink refuses it with the fixed text and never launches.
    [Fact]
    public async Task OpenWebLink_InvisibleCharacter_RefusedNeverLaunched()
    {
        await data.RefreshAsync();

        ActionResult result = await data.Actions!.OpenWebLink("https://exa\u200Bmple.com");

        Assert.Equal(ActionKind.Refused, result.Kind);
        Assert.Equal("Can't open this link.", result.Text);
        Assert.Empty(data.UrlLauncher.Opened);
    }

    // Job 918 AC-1/AC-7: a mailto link keeps only to, cc, bcc, subject and body as written; attach, Attachment,
    // %61ttach, in-reply-to and unknown fields go, and with nothing kept the "?" goes too.
    [Theory]
    [InlineData(
        "mailto:a@b.c?to=x@y.z&cc=c@d.e&bcc=f@g.h&subject=S&body=B&attach=/p&Attachment=/p&%61ttach=/p&in-reply-to=%3Cm%3E&x-foo=1",
        "mailto:a@b.c?to=x@y.z&cc=c@d.e&bcc=f@g.h&subject=S&body=B")]
    [InlineData("mailto:a@b.c?attach=/p", "mailto:a@b.c")]
    [InlineData("mailto:a@b.c?Attachment=/p&in-reply-to=%3Cm%3E&x-foo=1", "mailto:a@b.c")]
    [InlineData("mailto:a@b.c?subject=Hi%20there&body=a%26b", "mailto:a@b.c?subject=Hi%20there&body=a%26b")]
    [InlineData("https://e.com/?attach=1", "https://e.com/?attach=1")]
    public void TryParse_Mailto_KeepsOnlyTheMailFields(string href, string original)
    {
        Assert.True(WebLink.TryParse(href, out Uri uri));
        Assert.Equal(original, uri.OriginalString);
    }

    // Job 918 (review-security 1): the shell gets AbsoluteUri, so an encoded & = ? # in a kept value or in the address
    // stays encoded and cannot bring back an attach field.
    [Theory]
    [InlineData("mailto:a@b.c?subject=x%26attach%3D/etc/passwd")]
    [InlineData("mailto:a%3Fattach=p@b.c")]
    [InlineData("mailto:a@b.c?body=x%23y%3Fz")]
    public void TryParse_Mailto_EncodedSeparatorsStayEncoded(string href)
    {
        Assert.True(WebLink.TryParse(href, out Uri uri));
        Assert.Equal(href, uri.AbsoluteUri);
    }

    // Job 918 AC-7: the launcher gets the cleaned mailto link once, Done with no message; https is opened unchanged.
    [Theory]
    [InlineData("mailto:a@b.c?attach=/etc/passwd&subject=Hi", "mailto:a@b.c?subject=Hi")]
    [InlineData("https://e.com/?attach=1", "https://e.com/?attach=1")]
    public async Task OpenWebLink_Mailto_OpensTheCleanedLink(string href, string opened)
    {
        await data.RefreshAsync();

        ActionResult result = await data.Actions!.OpenWebLink(href);

        Assert.Equal(ActionKind.Done, result.Kind);
        Assert.Equal(string.Empty, result.Text);
        Uri launched = Assert.Single(data.UrlLauncher.Opened);
        Assert.Equal(opened, launched.OriginalString);
        Assert.Equal(new Uri(opened), launched);
        Assert.Empty(data.Launcher.Launched);
    }

    private SortedDictionary<string, string> Files() => FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName);
}
