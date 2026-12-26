using System.Diagnostics;
using System.Text;

namespace Context.Tests;

// 1002 AC-2: an HTML-only body becomes plain text with no script content and no remote URL kept.
public sealed class MailHtmlTextTests
{
    // AC-2: scripts, styles, image and link URLs go; text, line breaks and list items stay.
    [Fact]
    public void ToText_DropsScriptsAndUrls()
    {
        string html =
            "<html><head><title>T</title><style>p { color: red }</style></head><body>" +
            "<script>alert(1)</script><p>Hello&nbsp;<b>world</b> &amp; you</p>" +
            "<img src=\"https://t.example/p.png\"><a href=\"https://x\">text</a><br>next line" +
            "<ul><li>one</li><li>two</li></ul><!-- hidden https://c --><div>a < b</div></body></html>";

        string text = MailHtmlText.ToText(html);

        Assert.Equal(["Hello world & you", "text", "next line", "- one", "- two", "a < b"],
            text.Replace('\u00a0', ' ').Split('\n').Where(l => l.Length > 0));
        Assert.Contains("text\nnext line", text);
        Assert.DoesNotContain("alert", text);
        Assert.DoesNotContain("https://", text);
        Assert.DoesNotContain("color", text);
        Assert.DoesNotContain("hidden", text);
    }

    // AC-2: no tag survives, and blank lines are capped at one empty line in a row.
    [Fact]
    public void ToText_NoTags_OneEmptyLine()
    {
        string text = MailHtmlText.ToText("<p>a</p><p></p><p></p><div><br><br><br>b</div><iframe src=\"https://f\">x</iframe>");

        Assert.DoesNotContain("<", text);
        Assert.DoesNotContain("\n\n\n", text);
        Assert.DoesNotContain("x", text);
        Assert.StartsWith("a", text);
        Assert.EndsWith("b", text);
    }

    // AC-2: a 1 MB input of unclosed tags and quotes completes quickly (no backtracking blow-up).
    [Fact]
    public void ToText_LargeInputCompletes()
    {
        StringBuilder html = new StringBuilder();
        while (html.Length < 1_000_000)
        {
            html.Append("<div class=\"a\" <b>word <script x='").Append("<p>text</p>");
        }

        Stopwatch watch = Stopwatch.StartNew();
        string text = MailHtmlText.ToText(html.ToString());
        watch.Stop();

        Assert.DoesNotContain("<script", text);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"Took {watch.Elapsed}.");
    }
}
