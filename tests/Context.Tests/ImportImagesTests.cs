using System.Text;

namespace Context.Tests;

// 597 AC-1 to AC-5: finding and rewriting the image references of an imported Markdown file, on bytes only.
public sealed class ImportImagesTests
{
    private static readonly byte[] Bom = [0xEF, 0xBB, 0xBF];

    // AC-1: plain, titled and angle-bracket destinations, percent-decoded, with their exact byte ranges.
    [Fact]
    public void Find_ThreeForms_DestinationsAndRanges()
    {
        string text = "![a](img/pic.png)\n![b](./img/My%20Pic.jpg \"t\")\n![c](<img/other pic.webp>)\n";
        byte[] content = Encoding.UTF8.GetBytes(text);

        IReadOnlyList<ImportImageReference> found = ImportImages.Find(content);

        Assert.Equal(["img/pic.png", "./img/My Pic.jpg", "img/other pic.webp"], found.Select(f => f.Destination));
        Assert.Equal("img/pic.png", Slice(content, found[0]));
        Assert.Equal("./img/My%20Pic.jpg", Slice(content, found[1]));
        Assert.Equal("<img/other pic.webp>", Slice(content, found[2]));
    }

    // AC-1: only the destinations change; BOM, CRLF, an invalid byte and the title stay; brackets go.
    [Fact]
    public void Rewrite_ReplacesOnlyTheDestinations()
    {
        byte[] content = [.. Bom, .. Encoding.UTF8.GetBytes("# P\r\n![b](./a.jpg \"t\")\r\n![c](<b c.png>) "), 0xFF, .. Encoding.UTF8.GetBytes("\r\n")];
        IReadOnlyList<ImportImageReference> found = ImportImages.Find(content);
        Dictionary<ImportImageReference, string> map = new()
        {
            [found[0]] = ".attachments/a.jpg",
            [found[1]] = ".attachments/b-c.png",
        };

        byte[] rewritten = ImportImages.Rewrite(content, map);

        byte[] expected = [.. Bom, .. Encoding.UTF8.GetBytes("# P\r\n![b](.attachments/a.jpg \"t\")\r\n![c](.attachments/b-c.png) "), 0xFF, .. Encoding.UTF8.GetBytes("\r\n")];
        Assert.Equal(expected, rewritten);
    }

    // AC-1: an empty map leaves every byte as it was.
    [Fact]
    public void Rewrite_EmptyMap_SameBytes()
    {
        byte[] content = [.. Bom, .. Encoding.UTF8.GetBytes("![a](x.png)\r\n"), 0xFF];

        Assert.Equal(content, ImportImages.Rewrite(content, new Dictionary<ImportImageReference, string>()));
    }

    // AC-2: absolute paths and a Windows drive are paths; ".." stays for the caller to resolve.
    [Theory]
    [InlineData("![a](/abs/pic.png)", "/abs/pic.png")]
    [InlineData("![a](C:\\pics\\pic.png)", "C:\\pics\\pic.png")]
    [InlineData("![a](C:/pics/pic.png)", "C:/pics/pic.png")]
    [InlineData("![a](../up/pic.png)", "../up/pic.png")]
    [InlineData("![a](a\\(1\\).png)", "a(1).png")]
    [InlineData("![a](a(1).png)", "a(1).png")]
    [InlineData("![a](50%.png)", "50%.png")]
    [InlineData("![a](%FF.png)", "%FF.png")]
    [InlineData("![a](%C3%A9.png)", "\u00e9.png")]
    [InlineData("![a [b]](x.png 'title')", "x.png")]
    [InlineData("![a](x.png (title))", "x.png")]
    [InlineData("[![a](x.png)](https://example.com)", "x.png")]
    public void Find_LocalPaths(string text, string destination)
    {
        IReadOnlyList<ImportImageReference> found = ImportImages.Find(Encoding.UTF8.GetBytes(text));

        Assert.Equal([destination], found.Select(f => f.Destination));
    }

    // AC-4: URLs, code, other image syntaxes and broken references are not found.
    [Theory]
    [InlineData("![a](https://example.com/x.png)")]
    [InlineData("![a](HTTP://example.com/x.png)")]
    [InlineData("![a](data:image/png;base64,AAAA)")]
    [InlineData("![a](file:///tmp/x.png)")]
    [InlineData("![a](my+app:x.png)")]
    [InlineData("![a][id]\n\n[id]: x.png")]
    [InlineData("<img src=\"x.png\">")]
    [InlineData("![[x.png]]")]
    [InlineData("`![a](x.png)`")]
    [InlineData("``code ` ![a](x.png)``")]
    [InlineData("```\n![a](x.png)\n```\n")]
    [InlineData("~~~~md\n![a](x.png)\n~~~\n![b](y.png)\n")]
    [InlineData("  ```\r\n![a](x.png)\r\n")]
    [InlineData("\\![a](x.png)")]
    [InlineData("![a](x.png")]
    [InlineData("![a]()")]
    [InlineData("![a](<x.png)")]
    [InlineData("![a](x.png \"t)")]
    public void Find_NothingLocal(string text)
    {
        Assert.Empty(ImportImages.Find(Encoding.UTF8.GetBytes(text)));
    }

    // AC-4: after a closed fence or an unmatched backtick, references count again.
    [Theory]
    [InlineData("```\n![a](x.png)\n```\n![b](y.png)\n")]
    [InlineData("a ` b\n\n![b](y.png)")]
    [InlineData("`a` ![b](y.png) `c`")]
    [InlineData("```js `x`\n![b](y.png)")]
    public void Find_AfterCode_Found(string text)
    {
        Assert.Equal(["y.png"], ImportImages.Find(Encoding.UTF8.GetBytes(text)).Select(f => f.Destination));
    }

    // AC-1: a BOM before the first line still lets a fence open there.
    [Fact]
    public void Find_BomThenFence_Skipped()
    {
        byte[] content = [.. Bom, .. Encoding.UTF8.GetBytes("```\n![a](x.png)\n```\n![b](y.png)")];

        Assert.Equal(["y.png"], ImportImages.Find(content).Select(f => f.Destination));
    }

    // AC-5 groundwork: after an unmatched backtick, many references are all found.
    [Fact]
    public void Find_ManyReferences_AllFound()
    {
        StringBuilder text = new StringBuilder("` ");
        for (int k = 0; k < 500; k++)
        {
            text.Append("![a](p").Append(k).Append(".png) ");
        }

        Assert.Equal(500, ImportImages.Find(Encoding.UTF8.GetBytes(text.ToString())).Count);
    }

    [Theory]
    [InlineData("http://x", true)]
    [InlineData("data:x", true)]
    [InlineData("C:\\x", false)]
    [InlineData("c:/x", false)]
    [InlineData("img/a:b.png", false)]
    [InlineData("1ab:x", false)]
    public void HasScheme(string destination, bool expected)
    {
        Assert.Equal(expected, ImportImages.HasScheme(destination));
    }

    private static string Slice(byte[] content, ImportImageReference reference) =>
        Encoding.UTF8.GetString(content, reference.Start, reference.Length);
}
