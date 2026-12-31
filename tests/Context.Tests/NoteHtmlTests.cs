using System.Diagnostics;
using System.Text;

namespace Context.Tests;

// 250 AC-1 to AC-7: NoteHtml.Render, the page Share writes. Pure: images come from a fake resolver, except in one test
// with real attachments in a temp folder.
public sealed class NoteHtmlTests
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];

    private static readonly Func<string, ResolvedAttachment?> NoImages = _ => null;

    // 438 AC-3: long lines in a fenced block wrap on the shared page; no horizontal scroll bar on pre.
    [Fact]
    public void Render_CodeBlock_PreWraps()
    {
        string html = NoteHtml.Render("Note", "```\n" + new string('x', 500) + "\n```\n", NoImages, leaveOutPrivate: true).Html;

        System.Text.RegularExpressions.Match pre = System.Text.RegularExpressions.Regex.Match(html, @"(?m)^pre \{([^}]*)\}");
        Assert.True(pre.Success);
        Assert.Contains("white-space: pre-wrap", pre.Groups[1].Value, StringComparison.Ordinal);
        Assert.Contains("overflow-wrap: anywhere", pre.Groups[1].Value, StringComparison.Ordinal);
        Assert.DoesNotContain("overflow-x", pre.Groups[1].Value, StringComparison.Ordinal);
        Assert.Contains(new string('x', 500), html, StringComparison.Ordinal);
    }

    // AC-1: the page's frame: doctype, charset, the CSP, the encoded title, one inline style and no script.
    [Fact]
    public void Render_Page_HasDoctypeCharsetCspTitleAndOneStyle()
    {
        string html = NoteHtml.Render("Plan <b>&</b> \"x\"", "Text\n", NoImages, leaveOutPrivate: true).Html;

        Assert.StartsWith("<!DOCTYPE html>\n<html>\n<head>\n<meta charset=\"utf-8\">\n", html, StringComparison.Ordinal);
        Assert.Contains(
            "<meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; img-src data:; style-src 'unsafe-inline'\">",
            html,
            StringComparison.Ordinal);
        Assert.Contains("<title>Plan &lt;b&gt;&amp;&lt;/b&gt; &quot;x&quot;</title>", html, StringComparison.Ordinal);
        Assert.Equal(1, Count(html, "<style>"));
        Assert.Equal(1, Count(html, "</style>"));
        Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith("</html>\n", html, StringComparison.Ordinal);
    }

    // AC-2: headings h1 to h6; seven # is a paragraph.
    [Fact]
    public void Render_Headings()
    {
        string body = Body("# One\n## Two\n### Three\n#### Four\n##### Five\n###### Six\n####### Seven\n");

        Assert.Equal(
            "<h1>One</h1>\n<h2>Two</h2>\n<h3>Three</h3>\n<h4>Four</h4>\n<h5>Five</h5>\n<h6>Six</h6>\n<p>####### Seven</p>\n",
            body);
    }

    // AC-2: paragraphs are split by blank lines; lines in one paragraph stay together.
    [Fact]
    public void Render_Paragraphs()
    {
        Assert.Equal("<p>one\ntwo</p>\n<p>three</p>\n", Body("one\ntwo\n\nthree\n"));
    }

    // AC-2: lists nest by indentation, numbered lists keep their start, task items show ☐ and ☑.
    [Fact]
    public void Render_Lists_NestedOrderedAndTasks()
    {
        string body = Body("- a\n  - b\n- c\n\n3. x\n4. y\n\n- [ ] open\n- [x] done\n");

        Assert.Equal(
            "<ul>\n<li>a\n<ul>\n<li>b</li>\n</ul>\n</li>\n<li>c</li>\n</ul>\n"
            + "<ol start=\"3\">\n<li>x</li>\n<li>y</li>\n</ol>\n"
            + "<ul>\n<li>☐ open</li>\n<li>☑ done</li>\n</ul>\n",
            body);
    }

    // AC-2: quotes, fenced code, inline code, strong and emphasis.
    [Fact]
    public void Render_QuoteCodeStrongEmphasis()
    {
        string body = Body("> said\n\n```\nif (a < b)\n  **x**\n```\n\nuse `a<b` and **bold** and *it* and _it2_\n");

        Assert.Equal(
            "<blockquote>\n<p>said</p>\n</blockquote>\n"
            + "<pre><code>if (a &lt; b)\n  **x**</code></pre>\n"
            + "<p>use <code>a&lt;b</code> and <strong>bold</strong> and <em>it</em> and <em>it2</em></p>\n",
            body);
    }

    // 594 AC-6: bold and italic in list items, nested too, render inside the <li> elements.
    [Fact]
    public void Render_ListItems_StrongAndEmphasis()
    {
        string body = Body("- a **b** *c*\n  - *d*\n");

        Assert.Equal(
            "<ul>\n<li>a <strong>b</strong> <em>c</em>\n<ul>\n<li><em>d</em></li>\n</ul>\n</li>\n</ul>\n",
            body);
    }

    // 594 AC-6: "- > quote" is a quote inside the list item, with the inline pass applied and the text still encoded.
    [Fact]
    public void Render_ListItemQuote_IsBlockquoteInItem()
    {
        string body = Body("- > quote **b**\n- plain\n");

        Assert.Contains("<ul>\n<li><blockquote><p>quote <strong>b</strong></p></blockquote></li>\n<li>plain</li>\n</ul>", body);
        Assert.Contains("<li><blockquote><p>&lt;x&gt;</p></blockquote></li>", Body("- > <x>\n"));
        Assert.Contains("li > blockquote, li > blockquote > p { margin-bottom: 0; }", NoteHtml.Render("Note", "- > q\n", NoImages, true).Html);
    }

    // AC-2: a table, or anything else not listed, is a paragraph of its text.
    [Fact]
    public void Render_Table_IsAParagraph()
    {
        Assert.Equal("<p>| a | b |\n| - | - |\n| 1 | 2 |</p>\n", Body("| a | b |\n| - | - |\n| 1 | 2 |\n"));
    }

    // AC-3: raw HTML and script-like text are shown as text, in every kind of block.
    [Theory]
    [InlineData("<script>alert(1)</script>")]
    [InlineData("<img src=x onerror=alert(1)>")]
    [InlineData("# <script>alert(1)</script>")]
    [InlineData("- <iframe src=\"https://evil.example\"></iframe>")]
    [InlineData("> <svg onload=alert(1)>")]
    [InlineData("```\n</code></pre><script>alert(1)</script>\n```")]
    [InlineData("`</code><script>x</script>`")]
    [InlineData("**<b onclick=alert(1)>x</b>**")]
    [InlineData("[<script>x</script>](https://example.com)")]
    [InlineData("[x](https://example.com/\"onmouseover=\"alert(1))")]
    [InlineData("![<script>](.attachments/a.png)")]
    [InlineData("<!-- comment --> &amp; &lt;")]
    [InlineData("#[<script>] @[<b>Ann</b>] [[<i>Note</i>]]")]
    public void Render_RawHtml_IsEncoded(string text)
    {
        string body = Body(text + "\n");

        Assert.DoesNotContain("<script", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<img", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<iframe", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<svg", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<b ", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<b>", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<i>", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<!--", body, StringComparison.Ordinal);
        Assert.DoesNotContain("\"onmouseover", body, StringComparison.Ordinal);
    }

    // AC-3: the encoded text reads back as written.
    [Fact]
    public void Render_Text_EncodedExactly()
    {
        Assert.Equal("<p>a &lt;b&gt; &amp; &quot;c&quot; &#39;d&#39;</p>\n", Body("a <b> & \"c\" 'd'\n"));
    }

    // AC-4: tags show as TagParser.Format, links as their target, mentions as the name; none is a link.
    [Fact]
    public void Render_TagsLinksMentions_ArePlainText()
    {
        string body = Body("See #Work and #[big plan], [[Plan]], [[Plan#Goals]] with @[Ann Lee].\n");

        Assert.Equal("<p>See #work and #[big plan], Plan, Plan#Goals with Ann Lee.</p>\n", body);
        Assert.DoesNotContain("<a", body, StringComparison.Ordinal);
    }

    // AC-4: inside code they stay as written.
    [Fact]
    public void Render_TagsLinksMentions_InCode_StayAsWritten()
    {
        string body = Body("`#Work [[Plan]] @[Ann]`\n\n```\n#Work [[Plan]] @[Ann]\n```\n");

        Assert.Equal(
            "<p><code>#Work [[Plan]] @[Ann]</code></p>\n<pre><code>#Work [[Plan]] @[Ann]</code></pre>\n", body);
    }

    // 263 AC-10: a Mermaid fence is still shared as plain code with its text, never as a diagram.
    [Fact]
    public void Render_MermaidFence_IsPlainCode()
    {
        Assert.Equal("<pre><code>graph TD\n  A --&gt; B</code></pre>\n", Body("```mermaid\ngraph TD\n  A --> B\n```\n"));
    }

    // AC-5: http, https and mailto (any case) become links; the text inside is encoded.
    [Theory]
    [InlineData("https://example.com/a?b=1&c=2", "https://example.com/a?b=1&amp;c=2")]
    [InlineData("HTTP://example.com", "HTTP://example.com")]
    [InlineData("mailto:ann@example.com", "mailto:ann@example.com")]
    [InlineData("MailTo:ann@example.com", "MailTo:ann@example.com")]
    public void Render_SafeLink_IsAnAnchor(string url, string href)
    {
        Assert.Equal($"<p>go <a href=\"{href}\">there</a></p>\n", Body($"go [there]({url})\n"));
    }

    // Job 918 AC-2: a shared mailto link keeps only to, cc, bcc, subject and body; an https link keeps its query.
    [Theory]
    [InlineData("mailto:a@b.c?subject=Hi&attach=/etc/passwd", "mailto:a@b.c?subject=Hi")]
    [InlineData("mailto:a@b.c?attach=x", "mailto:a@b.c")]
    [InlineData(
        "mailto:a@b.c?to=x@y.z&cc=c@d.e&bcc=f@g.h&subject=S&body=B&Attachment=/p&%61ttach=/p&in-reply-to=%3Cm%3E&x-foo=1",
        "mailto:a@b.c?to=x@y.z&amp;cc=c@d.e&amp;bcc=f@g.h&amp;subject=S&amp;body=B")]
    [InlineData("https://e.com/?attach=1", "https://e.com/?attach=1")]
    public void Render_MailtoLink_KeepsOnlyTheMailFields(string url, string href)
    {
        Assert.Equal($"<p>go <a href=\"{href}\">there</a></p>\n", Body($"go [there]({url})\n"));
    }

    // AC-5: any other scheme, or no scheme, shows only the text.
    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("JaVaScRiPt:alert(1)")]
    [InlineData("data:text/html,<script>x</script>")]
    [InlineData("vbscript:x")]
    [InlineData("file:///etc/passwd")]
    [InlineData("Other note")]
    [InlineData("//evil.example")]
    [InlineData(" javascript:alert(1)")]
    public void Render_UnsafeLink_ShowsOnlyText(string url)
    {
        string body = Body($"go [there]({url})\n");

        // A ")" inside the target ends it early, as in Markdown; what is left is text.
        Assert.StartsWith("<p>go there", body, StringComparison.Ordinal);
        Assert.DoesNotContain("<a", body, StringComparison.Ordinal);
        Assert.DoesNotContain("href", body, StringComparison.Ordinal);
        Assert.DoesNotContain(":", body, StringComparison.Ordinal);
    }

    // AC-6: a resolved attachment image is embedded as a data: URL with its alt.
    [Fact]
    public void Render_ResolvedImage_IsDataUrl()
    {
        List<string> asked = [];
        string body = Body("![A <shot>](.attachments/shot.png)\n", src =>
        {
            asked.Add(src);
            return new ResolvedAttachment("unused", AttachmentType.Png, Png);
        });

        Assert.Equal(
            $"<p><img alt=\"A &lt;shot&gt;\" src=\"data:image/png;base64,{Convert.ToBase64String(Png)}\"></p>\n", body);
        Assert.Equal([".attachments/shot.png"], asked);
    }

    // AC-6: an unresolved image, a PDF and a remote image show [image: alt]; a remote one is never asked for.
    [Fact]
    public void Render_UnresolvedPdfAndRemoteImages_ShowAlt()
    {
        List<string> asked = [];
        SharedPage page = Page("![gone](.attachments/gone.png)\n\n![doc](.attachments/doc.pdf)\n\n![far](https://example.com/x.png)\n", src =>
        {
            asked.Add(src);
            return src.EndsWith(".pdf", StringComparison.Ordinal)
                ? new ResolvedAttachment("unused", AttachmentType.Pdf, Encoding.ASCII.GetBytes("%PDF-1.7"))
                : null;
        });
        string body = Body(page);

        // 910 AC-7: images left out for these reasons are not counted against the total cap.
        Assert.Equal(0, page.LeftOut);

        Assert.Equal("<p>[image: gone]</p>\n<p>[image: doc]</p>\n<p>[image: far]</p>\n", body);
        Assert.DoesNotContain("https://example.com/x.png", asked);
        Assert.DoesNotContain("<img", body, StringComparison.Ordinal);
    }

    // AC-6: images beyond the 20-image cap show [image: alt].
    [Fact]
    public void Render_ImagesOverTheCap_ShowAlt()
    {
        StringBuilder text = new StringBuilder();
        for (int i = 1; i <= NoteAttachments.MaxInlineImages + 2; i++)
        {
            text.Append("![i").Append(i).Append("](.attachments/i").Append(i).Append(".png)\n\n");
        }

        SharedPage page = Page(text.ToString(), _ => new ResolvedAttachment("unused", AttachmentType.Png, Png));
        string body = Body(page);

        // 910 AC-7: the 20-image cap is not the total cap, so nothing is counted as left out.
        Assert.Equal(0, page.LeftOut);
        Assert.Equal(NoteAttachments.MaxInlineImages, Count(body, "<img "));
        Assert.Contains("[image: i21]", body, StringComparison.Ordinal);
        Assert.Contains("[image: i22]", body, StringComparison.Ordinal);
        Assert.DoesNotContain("[image: i20]", body, StringComparison.Ordinal);
    }

    // AC-6: with real attachments in a temp folder: the PNG is embedded, the PDF shows its alt.
    [Fact]
    public void Render_RealAttachments_EmbedsImageOnly()
    {
        string parent = Path.Combine(Path.GetTempPath(), "context-share-" + Guid.NewGuid().ToString("N"));
        try
        {
            string root = Path.Combine(parent, "Context");
            Directory.CreateDirectory(root);
            NoteStore store = new NoteStore(root);
            File.WriteAllText(Path.Combine(root, "Plan.md"), "x\n");
            NoteAttachments attachments = new NoteAttachments(store);
            AttachmentAdd image = attachments.Add("Plan", "shot.png", Png);
            AttachmentAdd pdf = attachments.Add("Plan", "doc.pdf", Encoding.ASCII.GetBytes("%PDF-1.7\n%..."));

            string body = Body($"![shot]({image.Src})\n\n![doc]({pdf.Src})\n", src => attachments.TryResolve("Plan", src));

            Assert.Equal(
                $"<p><img alt=\"shot\" src=\"data:image/png;base64,{Convert.ToBase64String(Png)}\"></p>\n<p>[image: doc]</p>\n",
                body);
        }
        finally
        {
            if (Directory.Exists(parent))
            {
                Directory.Delete(parent, recursive: true);
            }
        }
    }

    // AC-7: with leaveOutPrivate the lines tagged #private are left out; code lines are not tags and stay.
    [Fact]
    public void Render_LeaveOutPrivate_DropsTaggedLines()
    {
        const string Text = "keep\nsecret #private\nalso #Private here\n- item #[private]\n`#private` in code\n```\n#private\n```\n";

        string body = Body(Text, NoImages, leaveOutPrivate: true);

        Assert.Equal("<p>keep\n<code>#private</code> in code</p>\n<pre><code>#private</code></pre>\n", body);
    }

    // 943 AC-12: shared HTML is unchanged by the ~~~ fence rule: a ~~~ block is drawn as text, so its #private line is
    // still left out, and after ```` ... ``` (RenderFence closes at ```) a #private line is drawn outside <pre> and left
    // out too.
    [Fact]
    public void Render_LeaveOutPrivate_FollowsRenderFence()
    {
        Assert.Equal("<p>keep\n~~~\n~~~</p>\n", Body("keep\n~~~\nsecret #private\n~~~\n"));
        Assert.Equal(
            "<pre><code>code</code></pre>\n<p>after</p>\n",
            Body("````\ncode\n```\nsecret #private\nafter\n"));
    }

    // AC-7: without it the lines stay, with the tag as plain text.
    [Fact]
    public void Render_KeepPrivate_ShowsTagAsText()
    {
        string body = Body("keep\nsecret #private\n", NoImages, leaveOutPrivate: false);

        Assert.Equal("<p>keep\nsecret #private</p>\n", body);
    }

    // AC-7 / AC-2: a 10,000-line note of #private lines and backticks renders in linear work: the output grows with
    // the input and every kept line is there. No timer: the counts are the check.
    [Fact]
    public void Render_LargeNote_RendersEveryLine()
    {
        StringBuilder text = new StringBuilder();
        for (int i = 0; i < 10_000; i++)
        {
            text.Append(i % 2 == 0 ? "line #private `a` `" : "kept ` * _ [ ** [[ @[ ").Append(i).Append('\n');
        }

        string dropped = Body(text.ToString(), NoImages, leaveOutPrivate: true);
        string kept = Body(text.ToString(), NoImages, leaveOutPrivate: false);

        Assert.Equal(5_000, Count(dropped, "kept "));
        Assert.Equal(0, Count(dropped, "line "));
        Assert.Equal(5_000, Count(kept, "#private"));
        Assert.Equal(5_000, Count(kept, "line "));
        Assert.True(kept.Length < text.Length * 8, "The page grows linearly with the note.");
    }

    // AC-6: nothing is fetched: a remote image source is never passed to the resolver.
    [Fact]
    public void Render_RemoteImage_NotResolved()
    {
        int calls = 0;
        Body("![x](http://example.com/a.png) ![y](//example.com/b.png)\n", _ =>
        {
            calls++;
            return null;
        });

        Assert.Equal(0, calls);
    }

    // 910 AC-1, AC-6: in render order, the image that would go over the total cap is left out and counted; a later,
    // smaller one that still fits (the total is then exactly the cap) is embedded.
    [Fact]
    public void Render_ImagesOverTotalCap_LeaveOutAndCount()
    {
        const long MiB = 1024 * 1024;
        Dictionary<string, byte[]> images = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        StringBuilder text = new StringBuilder();
        for (int i = 1; i <= 6; i++)
        {
            string src = $".attachments/i{i}.png";
            images[src] = PngOf(i <= 5 ? 6 * MiB : MiB);
            text.Append("![i").Append(i).Append("](").Append(src).Append(")\n\n");
        }

        SharedPage page = Page(text.ToString(), src => new ResolvedAttachment("unused", AttachmentType.Png, images[src]));
        string body = Body(page);

        string[] paragraphs = body.Split("</p>\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(6, paragraphs.Length);
        for (int i = 0; i < 4; i++)
        {
            Assert.StartsWith($"<p><img alt=\"i{i + 1}\"", paragraphs[i], StringComparison.Ordinal);
        }

        Assert.Equal("<p>[image: i5]", paragraphs[4]);
        Assert.StartsWith("<p><img alt=\"i6\"", paragraphs[5], StringComparison.Ordinal);
        Assert.Equal(1, page.LeftOut);
    }

    // 910 AC-6: images that sum to exactly the total cap are all embedded and none is counted.
    [Fact]
    public void Render_ImagesExactlyAtTotalCap_AllEmbedded()
    {
        byte[] half = PngOf(NoteHtml.MaxTotalImageBytes / 2);
        byte[] rest = PngOf(NoteHtml.MaxTotalImageBytes - half.Length);
        SharedPage page = Page("![a](.attachments/a.png)\n\n![b](.attachments/b.png)\n", src =>
            new ResolvedAttachment("unused", AttachmentType.Png, src.Contains("/a.", StringComparison.Ordinal) ? half : rest));
        string body = Body(page);

        Assert.Equal(2, Count(body, "<img "));
        Assert.DoesNotContain("[image:", body, StringComparison.Ordinal);
        Assert.Equal(0, page.LeftOut);
    }

    // 910 AC-2: one 9 MiB source written three times is resolved once, but each embedded occurrence counts: two fit,
    // the third would go over.
    [Fact]
    public void Render_RepeatedImage_CountsEachOccurrence()
    {
        byte[] nine = PngOf(9L * 1024 * 1024);
        int asked = 0;
        SharedPage page = Page("![alt](.attachments/big.png)\n\n![alt](.attachments/big.png)\n\n![alt](.attachments/big.png)\n", _ =>
        {
            asked++;
            return new ResolvedAttachment("unused", AttachmentType.Png, nine);
        });
        string body = Body(page);

        Assert.Equal(1, asked);
        Assert.Equal(2, Count(body, "<img "));
        Assert.Equal(1, Count(body, "[image: alt]"));
        Assert.EndsWith("<p>[image: alt]</p>\n", body, StringComparison.Ordinal);
        Assert.Equal(1, page.LeftOut);
    }

    // 910 AC-8: the total cap, the unchanged per-note limits, and SharedPage never formats its page text.
    [Fact]
    public void Limits_AndSharedPageToString()
    {
        Assert.Equal(25L * 1024 * 1024, NoteHtml.MaxTotalImageBytes);
        Assert.Equal(20, NoteAttachments.MaxInlineImages);
        Assert.Equal(10L * 1024 * 1024, NoteAttachments.MaxBytes);
        Assert.Equal("SharedPage", new SharedPage("<p>secret</p>", 3).ToString());
    }

    private static string Body(string text) => Body(text, NoImages, leaveOutPrivate: true);

    private static string Body(string text, Func<string, ResolvedAttachment?> resolve, bool leaveOutPrivate = true) =>
        Body(Page(text, resolve, leaveOutPrivate));

    private static SharedPage Page(string text, Func<string, ResolvedAttachment?> resolve, bool leaveOutPrivate = true) =>
        NoteHtml.Render("Note", text, resolve, leaveOutPrivate);

    // #339 AC-6: ForPdf adds one print style block before </head> and changes nothing else, also when the note's own text
    // looks like the end of the head; the CSP stays and there is no script.
    [Theory]
    [InlineData("# Plan\n\nText\n")]
    [InlineData("</head><style>x</style><script>x</script>\n")]
    [InlineData("")]
    public void ForPdf_AddsOnlyOnePrintStyle(string text)
    {
        string html = NoteHtml.Render("</head> Plan", text, NoImages, leaveOutPrivate: true).Html;

        string pdf = NoteHtml.ForPdf(html);

        int at = html.IndexOf("</head>", StringComparison.Ordinal);
        string style = pdf.Substring(at, pdf.Length - html.Length);
        Assert.Equal(html, pdf.Remove(at, style.Length));
        Assert.StartsWith("<style>\n@media print {\n", style, StringComparison.Ordinal);
        Assert.EndsWith("}\n</style>\n", style, StringComparison.Ordinal);
        Assert.Equal(1, Count(style, "<style>"));
        Assert.Equal(1, Count(pdf, "Content-Security-Policy"));
        Assert.DoesNotContain("<script", pdf, StringComparison.OrdinalIgnoreCase);
    }

    // #339 AC-6: the rules that keep a heading with what follows it, headings and images whole, and an image on one
    // page; and the one that prints the grey of code.
    [Fact]
    public void ForPdf_HasThePageBreakRules()
    {
        string html = NoteHtml.Render("Plan", "text\n", NoImages, leaveOutPrivate: true).Html;

        string pdf = NoteHtml.ForPdf(html);

        foreach (string rule in new[]
        {
            "h1, h2, h3, h4, h5, h6 { break-inside: avoid; break-after: avoid; }",
            "h1::after, h2::after, h3::after, h4::after, h5::after, h6::after "
                + "{ content: \"\"; display: block; height: 5rem; margin-bottom: -5rem; }",
            "img { break-inside: avoid; max-height: 190mm; }",
            "main { orphans: 3; widows: 2; }",
            "code, pre { -webkit-print-color-adjust: exact; print-color-adjust: exact; }",
            ":is(h1, h2, h3, h4, h5, h6) + p:has(> img) { display: inline-block;",
        })
        {
            Assert.Contains(rule, pdf, StringComparison.Ordinal);
            Assert.DoesNotContain(rule, html, StringComparison.Ordinal);
        }

        Assert.Throws<ArgumentException>(() => NoteHtml.ForPdf("no page"));
    }

    // A PNG (its signature first) of exactly the given number of bytes.
    private static byte[] PngOf(long length)
    {
        byte[] bytes = new byte[length];
        Png.AsSpan(0, 8).CopyTo(bytes);
        return bytes;
    }

    private static string Body(SharedPage page)
    {
        string html = page.Html;
        const string Open = "<main>\n";
        int start = html.IndexOf(Open, StringComparison.Ordinal) + Open.Length;
        int end = html.IndexOf("</main>", StringComparison.Ordinal);
        Debug.Assert(start >= Open.Length && end >= start, "The page has a main element.");
        return html[start..end];
    }

    private static int Count(string text, string part)
    {
        int count = 0;
        for (int i = text.IndexOf(part, StringComparison.Ordinal); i >= 0; i = text.IndexOf(part, i + part.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }

    // 1122 AC-3, AC-11: the page hides the backslash the editor added before a lone backtick exactly where the editor
    // does, also with the code on a later line of the paragraph; code stays code.
    [Theory]
    [InlineData("a \\` b `x`\n", "<p>a ` b <code>x</code></p>\n")]
    [InlineData("a \\` b `` a`b ``\n", "<p>a ` b <code> a`b </code></p>\n")]
    [InlineData("\\``x`\n", "<p>`<code>x</code></p>\n")]
    [InlineData("`a`\\` and `b`\n", "<p><code>a</code>` and <code>b</code></p>\n")]
    [InlineData("`a`\\` and ```c``d```\n", "<p><code>a</code>` and <code>c``d</code></p>\n")]
    [InlineData("a \\` b\nsee `x`\n", "<p>a ` b\nsee <code>x</code></p>\n")]
    [InlineData("# a \\` b `x`\n", "<h1>a ` b <code>x</code></h1>\n")]
    [InlineData("- a \\` b `x`\n", "<ul>\n<li>a ` b <code>x</code></li>\n</ul>\n")]
    [InlineData("[a \\` b](https://x.y) `x`\n", "<p><a href=\"https://x.y\">a ` b</a> <code>x</code></p>\n")]
    [InlineData("- > a \\` b `x`\n", "<ul>\n<li><blockquote><p>a ` b <code>x</code></p></blockquote></li>\n</ul>\n")]
    [InlineData("\\` a `x` \\` b `y`\n", "<p>` a <code>x</code> ` b <code>y</code></p>\n")]
    public void Render_AddedBackslash_Hidden(string text, string body)
    {
        Assert.Equal(body, Body(text));
    }

    // 1122 AC-11: any other \` still shows as typed: no code after it, code it can't pair with, code of another block.
    [Theory]
    [InlineData("a \\` b\n", "<p>a \\` b</p>\n")]
    [InlineData("`x` a \\` b\n", "<p><code>x</code> a \\` b</p>\n")]
    [InlineData("a \\` b ```c``d```\n", "<p>a \\` b <code>c``d</code></p>\n")]
    [InlineData("a \\` b\n\n`x`\n", "<p>a \\` b</p>\n<p><code>x</code></p>\n")]
    [InlineData("- a \\` b\n- `x`\n", "<ul>\n<li>a \\` b</li>\n<li><code>x</code></li>\n</ul>\n")]
    [InlineData("a \\\\` b\n", "<p>a \\\\` b</p>\n")]
    public void Render_OtherEscapedBacktick_Shown(string text, string body)
    {
        Assert.Equal(body, Body(text));
    }

    // 1122 AC-3, AC-11: a table is one paragraph on the page as in the editor, so backticks pair across its cells and
    // rows. CodeBlockBundleTests.EscapedBacktick_InTable_PairsAcrossCells has the same tables.
    [Theory]
    [InlineData("| h | i |\n|---|---|\n| p ` q | a \\` b `x` |\n", "<p>| h | i |\n|---|---|\n| p <code> q | a \\</code> b <code>x</code> |</p>\n")]
    [InlineData("| h | i |\n|---|---|\n| a \\` b | `x` |\n", "<p>| h | i |\n|---|---|\n| a ` b | <code>x</code> |</p>\n")]
    [InlineData("| h | i |\n|---|---|\n| a \\` b | c |\n| d | `x` |\n", "<p>| h | i |\n|---|---|\n| a ` b | c |\n| d | <code>x</code> |</p>\n")]
    public void Render_TableBackticks_PairAsInEditor(string text, string body)
    {
        Assert.Equal(body, Body(text));
    }

    // 1122 AC-11: a #private line after such a backtick is left out, and leaving a line out moves no hidden backslash.
    [Fact]
    public void Render_EscapedBacktickAndPrivate_LineLeftOut()
    {
        Assert.Equal("<p>keep</p>\n", Body("keep\n\\` #private `x`\n"));
        Assert.Equal(
            "<p>a ` b <code>w</code>\n<code>x</code> and ` c <code>y</code></p>\n",
            Body("a \\` b `w`\nno \\` #private `z`\n`x` and \\` c `y`\n"));
    }

    // 1122 AC-13: long lines of markers, brackets and nested images with an escaped backtick stay linear too (bounded by
    // the suite's hang timeout).
    [Theory]
    [InlineData("- ", "x \\` `y`", "")]
    [InlineData("> ", "x \\` `y`", "")]
    [InlineData("![", "\\` `y` ", "](u)")]
    [InlineData("[", "\\` `y` ", "](u)")]
    [InlineData("](a \"", "\\` `y`", "")]
    public void AddedBackslashes_RepeatedMarkup_IsLinear(string before, string middle, string after)
    {
        const int Times = 20_000;
        string text = string.Concat(Enumerable.Repeat(before, Times)) + string.Concat(Enumerable.Repeat(middle, Times))
            + string.Concat(Enumerable.Repeat(after, Times));

        Assert.True(AddedBackslashes.Find(text).Count <= 1);
    }

    // 1122 AC-13: one long line of lone backticks renders in linear time (bounded by the suite's hang timeout).
    [Fact]
    public void Render_ManyLoneBackticks_IsLinear()
    {
        string body = Body(string.Concat(Enumerable.Repeat("a \\` ", 20_000)) + "`x`\n");

        // As in the editor only the last one's backslash is an added one: the others would pair with each other.
        Assert.Equal(19_999, body.Count(c => c == '\\'));
        Assert.EndsWith("a ` <code>x</code></p>\n", body, StringComparison.Ordinal);
    }
}
