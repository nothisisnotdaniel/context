using System.Text;

namespace Context.Tests;

// 597 AC-1 to AC-5: finding and rewriting the image references of an imported Markdown file, on bytes only.
public sealed class ImportImagesTests
{
    private static readonly byte[] Bom = [0xEF, 0xBB, 0xBF];

    // Review round 1 (security 2): the bound for scanning a crafted 5 MB file.
    private static readonly TimeSpan ScanBound = TimeSpan.FromSeconds(60);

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

    // Review round 1 (security 1): UNC, device and autofs paths are refused before any file-system call.
    [Theory]
    [InlineData("\\\\attacker.example\\s\\a.png")]
    [InlineData("//attacker.example/s/a.png")]
    [InlineData("\\/attacker.example/s/a.png")]
    [InlineData("\\\\?\\C:\\a.png")]
    [InlineData("\\\\.\\pipe\\x.png")]
    [InlineData("/net/attacker.example/s/a.png")]
    [InlineData("/NET/attacker.example/s/a.png")]
    [InlineData("/Network/Servers/attacker.example/a.png")]
    [InlineData("\\??\\UNC\\attacker.example\\s\\a.png")]
    [InlineData("\\??\\C:\\a.png")]
    [InlineData("\\??\\GLOBALROOT\\Device\\x.png")]
    [InlineData("/??/UNC/attacker.example/s/a.png")]
    public void ResolvePath_NetworkPath_Null(string destination)
    {
        Assert.Null(ImportImages.ResolvePath(Path.GetTempPath(), destination));
    }

    // Review round 2 (security 1, 2): the allow-list, with both OS rules checked on every OS.
    [Theory]
    [InlineData("C:\\pics\\a.png", true, true)]
    [InlineData("c:/pics/a.png", true, true)]
    [InlineData("\\??\\UNC\\attacker.example\\s\\a.png", true, false)]
    [InlineData("\\??\\C:\\a.png", true, false)]
    [InlineData("\\\\?\\C:\\a.png", true, false)]
    [InlineData("\\\\.\\pipe\\a.png", true, false)]
    [InlineData("\\\\attacker.example\\s\\a.png", true, false)]
    [InlineData("\\pics\\a.png", true, false)]
    [InlineData("/Users/me/a.png", false, true)]
    [InlineData("/netx/a.png", false, true)]
    [InlineData("//attacker.example/s/a.png", false, false)]
    [InlineData("/net/attacker.example/a.png", false, false)]
    [InlineData("/NET/attacker.example/a.png", false, false)]
    [InlineData("/Net", false, false)]
    [InlineData("/network/x/a.png", false, false)]
    [InlineData("/System/Volumes/Data/net/attacker.example/a.png", false, false)]
    [InlineData("/system/volumes/data/NETWORK/x/a.png", false, false)]
    [InlineData("/System/Volumes/Data/Users/me/a.png", false, true)]
    [InlineData("pics/a.png", false, false)]
    public void IsAllowedPath_FromALocalFolder(string full, bool windows, bool allowed)
    {
        string folder = windows ? "C:\\notes" : "/Users/me/notes";

        Assert.Equal(allowed, ImportImages.IsAllowedPath(full, folder, windows));
    }

    // Review round 2 (security 1): a source on a share may name images on that same share only, on both OS rules.
    [Theory]
    [InlineData("\\\\host\\s\\img\\a.png", "\\\\HOST\\s\\notes", true, true)]
    [InlineData("\\\\other\\s\\a.png", "\\\\host\\s\\notes", true, false)]
    [InlineData("\\\\host\\t\\a.png", "\\\\host\\s\\notes", true, false)]
    [InlineData("\\??\\UNC\\host\\s\\a.png", "\\\\host\\s\\notes", true, false)]
    [InlineData("/net/host/s/a.png", "/NET/host/notes", false, true)]
    [InlineData("/net/other/s/a.png", "/net/host/notes", false, false)]
    public void IsAllowedPath_FromAShare(string full, string folder, bool windows, bool allowed)
    {
        Assert.Equal(allowed, ImportImages.IsAllowedPath(full, folder, windows));
    }

    // Review round 1 (security 1): ".." from a local folder never ends on /net; local paths resolve.
    [Fact]
    public void ResolvePath_LocalPaths()
    {
        string folder = Path.Combine(Path.GetTempPath(), "a", "b");

        Assert.Equal(Path.Combine(Path.GetTempPath(), "a", "img", "p.png"), ImportImages.ResolvePath(folder, "../img/p.png"));
        Assert.Equal(Path.Combine(folder, "p.png"), ImportImages.ResolvePath(folder, "./p.png"));
        string absolute = Path.Combine(Path.GetTempPath(), "p.png");
        Assert.Equal(absolute, ImportImages.ResolvePath(folder, absolute));
        Assert.True(ImportImages.IsLocalPath(absolute, OperatingSystem.IsWindows()));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Null(ImportImages.ResolvePath("/x", "../net/host/s/a.png"));
            Assert.Null(ImportImages.ResolvePath("/x", "../NET/host/s/a.png"));
        }
    }

    // Review round 1 (security 1): from a file on a share, images next to it on that share resolve, another host not.
    [Fact]
    public void ResolvePath_FromAShare_SameShareOnly()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal(@"\\host\s\img\a.png", ImportImages.ResolvePath(@"\\host\s\notes", @"..\img\a.png"));
            // ".." never climbs above \\host\s on Windows, so it stays on that share.
            Assert.Equal(@"\\host\s\other\s\a.png", ImportImages.ResolvePath(@"\\host\s\notes", @"..\..\other\s\a.png"));
            return;
        }

        Assert.Equal("/net/host/s/img/a.png", ImportImages.ResolvePath("/net/host/s/notes", "../img/a.png"));
        Assert.Null(ImportImages.ResolvePath("/net/host/s/notes", "../../../other/s/a.png"));
    }

    // Review round 1 (security 2): crafted 5 MB files are scanned in linear time (each "![" costs a bounded amount).
    [Theory]
    [InlineData("![a](b (")]
    [InlineData("![")]
    [InlineData("![a](b")]
    [InlineData("![a](<b")]
    [InlineData("![a](b \"")]
    public async Task Find_CraftedFile_FinishesBounded(string unit)
    {
        StringBuilder text = new StringBuilder();
        while (text.Length < NoteStore.MaxImportBytes - unit.Length)
        {
            text.Append(unit);
        }

        byte[] content = Encoding.UTF8.GetBytes(text.ToString());

        IReadOnlyList<ImportImageReference> found = await Task.Run(() => ImportImages.Find(content)).WaitAsync(ScanBound);

        Assert.NotNull(found);
    }

    // Review round 1 (security 2): a destination or title over its cap is no image.
    [Fact]
    public void Find_OverTheCaps_NoImage()
    {
        string longPath = new string('a', ImportImages.MaxDestinationBytes + 1) + ".png";
        string longTitle = new string('t', ImportImages.MaxTitleBytes + 1);

        Assert.Empty(ImportImages.Find(Encoding.UTF8.GetBytes($"![a]({longPath})")));
        Assert.Empty(ImportImages.Find(Encoding.UTF8.GetBytes($"![a](<{longPath}>)")));
        Assert.Empty(ImportImages.Find(Encoding.UTF8.GetBytes($"![a](x.png \"{longTitle}\")")));
        Assert.Empty(ImportImages.Find(Encoding.UTF8.GetBytes($"![{longTitle}](x.png)")));
    }

    private static string Slice(byte[] content, ImportImageReference reference) =>
        Encoding.UTF8.GetString(content, reference.Start, reference.Length);
}
