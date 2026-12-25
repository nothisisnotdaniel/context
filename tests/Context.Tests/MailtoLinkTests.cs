namespace Context.Tests;

// Job 918 AC-6: MailtoLink.Clean keeps only the to, cc, bcc, subject and body fields of a mailto link, as written.
public sealed class MailtoLinkTests
{
    [Theory]
    [InlineData("mailto:a@b.c?ATTACH=x", "mailto:a@b.c")]
    [InlineData("mailto:a@b.c?attach", "mailto:a@b.c")]
    [InlineData("mailto:a@b.c?subject=S&attach&body=B", "mailto:a@b.c?subject=S&body=B")]
    [InlineData("mailto:a@b.c?subject=S&&body=B", "mailto:a@b.c?subject=S&body=B")]
    [InlineData("mailto:a@b.c?=x&subject=S", "mailto:a@b.c?subject=S")]
    [InlineData("mailto:a@b.c?=x", "mailto:a@b.c")]
    [InlineData("mailto:a@b.c?", "mailto:a@b.c")]
    [InlineData("mailto:a@b.c?subject=Hi%20there&body=a%26b", "mailto:a@b.c?subject=Hi%20there&body=a%26b")]
    [InlineData("mailto:a@b.c?body=B&attach=/p&subject=S", "mailto:a@b.c?body=B&subject=S")]
    [InlineData("mailto:a@b.c?to=x@y.z&to=u@v.w", "mailto:a@b.c?to=x@y.z&to=u@v.w")]
    [InlineData("mailto:a@b.c?%73ubject=S&%61ttach=/p", "mailto:a@b.c?%73ubject=S")]
    [InlineData("mailto:a@b.c?Subject=S&BODY=B", "mailto:a@b.c?Subject=S&BODY=B")]
    [InlineData("mailto:", "mailto:")]
    [InlineData("mailto:a@b.c", "mailto:a@b.c")]
    [InlineData("MailTo:a@b.c?attach=/p&subject=S", "MailTo:a@b.c?subject=S")]
    [InlineData("MAILTO:a@b.c", "MAILTO:a@b.c")]
    [InlineData("mailto:a@b.c?subject=S#body=hidden", "mailto:a@b.c?subject=S")]
    [InlineData("mailto:a@b.c#x", "mailto:a@b.c")]
    [InlineData("http://e.com/?attach=1", "http://e.com/?attach=1")]
    [InlineData("https://e.com/?attach=1#f", "https://e.com/?attach=1#f")]
    [InlineData("HTTPS://e.com/a?attach=1&x", "HTTPS://e.com/a?attach=1&x")]
    [InlineData("ftp://e.com/?attach=1", "ftp://e.com/?attach=1")]
    [InlineData("notes/a.md?attach=1", "notes/a.md?attach=1")]
    [InlineData("", "")]
    public void Clean_KeepsOnlyTheMailFields(string href, string cleaned)
    {
        Assert.Equal(cleaned, MailtoLink.Clean(href));
    }
}
