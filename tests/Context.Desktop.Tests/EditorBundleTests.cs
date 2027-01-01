using System.Text.Json;
using Jint;

namespace Context.Tests;

/// <summary>Loads the committed editor bundle (<c>wwwroot/editor/editor.js</c>) once into a Jint engine.</summary>
public sealed class EditorBundle
{
    private readonly Engine engine;

    public EditorBundle()
    {
        string path = Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "wwwroot", "editor", "editor.js");
        engine = BundleEngine.Create();
        engine.Execute(File.ReadAllText(path));
    }

    /// <summary>Calls <c>ContextEditor.&lt;function&gt;(markdown)</c> and returns its result as a string.</summary>
    public string Call(string function, string markdown)
    {
        lock (engine)
        {
            engine.SetValue("input", markdown);
            return engine.Evaluate($"String(ContextEditor.{function}(input))").AsString();
        }
    }

    /// <summary>Evaluates a JavaScript expression and returns its result as JSON text.</summary>
    public string Json(string expression)
    {
        lock (engine)
        {
            return engine.Evaluate($"JSON.stringify({expression})").AsString();
        }
    }

    /// <summary>
    /// Evaluates a JavaScript expression that gives a promise of a string and returns the string it settles to; Jint
    /// runs the promise's jobs until it has settled (no delay, no timer), and a rejection throws.
    /// </summary>
    public string Settled(string expression)
    {
        lock (engine)
        {
            return engine.Evaluate(expression).UnwrapIfPromise().AsString();
        }
    }
}

// 094 AC-1 to AC-4: the editor's Markdown round trip, its tags and links, raw HTML and lossy notes, run on the
// bundled editor.js in Jint (no browser, no DOM).
public sealed class EditorBundleTests : IClassFixture<EditorBundle>
{
    private readonly EditorBundle bundle;

    public EditorBundleTests(EditorBundle bundle)
    {
        this.bundle = bundle;
    }

    public static TheoryData<string> Lossless() => new(FixtureFiles("lossless"));

    public static TheoryData<string> Lossy() => new(FixtureFiles("lossy"));

    public static TheoryData<string> All() => new(FixtureFiles("lossless").Concat(FixtureFiles("lossy")));

    // 489 AC-4: the built bundle reports the editor's top scroll margin (the sticky bar's 44px plus 5).
    [Fact]
    public void EditorBarMargin_Is49()
    {
        Assert.Equal("49", bundle.Json("ContextEditor.EditorBarMargin"));
    }

    // AC-1: every lossless fixture comes back byte for byte (LF, as committed) and is reported lossless.
    [Theory]
    [MemberData(nameof(Lossless))]
    public void Lossless_RoundTripsByteForByte(string file)
    {
        string markdown = Read(file);

        Assert.Equal(markdown, bundle.Call("roundTrip", markdown));
        Assert.Equal("true", bundle.Call("isLossless", markdown));
    }

    // AC-1: the fixtures cover what the spec lists.
    [Fact]
    public void Lossless_FixturesCoverTheSpec()
    {
        string all = string.Concat(FixtureFiles("lossless").Select(Read));
        string[] needed =
        [
            "\n# ", "\n## ", "soft\nwrapped", "\n- ", "\n  - ", "\n1. ", "- LATER ", "- DONE ", "*em*", "**strong**", "`inline code`",
            "```\n#not-a-tag [[Not a link]]", "\n> ", "[link](https://example.com/page)", "#tag", "#[tag with spaces]",
            "[[Note]]", "[[Note|alias]]", "C#", "#1", "a_b", "Literal [ bracket",
            // 290 AC-3: escapes.md and escaped-pipe.md keep their escapes and entities.
            "\\*", "\\`", "\\_", "\\#", "\\[", "\\\\", "&amp;", "a \\| b",
        ];

        Assert.All(needed, n => Assert.Contains(n, all, StringComparison.Ordinal));
        Assert.Contains(FixtureFiles("lossless"), file => !Read(file).EndsWith('\n'));
        Assert.Contains(FixtureFiles("lossless"), file => Read(file).EndsWith('\n'));
    }

    // 157 AC-11: the attributes fixture holds attribute lines, a [[link]] value, an empty placeholder and a fenced
    // x:: y, and the C# parser finds exactly the attributes outside the fence.
    [Fact]
    public void Lossless_AttributesFixture()
    {
        string markdown = Read("lossless/attributes.md");

        Assert.Contains("affiliation:: [[ACME]]\n", markdown, StringComparison.Ordinal);
        Assert.Contains("\nrole::\n", markdown, StringComparison.Ordinal);
        Assert.Contains("```\nx:: y\n```", markdown, StringComparison.Ordinal);
        Assert.Equal(
            ["affiliation", "role", "type", "start-date_2"],
            AttributeParser.Parse(markdown).Select(a => a.Key).ToArray());
        Assert.Equal(markdown, bundle.Call("roundTrip", markdown));
    }

    // AC-1: a few small cases beyond the fixtures.
    [Theory]
    [InlineData("")]
    [InlineData("x\n")]
    [InlineData("#tag\n")]
    [InlineData("#[tag with spaces]\n")]
    [InlineData("[[Note|alias]] and #x.\n")]
    [InlineData("1) item\n")]
    [InlineData("a * b and 2 * 3\n")]
    [InlineData("C# and F# and #1 and #\n")]
    [InlineData("![alt](pic.png)\n")]
    public void Small_RoundTrips(string markdown)
    {
        if (bundle.Call("isLossless", markdown) == "true")
        {
            Assert.Equal(markdown, bundle.Call("roundTrip", markdown));
        }
        else
        {
            Assert.NotEqual(markdown, bundle.Call("roundTrip", markdown));
        }
    }

    // AC-2: the editor's tag and link nodes are exactly what TagParser and NoteLinkParser find, fixture by fixture.
    // 156 AC-9: so are its mention nodes and PersonParser.
    [Theory]
    [MemberData(nameof(All))]
    public void InlineNodes_MatchCoreParsers(string file)
    {
        string markdown = Read(file);
        using JsonDocument nodes = JsonDocument.Parse(bundle.Call("inlineNodes", markdown));

        Assert.Equal(
            TagParser.Parse(markdown).ToArray(),
            nodes.RootElement.GetProperty("tags").EnumerateArray().Select(t => t.GetString()!).ToArray());
        Assert.Equal(
            NoteLinkParser.Parse(markdown).ToArray(),
            nodes.RootElement.GetProperty("links").EnumerateArray().Select(t => t.GetString()!).ToArray());
        Assert.Equal(
            PersonParser.Parse(markdown).ToArray(),
            nodes.RootElement.GetProperty("mentions").EnumerateArray().Select(t => t.GetString()!).ToArray());
    }

    // 156 AC-9: the mentions fixture finds exactly the AC-1 mentions, and none of the cases that are no mention.
    [Fact]
    public void Mentions_Fixture_HasEveryCase()
    {
        string markdown = Read("lossless/mentions.md");

        Assert.Equal(["Anna Schmidt", "Bob Jones", "Frida", "Greta"], PersonParser.Parse(markdown));
        using JsonDocument nodes = JsonDocument.Parse(bundle.Call("inlineNodes", markdown));
        Assert.Equal(
            ["Anna Schmidt", "Bob Jones", "Frida", "Greta"],
            nodes.RootElement.GetProperty("mentions").EnumerateArray().Select(t => t.GetString()!).ToArray());
        Assert.Equal(markdown, bundle.Call("roundTrip", markdown));
    }

    // Job 897 AC-7: a mention with an invisible character is no mention in the bundle (normalizePerson) as in
    // PersonParser; a joined emoji name still is one.
    [Theory]
    [InlineData("@[Anna\u200BSchmidt]", false)]
    [InlineData("@[Anna\u202ESchmidt]", false)]
    [InlineData("@[Anna\uFEFFSchmidt]", false)]
    [InlineData("@[Anna\U000E0041]", false)]
    [InlineData("@[\U0001F469\u200D\U0001F4BB Team]", true)]
    public void Mentions_InvisibleCharacters_LikeCore(string markdown, bool mention)
    {
        string[] core = PersonParser.Parse(markdown).ToArray();
        using JsonDocument nodes = JsonDocument.Parse(bundle.Call("inlineNodes", markdown));
        string[] editor = nodes.RootElement.GetProperty("mentions").EnumerateArray().Select(t => t.GetString()!).ToArray();

        Assert.Equal(mention ? 1 : 0, core.Length);
        Assert.Equal(core, editor);
    }

    // Job 897 AC-7: lone surrogates too (a fact, so no test name holds one).
    [Fact]
    public void Mentions_LoneSurrogate_NoMention()
    {
        foreach (string markdown in new[] { "@[An\uD800na]", "@[An\uDC00na]" })
        {
            using JsonDocument nodes = JsonDocument.Parse(bundle.Call("inlineNodes", markdown));
            Assert.Empty(PersonParser.Parse(markdown));
            Assert.Equal(0, nodes.RootElement.GetProperty("mentions").GetArrayLength());
        }
    }

    // 609 AC-7: Surname, Firstname mentions are the swapped person in the bundle as in PersonParser, the mention node
    // keeps the raw text, and the fixture round-trips byte for byte.
    [Fact]
    public void Mentions_SurnameFixture_SwapsLikeCore()
    {
        string markdown = Read("lossless/mentions-surname.md");
        string[] expected = ["Anna Schmidt", "Anna Maria von Berg", "A, B, C", "Jones,", ", Carl"];

        Assert.Equal(expected, PersonParser.Parse(markdown));
        using JsonDocument nodes = JsonDocument.Parse(bundle.Call("inlineNodes", markdown));
        Assert.Equal(expected, nodes.RootElement.GetProperty("mentions").EnumerateArray().Select(t => t.GetString()!).ToArray());
        Assert.Equal(markdown, bundle.Call("roundTrip", markdown));
        Assert.Equal(["mention|@[Schmidt, Anna]|Anna Schmidt"], Children(TypedBlock("@[Schmidt, Anna]")));
    }

    // AC-2: nothing inside a fenced block or a code span becomes a tag or link node.
    [Fact]
    public void InlineNodes_NothingInCode()
    {
        string markdown = Read("lossless/code.md");
        using JsonDocument doc = JsonDocument.Parse(bundle.Call("docJson", markdown));

        List<JsonElement> code = Nodes(doc.RootElement).Where(n => Type(n) == "code_block").ToList();
        Assert.Equal(2, code.Count);
        Assert.All(code, c => Assert.DoesNotContain(Nodes(c).Skip(1), n => Type(n) is "tag" or "noteLink"));
        Assert.DoesNotContain(Nodes(doc.RootElement), n => Type(n) is "tag" or "noteLink");
        Assert.Contains(Nodes(doc.RootElement), n => Type(n) == "text" && Text(n) == "#code" && HasMark(n, "code"));
        Assert.Equal(
            "{\"tags\":[],\"links\":[],\"mentions\":[]}",
            bundle.Call("inlineNodes", "`#x [[y]] @[w]`\n\n```\n#z @[v]\n```\n"));
    }

    // 943 AC-3: lowerInvariant gives C#'s char.ToLowerInvariant for every BMP code point (lone surrogates as
    // themselves), U+0130 included, in one Jint call.
    [Fact]
    public void LowerInvariant_EveryBmpCodePoint_MatchesCSharp()
    {
        string json = bundle.Json(
            "(function () { var r = []; for (var c = 0; c < 0x10000; c++) { var l = ContextEditor.lowerInvariant("
                + "String.fromCharCode(c)); r.push(l.length === 1 ? l.charCodeAt(0) : -1); } return r; })()");
        int[] editor = JsonSerializer.Deserialize<int[]>(json)!;

        Assert.Equal(0x10000, editor.Length);
        List<string> differ = [];
        for (int c = 0; c < 0x10000; c++)
        {
            int expected = char.ToLowerInvariant((char)c);
            if (editor[c] != expected)
            {
                differ.Add($"U+{c:X4}: {editor[c]:X4} != {expected:X4}");
            }
        }

        Assert.Empty(differ);
        Assert.Equal(0x130, editor[0x130]);
    }

    // 943 AC-11: an astral letter is lowered as C#'s string.ToLowerInvariant does (U+10400 gives U+10428), and the
    // editor's tag for #\u0130stanbul and #[\u0130stanbul x] equals TagParser.Parse's, U+0130 kept.
    [Fact]
    public void LowerInvariant_AstralAndDottedI_MatchCSharp()
    {
        const string Text = "\U00010400X\u0130\u03A3";
        Assert.Equal(Text.ToLowerInvariant(), JsonSerializer.Deserialize<string>(bundle.Json($"ContextEditor.lowerInvariant({Js(Text)})")));
        Assert.Equal("\U00010428", JsonSerializer.Deserialize<string>(bundle.Json($"ContextEditor.lowerInvariant({Js("\U00010400")})")));

        const string Markdown = "#\u0130STANBUL #[\u0130stanbul X]";
        using JsonDocument nodes = JsonDocument.Parse(bundle.Call("inlineNodes", Markdown));
        string[] tags = nodes.RootElement.GetProperty("tags").EnumerateArray().Select(t => t.GetString()!).ToArray();
        Assert.Equal(TagParser.Parse(Markdown).ToArray(), tags);
        Assert.Equal(["\u0130stanbul", "\u0130stanbul x"], tags);
    }

    // 943 AC-4: mentions that differ only in casing, U+0130 too, are one entry in the editor as in PersonParser.
    [Theory]
    [InlineData("@[\u0130X] @[\u0130x]")]
    [InlineData("@[ann] @[ANN]")]
    [InlineData("@[Anna Schmidt] @[anna schmidt]")]
    public void Mentions_CasingPairs_OneSpellingLikeCore(string markdown)
    {
        using JsonDocument nodes = JsonDocument.Parse(bundle.Call("inlineNodes", markdown));
        string[] editor = nodes.RootElement.GetProperty("mentions").EnumerateArray().Select(t => t.GetString()!).ToArray();

        Assert.Single(editor);
        Assert.Equal(PersonParser.Parse(markdown).ToArray(), editor);
    }

    // 943 AC-5, AC-10: a [[..]], @[..] or #[..] that runs into a matched code span is no node in the editor and nothing
    // in Core; with a lone backtick the link and the mention keep it as text, in both.
    [Theory]
    [InlineData("[[a `b]] c`", false)]
    [InlineData("@[a `b] c`", false)]
    [InlineData("#[a `b] c`", false)]
    [InlineData("x [[a `b]] @[c] d` [[e]]", false)]
    [InlineData("[[a `b]]", true)]
    [InlineData("@[a `b]", true)]
    public void InlineNodes_RunIntoCode_LikeCore(string markdown, bool lone)
    {
        using JsonDocument nodes = JsonDocument.Parse(bundle.Call("inlineNodes", markdown));
        JsonElement root = nodes.RootElement;

        Assert.Equal(TagParser.Parse(markdown).ToArray(), root.GetProperty("tags").EnumerateArray().Select(t => t.GetString()!).ToArray());
        Assert.Equal(NoteLinkParser.Parse(markdown).ToArray(), root.GetProperty("links").EnumerateArray().Select(t => t.GetString()!).ToArray());
        Assert.Equal(PersonParser.Parse(markdown).ToArray(), root.GetProperty("mentions").EnumerateArray().Select(t => t.GetString()!).ToArray());
        using JsonDocument doc = JsonDocument.Parse(bundle.Call("docJson", markdown));
        List<JsonElement> chips = Nodes(doc.RootElement).Where(n => Type(n) is "tag" or "noteLink" or "mention").ToList();
        if (lone)
        {
            Assert.Single(chips);
        }
        else
        {
            Assert.DoesNotContain(chips, n => Type(n) is "tag" || n.GetProperty("attrs").ToString().Contains('`', StringComparison.Ordinal));
            Assert.Equal(markdown.StartsWith('x') ? 1 : 0, chips.Count);
        }
    }

    // 943 AC-8: the fence rule for both characters, unclosed fences included: the editor and the Core parsers agree.
    [Theory]
    [InlineData("#a\n\n~~~\n#in @[In] [[In]]\n```\n#in2\n~~~\n\n#out @[Out] [[Out]]\n")]
    [InlineData("#a\n\n````\n#in @[In] [[In]]\n```\n#in2\n````\n\n#out @[Out] [[Out]]\n")]
    [InlineData("#a\n\n~~~~\n#in\n~~~\n#in2\n~~~~~\n\n#out @[Out] [[Out]]\n")]
    [InlineData("#a\n\n~~~js\n#in\n~~~js\n#in2\n~~~\n\n#out [[Out]]\n")]
    [InlineData("#a\n\n```\n#in\n```js\n#in2\n```\n\n#out [[Out]]\n")]
    [InlineData("#a\n\n~~~\n#in @[In] [[In]]\n```\n#in2\n")]
    [InlineData("#a\n\n````\n#in\n```\n#in2 [[In]]\n")]
    [InlineData("#a\n\n~~~~\n#in\n~~~\n@[In]\n")]
    public void InlineNodes_FenceRule_LikeCore(string markdown)
    {
        using JsonDocument nodes = JsonDocument.Parse(bundle.Call("inlineNodes", markdown));
        JsonElement root = nodes.RootElement;
        string[] tags = root.GetProperty("tags").EnumerateArray().Select(t => t.GetString()!).ToArray();

        Assert.Equal(TagParser.Parse(markdown).ToArray(), tags);
        Assert.Equal(NoteLinkParser.Parse(markdown).ToArray(), root.GetProperty("links").EnumerateArray().Select(t => t.GetString()!).ToArray());
        Assert.Equal(PersonParser.Parse(markdown).ToArray(), root.GetProperty("mentions").EnumerateArray().Select(t => t.GetString()!).ToArray());
        Assert.DoesNotContain(tags, t => t.StartsWith("in", StringComparison.Ordinal));
        Assert.Contains("a", tags);
    }

    // 943: the code-in-inline fixture holds every case above, so InlineNodes_MatchCoreParsers compares them; Core finds
    // only the text outside the blocks and spans.
    [Fact]
    public void CodeInInline_Fixture_FindsOnlyTheTextOutsideCode()
    {
        string markdown = Read("lossless/code-in-inline.md");

        Assert.Equal(["before", "\u0130stanbul", "\u0130stanbul x", "after"], TagParser.Parse(markdown));
        Assert.Equal(["A", "x `y", "\u0130", "i"], NoteLinkParser.Parse(markdown));
        Assert.Equal(["Ann", "x `y", "\u0130X"], PersonParser.Parse(markdown));
    }

    // AC-3: raw HTML is parsed as literal text, never as an html node, and round-trips unchanged.
    [Theory]
    [InlineData("<script>alert(1)</script>\n")]
    [InlineData("Inline <b>x</b> here.\n")]
    [InlineData("<img src=x onerror=alert(1)>\n")]
    [InlineData("a <img src=x onerror=alert(1)> b\n")]
    public void RawHtml_IsLiteralText(string markdown)
    {
        using JsonDocument doc = JsonDocument.Parse(bundle.Call("docJson", markdown));

        Assert.DoesNotContain(Nodes(doc.RootElement), n => Type(n).Contains("html", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(Nodes(doc.RootElement), n => Type(n) == "image");
        string text = string.Concat(Nodes(doc.RootElement).Where(n => Type(n) == "text").Select(Text));
        Assert.Equal(markdown.TrimEnd('\n'), text);
        Assert.Equal(markdown, bundle.Call("roundTrip", markdown));
    }

    // AC-3: the html fixture has no html node either.
    [Fact]
    public void RawHtml_FixtureHasNoHtmlNode()
    {
        using JsonDocument doc = JsonDocument.Parse(bundle.Call("docJson", Read("lossless/html.md")));

        Assert.DoesNotContain(Nodes(doc.RootElement), n => Type(n).Contains("html", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(Nodes(doc.RootElement), n => Type(n) == "text" && Text(n).Contains("<b>x</b>", StringComparison.Ordinal));
    }

    // AC-4: the lossy fixtures are reported lossy, and they really change on a round trip.
    [Theory]
    [MemberData(nameof(Lossy))]
    public void Lossy_IsReportedLossy(string file)
    {
        string markdown = Read(file);

        Assert.Equal("false", bundle.Call("isLossless", markdown));
        Assert.NotEqual(markdown, bundle.Call("roundTrip", markdown));
    }

    // AC-4: the four lossy cases the spec names are fixtures.
    [Fact]
    public void Lossy_FixturesCoverTheSpec()
    {
        string all = string.Concat(FixtureFiles("lossy").Select(Read));

        Assert.Contains("* star item", all, StringComparison.Ordinal);
        Assert.Contains("\n=====", all, StringComparison.Ordinal);
        Assert.Contains("__bold__", all, StringComparison.Ordinal);
    }

    // Images are an image node (shown as a grey placeholder by the schema), not text the editor drops.
    [Fact]
    public void Image_IsKeptAsImageNode()
    {
        using JsonDocument doc = JsonDocument.Parse(bundle.Call("docJson", "![alt](pic.png)\n"));

        JsonElement image = Assert.Single(Nodes(doc.RootElement), n => Type(n) == "image");
        Assert.Equal("pic.png", image.GetProperty("attrs").GetProperty("src").GetString());
    }

    // 177 AC-8: an attachment image keeps its stored name as alt and its source exactly, a PDF link its href, and the
    // fixture round-trips byte for byte (checked by Lossless_RoundTripsByteForByte too).
    [Fact]
    public void Attachments_FixtureKeepsNamesAndSources()
    {
        string markdown = Read("lossless/attachments.md");
        using JsonDocument doc = JsonDocument.Parse(bundle.Call("docJson", markdown));

        List<JsonElement> images = Nodes(doc.RootElement).Where(n => Type(n) == "image").ToList();
        Assert.Equal(
            ["shot.png", "a_b-2.png", "_lead.jpg", "two.webp", "x.gif"],
            images.Select(i => i.GetProperty("attrs").GetProperty("alt").GetString()));
        Assert.All(images, i => Assert.Equal(
            ".attachments/" + i.GetProperty("attrs").GetProperty("alt").GetString(),
            i.GetProperty("attrs").GetProperty("src").GetString()));
        Assert.Equal(
            NoteAttachments.ImageSources(markdown),
            images.Select(i => i.GetProperty("attrs").GetProperty("src").GetString()!).ToArray());
        string[] hrefs = Nodes(doc.RootElement)
            .Where(n => n.TryGetProperty("marks", out _))
            .SelectMany(n => n.GetProperty("marks").EnumerateArray())
            .Where(m => m.GetProperty("type").GetString() == "link")
            .Select(m => m.GetProperty("attrs").GetProperty("href").GetString()!)
            .ToArray();
        Assert.Equal([".attachments/plan.pdf", ".attachments/a_b-3.pdf"], hrefs);
        Assert.Equal(markdown, bundle.Call("roundTrip", markdown));
        Assert.Equal("true", bundle.Call("isLossless", markdown));
    }

    // 177 AC-8: every name Add can store round-trips as an image and as a PDF link.
    [Theory]
    [InlineData("shot.png")]
    [InlineData("_a_.png")]
    [InlineData("a__b.jpeg")]
    [InlineData("A-2.gif")]
    [InlineData("x_y_z-99.pdf")]
    public void Attachments_StoredNamesRoundTrip(string name)
    {
        Assert.True(NoteAttachments.IsStoredName(name));
        string image = $"![{name}](.attachments/{name})\n";
        string link = $"[{name}](.attachments/{name})\n";

        Assert.Equal(image, bundle.Call("roundTrip", image));
        Assert.Equal(link, bundle.Call("roundTrip", link));
    }

    // Job 384 AC-8: isDrawingSrc matches only a stored .excalidraw name right under .attachments/.
    [Theory]
    [InlineData(".attachments/d.excalidraw", true)]
    [InlineData(".attachments/My-Sketch_1.excalidraw", true)]
    [InlineData(".attachments/d.excalidraw.png", false)]
    [InlineData(".attachments/d.png", false)]
    [InlineData(".attachments/a/d.excalidraw", false)]
    [InlineData(".attachments/a\\d.excalidraw", false)]
    [InlineData("other/d.excalidraw", false)]
    [InlineData("x.attachments/d.excalidraw", false)]
    [InlineData(".attachments/d.excalidraw ", false)]
    [InlineData(".attachments/.excalidraw", false)]
    [InlineData(".attachments/d.EXCALIDRAW", false)]
    public void IsDrawingSrc_OnlyStoredDrawings(string src, bool expected)
    {
        Assert.Equal(expected ? "true" : "false", bundle.Json($"ContextEditor.isDrawingSrc({Js(src)})"));
    }

    // Job 384 AC-8/AC-11: a drawing image link is an image node and round-trips byte for byte.
    [Theory]
    [InlineData("![x](.attachments/d.excalidraw)\n")]
    [InlineData("# Plan\n\nSee ![My-Sketch.excalidraw](.attachments/My-Sketch.excalidraw) here.\n")]
    public void Drawing_IsImageNode_AndRoundTrips(string markdown)
    {
        using JsonDocument doc = JsonDocument.Parse(bundle.Call("docJson", markdown));

        JsonElement image = Assert.Single(Nodes(doc.RootElement), n => Type(n) == "image");
        Assert.EndsWith(".excalidraw", image.GetProperty("attrs").GetProperty("src").GetString(), StringComparison.Ordinal);
        Assert.Equal(markdown, bundle.Call("roundTrip", markdown));
    }

    // Job 384 AC-8: the image node view of a drawing with a URL is the img plus an "Open in Excalidraw" button whose
    // click only asks .NET to open the source; without a URL it is the placeholder; an attachment image with a URL is
    // the img with a "Delete image" button (job 691 AC-1).
    [Theory]
    [InlineData(".attachments/d.excalidraw", true)]
    [InlineData(".attachments/d.excalidraw", false)]
    [InlineData(".attachments/shot.png", true)]
    public void ImageView_Drawing_OpenButton(string src, bool hasUrl)
    {
        string json = bundle.Json($$"""
            (() => {
              const element = tag => ({
                tagName: tag.toUpperCase(), className: "", textContent: "", children: [], listeners: [],
                appendChild(child) { this.children.push(child); return child; },
                addEventListener(type, listener) { this.listeners.push({ type, listener }); },
                setAttribute(name, value) { this.attrs = { ...(this.attrs || {}), [name]: String(value) }; },
              });
              globalThis.document = { createElement: element };
              const calls = [];
              const dispatches = [];
              const images = new Map();
              if ({{(hasUrl ? "true" : "false")}}) images.set({{Js(src)}}, "blob:drawing");
              const editor = {
                images,
                dotnet: { invokeMethodAsync(...args) { calls.push(args); return undefined; } },
                view: { dispatch(tr) { dispatches.push(tr); } },
              };
              try {
                const view = ContextEditor.imageViewTest(editor)({ attrs: { src: {{Js(src)}}, alt: "Sketch" } });
                const dom = view.dom;
                const describe = e => ({ tag: e.tagName, cls: e.className, text: e.textContent, alt: e.alt ?? null,
                  src: e.src ?? null, type: e.type ?? null, label: (e.attrs || {})["aria-label"] ?? null,
                  listeners: e.listeners.map(l => l.type) });
                const result = { dom: describe(dom), children: dom.children.map(describe) };
                const button = dom.children.find(c => c.className === "drawing-open");
                if (button) {
                  const event = { target: button, prevented: 0, stopped: 0,
                    preventDefault() { this.prevented++; }, stopPropagation() { this.stopped++; } };
                  button.listeners.find(l => l.type === "click").listener(event);
                  result.prevented = event.prevented;
                  result.stopped = event.stopped;
                  result.stopsButton = view.stopEvent({ target: button });
                  result.stopsImage = view.stopEvent({ target: dom.children[0] });
                }
                result.calls = calls;
                result.dispatches = dispatches.length;
                return result;
              } finally {
                delete globalThis.document;
              }
            })()
            """);

        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;
        JsonElement dom = root.GetProperty("dom");
        Assert.Equal(0, root.GetProperty("dispatches").GetInt32());
        Assert.Equal("\"undefined\"", bundle.Json("typeof document"));
        if (!hasUrl)
        {
            Assert.Equal(("SPAN", "image-placeholder grey", "[image: Sketch]"),
                (dom.GetProperty("tag").GetString(), dom.GetProperty("cls").GetString(), dom.GetProperty("text").GetString()));
            Assert.Empty(root.GetProperty("children").EnumerateArray());
            Assert.Empty(root.GetProperty("calls").EnumerateArray());
            return;
        }

        if (!src.EndsWith(".excalidraw", StringComparison.Ordinal))
        {
            // Job 691: an attachment image is now the img inside span.image with its "Delete image" button.
            Assert.Equal(("SPAN", "image"), (dom.GetProperty("tag").GetString(), dom.GetProperty("cls").GetString()));
            JsonElement[] parts = root.GetProperty("children").EnumerateArray().ToArray();
            Assert.Equal(("IMG", "blob:drawing", "Sketch"),
                (parts[0].GetProperty("tag").GetString(), parts[0].GetProperty("src").GetString(), parts[0].GetProperty("alt").GetString()));
            Assert.Equal(("BUTTON", "image-delete"), (parts[1].GetProperty("tag").GetString(), parts[1].GetProperty("cls").GetString()));
            Assert.Equal(2, parts.Length);
            Assert.Empty(root.GetProperty("calls").EnumerateArray());
            return;
        }

        Assert.Equal(("SPAN", "drawing"), (dom.GetProperty("tag").GetString(), dom.GetProperty("cls").GetString()));
        JsonElement[] children = root.GetProperty("children").EnumerateArray().ToArray();
        Assert.Equal(2, children.Length);
        Assert.Equal(("IMG", "blob:drawing", "Sketch"),
            (children[0].GetProperty("tag").GetString(), children[0].GetProperty("src").GetString(), children[0].GetProperty("alt").GetString()));
        Assert.Equal(("BUTTON", "drawing-open", "Open in Excalidraw", "button"),
            (children[1].GetProperty("tag").GetString(), children[1].GetProperty("cls").GetString(),
                children[1].GetProperty("text").GetString(), children[1].GetProperty("type").GetString()));
        Assert.Equal("Open Sketch in Excalidraw", children[1].GetProperty("label").GetString());
        Assert.Equal(1, root.GetProperty("prevented").GetInt32());
        Assert.Equal(1, root.GetProperty("stopped").GetInt32());
        Assert.True(root.GetProperty("stopsButton").GetBoolean());
        Assert.False(root.GetProperty("stopsImage").GetBoolean());
        JsonElement call = Assert.Single(root.GetProperty("calls").EnumerateArray());
        Assert.Equal(["OnAttachment", src], call.EnumerateArray().Select(a => a.GetString()));
    }

    // 177 AC-8/AC-12: a link whose name a move rewrote keeps its old label as written.
    [Theory]
    [InlineData("[a_b.pdf](.attachments/a_b-2.pdf)\n")]
    [InlineData("![_x_.png](.attachments/_x_-2.png) and [b_.pdf](.attachments/b_.pdf)\n")]
    public void Attachments_LabelsRoundTrip(string markdown)
    {
        Assert.Equal(markdown, bundle.Call("roundTrip", markdown));
    }

    // 177 AC-10, 224 AC-1/AC-4: at load the bundle registers dragover, drop and contextmenu on the window, one listener
    // each (364: and keydown, see KeyDown_CtrlOrCmdP_NeverPrints), and dragover and drop are still blocked, so a dropped
    // file never navigates.
    [Fact]
    public void Bundle_RegistersWindowListeners_AndBlocksDragAndDrop()
    {
        Engine engine = LoadWithRecordedListeners();

        string types = engine.Evaluate("JSON.stringify(added.map(function (a) { return a[0]; }))").AsString();
        string drag = engine.Evaluate(
            "JSON.stringify(added.filter(function (a) { return a[0] === 'dragover' || a[0] === 'drop'; }).map(function (a) {"
            + " var e = { prevented: 0, preventDefault: function () { this.prevented++; } }; a[1](e); return [a[0], e.prevented]; }))")
            .AsString();

        Assert.Equal("[\"dragover\",\"drop\",\"keydown\",\"contextmenu\"]", types);
        Assert.Equal("[[\"dragover\",1],[\"drop\",1]]", drag);
    }

    // 364 AC-10: the window keydown listener prevents the default of Ctrl/Cmd+P (no Alt or Shift) only, so the web
    // view never prints; every other key keeps its default.
    [Theory]
    [InlineData("{ key: 'p', ctrlKey: true }", 1)]
    [InlineData("{ key: 'p', metaKey: true }", 1)]
    [InlineData("{ key: 'P', ctrlKey: true }", 1)]
    [InlineData("{ key: 'p', ctrlKey: true, shiftKey: true }", 0)]
    [InlineData("{ key: 'p', metaKey: true, altKey: true }", 0)]
    [InlineData("{ key: 'p' }", 0)]
    [InlineData("{ key: 'k', ctrlKey: true }", 0)]
    [InlineData("{ ctrlKey: true }", 0)]
    public void KeyDown_CtrlOrCmdP_NeverPrints(string fields, double expected)
    {
        Engine engine = LoadWithRecordedListeners();

        double prevented = engine.Evaluate(
            "(function () { var e = " + fields + "; e.prevented = 0; e.preventDefault = function () { this.prevented++; };"
            + " added.filter(function (a) { return a[0] === 'keydown'; }).forEach(function (a) { a[1](e); }); return e.prevented; })()")
            .AsNumber();

        Assert.Equal(expected, prevented);
    }

    // 224 AC-2: a right click on a plain element, on a target without closest, or with no target shows no menu.
    [Theory]
    [InlineData("{ closest: function (s) { seen = s; return null; } }")]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("undefined")]
    public void ContextMenu_PreventedOutsideTextEditing(string target)
    {
        Engine engine = LoadWithRecordedListeners();

        double prevented = engine.Evaluate(ContextMenuCall(target)).AsNumber();

        Assert.Equal(1, prevented);
    }

    // 224 AC-3, 801 AC-2/AC-5: in an input, a text area or editable editor text the platform's text menu stays.
    [Theory]
    [InlineData("input, textarea")]
    [InlineData("[contenteditable=\"true\"]")]
    public void ContextMenu_AllowedInTextEditing(string matching)
    {
        Engine engine = LoadWithRecordedListeners();

        double prevented = engine.Evaluate(ContextMenuCall(ClosestFake(matching))).AsNumber();

        Assert.Equal(0, prevented);
    }

    // 801 AC-1/AC-7: a tag or note-link chip (contenteditable=false inside the editor's contenteditable=true) is prevented.
    [Theory]
    [InlineData("tag")]
    [InlineData("note-link")]
    public void ContextMenu_PreventedOnNonEditableChip(string kind)
    {
        Engine engine = LoadWithRecordedListeners();

        double prevented = engine.Evaluate(ContextMenuCall(
            "{ className: '" + kind + "', closest: " + DomClosest("[contenteditable=\"false\"]", "[contenteditable=\"true\"]") + " }")).AsNumber();

        Assert.Equal(1, prevented);
    }

    // Fake target whose closest answers like a DOM closest: it splits a selector list on commas and
    // matches when any part is one of the given selectors.
    private static string ClosestFake(string selector) => "{ closest: " + DomClosest(selector.Split(',', StringSplitOptions.TrimEntries)) + " }";

    private static string DomClosest(params string[] matching) =>
        "function (s) { var m = " + System.Text.Json.JsonSerializer.Serialize(matching)
        + "; return s.split(',').some(function (p) { return m.indexOf(p.trim()) >= 0; }) ? { x: 1 } : null; }";

    // A fresh engine per test with a recording globalThis.addEventListener, then the committed bundle.
    private static Engine LoadWithRecordedListeners()
    {
        string path = Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "wwwroot", "editor", "editor.js");
        Engine engine = BundleEngine.Create();
        engine.Execute("var seen = null; var added = []; globalThis.addEventListener = function (type, handler) { added.push([type, handler]); };");
        engine.Execute(File.ReadAllText(path));
        return engine;
    }

    // Calls every recorded contextmenu listener with a fake event for the target; gives the preventDefault count.
    private static string ContextMenuCall(string target) =>
        "(function () { var e = { target: " + target + ", prevented: 0, preventDefault: function () { this.prevented++; } };"
        + " added.filter(function (a) { return a[0] === 'contextmenu'; }).forEach(function (a) { a[1](e); }); return e.prevented; })()";

    private static List<string> FixtureFiles(string kind)
    {
        string folder = Path.Combine(RepoFiles.Root(), "tests", "Context.Desktop.Tests", "RoundTrip", kind);
        return Directory.EnumerateFiles(folder, "*.md")
            .Select(f => kind + "/" + Path.GetFileName(f))
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    // 142 AC-1, AC-2: a chip is a span with a role that says what Enter does. 644 AC-3: it is no Tab stop.
    [Theory]
    [InlineData("tag", "#work", "chip tag accent", "button")]
    [InlineData("noteLink", "[[A|b]]", "chip note-link accent", "link")]
    [InlineData("mention", "@[Anna]", "chip mention accent", "link")]
    public void ChipDom_IsAFocusableSpanWithARole(string kind, string raw, string cssClass, string role)
    {
        string call = $"ContextEditor.chipDom({JsonSerializer.Serialize(kind)}, {JsonSerializer.Serialize(raw)})";
        using JsonDocument spec = JsonDocument.Parse(bundle.Json(call));
        JsonElement[] parts = spec.RootElement.EnumerateArray().ToArray();

        Assert.Equal(3, parts.Length);
        Assert.Equal("span", parts[0].GetString());
        Dictionary<string, string?> attributes = parts[1].EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString());
        Assert.Equal(4, attributes.Count);
        Assert.Equal(cssClass, attributes["class"]);
        Assert.Equal(raw, attributes["title"]);
        Assert.Equal("-1", attributes["tabindex"]);
        Assert.Equal(role, attributes["role"]);
        Assert.Equal(raw, parts[2].GetString());
    }

    // 142 AC-3: only a bare Enter opens a focused chip; 937 AC-1: an auto-repeat of a held Enter does not.
    [Theory]
    [InlineData("{ key: 'Enter' }", true)]
    [InlineData("{ key: 'Enter', ctrlKey: false, metaKey: false, altKey: false, shiftKey: false }", true)]
    [InlineData("{ key: 'Tab' }", false)]
    [InlineData("{ key: ' ' }", false)]
    [InlineData("{ key: 'Escape' }", false)]
    [InlineData("{ key: 'Backspace' }", false)]
    [InlineData("{ key: 'a' }", false)]
    [InlineData("{ key: 'Enter', ctrlKey: true }", false)]
    [InlineData("{ key: 'Enter', metaKey: true }", false)]
    [InlineData("{ key: 'Enter', altKey: true }", false)]
    [InlineData("{ key: 'Enter', shiftKey: true }", false)]
    [InlineData("{ key: 'Enter', repeat: true }", false)]
    [InlineData("{ key: 'Enter', repeat: false }", true)]
    public void OpensChip_OnlyForEnterWithoutModifiers(string keyEvent, bool expected)
    {
        Assert.Equal(expected ? "true" : "false", bundle.Json($"ContextEditor.opensChip({keyEvent})"));
    }

    // 202 AC-1: the first line "# <name>" (case and surrounding spaces ignored, or the name's last segment) is the
    // head, with its newline and the blank lines straight after it; head + body is the input.
    [Theory]
    [InlineData("# Ideas\n\nText\n", "Ideas", "# Ideas\n\n", "Text\n")]
    [InlineData("# ideas\nText\n", "Ideas", "# ideas\n", "Text\n")]
    [InlineData("#   Ideas  \n\n \t\nText\n", "IDEAS", "#   Ideas  \n\n \t\n", "Text\n")]
    [InlineData("# Anna\n\nNotes\n", "people/Anna", "# Anna\n\n", "Notes\n")]
    [InlineData("# people/Anna\n", "people/Anna", "# people/Anna\n", "")]
    [InlineData("# T", "T", "# T", "")]
    [InlineData("# T\n\n", "T", "# T\n\n", "")]
    [InlineData("# T\n\n\nBody\n", "T", "# T\n\n\n", "Body\n")]
    [InlineData("## Ideas\n\nText\n", "Ideas", "", "## Ideas\n\nText\n")]
    [InlineData("# Other\n\nText\n", "Ideas", "", "# Other\n\nText\n")]
    [InlineData("Ideas\n===\n\nText\n", "Ideas", "", "Ideas\n===\n\nText\n")]
    [InlineData("Ideas\n\n# Ideas\n", "Ideas", "", "Ideas\n\n# Ideas\n")]
    [InlineData("#Ideas\n", "Ideas", "", "#Ideas\n")]
    [InlineData("# Anna\n", "people/Ann", "", "# Anna\n")]
    [InlineData("\n# Ideas\n", "Ideas", "", "\n# Ideas\n")]
    [InlineData("", "Ideas", "", "")]
    // Job 1065 AC-6: a meeting note's title line is "# <title> <date>" or the old "# <date>"; the check is ShownTitle's.
    [InlineData("# Weekly sync 2026-11-15\n\nText\n", "Meetings/Weekly sync/2026-11-15", "# Weekly sync 2026-11-15\n\n", "Text\n")]
    [InlineData("# weekly SYNC 2026-11-15\nText\n", "meetings/Weekly sync/2026-11-15", "# weekly SYNC 2026-11-15\n", "Text\n")]
    [InlineData("# 2026-11-15\n\nText\n", "Meetings/Weekly sync/2026-11-15", "# 2026-11-15\n\n", "Text\n")]
    [InlineData("# A 2028-02-29\n", "Meetings/A/2028-02-29", "# A 2028-02-29\n", "")]
    [InlineData("# Planning 2026-11-15\n", "Meetings/Weekly sync/2026-11-15", "", "# Planning 2026-11-15\n")]
    [InlineData("# A 2026-02-29\n", "Meetings/A/2026-02-29", "", "# A 2026-02-29\n")]
    [InlineData("# A 2026-11-15\n", "Work/A/2026-11-15", "", "# A 2026-11-15\n")]
    [InlineData("# B 2026-11-15\n", "Meetings/A/B/2026-11-15", "", "# B 2026-11-15\n")]
    public void SplitTitle_HidesOnlyAMatchingFirstLine(string markdown, string name, string head, string body)
    {
        using JsonDocument split = JsonDocument.Parse(SplitTitle(markdown, name));

        Assert.Equal(head, split.RootElement.GetProperty("head").GetString());
        Assert.Equal(body, split.RootElement.GetProperty("body").GetString());
    }

    public static TheoryData<string> LosslessWithTitles() => new(FixtureFiles("lossless").Select(Read).Concat(
        ["# T\n", "# T", "# T\n\n\nBody\n", "# T\n\n", "# T\n\n# T\n\nText\n", "# t\n- LATER todo\n"]));

    // 202 AC-2: with the name T, every lossless fixture and every titled note round-trips byte for byte.
    [Theory]
    [MemberData(nameof(LosslessWithTitles))]
    public void TitleName_RoundTripsByteForByte(string markdown)
    {
        Assert.Equal(markdown, RoundTrip(markdown, "T"));
        Assert.Equal("true", bundle.Json($"ContextEditor.isLossless({Js(markdown)}, {Js("T")})"));
    }

    // 202 AC-2: a fixture with its own title as the name keeps its bytes too, and the title fixture hides its title.
    [Theory]
    [MemberData(nameof(Lossless))]
    public void OwnTitleName_RoundTripsByteForByte(string file)
    {
        string markdown = Read(file);
        string name = OwnTitle(markdown) ?? "T";

        Assert.Equal(markdown, RoundTrip(markdown, name));
        Assert.Equal("true", bundle.Json($"ContextEditor.isLossless({Js(markdown)}, {Js(name)})"));
    }

    // 202 AC-2: without a name nothing changes: "# T\n\n\nBody\n" is still lossy and keeps today's result.
    [Fact]
    public void NoName_BehavesAsBefore()
    {
        string markdown = "# T\n\n\nBody\n";

        Assert.Equal("false", bundle.Call("isLossless", markdown));
        Assert.Equal("true", bundle.Json($"ContextEditor.isLossless({Js(markdown)}, {Js("T")})"));
    }

    // 202 AC-3: the body the editor mounts never holds the hidden title.
    [Theory]
    [InlineData("# Ideas\n\nText\n", "Ideas")]
    [InlineData("# Title line\n\nText\n", "title line")]
    [InlineData("# Anna\n\nAnna notes\n", "people/Anna")]
    [InlineData("# T", "T")]
    public void MountedBody_HasNoHiddenTitle(string markdown, string name)
    {
        using JsonDocument split = JsonDocument.Parse(SplitTitle(markdown, name));
        string head = split.RootElement.GetProperty("head").GetString()!;
        string body = split.RootElement.GetProperty("body").GetString()!;
        Assert.NotEqual(string.Empty, head);

        using JsonDocument doc = JsonDocument.Parse(bundle.Call("docJson", body));

        Assert.DoesNotContain(Nodes(doc.RootElement), n => Type(n) == "heading" && n.GetProperty("attrs").GetProperty("level").GetInt32() == 1);
        Assert.DoesNotContain(head.TrimEnd('\n'), body, StringComparison.Ordinal);
    }

    // 202 AC-3: the title fixture's mounted body starts with its text, not its title.
    [Fact]
    public void TitleFixture_BodyStartsAfterTheTitle()
    {
        string markdown = Read("lossless/title-line.md");
        using JsonDocument split = JsonDocument.Parse(SplitTitle(markdown, "Title line"));
        using JsonDocument doc = JsonDocument.Parse(bundle.Call("docJson", split.RootElement.GetProperty("body").GetString()!));

        JsonElement first = doc.RootElement.GetProperty("content")[0];
        Assert.Equal("paragraph", Type(first));
        Assert.DoesNotContain(Nodes(doc.RootElement), n => Type(n) == "heading" && string.Concat(Nodes(n).Select(Text)) == "Title line");
    }

    // 202 AC-4: a level-1 heading that is not hidden keeps level 1, is drawn as h2 and is saved as "# ".
    [Theory]
    [InlineData("Other")]
    [InlineData(null)]
    public void UnhiddenLevelOne_KeptAndDrawnAsH2(string? name)
    {
        string markdown = Read("lossless/headings.md");
        string nameArgument = name is null ? "undefined" : Js(name);
        using JsonDocument split = JsonDocument.Parse(bundle.Json($"JSON.parse(ContextEditor.splitTitle({Js(markdown)}, {nameArgument}))"));
        Assert.Equal(string.Empty, split.RootElement.GetProperty("head").GetString());
        using JsonDocument doc = JsonDocument.Parse(bundle.Call("docJson", markdown));

        JsonElement heading = doc.RootElement.GetProperty("content")[0];
        Assert.Equal("heading", Type(heading));
        Assert.Equal(1, heading.GetProperty("attrs").GetProperty("level").GetInt32());
        Assert.Equal("[\"h2\",{\"class\":\"heading-level-1\"},0]", bundle.Json("ContextEditor.headingDom(1)"));
        string saved = JsonSerializer.Deserialize<string>(bundle.Json($"ContextEditor.roundTrip({Js(markdown)}, {nameArgument})"))!;
        Assert.StartsWith("# Project notes\n", saved, StringComparison.Ordinal);
        Assert.Equal(markdown, saved);
    }

    // 202 AC-4: a level-1 heading below a hidden title stays level 1 in the doc and is saved as "# ".
    [Fact]
    public void LevelOneBelowTitle_StaysLevelOne()
    {
        string markdown = Read("lossless/title-line.md");
        using JsonDocument split = JsonDocument.Parse(SplitTitle(markdown, "Title line"));
        using JsonDocument doc = JsonDocument.Parse(bundle.Call("docJson", split.RootElement.GetProperty("body").GetString()!));

        JsonElement heading = Assert.Single(Nodes(doc.RootElement), n => Type(n) == "heading");
        Assert.Equal(1, heading.GetProperty("attrs").GetProperty("level").GetInt32());
        Assert.Contains("\n# Another level one\n", RoundTrip(markdown, "Title line"), StringComparison.Ordinal);
    }

    // 202 AC-4, 215 AC-1: every heading level is drawn at h2 or below; level 1 is an h2 with the class heading-level-1.
    [Theory]
    [InlineData(1, "[\"h2\",{\"class\":\"heading-level-1\"},0]")]
    [InlineData(2, "[\"h2\",0]")]
    [InlineData(3, "[\"h3\",0]")]
    [InlineData(4, "[\"h4\",0]")]
    [InlineData(5, "[\"h5\",0]")]
    [InlineData(6, "[\"h6\",0]")]
    public void HeadingDom_NeverH1(int level, string expected)
    {
        string dom = bundle.Json($"ContextEditor.headingDom({level})");
        Assert.Equal(expected, dom);
        Assert.DoesNotContain("\"h1\"", dom, StringComparison.Ordinal);
    }

    // 202 AC-5: typing "# " or "## " makes a level-2 heading, "### " level 3; no typed input gives level 1.
    [Theory]
    [InlineData("# ", 2)]
    [InlineData("## ", 2)]
    [InlineData("### ", 3)]
    [InlineData("#### ", 4)]
    [InlineData("###### ", 6)]
    [InlineData("# Title", 2)]
    public void TypedBlock_HeadingLevels(string typed, int level)
    {
        using JsonDocument doc = JsonDocument.Parse(TypedBlock(typed));

        JsonElement heading = Assert.Single(doc.RootElement.GetProperty("content").EnumerateArray());
        Assert.Equal("heading", Type(heading));
        Assert.Equal(level, heading.GetProperty("attrs").GetProperty("level").GetInt32());
    }

    // 202 AC-5: other input stays a paragraph or another block, never a level-1 heading.
    [Theory]
    [InlineData("#")]
    [InlineData("####### ")]
    [InlineData("#tag ")]
    [InlineData("text # ")]
    [InlineData("- # ")]
    [InlineData("> # ")]
    [InlineData("Ideas")]
    public void TypedBlock_NeverLevelOne(string typed)
    {
        using JsonDocument doc = JsonDocument.Parse(TypedBlock(typed));

        Assert.DoesNotContain(Nodes(doc.RootElement), n => Type(n) == "heading" && n.GetProperty("attrs").GetProperty("level").GetInt32() < 2);
    }

    // 202 AC-6: no keymap, input rule or command in the editor sources sets a heading to level 1 (957: notelinkpicker.js added, 1012: workitems.js).
    [Fact]
    public void Sources_NeverSetLevelOne()
    {
        string folder = Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "editor", "src");
        string[] files = ["decisions.js", "glossary.js", "habits.js", "highlight.js", "index.js", "linkify-off.js", "markdown.js", "mermaid-frame.js", "mermaid.js", "notelinkpicker.js", "paste.js", "region.js", "schema.js", "sidebars.js", "table.js", "theme.js", "todomove.js", "view.js", "workitems.js"];
        Assert.Equal(files, Directory.EnumerateFiles(folder, "*.js").Select(f => Path.GetFileName(f)).Order(StringComparer.Ordinal).ToArray());

        foreach (string file in files)
        {
            string text = File.ReadAllText(Path.Combine(folder, file));
            Assert.DoesNotContain("level: 1", text, StringComparison.Ordinal);
            Assert.DoesNotContain("{ level: m[1].length }", text, StringComparison.Ordinal);
        }

        Assert.Contains("level: { default: 1 }", File.ReadAllText(Path.Combine(folder, "schema.js")), StringComparison.Ordinal);
        Assert.Contains("Math.max(m[1].length, 2)", File.ReadAllText(Path.Combine(folder, "view.js")), StringComparison.Ordinal);
    }

    // 689 rework: linkify-it stays out of the bundle (build.mjs aliases it to src/linkify-off.js), so loading the bundle
    // builds none of its large regexes; a bare URL is still plain text, as with linkify off.
    [Fact]
    public void Bundle_HasNoLinkifyIt_UrlStaysText()
    {
        string editor = Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "editor");
        string js = File.ReadAllText(Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "wwwroot", "editor", "editor.js"));
        Assert.Contains("alias: { \"linkify-it\": \"./src/linkify-off.js\" }", File.ReadAllText(Path.Combine(editor, "build.mjs")), StringComparison.Ordinal);
        Assert.DoesNotContain("src_xn", js, StringComparison.Ordinal);
        Assert.DoesNotContain("tpl_email_fuzzy", js, StringComparison.Ordinal);

        string markdown = "See https://example.com/page and www.example.com today\n";
        Assert.Equal(markdown, bundle.Call("roundTrip", markdown));
        Assert.DoesNotContain("\"link\"", bundle.Call("docJson", markdown), StringComparison.Ordinal);
    }

    // 236 AC-1: the leading block's rows (key as written, value trimmed), the body without it, later lines kept.
    [Fact]
    public void AttributeRows_LeadingBlockOnly()
    {
        string markdown = "# P\n\naliases:: A, B\ntype:: person\nrole::\n\nBody\nrole:: x\n";

        Assert.Equal(
            [("aliases", "A, B"), ("type", "person"), ("role", string.Empty)],
            Rows(bundle.Json($"ContextEditor.attributeRows({Js(markdown)}, {Js("P")})")));
        (string head, string attrs, string body) = Split(markdown, "P");
        Assert.Equal(("# P\n\n", "aliases:: A, B\ntype:: person\nrole::\n\n", "Body\nrole:: x\n"), (head, attrs, body));
        using JsonDocument doc = JsonDocument.Parse(bundle.Call("docJson", body));
        JsonElement[] blocks = doc.RootElement.GetProperty("content").EnumerateArray().ToArray();
        string first = string.Concat(Nodes(blocks[0]).Select(Text));
        Assert.StartsWith("Body", first, StringComparison.Ordinal);
        Assert.Contains("role:: x", string.Concat(blocks.SelectMany(Nodes).Select(Text)), StringComparison.Ordinal);
    }

    // 236 AC-1: without a title head the block starts at the very first line; a key shape per KeyEnd, at most 50 chars.
    [Theory]
    [InlineData("role:: x\nText\n", "role", "x")]
    [InlineData("Start-Date_2::   2026  \n", "Start-Date_2", "2026")]
    [InlineData("\u00e9t\u00e9:: v", "\u00e9t\u00e9", "v")]
    [InlineData("a::b\n", "a", "b")]
    public void AttributeRows_NoTitle_FirstLine(string markdown, string key, string value)
    {
        Assert.Equal([(key, value)], Rows(bundle.Json($"ContextEditor.attributeRows({Js(markdown)}, {Js("T")})")));
    }

    // 236 AC-1: a first body line that is not attribute-shaped gives no rows and leaves the body as it is.
    [Theory]
    [InlineData("# T\n\nText\nrole:: x\n")]
    [InlineData("\nrole:: x\n")]
    [InlineData("```\nrole:: x\n```\n")]
    [InlineData(" role:: x\n")]
    [InlineData("# T\n\n role:: x\n")]
    [InlineData("1role:: x\n")]
    [InlineData("role : x\n")]
    [InlineData("role: x\n")]
    [InlineData("-role:: x\n")]
    [InlineData("# Other\n\nrole:: x\n")]
    public void AttributeRows_NoBlock_BodyUnchanged(string markdown)
    {
        Assert.Empty(Rows(bundle.Json($"ContextEditor.attributeRows({Js(markdown)}, {Js("T")})")));
        (string head, string attrs, string body) = Split(markdown, "T");
        Assert.Equal(string.Empty, attrs);
        Assert.Equal(markdown, head + body);
        Assert.Equal(JsonDocument.Parse(SplitTitle(markdown, "T")).RootElement.GetProperty("body").GetString(), body);
    }

    // 236 AC-1: a key over 50 chars is no attribute line; 50 is.
    [Fact]
    public void AttributeRows_KeyLength()
    {
        string fifty = "k" + new string('a', 49);

        Assert.Single(Rows(bundle.Json($"ContextEditor.attributeRows({Js(fifty + ":: v\n")}, {Js("T")})")));
        Assert.Empty(Rows(bundle.Json($"ContextEditor.attributeRows({Js(fifty + "a:: v\n")}, {Js("T")})")));
    }

    // 236 AC-2: for every lossless fixture (with its own title as the name, and with T) head + attrs + body is the input.
    [Theory]
    [MemberData(nameof(Lossless))]
    public void AttributeSplit_JoinsBackExactly(string file)
    {
        string markdown = Read(file);
        foreach (string name in new[] { OwnTitle(markdown) ?? "T", "T" })
        {
            (string head, string attrs, string body) = Split(markdown, name);
            Assert.Equal(markdown, head + attrs + body);
        }
    }

    // 236 AC-2: the new fixture holds a title, a block with empty values and [[Link]] values, and later attribute lines;
    // its block is split off.
    [Fact]
    public void AttributeBlockFixture_CoversTheSpec()
    {
        string markdown = Read(Path.Combine("lossless", "attribute-block.md"));
        (string head, string attrs, string body) = Split(markdown, "Attribute block");

        Assert.Equal("# Attribute block\n\n", head);
        Assert.DoesNotContain('\r', markdown);
        Assert.Contains("role::\n", attrs, StringComparison.Ordinal);
        Assert.Contains("[[ACME]]", attrs, StringComparison.Ordinal);
        Assert.Contains("later:: ", body, StringComparison.Ordinal);
        Assert.Equal(5, Rows(bundle.Json($"ContextEditor.attributeRows({Js(markdown)}, {Js("Attribute block")})")).Count);
        Assert.Equal(markdown, RoundTrip(markdown, "Attribute block"));
    }

    // 236 AC-3: a changed value rewrites only its line; the other rows keep their bytes (LF and CRLF).
    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void EditAttributes_ChangedValue_OnlyThatLine(string eol)
    {
        string attrs = $"aliases::  A,  B {eol}type:: person{eol}role::{eol}{eol}";

        string? edited = Edit(attrs, Edits((0, "aliases", "A,  B"), (1, "type", "company"), (2, "role", string.Empty)));

        Assert.Equal($"aliases::  A,  B {eol}type:: company{eol}role::{eol}{eol}", edited);
        AssertParsed(edited!, ("aliases", "A, B"), ("type", "company"));
    }

    // 236 AC-3: an empty value is written "key::"; nothing changed keeps every byte.
    [Fact]
    public void EditAttributes_EmptyValueAndUnchanged()
    {
        string attrs = "Type::\tperson\nrole::\n";

        Assert.Equal(attrs, Edit(attrs, Edits((0, "Type", "person"), (1, "role", string.Empty))));
        Assert.Equal("Type::\nrole::\n", Edit(attrs, Edits((0, "Type", string.Empty), (1, "role", string.Empty))));
    }

    // 236 AC-3: an added row goes after the last row, before the trailing blank lines, with the block's line ending.
    [Theory]
    [InlineData("type:: person\n\n\n", "type:: person\nstart:: 2026\n\n\n")]
    [InlineData("type:: person\r\n\r\n", "type:: person\r\nstart:: 2026\r\n\r\n")]
    [InlineData("type:: person", "type:: person\nstart:: 2026\n")]
    [InlineData("type:: person\r\n  ", "type:: person\r\nstart:: 2026\r\n  ")]
    public void EditAttributes_Add_BeforeTrailingBlanks(string attrs, string expected)
    {
        string? edited = Edit(attrs, Edits((0, "type", "person"), (-1, "start", "2026")));

        Assert.Equal(expected, edited);
        AssertParsed(edited!, ("type", "person"), ("start", "2026"));
    }

    // 236 AC-3: removing a row drops its line; removing all drops the block and its trailing blank lines.
    [Fact]
    public void EditAttributes_Remove()
    {
        string attrs = "aliases:: A\ntype:: person\nrole:: lead\n\n";

        string? edited = Edit(attrs, Edits((0, "aliases", "A"), (2, "role", "lead")));
        Assert.Equal("aliases:: A\nrole:: lead\n\n", edited);
        AssertParsed(edited!, ("aliases", "A"), ("role", "lead"));
        Assert.Equal(string.Empty, Edit(attrs, "[]"));
        Assert.Equal("aliases:: A\n\n", Edit("aliases:: A\ntype:: x", Edits((0, "aliases", "A"))) + "\n");
    }

    // 236 AC-3: a key or value with a line break or another control character can never add a line.
    [Fact]
    public void EditAttributes_ControlCharacters_StayOnOneLine()
    {
        string? edited = Edit("type:: person\n", Edits((0, "type", "a\nb\r\u2028c\u0000"), (-1, "role", "x\ninjected:: y")));

        Assert.Equal("type:: a b  c\nrole:: x injected:: y\n", edited);
        AssertParsed(edited!, ("type", "a b c"), ("role", "x injected:: y"));
    }

    // 236 AC-3: malformed edits change nothing (null).
    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("[{\"line\":5,\"key\":\"a\",\"value\":\"b\"}]")]
    [InlineData("[{\"line\":-2,\"key\":\"a\",\"value\":\"b\"}]")]
    [InlineData("[{\"line\":0.5,\"key\":\"a\",\"value\":\"b\"}]")]
    [InlineData("[{\"line\":-1,\"key\":1,\"value\":\"b\"}]")]
    [InlineData("[{\"line\":-1,\"key\":\"a\"}]")]
    [InlineData("[{\"line\":-1,\"key\":\"1a\",\"value\":\"b\"}]")]
    [InlineData("[{\"line\":-1,\"key\":\"a b\",\"value\":\"b\"}]")]
    [InlineData("[{\"line\":-1,\"key\":\"\",\"value\":\"b\"}]")]
    [InlineData("[null]")]
    public void EditAttributes_Malformed_Null(string edits)
    {
        Assert.Null(Edit("type:: person\n", edits));
    }

    // 236 AC-3: an edited block parses back to the same rows, and the C# parser reads the same pairs from the whole note.
    [Fact]
    public void EditAttributes_WholeNote_ParsesAsExpected()
    {
        string markdown = "# P\n\naliases:: A, B\ntype:: person\nrole::\n\nBody\nlater:: z\n";
        (string head, string attrs, string body) = Split(markdown, "P");

        string edited = Edit(attrs, Edits((0, "aliases", "A, B"), (2, "role", "Lead"), (-1, "affiliation", "[[ACME]]")))!;

        Assert.Equal(
            [("aliases", "A, B"), ("role", "Lead"), ("affiliation", "[[ACME]]")],
            Rows(bundle.Json($"ContextEditor.attributeRows({Js(head + edited + body)}, {Js("P")})")));
        Assert.Equal(
            [("aliases", "A, B"), ("role", "Lead"), ("affiliation", "[[ACME]]"), ("later", "z")],
            AttributeParser.Parse(head + edited + body).Select(a => (a.Key, a.Value)));
    }

    // 656 AC-7: a first row on a note without a block ends with one blank line (LF), so the body stays its own paragraph.
    [Fact]
    public void EditAttributes_NewBlock_EndsWithBlankLine()
    {
        Assert.Equal("Status:: in review\n\n", Edit(string.Empty, "[{\"line\":-1,\"key\":\"Status\",\"value\":\"in review\"}]"));
        Assert.Equal("a:: 1\nb::\n\n", Edit(string.Empty, Edits((-1, "a", "1"), (-1, "b", string.Empty))));
        Assert.Equal(string.Empty, Edit(string.Empty, "[]"));
    }

    // 656 AC-7: the edited note (with a title, without one, with an empty body) parses the new row in JS and C#, keeps
    // the body as its own paragraph and round-trips byte for byte. AC-7 as amended after round 2: a CRLF note reaches
    // the editor as LF (the desktop mounts it with "\r\n" as "\n", Open_MountsTextAndFocuses), so the CRLF note is
    // checked as the text the editor gets; an exact CRLF result is out of scope.
    [Theory]
    [InlineData("# Plan\n\nBody\n", "# Plan\n\nStatus:: in review\n\nBody\n")]
    [InlineData("Body\n", "Status:: in review\n\nBody\n")]
    [InlineData("# Plan\n\n", "# Plan\n\nStatus:: in review\n\n")]
    [InlineData("# Plan\r\n\r\nBody\r\n", "# Plan\n\nStatus:: in review\n\nBody\n")]
    public void EditAttributes_NewBlock_WholeNote(string note, string expected)
    {
        string markdown = note.Replace("\r\n", "\n", StringComparison.Ordinal);
        (string head, string attrs, string body) = Split(markdown, "Plan");
        Assert.Equal(string.Empty, attrs);

        string edited = head + Edit(attrs, Edits((-1, "Status", "in review"))) + body;

        Assert.Equal(expected, edited);
        Assert.Equal([("Status", "in review")], Rows(bundle.Json($"ContextEditor.attributeRows({Js(edited)}, {Js("Plan")})")));
        Assert.Equal([("status", "in review")], AttributeParser.Parse(edited).Select(a => (a.Key, a.Value)));
        Assert.Equal(edited, RoundTrip(edited, "Plan"));
        (string _, string newAttrs, string rest) = Split(edited, "Plan");
        Assert.Equal("Status:: in review\n\n", newAttrs);
        Assert.Equal(body, rest);
    }

    private (string Head, string Attrs, string Body) Split(string markdown, string name)
    {
        using JsonDocument title = JsonDocument.Parse(SplitTitle(markdown, name));
        string head = title.RootElement.GetProperty("head").GetString()!;
        using JsonDocument split = JsonDocument.Parse(JsonSerializer.Deserialize<string>(
            bundle.Json($"ContextEditor.attributeSplitJson({Js(title.RootElement.GetProperty("body").GetString()!)})"))!);
        return (head, split.RootElement.GetProperty("attrs").GetString()!, split.RootElement.GetProperty("body").GetString()!);
    }

    private static List<(string Key, string Value)> Rows(string json)
    {
        using JsonDocument doc = JsonDocument.Parse(JsonSerializer.Deserialize<string>(json)!);
        return doc.RootElement.EnumerateArray()
            .Select(r => (r.GetProperty("key").GetString()!, r.GetProperty("value").GetString()!)).ToList();
    }

    private string? Edit(string attrs, string edits) =>
        JsonSerializer.Deserialize<string?>(bundle.Json($"ContextEditor.editAttributes({Js(attrs)}, {Js(edits)})"));

    private static string Edits(params (int Line, string Key, string Value)[] edits) =>
        JsonSerializer.Serialize(edits.Select(e => new { line = e.Line, key = e.Key, value = e.Value }));

    private static void AssertParsed(string text, params (string Key, string Value)[] expected) =>
        Assert.Equal(expected.Select(e => (e.Key.ToLowerInvariant(), e.Value)), AttributeParser.Parse(text).Select(a => (a.Key, a.Value)));

    private string SplitTitle(string markdown, string name) =>
        JsonSerializer.Deserialize<string>(bundle.Json($"ContextEditor.splitTitle({Js(markdown)}, {Js(name)})"))!;

    private string RoundTrip(string markdown, string name) =>
        JsonSerializer.Deserialize<string>(bundle.Json($"ContextEditor.roundTrip({Js(markdown)}, {Js(name)})"))!;

    private string Outline(string markdown, string name) =>
        JsonSerializer.Deserialize<string>(bundle.Json($"ContextEditor.outline({Js(markdown)}, {Js(name)})"))!;

    private static List<string> Headings(string json)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        return doc.RootElement.EnumerateArray()
            .Select(h => $"{h.GetProperty("level").GetInt32()}|{h.GetProperty("text").GetString()}")
            .ToList();
    }

    // 205 AC-11: the body's headings without the hidden title, chips as raw text, marks dropped, code left out.
    [Fact]
    public void Outline_BodyHeadings_NoTitle_ChipsRaw()
    {
        string markdown = "# Plan\n\n## A\ntext\n### **B** #x\n```\n# not\n```\n";

        Assert.Equal(["2|A", "3|B #x"], Headings(Outline(markdown, "Plan")));
    }

    // 205 AC-11: without a matching name the first line is a heading of the body.
    [Fact]
    public void Outline_OtherName_KeepsFirstHeading()
    {
        Assert.Equal(["1|Plan", "2|A"], Headings(Outline("# Plan\n\n## A\n", "Other")));
        Assert.Equal([], Headings(Outline("", "Plan")));
    }

    // 205 AC-11: a heading link survives the round trip.
    [Theory]
    [InlineData("[[Plan#Goals]]\n")]
    [InlineData("See [[Plan#Next steps]] and [[#Intro]].\n")]
    public void RoundTrip_HeadingLink_Unchanged(string markdown)
    {
        Assert.Equal(markdown, bundle.Call("roundTrip", markdown));
    }

    // 205: the page functions exist in the bundle.
    [Fact]
    public void Bundle_HasHeadingFunctions()
    {
        Assert.Equal("[\"function\",\"function\",\"function\"]", bundle.Json(
            "[typeof ContextEditor.outline, typeof ContextEditor.headings, typeof ContextEditor.scrollToHeading]"));
    }

    // 232 AC-1: a typed @[Name] is the same mention node the parser makes.
    [Fact]
    public void TypedBlock_Mention_SameAsParsed()
    {
        string typed = "@[Anna Schmidt]";

        Assert.Equal(["mention|@[Anna Schmidt]|Anna Schmidt"], Children(TypedBlock(typed)));
        using JsonDocument typedDoc = JsonDocument.Parse(TypedBlock(typed));
        using JsonDocument parsedDoc = JsonDocument.Parse(bundle.Call("docJson", typed));
        JsonElement typedNode = Nodes(typedDoc.RootElement).Single(n => Type(n) == "mention");
        JsonElement parsedNode = Nodes(parsedDoc.RootElement).Single(n => Type(n) == "mention");
        Assert.Equal(parsedNode.GetRawText(), typedNode.GetRawText());
    }

    // 232 AC-2, AC-3: the chip appears on ']', between the text around it; the name is normalized, raw kept.
    [Theory]
    [InlineData("@[Anna", new[] { "text|@[Anna" })]
    [InlineData("Met @[Anna] today", new[] { "text|Met ", "mention|@[Anna]|Anna", "text| today" })]
    [InlineData("@[  Anna   Schmidt ]", new[] { "mention|@[  Anna   Schmidt ]|Anna Schmidt" })]
    [InlineData("a\t@[Anna]", new[] { "text|a\t", "mention|@[Anna]|Anna" })]
    public void TypedBlock_Mention_Children(string typed, string[] children)
    {
        Assert.Equal(children, Children(TypedBlock(typed)));
    }

    public static TheoryData<string> NoMentionTyped() => new()
    {
        "a@[Anna]",
        "@[]",
        "@[ ]",
        "@[a/b]",
        "@[.Anna]",
        "@[Anna.]",
        "@[CON]",
        "@[" + new string('a', 101) + "]",
    };

    // 232 AC-4: what the parser refuses stays plain text.
    [Theory]
    [MemberData(nameof(NoMentionTyped))]
    public void TypedBlock_NoMention_PlainText(string typed)
    {
        using JsonDocument doc = JsonDocument.Parse(TypedBlock(typed));

        Assert.DoesNotContain(Nodes(doc.RootElement), n => Type(n) == "mention");
        Assert.Equal(typed, string.Concat(Nodes(doc.RootElement).Select(Text)));
    }

    // 232 AC-4: no chip in a code block.
    [Fact]
    public void TypedBlock_NoMention_InCodeBlock()
    {
        using JsonDocument doc = JsonDocument.Parse(TypedBlock("``` \n@[Anna]"));

        Assert.Equal("code_block", Type(Assert.Single(doc.RootElement.GetProperty("content").EnumerateArray())));
        Assert.DoesNotContain(Nodes(doc.RootElement), n => Type(n) == "mention");
        Assert.Equal("\n@[Anna]", string.Concat(Nodes(doc.RootElement).Select(Text)));
    }

    // 232 AC-5: '(' straight after the chip turns it back into text; any other character keeps it.
    [Theory]
    [InlineData("@[Anna](", new[] { "text|@[Anna](" })]
    [InlineData("Met @[Anna](", new[] { "text|Met @[Anna](" })]
    [InlineData("@[Anna] ", new[] { "mention|@[Anna]|Anna", "text| " })]
    [InlineData("@[Anna].", new[] { "mention|@[Anna]|Anna", "text|." })]
    [InlineData("@[Anna] (", new[] { "mention|@[Anna]|Anna", "text| (" })]
    [InlineData("#tag(", new[] { "text|#tag(" })]
    [InlineData("[[Plan]](", new[] { "noteLink|[[Plan]]", "text|(" })]
    public void TypedBlock_Mention_Paren(string typed, string[] children)
    {
        Assert.Equal(children, Children(TypedBlock(typed)));
    }

    public static TheoryData<string> MentionTyped()
    {
        TheoryData<string> data = new()
        {
            // "@[Anna] x", not "@[Anna] ": the parser drops a paragraph's trailing space whatever comes before it.
            "@[Anna Schmidt]", "@[Anna", "Met @[Anna] today", "@[  Anna   Schmidt ]", "@[Anna](", "@[Anna] x", "@[Anna].",
            "@[Anna] (",
        };
        foreach (string typed in NoMentionTyped())
        {
            data.Add(typed);
        }

        return data;
    }

    // 232 AC-6: saving a typed note writes what a saved and reopened note gives (a saved note ends with "\n").
    [Theory]
    [MemberData(nameof(MentionTyped))]
    public void TypedMarkdown_EqualsRoundTrip(string typed)
    {
        Assert.Equal(bundle.Call("roundTrip", typed + "\n"), TypedMarkdown(typed));
    }

    // 232 AC-6: in a code block the typed text is saved as code (typedBlock types "\n" as text inside the block).
    [Fact]
    public void TypedMarkdown_CodeBlock_AsTyped()
    {
        Assert.Equal("```\n\n@[Anna]\n```\n", TypedMarkdown("``` \n@[Anna]"));
        Assert.Equal("```\n\n@[Anna]\n```\n", bundle.Call("roundTrip", "```\n\n@[Anna]\n```\n"));
    }

    // 232 AC-6: the typed text is saved as typed.
    [Theory]
    [InlineData("@[Anna Schmidt]")]
    [InlineData("Met @[Anna] today")]
    public void TypedMarkdown_AsTyped(string typed)
    {
        Assert.Equal(typed + "\n", TypedMarkdown(typed));
    }

    // 232 AC-7: the saved text lists the person as a mention.
    [Fact]
    public void TypedMarkdown_ListsMention()
    {
        using JsonDocument doc = JsonDocument.Parse(bundle.Call("inlineNodes", TypedMarkdown("@[Anna Schmidt]")));

        Assert.Equal(["Anna Schmidt"], doc.RootElement.GetProperty("mentions").EnumerateArray().Select(m => m.GetString()!).ToArray());
    }

    private string TypedMarkdown(string text) =>
        JsonSerializer.Deserialize<string>(bundle.Json($"ContextEditor.typedMarkdown({Js(text)})"))!;

    // The first block's children as "type|text" or "type|raw|name" (mention) or "type|raw" (other chips).
    private static string[] Children(string json)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement block = Assert.Single(doc.RootElement.GetProperty("content").EnumerateArray());
        if (!block.TryGetProperty("content", out JsonElement content))
        {
            return [];
        }

        return content.EnumerateArray().Select(n => Type(n) switch
        {
            "text" => "text|" + Text(n),
            "mention" => $"mention|{n.GetProperty("attrs").GetProperty("raw").GetString()}|{n.GetProperty("attrs").GetProperty("name").GetString()}",
            _ => $"{Type(n)}|{n.GetProperty("attrs").GetProperty("raw").GetString()}",
        }).ToArray();
    }

    private string TypedBlock(string text) =>
        JsonSerializer.Deserialize<string>(bundle.Json($"ContextEditor.typedBlock({Js(text)})"))!;

    // 263 AC-1: a fence is a Mermaid fence when the first word of its info is "mermaid" in any ASCII case.
    [Theory]
    [InlineData("mermaid", true)]
    [InlineData(" Mermaid title", true)]
    [InlineData("MERMAID", true)]
    [InlineData("mermaid\ttitle=\"x\"", true)]
    [InlineData("mermaidx", false)]
    [InlineData("", false)]
    [InlineData("js", false)]
    [InlineData("mer maid", false)]
    [InlineData("x mermaid", false)]
    public void Mermaid_IsMermaidFence(string info, bool expected)
    {
        Assert.Equal(expected ? "true" : "false", bundle.Json($"ContextEditor.isMermaidFence({Js(info)})"));
    }

    // 263 AC-2: only a matching "rendered" reply with a bounded string that starts with <svg is drawn.
    [Theory]
    [InlineData("""{"type":"rendered","id":7,"svg":"<svg viewBox=\"0 0 1 1\"></svg>"}""", "svg")]
    [InlineData("""{"type":"rendered","id":7,"svg":"  \n<svg></svg>"}""", "svg")]
    [InlineData("""{"type":"failed","id":7}""", "failed")]
    [InlineData("""{"type":"rendered","id":7}""", "failed")]
    [InlineData("""{"type":"rendered","id":7,"svg":null}""", "failed")]
    [InlineData("""{"type":"rendered","id":7,"svg":42}""", "failed")]
    [InlineData("""{"type":"rendered","id":7,"svg":"<img src=x onerror=alert(1)>"}""", "failed")]
    [InlineData("""{"type":"rendered","id":7,"svg":"text <svg></svg>"}""", "failed")]
    [InlineData("""{"type":"rendered","id":8,"svg":"<svg></svg>"}""", "ignore")]
    [InlineData("""{"type":"failed","id":"7"}""", "ignore")]
    [InlineData("""{"type":"rendered","svg":"<svg></svg>"}""", "ignore")]
    [InlineData("""{"type":"other","id":7,"svg":"<svg></svg>"}""", "ignore")]
    [InlineData("""{"id":7,"svg":"<svg></svg>"}""", "ignore")]
    [InlineData("null", "ignore")]
    [InlineData("7", "ignore")]
    [InlineData("\"<svg></svg>\"", "ignore")]
    [InlineData("""[{"type":"rendered","id":7,"svg":"<svg></svg>"}]""", "ignore")]
    [InlineData("not json", "ignore")]
    public void Mermaid_ResultKind(string json, string kind)
    {
        Assert.Equal(Js(kind), bundle.Json($"ContextEditor.mermaidResultJson({Js(json)}, 7).kind"));
    }

    // 263 AC-2: a drawn result carries the svg unchanged, and a failed one carries nothing else.
    [Fact]
    public void Mermaid_ResultShapes()
    {
        string svg = """{"type":"rendered","id":3,"svg":"<svg><text>x</text></svg>"}""";
        Assert.Equal("""{"kind":"svg","svg":"<svg><text>x</text></svg>"}""", bundle.Json($"ContextEditor.mermaidResultJson({Js(svg)}, 3)"));
        Assert.Equal("""{"kind":"failed"}""", bundle.Json($"ContextEditor.mermaidResultJson({Js("""{"type":"failed","id":3,"error":"Parse error"}""")}, 3)"));
    }

    // 263 AC-2: the svg may be at most 5,000,000 chars.
    [Theory]
    [InlineData(5_000_000, "svg")]
    [InlineData(5_000_001, "failed")]
    public void Mermaid_ResultSvgSizeLimit(int length, string kind)
    {
        string expression = "ContextEditor.mermaidResultJson(JSON.stringify({ type: \"rendered\", id: 1, svg: \"<svg\" + \"a\".repeat("
            + (length - 4) + ") }), 1).kind";
        Assert.Equal(Js(kind), bundle.Json(expression));
    }

    // 263 AC-3: text over 50,000 chars, empty or whitespace-only text is never sent to the frame.
    [Theory]
    [InlineData(1, true)]
    [InlineData(50_000, true)]
    [InlineData(50_001, false)]
    public void Mermaid_ShouldRenderLimit(int length, bool expected)
    {
        Assert.Equal(expected ? "true" : "false", bundle.Json($"ContextEditor.shouldRender(\"a\".repeat({length}))"));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("\n\t  \n")]
    public void Mermaid_ShouldRender_NotForBlankText(string text)
    {
        Assert.Equal("false", bundle.Json($"ContextEditor.shouldRender({Js(text)})"));
    }

    // 263 AC-5: the Mermaid fixture covers backtick and tilde fences, longer fences and info words after "mermaid", and
    // round-trips byte for byte (Lossless_RoundTripsByteForByte runs it too).
    [Fact]
    public void Mermaid_FixtureRoundTrips()
    {
        string markdown = Read(Path.Combine("lossless", "mermaid.md"));
        string[] needed = ["```mermaid\n", "```Mermaid title=", "~~~mermaid\n", "~~~~mermaid\n", "````mermaid\n", "```mermaidx\n"];

        Assert.All(needed, n => Assert.Contains(n, markdown, StringComparison.Ordinal));
        Assert.Equal(markdown, bundle.Call("roundTrip", markdown));
        Assert.Equal("true", bundle.Call("isLossless", markdown));
    }

    // 263 AC-5: tilde and longer fences are kept for every code block, and a fence grows past a run of its own character.
    [Theory]
    [InlineData("~~~\ncode\n~~~\n")]
    [InlineData("~~~js\ncode\n~~~\n")]
    [InlineData("~~~~~mermaid\ngraph TD\n~~~~~\n")]
    [InlineData("````\n```\ninner\n```\n````\n")]
    [InlineData("~~~mermaid\nA --> B\n~~~")]
    public void Fences_RoundTrip(string markdown)
    {
        Assert.Equal(markdown, bundle.Call("roundTrip", markdown));
    }

    // 263 AC-5: a CRLF note with Mermaid fences reaches the editor as LF (NoteStore.ReadForEdit), round-trips byte for
    // byte there, and saving that unchanged text writes nothing, so the file keeps its CRLF bytes.
    [Fact]
    public void Mermaid_CrlfNote_RoundTripsAndStaysUnchanged()
    {
        string root = Path.Combine(Path.GetTempPath(), "context-mermaid-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string lf = Read(Path.Combine("lossless", "mermaid.md"));
            byte[] bytes = System.Text.Encoding.UTF8.GetBytes(lf.Replace("\n", "\r\n", StringComparison.Ordinal));
            string path = Path.Combine(root, "Diagrams.md");
            File.WriteAllBytes(path, bytes);
            NoteStore store = new(root);

            EditableNote opened = store.ReadForEdit(new NoteInfo("Diagrams", File.GetLastWriteTime(path), path));
            string edited = bundle.Call("roundTrip", opened.Text);

            Assert.Equal(lf, opened.Text);
            Assert.True(opened.HadCrlf);
            Assert.Equal(opened.Text, edited);
            Assert.Equal(NoteSaveResult.Unchanged, store.SaveIfUnchanged(opened, edited, out _));
            Assert.Equal(bytes, File.ReadAllBytes(path));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static string Js(string text) => JsonSerializer.Serialize(text);

    private static string? OwnTitle(string markdown)
    {
        string first = markdown.Split('\n')[0];
        return first.StartsWith("# ", StringComparison.Ordinal) ? first[2..].Trim() : null;
    }

    private static string Read(string file)
    {
        byte[] bytes = File.ReadAllBytes(Path.Combine(RepoFiles.Root(), "tests", "Context.Desktop.Tests", "RoundTrip", file));
        return new System.Text.UTF8Encoding(false, true).GetString(bytes);
    }

    private static IEnumerable<JsonElement> Nodes(JsonElement node)
    {
        yield return node;
        if (node.TryGetProperty("content", out JsonElement content))
        {
            foreach (JsonElement child in content.EnumerateArray())
            {
                foreach (JsonElement nested in Nodes(child))
                {
                    yield return nested;
                }
            }
        }
    }

    private static string Type(JsonElement node) => node.GetProperty("type").GetString()!;

    private static string Text(JsonElement node) => node.TryGetProperty("text", out JsonElement text) ? text.GetString()! : string.Empty;

    private static bool HasMark(JsonElement node, string mark) =>
        node.TryGetProperty("marks", out JsonElement marks) && marks.EnumerateArray().Any(m => m.GetProperty("type").GetString() == mark);

    // 329 AC-5, 602 AC-9: both task kinds in Logseq's keywords round-trip byte for byte, also nested, numbered and next
    // to plain items.
    [Theory]
    [InlineData("- GLATER a\n")]
    [InlineData("- GNOW a\n")]
    [InlineData("- GDONE a\n")]
    [InlineData("- LATER a\n")]
    [InlineData("- NOW a\n")]
    [InlineData("- DONE a\n")]
    [InlineData("- GLATER a\n- LATER b\n- GDONE c\n- DONE d\n- GNOW e\n- NOW f\n- g\n")]
    [InlineData("- GLATER a\n  - LATER nested\n")]
    [InlineData("1. GLATER a\n2. LATER b\n")]
    public void TaskKinds_RoundTripByteForByte(string markdown)
    {
        Assert.Equal(markdown, bundle.Call("roundTrip", markdown));
        Assert.Equal("true", bundle.Call("isLossless", markdown));
    }

    // 602 AC-9: an old box opened in the editor is saved in keyword form; a keyword-like word that is no marker stays.
    [Theory]
    [InlineData("- { } a\n", "- GLATER a\n")]
    [InlineData("- {x} a\n", "- GDONE a\n")]
    [InlineData("- {X} a\n", "- GDONE a\n")]
    [InlineData("- [ ] a\n", "- LATER a\n")]
    [InlineData("- [x] a\n", "- DONE a\n")]
    [InlineData("- [X] a\n", "- DONE a\n")]
    [InlineData("* [ ] a\n", "- LATER a\n")]
    [InlineData("- LATERx a\n", "- LATERx a\n")]
    [InlineData("- later a\n", "- later a\n")]
    public void OldBoxes_SavedAsKeywords(string markdown, string expected)
    {
        Assert.Equal(expected, bundle.Call("roundTrip", markdown));
    }

    // 329 AC-5, 602 AC-9: docJson gives each list item's checked, kind and now: "global" for the G-keywords, "local"
    // for the others, null for a plain item; now is true for an open NOW item only.
    [Fact]
    public void DocJson_TaskItems_HaveCheckedAndKind()
    {
        using JsonDocument doc = JsonDocument.Parse(
            bundle.Call("docJson", "- GLATER a\n- GDONE b\n- LATER c\n- DONE d\n- e\n- GNOW f\n- NOW g\n"));

        string[] items = Nodes(doc.RootElement)
            .Where(n => Type(n) == "list_item")
            .Select(n => $"{Attr(n, "checked")}|{Attr(n, "kind")}|{Attr(n, "now")}")
            .ToArray();

        Assert.Equal(
            ["False|global|False", "True|global|False", "False|local|False", "True|local|False", "null|null|False",
                "False|global|True", "False|local|True"],
            items);
    }

    // 602 AC-9: a NOW item has the class "now" next to its kind's classes; a LATER or DONE item has not.
    [Fact]
    public void TaskClass_NowItem_HasNowClass()
    {
        string json = bundle.Call("taskClassesJson", "- GNOW a\n- NOW b\n- GLATER c\n- DONE d\n- [>] e\n");

        Assert.Equal(
            ["task global now", "task local now", "task global", "task local done", "task local carry"],
            JsonSerializer.Deserialize<string[]>(json)!);
    }

    // 329 AC-5, 602 AC-10: ticking a task item writes DONE/GDONE of its own kind, and unticking LATER/GLATER; a NOW
    // item ticks to DONE.
    [Theory]
    [InlineData("- GLATER a\n", 0, "- GDONE a\n")]
    [InlineData("- GDONE a\n", 0, "- GLATER a\n")]
    [InlineData("- LATER a\n", 0, "- DONE a\n")]
    [InlineData("- DONE a\n", 0, "- LATER a\n")]
    [InlineData("- GNOW a\n", 0, "- GDONE a\n")]
    [InlineData("- NOW a\n", 0, "- DONE a\n")]
    [InlineData("- LATER a\n- GLATER b\n", 1, "- LATER a\n- GDONE b\n")]
    public void Toggle_KeepsTheKind(string markdown, int index, string expected)
    {
        string json = bundle.Json($"ContextEditor.toggledMarkdown({Js(markdown)}, {index})");

        Assert.Equal(expected, JsonSerializer.Deserialize<string>(json));
    }

    // 602 AC-10: Mod-Enter's cycle LATER -> NOW -> DONE -> LATER, the G-forms likewise; a carried item counts as LATER.
    [Theory]
    [InlineData("- LATER a\n", 1, "- NOW a\n")]
    [InlineData("- LATER a\n", 2, "- DONE a\n")]
    [InlineData("- LATER a\n", 3, "- LATER a\n")]
    [InlineData("- GLATER a\n", 1, "- GNOW a\n")]
    [InlineData("- GNOW a\n", 1, "- GDONE a\n")]
    [InlineData("- GDONE a\n", 1, "- GLATER a\n")]
    [InlineData("- [>] a\n", 1, "- NOW a\n")]
    public void Cycle_LaterNowDone(string markdown, int times, string expected)
    {
        string json = bundle.Json($"ContextEditor.cycledMarkdown({Js(markdown)}, 0, {times})");

        Assert.Equal(expected, JsonSerializer.Deserialize<string>(json));
    }

    // 602 AC-10: Mod-Enter cycles the innermost task item around the caret; in a plain item it changes nothing.
    [Theory]
    [InlineData("- LATER a⟦b", "- NOW ab")]
    [InlineData("- GNOW a⟦b", "- GDONE ab")]
    [InlineData("- LATER outer\n  - GLATER in⟦ner", "- LATER outer\n  - GNOW inner")]
    [InlineData("- a⟦b", "- ab")]
    public void CycleKey_CyclesInnermostTaskItem(string markdown, string expected)
    {
        string json = bundle.Json($"ContextEditor.commandMarkdown({Js(markdown)}, \"Mod-Enter\")");

        Assert.Equal(expected, JsonSerializer.Deserialize<string>(json));
    }

    // 329 AC-5, 602 AC-10, 727 AC-2, AC-3: Alt-Enter (Enter before job 727) at the end of a task item makes an
    // unchecked LATER/GLATER item of the same kind. 727 AC-9: in the middle it splits the item into two tasks; the
    // second half of a done task stays done, of an open task is open.
    [Theory]
    [InlineData("- GLATER a⟦", "- GLATER a\n- GLATER b")]
    [InlineData("- GDONE a⟦", "- GDONE a\n- GLATER b")]
    [InlineData("- GNOW a⟦", "- GNOW a\n- GLATER b")]
    [InlineData("- LATER a⟦", "- LATER a\n- LATER b")]
    [InlineData("- DONE a⟦", "- DONE a\n- LATER b")]
    [InlineData("- NOW a⟦", "- NOW a\n- LATER b")]
    [InlineData("- a⟦", "- a\n- b")]
    [InlineData("- GLATER a⟦c", "- GLATER a\n- GLATER bc")]
    [InlineData("- DONE a⟦c", "- DONE a\n- DONE bc")]
    [InlineData("- GDONE a⟦c", "- GDONE a\n- GDONE bc")]
    [InlineData("- NOW a⟦c", "- NOW a\n- LATER bc")]
    [InlineData("- GNOW a⟦c", "- GNOW a\n- GLATER bc")]
    [InlineData("- [>] a⟦c", "- [>] a\n- LATER bc")]
    public void AltEnter_InTaskItem_SameKindUnchecked(string markdown, string expected)
    {
        string json = bundle.Json($"ContextEditor.commandMarkdown({Js(markdown)}, \"Alt-Enter\", \"b\")");

        Assert.Equal(expected, JsonSerializer.Deserialize<string>(json));
    }

    // 727 AC-1, AC-5, AC-8: Enter in a task item of any kind gives a plain item: at the end a new plain item, in the
    // middle a split whose first half keeps its keyword and whose second half is plain; with the caret at the start of
    // the text an empty task of the same keyword stays above and the text moves below as a plain item.
    [Theory]
    [InlineData("- LATER a⟦", "- LATER a\n- b")]
    [InlineData("- NOW a⟦", "- NOW a\n- b")]
    [InlineData("- DONE a⟦", "- DONE a\n- b")]
    [InlineData("- GLATER a⟦", "- GLATER a\n- b")]
    [InlineData("- GNOW a⟦", "- GNOW a\n- b")]
    [InlineData("- GDONE a⟦", "- GDONE a\n- b")]
    [InlineData("- [>] a⟦", "- [>] a\n- b")]
    [InlineData("- LATER a⟦c", "- LATER a\n- bc")]
    [InlineData("- NOW a⟦c", "- NOW a\n- bc")]
    [InlineData("- DONE a⟦c", "- DONE a\n- bc")]
    [InlineData("- GLATER a⟦c", "- GLATER a\n- bc")]
    [InlineData("- GNOW a⟦c", "- GNOW a\n- bc")]
    [InlineData("- GDONE a⟦c", "- GDONE a\n- bc")]
    [InlineData("- [>] a⟦c", "- [>] a\n- bc")]
    [InlineData("- x\n  - GLATER a⟦", "- x\n  - GLATER a\n  - b")]
    [InlineData("- LATER ⟦a", "- LATER \n- ba")]
    [InlineData("- GDONE ⟦a", "- GDONE \n- ba")]
    public void Enter_InTaskItem_GivesPlainItem(string markdown, string expected)
    {
        string json = bundle.Json($"ContextEditor.commandMarkdown({Js(markdown)}, \"Enter\", \"b\")");

        Assert.Equal(expected, JsonSerializer.Deserialize<string>(json));
    }

    // 727 AC-1, AC-5: the second half of a mid-split is a plain item in the doc (no checked, kind or now state), the
    // first half keeps its own.
    [Fact]
    public void Enter_MidSplitOfTask_SecondHalfHasNoTaskState()
    {
        string markdown = JsonSerializer.Deserialize<string>(
            bundle.Json($"ContextEditor.commandMarkdown({Js("- GNOW a⟦c")}, \"Enter\")"))!;
        using JsonDocument doc = JsonDocument.Parse(bundle.Call("docJson", markdown));

        List<JsonElement> items = Nodes(doc.RootElement).Where(n => Type(n) == "list_item").ToList();
        Assert.Equal(("False", "global", "True"),
            (Attr(items[0], "checked"), Attr(items[0], "kind"), Attr(items[0], "now")));
        Assert.Equal(("null", "null", "False"),
            (Attr(items[1], "checked"), Attr(items[1], "kind"), Attr(items[1], "now")));
    }

    // 727 AC-2, AC-6: on any line that is no task with text, Alt-Enter does exactly what Enter does: a plain item, a
    // paragraph, a code block line, and an empty task (whose handling stays as before).
    [Theory]
    [InlineData("- a⟦", "- a\n- ")]
    [InlineData("- a⟦b", "- a\n- b")]
    [InlineData("a⟦b", "a\n\nb")]
    [InlineData("```\nab⟦\n```", "```\nab\n\n```")]
    [InlineData("- LATER a\n- LATER ⟦", "- LATER a")]
    [InlineData("- a\n  - GLATER ⟦", "- a\n- ")]
    public void AltEnter_OffATask_IsEnter(string markdown, string expected)
    {
        string enter = JsonSerializer.Deserialize<string>(
            bundle.Json($"ContextEditor.commandMarkdown({Js(markdown)}, \"Enter\")"))!;
        string alt = JsonSerializer.Deserialize<string>(
            bundle.Json($"ContextEditor.commandMarkdown({Js(markdown)}, \"Alt-Enter\")"))!;

        Assert.Equal(expected, alt);
        Assert.Equal(enter, alt);
    }

    // 727 AC-4: Shift-Enter and Enter on an empty task behave as before job 727 (values recorded from the bundle before
    // the change): Shift-Enter breaks the line in the item, Enter on an empty last task ends the list, a nested one
    // moves out as a plain item.
    [Theory]
    [InlineData("- LATER a⟦b", "Shift-Enter", "- LATER a\\\n  b")]
    [InlineData("- LATER a\n- LATER ⟦", "Enter", "- LATER a")]
    [InlineData("- a\n  - GLATER ⟦", "Enter", "- a\n- ")]
    public void ShiftEnterAndEmptyTaskEnter_AsBefore(string markdown, string key, string expected)
    {
        string json = bundle.Json($"ContextEditor.commandMarkdown({Js(markdown)}, {Js(key)})");

        Assert.Equal(expected, JsonSerializer.Deserialize<string>(json));
    }

    // 329 AC-6, 602 AC-10: typing a keyword or an old box after -, * or + at a paragraph start, or in an empty list
    // item, makes that kind of task item at once (saved as keyword), and the next typed text lands right after the
    // marker (the caret did not move).
    [Theory]
    [InlineData("⟦", "- LATER abc", "- LATER abc")]
    [InlineData("⟦", "- GLATER abc", "- GLATER abc")]
    [InlineData("⟦", "- NOW abc", "- NOW abc")]
    [InlineData("⟦", "- GDONE abc", "- GDONE abc")]
    [InlineData("⟦", "- [ ] abc", "- LATER abc")]
    [InlineData("⟦", "- [x] abc", "- DONE abc")]
    [InlineData("⟦", "- { } abc", "- GLATER abc")]
    [InlineData("⟦", "- {x} abc", "- GDONE abc")]
    [InlineData("⟦", "* { } abc", "- GLATER abc")]
    [InlineData("⟦", "+ [ ] abc", "- LATER abc")]
    [InlineData("⟦rest", "* GLATER ", "- GLATER rest")]
    [InlineData("⟦rest", "+ [ ] ", "- LATER rest")]
    [InlineData("- ⟦", "{ } abc", "- GLATER abc")]
    [InlineData("- ⟦", "GLATER abc", "- GLATER abc")]
    [InlineData("- ⟦", "[x] abc", "- DONE abc")]
    [InlineData("1. ⟦", "LATER abc", "1. LATER abc")]
    public void Typing_Box_MakesTaskItem_CaretAfterBox(string markdown, string typed, string expected)
    {
        Assert.Equal(expected, TypedAt(markdown, typed));
    }

    // 329 AC-6: the item made by typing has the typed kind and checked state in the doc, not text.
    [Fact]
    public void Typing_Box_GivesTaskNodeNotText()
    {
        using JsonDocument doc = JsonDocument.Parse(bundle.Call("docJson", TypedAt("⟦", "* { } abc")));

        JsonElement item = Nodes(doc.RootElement).Single(n => Type(n) == "list_item");
        Assert.Equal(("False", "global"), (Attr(item, "checked"), Attr(item, "kind")));
        Assert.Equal("abc", Nodes(item).Where(n => Type(n) == "text").Select(Text).Single());
    }

    // 329 AC-6: the input rules never fire in a code block, inline code, mid-line, in a task item or for {X}.
    [Theory]
    [InlineData("```\n⟦\n```", "- { } x", "```\n- { } x\n```")]
    [InlineData("```\n⟦\n```", "- GLATER x", "```\n- GLATER x\n```")]
    [InlineData("`⟦x`", "- { } ", "`- { } x`")]
    [InlineData("a ⟦", "- { } x", "a - { } x")]
    [InlineData("a ⟦", "- LATER x", "a - LATER x")]
    [InlineData("- LATER ⟦", "{ } x", "- LATER { } x")]
    [InlineData("- LATER ⟦", "GLATER x", "- LATER GLATER x")]
    [InlineData("⟦", "* {X} x", "* {X} x")]
    public void Typing_Box_NotInCodeOrMidLine(string markdown, string typed, string expected)
    {
        Assert.Equal(expected, TypedAt(markdown, typed));
    }

    // 329 AC-6, 602 AC-10: pasted lines of both kinds, keywords or old boxes, become task items of their kind.
    [Fact]
    public void Paste_BothKinds_GivesTaskItems()
    {
        string json = bundle.Json($"ContextEditor.pastedMarkdown({Js("- GLATER a\n- LATER b\n- GDONE c\n- NOW d\n")}, false, \"\")");
        using JsonDocument pasted = JsonDocument.Parse(JsonSerializer.Deserialize<string>(json)!);
        string markdown = pasted.RootElement.GetProperty("markdown").GetString()!;

        using JsonDocument doc = JsonDocument.Parse(bundle.Call("docJson", markdown));
        Assert.Equal(
            ["False|global", "False|local", "True|global", "False|local"],
            Nodes(doc.RootElement).Where(n => Type(n) == "list_item").Select(n => $"{Attr(n, "checked")}|{Attr(n, "kind")}"));
        Assert.Equal("- GLATER a\n- LATER b\n- GDONE c\n- NOW d", markdown.TrimEnd('\n'));

        string old = bundle.Json($"ContextEditor.pastedMarkdown({Js("- { } a\n- [x] b\n")}, false, \"\")");
        using JsonDocument oldDoc = JsonDocument.Parse(JsonSerializer.Deserialize<string>(old)!);
        Assert.Equal(
            "- GLATER a\n- DONE b",
            bundle.Call("roundTrip", oldDoc.RootElement.GetProperty("markdown").GetString()!).TrimEnd('\n'));

        // After text in a paragraph: the item follows that text's paragraph; other pasted text stays the default paste.
        string after = bundle.Json($"ContextEditor.pastedMarkdown({Js("- GLATER x\r\n")}, false, {Js("intro")})");
        using JsonDocument afterDoc = JsonDocument.Parse(JsonSerializer.Deserialize<string>(after)!);
        Assert.Equal("intro\n\n- GLATER x", afterDoc.RootElement.GetProperty("markdown").GetString()!.TrimEnd('\n'));
        string mixed = bundle.Json($"ContextEditor.pastedMarkdown({Js("- GLATER x\nplain")}, false, \"\")");
        using JsonDocument mixedDoc = JsonDocument.Parse(JsonSerializer.Deserialize<string>(mixed)!);
        Assert.Equal(JsonValueKind.Null, mixedDoc.RootElement.GetProperty("markdown").ValueKind);
    }

    // 330 AC-5: a "[>]" item is an unchecked task of kind "carry"; it round-trips byte for byte; in code it is text.
    [Theory]
    [InlineData("- [>] a\n")]
    [InlineData("- a\n  - [>] nested\n")]
    [InlineData("- [>] a\n- LATER b\n- GLATER c\n")]
    [InlineData("```\n- [>] a\n```\n")]
    public void CarryItem_RoundTripsByteForByte(string markdown)
    {
        Assert.Equal(markdown, bundle.Call("roundTrip", markdown));
        Assert.Equal("true", bundle.Call("isLossless", markdown));
    }

    // 330 AC-5: a "*" list keeps its "[>]" box; the editor writes every bullet as "-" (house style, as for "* LATER").
    [Fact]
    public void CarryItem_StarBullet_KeepsTheBox()
    {
        Assert.Equal("- [>] a\n", bundle.Call("roundTrip", "* [>] a\n"));
        Assert.Equal(
            bundle.Call("roundTrip", "* LATER a\n").Replace("LATER", "[>]", StringComparison.Ordinal),
            bundle.Call("roundTrip", "* [>] a\n"));
    }

    [Fact]
    public void CarryItem_DocJson_UncheckedCarry_TextInCode()
    {
        using JsonDocument doc = JsonDocument.Parse(bundle.Call("docJson", "- [>] a\n"));
        JsonElement item = Nodes(doc.RootElement).Single(n => Type(n) == "list_item");
        Assert.Equal(("False", "carry"), (Attr(item, "checked"), Attr(item, "kind")));
        Assert.Equal("a", Nodes(item).Where(n => Type(n) == "text").Select(Text).Single());

        using JsonDocument code = JsonDocument.Parse(bundle.Call("docJson", "```\n- [>] a\n```\n"));
        Assert.DoesNotContain(Nodes(code.RootElement), n => Type(n) == "list_item");
        Assert.Equal("- [>] a", Nodes(code.RootElement).Where(n => Type(n) == "text").Select(Text).Single());
    }

    // 330 AC-6: carriedMarkdown turns "LATER" into "[>]" and back; other markers stay as they are.
    [Theory]
    [InlineData("- LATER a\n", 0, "- [>] a\n")]
    [InlineData("- [>] a\n", 0, "- LATER a\n")]
    [InlineData("- DONE a\n", 0, "- DONE a\n")]
    [InlineData("- GLATER a\n", 0, "- GLATER a\n")]
    [InlineData("- GDONE a\n", 0, "- GDONE a\n")]
    [InlineData("- GLATER a\n- LATER b\n", 1, "- GLATER a\n- [>] b\n")]
    [InlineData("1. LATER a\n", 0, "1. [>] a\n")]
    public void Carried_TogglesOnlyOpenCheckboxes(string markdown, int index, string expected)
    {
        string json = bundle.Json($"ContextEditor.carriedMarkdown({Js(markdown)}, {index})");

        Assert.Equal(expected, JsonSerializer.Deserialize<string>(json));
    }

    // 330 AC-7, 602 AC-10, 727 AC-3: ticking a "[>]" item gives "DONE" (and unticking that "LATER"); Alt-Enter (Enter
    // before job 727) in it makes a "LATER" item.
    [Fact]
    public void CarryItem_TickAndEnter()
    {
        string ticked = JsonSerializer.Deserialize<string>(bundle.Json($"ContextEditor.toggledMarkdown({Js("- [>] a\n")}, 0)"))!;
        Assert.Equal("- DONE a\n", ticked);
        Assert.Equal("- LATER a\n", JsonSerializer.Deserialize<string>(bundle.Json($"ContextEditor.toggledMarkdown({Js(ticked)}, 0)")));

        string json = bundle.Json($"ContextEditor.commandMarkdown({Js("- [>] a⟦")}, \"Alt-Enter\", \"b\")");
        Assert.Equal("- [>] a\n- LATER b", JsonSerializer.Deserialize<string>(json));
    }

    // 330 AC-8: typing "- [>] " at a paragraph start, or "[>] " in an empty plain item, makes a carry item at once.
    [Theory]
    [InlineData("⟦", "- [>] abc", "- [>] abc")]
    [InlineData("⟦", "* [>] abc", "- [>] abc")]
    [InlineData("⟦rest", "+ [>] ", "- [>] rest")]
    [InlineData("- ⟦", "[>] abc", "- [>] abc")]
    public void Typing_CarryBox_MakesCarryItem(string markdown, string typed, string expected)
    {
        Assert.Equal(expected, TypedAt(markdown, typed));
        using JsonDocument doc = JsonDocument.Parse(bundle.Call("docJson", TypedAt(markdown, typed)));
        JsonElement item = Nodes(doc.RootElement).Single(n => Type(n) == "list_item");
        Assert.Equal(("False", "carry"), (Attr(item, "checked"), Attr(item, "kind")));
    }

    [Fact]
    public void Typing_CarryBox_CommandMarkdown_GivesCarryItem()
    {
        string json = bundle.Json($"ContextEditor.commandMarkdown({Js("- ⟦")}, \"Mod-Alt-n\", \"[>] abc\")");

        Assert.Equal("- [>] abc", JsonSerializer.Deserialize<string>(json));
    }

    // 330 AC-9: Mod-Alt-n toggles the innermost task item around the caret; elsewhere the document stays the same.
    [Theory]
    [InlineData("- LATER a⟦b", "- [>] ab")]
    [InlineData("- [>] ⟦ab", "- LATER ab")]
    [InlineData("- LATER outer\n  - LATER in⟦ner", "- LATER outer\n  - [>] inner")]
    [InlineData("- LATER outer\n  - GLATER in⟦ner", "- LATER outer\n  - GLATER inner")]
    [InlineData("- DONE a⟦b", "- DONE ab")]
    [InlineData("- GLATER a⟦b", "- GLATER ab")]
    [InlineData("- GDONE a⟦b", "- GDONE ab")]
    [InlineData("- a⟦b", "- ab")]
    [InlineData("a⟦b", "ab")]
    public void CarryKey_TogglesInnermostOpenCheckbox(string markdown, string expected)
    {
        string json = bundle.Json($"ContextEditor.commandMarkdown({Js(markdown)}, \"Mod-Alt-n\")");

        Assert.Equal(expected, JsonSerializer.Deserialize<string>(json));
    }

    // ---- 341: the theme ----

    // 341 AC-6: setTheme sets data-theme on the root element for "light", "dark" and (575) "cream", and removes it for
    // "system" and any other value; it starts from a set attribute so a removal shows.
    [Theory]
    [InlineData("\"light\"", "light")]
    [InlineData("\"dark\"", "dark")]
    [InlineData("\"cream\"", "cream")]
    [InlineData("\"system\"", null)]
    [InlineData("\"Cream\"", null)]
    [InlineData("\"Dark\"", null)]
    [InlineData("\"blue\"", null)]
    [InlineData("\"\"", null)]
    [InlineData("null", null)]
    [InlineData("undefined", null)]
    [InlineData("1", null)]
    public void SetTheme_SetsOrRemovesDataTheme(string argument, string? expected)
    {
        string json = bundle.Json($$"""
            (() => {
              const attrs = { "data-theme": "dark" };
              const root = {
                setAttribute(name, value) { attrs[name] = String(value); },
                removeAttribute(name) { delete attrs[name]; },
              };
              globalThis.document = { documentElement: root };
              try {
                ContextEditor.setTheme({{argument}});
              } finally {
                delete globalThis.document;
              }
              return Object.prototype.hasOwnProperty.call(attrs, "data-theme") ? attrs["data-theme"] : null;
            })()
            """);

        Assert.Equal(expected is null ? "null" : Js(expected), json);
        Assert.Equal("\"undefined\"", bundle.Json("typeof document"));
    }

    // 341 AC-6: without a document setTheme does nothing and doesn't throw.
    [Fact]
    public void SetTheme_NoDocument_DoesNothing()
    {
        Assert.Equal("true", bundle.Json("ContextEditor.setTheme(\"dark\") === undefined"));
    }

    // 579 AC-10: a custom theme's overrides become one adopted sheet after the others, holding only the fixed keys
    // with a lower-case #rrggbb value (in key order, on the base's selectors; Cream adds its card and bar blocks); a
    // built-in theme then removes that sheet and keeps the others.
    [Fact]
    public void SetTheme_Overrides_AdoptOneCheckedSheet_BuiltInRemovesIt()
    {
        string json = bundle.Json("""
            (() => {
              const attrs = {};
              const root = {
                setAttribute(name, value) { attrs[name] = String(value); },
                removeAttribute(name) { delete attrs[name]; },
              };
              class FakeSheet {
                constructor() { this.text = null; }
                replaceSync(text) { this.text = text; }
              }
              const app = { text: "app" };
              const doc = { documentElement: root, adoptedStyleSheets: [app] };
              globalThis.document = doc;
              globalThis.CSSStyleSheet = FakeSheet;
              const texts = () => doc.adoptedStyleSheets.map((sheet) => sheet.text);
              try {
                const colours = Object.create({ inherited: "#000000" });
                Object.assign(colours, {
                  text: "#AABBCC", accent: "#abcdef", bogus: "#000000", panel: "red", background: "#fff;}",
                  line: "url(x)", frame: "#123456; color: red", grey: 5, "tag-bg": "#0a0b0c",
                });
                ContextEditor.setTheme("cream", {
                  colours,
                  cardColours: { background: "#fffff0", "tag-text": null, "x}y": "#111111" },
                });
                const cream = texts();
                ContextEditor.setTheme("dark", { colours: { accent: "#010203" } });
                const dark = texts();
                ContextEditor.setTheme("system", { colours: { evil: "#010203", text: "} body { x" } });
                const empty = texts();
                ContextEditor.setTheme("dark", { colours: { accent: "#010203" } });
                ContextEditor.setTheme("light");
                return { cream, dark, empty, light: texts(), theme: attrs["data-theme"] };
              } finally {
                delete globalThis.document;
                delete globalThis.CSSStyleSheet;
              }
            })()
            """);

        using JsonDocument result = JsonDocument.Parse(json);
        string[] Texts(string name) => result.RootElement.GetProperty(name).EnumerateArray().Select(e => e.GetString()!).ToArray();
        Assert.Equal(
            [
                "app",
                ":root[data-theme=\"cream\"] { --accent: #abcdef; --tag-bg: #0a0b0c; }\n"
                    + ":root[data-theme=\"cream\"] .current-region, :root[data-theme=\"cream\"] .todos-region, "
                    + ":root[data-theme=\"cream\"] .dialog { --background: #fffff0; }\n"
                    + ":root[data-theme=\"cream\"] .layout.right-collapsed > .todos-region, :root[data-theme=\"cream\"] .top-bar "
                    + "{ --accent: #abcdef; --tag-bg: #0a0b0c; }\n",
            ],
            Texts("cream"));
        Assert.Equal(["app", ":root[data-theme=\"dark\"] { --accent: #010203; }\n"], Texts("dark"));
        Assert.Equal(["app"], Texts("empty"));
        Assert.Equal(["app"], Texts("light"));
        Assert.Equal("light", result.RootElement.GetProperty("theme").GetString());
        Assert.Equal("\"undefined\"", bundle.Json("typeof CSSStyleSheet"));
    }

    // 934 AC-1, AC-2, AC-3: every setTheme call dispatches one "context-theme" event on document, detail { name } with
    // no overrides, after data-theme and the adopted sheet are applied; also when only the overrides change.
    [Fact]
    public void SetTheme_DispatchesContextThemeEvent_AfterTheThemeIsApplied()
    {
        string json = bundle.Json("""
            (() => {
              const attrs = {};
              const root = {
                setAttribute(name, value) { attrs[name] = String(value); },
                removeAttribute(name) { delete attrs[name]; },
              };
              class FakeSheet {
                constructor() { this.text = null; }
                replaceSync(text) { this.text = text; }
              }
              class FakeEvent {
                constructor(type, init) { this.type = type; this.detail = init ? init.detail : undefined; }
              }
              const events = [];
              const doc = {
                documentElement: root,
                adoptedStyleSheets: [],
                dispatchEvent(event) {
                  events.push({
                    type: event.type,
                    detail: event.detail,
                    keys: Object.keys(event.detail),
                    theme: Object.prototype.hasOwnProperty.call(attrs, "data-theme") ? attrs["data-theme"] : null,
                    sheets: doc.adoptedStyleSheets.map((sheet) => sheet.text),
                  });
                  return true;
                },
              };
              globalThis.document = doc;
              globalThis.CSSStyleSheet = FakeSheet;
              globalThis.CustomEvent = FakeEvent;
              try {
                const results = [];
                results.push(ContextEditor.setTheme("light"));
                results.push(ContextEditor.setTheme("dark", { colours: { accent: "#010203" } }));
                results.push(ContextEditor.setTheme("dark", { colours: { accent: "#040506" } }));
                results.push(ContextEditor.setTheme("system"));
                return { events, undefinedResults: results.every((r) => r === undefined) };
              } finally {
                delete globalThis.document;
                delete globalThis.CSSStyleSheet;
                delete globalThis.CustomEvent;
              }
            })()
            """);

        using JsonDocument result = JsonDocument.Parse(json);
        JsonElement[] events = result.RootElement.GetProperty("events").EnumerateArray().ToArray();
        Assert.Equal(4, events.Length);
        string[] names = ["light", "dark", "dark", "system"];
        string?[] themes = ["light", "dark", "dark", null];
        string[][] sheets =
        [
            [],
            [":root[data-theme=\"dark\"] { --accent: #010203; }\n"],
            [":root[data-theme=\"dark\"] { --accent: #040506; }\n"],
            [],
        ];
        for (int i = 0; i < events.Length; i++)
        {
            Assert.Equal("context-theme", events[i].GetProperty("type").GetString());
            Assert.Equal(names[i], events[i].GetProperty("detail").GetProperty("name").GetString());
            Assert.Equal(["name"], events[i].GetProperty("keys").EnumerateArray().Select(e => e.GetString()!).ToArray());
            JsonElement theme = events[i].GetProperty("theme");
            Assert.Equal(themes[i], theme.ValueKind == JsonValueKind.Null ? null : theme.GetString());
            Assert.Equal(sheets[i], events[i].GetProperty("sheets").EnumerateArray().Select(e => e.GetString()!).ToArray());
        }

        Assert.True(result.RootElement.GetProperty("undefinedResults").GetBoolean());
        Assert.Equal("\"undefined\"", bundle.Json("typeof CustomEvent"));
    }

    // 934 AC-1, AC-4: setTheme returns undefined, doesn't throw and dispatches nothing in a document without
    // dispatchEvent, a host without CustomEvent (dispatchEvent present) and a host without document.
    [Fact]
    public void SetTheme_HostWithoutEvents_DispatchesNothingAndDoesNotThrow()
    {
        string json = bundle.Json("""
            (() => {
              const root = { setAttribute() {}, removeAttribute() {} };
              let made = 0;
              class FakeEvent {
                constructor() { made += 1; }
              }
              const dispatched = [];
              const results = [];
              try {
                globalThis.document = { documentElement: root };
                globalThis.CustomEvent = FakeEvent;
                results.push(ContextEditor.setTheme("dark"));
                delete globalThis.CustomEvent;
                globalThis.document = { documentElement: root, dispatchEvent(event) { dispatched.push(event); return true; } };
                results.push(ContextEditor.setTheme("dark"));
                delete globalThis.document;
                globalThis.CustomEvent = FakeEvent;
                results.push(ContextEditor.setTheme("dark"));
              } finally {
                delete globalThis.document;
                delete globalThis.CustomEvent;
              }
              return { results: results.map((r) => r === undefined), made, dispatched: dispatched.length };
            })()
            """);

        Assert.Equal("{\"results\":[true,true,true],\"made\":0,\"dispatched\":0}", json);
        Assert.Equal("\"undefined\"", bundle.Json("typeof document"));
    }

    // 579 AC-10: themeCss gives System's overrides on :root:not([data-theme]) and nothing for a missing set.
    [Theory]
    [InlineData("\"system\", { colours: { panel: \"#0f0f0f\" } }", ":root:not([data-theme]) { --panel: #0f0f0f; }\n")]
    [InlineData("\"blue\", { colours: { panel: \"#0f0f0f\" } }", ":root:not([data-theme]) { --panel: #0f0f0f; }\n")]
    [InlineData("\"light\", { cardColours: { panel: \"#0f0f0f\" } }", "")]
    [InlineData("\"light\", null", "")]
    [InlineData("\"light\", \"--text: red\"", "")]
    [InlineData("\"light\"", "")]
    public void ThemeCss_ChecksTheOverrides(string arguments, string expected)
    {
        Assert.Equal(Js(expected), bundle.Json($"ContextEditor.themeCss({arguments})"));
    }

    // 583 AC-1: THEME_KEYS is ThemeColours.Keys in the same order: every key given (in reverse order) comes out once, in
    // Keys order, and nothing else does.
    [Fact]
    public void ThemeCss_KeysAreThemeColoursKeys_InOrder()
    {
        string colours = "{ " + string.Join(", ", ThemeColours.Keys.Reverse().Append("code-bg").Select(k => $"\"{k}\": \"#010203\"")) + " }";

        string css = JsonSerializer.Deserialize<string>(bundle.Json($"ContextEditor.themeCss(\"light\", {{ colours: {colours} }})"))!;

        string expected = ":root[data-theme=\"light\"] {" + string.Concat(ThemeColours.Keys.Select(k => $" --{k}: #010203;")) + " }\n";
        Assert.Equal(expected, css);
    }

    // 583 AC-4: the new keys are emitted on the same selectors as the other keys (Cream's frame, card and bar blocks);
    // an invalid value is dropped.
    [Fact]
    public void ThemeCss_NewKeys_SameSelectors_InvalidDropped()
    {
        string arguments = "\"cream\", { colours: { \"sidebar-text\": \"#111111\", red: \"#222222\", yellow: \"#ffd60a; x\" }, "
            + "cardColours: { \"todo-text\": \"#333333\", yellow: \"#7a5600\", red: \"red\" } }";

        string css = JsonSerializer.Deserialize<string>(bundle.Json($"ContextEditor.themeCss({arguments})"))!;

        Assert.Equal(
            ":root[data-theme=\"cream\"] { --sidebar-text: #111111; --red: #222222; }\n"
                + ":root[data-theme=\"cream\"] .current-region, :root[data-theme=\"cream\"] .todos-region, "
                + ":root[data-theme=\"cream\"] .dialog { --todo-text: #333333; --yellow: #7a5600; }\n"
                + ":root[data-theme=\"cream\"] .layout.right-collapsed > .todos-region, :root[data-theme=\"cream\"] .top-bar "
                + "{ --sidebar-text: #111111; --red: #222222; }\n",
            css);
    }

    // ---- 490: the sidebar widths ----

    // 490 AC-9: setSidebars sets --left-width and --right-width on the root element for integers in bounds and
    // leaves a variable alone for anything else ("abc", -5, a fraction, out of range, missing).
    [Theory]
    [InlineData("240, 280", "240px", "280px")]
    [InlineData("160, 520", "160px", "520px")]
    [InlineData("480, 200", "480px", "200px")]
    [InlineData("\"abc\", 300", null, "300px")]
    [InlineData("-5, -5", null, null)]
    [InlineData("159, 521", null, null)]
    [InlineData("481, 199", null, null)]
    [InlineData("200.5, 300", null, "300px")]
    [InlineData("\"240\", \"280\"", null, null)]
    [InlineData("300", "300px", null)]
    [InlineData("", null, null)]
    public void SetSidebars_SetsValidWidthsOnly(string arguments, string? left, string? right)
    {
        string json = bundle.Json($$"""
            (() => {
              const props = {};
              const root = { style: { setProperty(name, value) { props[name] = String(value); } } };
              globalThis.document = { documentElement: root };
              try {
                ContextEditor.setSidebars({{arguments}});
              } finally {
                delete globalThis.document;
              }
              return [props["--left-width"] ?? null, props["--right-width"] ?? null, Object.keys(props).length];
            })()
            """);

        int count = (left is null ? 0 : 1) + (right is null ? 0 : 1);
        Assert.Equal(
            "[" + (left is null ? "null" : Js(left)) + "," + (right is null ? "null" : Js(right)) + "," + count + "]",
            json);
        Assert.Equal("\"undefined\"", bundle.Json("typeof document"));
    }

    // 490 AC-9: the committed bundle exports setSidebars, and without a document it does nothing and doesn't throw.
    [Fact]
    public void SetSidebars_Exported_NoDocument_DoesNothing()
    {
        Assert.Equal("\"function\"", bundle.Json("typeof ContextEditor.setSidebars"));
        Assert.Equal("true", bundle.Json("ContextEditor.setSidebars(240, 280) === undefined"));
    }

    // ---- 836: the window's width for the narrow view ----

    // 836 AC-11: watchWidth reports the rounded width once at start, then once per animation frame after a resize and
    // only when the rounded value changed; it writes nothing on the page.
    [Fact]
    public void WatchWidth_ReportsOnceAtStartAndPerChangedResize()
    {
        string json = bundle.Json("""
            (() => {
              const calls = [];
              const frames = [];
              const listeners = {};
              const ref = { invokeMethodAsync(name, width) { calls.push([name, width]); return Promise.resolve(); } };
              globalThis.window = {
                innerWidth: 1084.4,
                addEventListener(type, handler) { (listeners[type] = listeners[type] || []).push(handler); },
                requestAnimationFrame(callback) { frames.push(callback); return frames.length; },
              };
              const resize = () => listeners.resize.forEach(h => h());
              const frame = () => frames.splice(0).forEach(f => f());
              try {
                ContextEditor.watchWidth(ref);
                const atStart = calls.length;
                window.innerWidth = 900;
                resize();
                resize();
                const queued = frames.length;
                const beforeFrame = calls.length;
                frame();
                window.innerWidth = 900.3;
                resize();
                frame();
                window.innerWidth = 599.6;
                resize();
                frame();
                return [atStart, queued, beforeFrame, Object.keys(listeners), calls];
              } finally {
                delete globalThis.window;
              }
            })()
            """);

        Assert.Equal(
            "[1,1,1,[\"resize\"],[[\"OnViewportWidth\",1084],[\"OnViewportWidth\",900],[\"OnViewportWidth\",600]]]",
            json);
        Assert.Equal("\"undefined\"", bundle.Json("typeof window"));
    }

    // 836 AC-11: without a window or a usable reference, watchWidth does nothing and doesn't throw.
    [Fact]
    public void WatchWidth_Exported_NoWindowOrReference_DoesNothing()
    {
        Assert.Equal("\"function\"", bundle.Json("typeof ContextEditor.watchWidth"));
        Assert.Equal("true", bundle.Json("ContextEditor.watchWidth({ invokeMethodAsync() { throw new Error('no'); } }) === undefined"));
        Assert.Equal("true", bundle.Json("""
            (() => {
              let added = 0;
              globalThis.window = { innerWidth: 500, addEventListener() { added++; } };
              try {
                ContextEditor.watchWidth(null);
                ContextEditor.watchWidth({});
                return added === 0;
              } finally {
                delete globalThis.window;
              }
            })()
            """));
    }

    // ---- 806: the split view's divider ----

    // 806 AC-16: setSplit sets --split-left on the root element for an integer from 20 to 80 and ignores anything else.
    [Theory]
    [InlineData("50", "50%")]
    [InlineData("20", "20%")]
    [InlineData("80", "80%")]
    [InlineData("19", null)]
    [InlineData("81", null)]
    [InlineData("50.5", null)]
    [InlineData("\"50\"", null)]
    [InlineData("null", null)]
    [InlineData("", null)]
    public void SetSplit_SetsValidPercentOnly(string arguments, string? left)
    {
        string json = bundle.Json($$"""
            (() => {
              const props = {};
              const root = { style: { setProperty(name, value) { props[name] = String(value); } } };
              globalThis.document = { documentElement: root };
              try {
                ContextEditor.setSplit({{arguments}});
              } finally {
                delete globalThis.document;
              }
              return [props["--split-left"] ?? null, Object.keys(props).length];
            })()
            """);

        Assert.Equal("[" + (left is null ? "null" : Js(left)) + "," + (left is null ? 0 : 1) + "]", json);
        Assert.Equal("\"undefined\"", bundle.Json("typeof document"));
    }

    // 806 AC-9: splitBox answers the split note area's left edge and width, or [0, 0] when there is none.
    [Fact]
    public void SplitBox_AnswersTheBox()
    {
        string json = bundle.Json("""
            (() => {
              const area = { getBoundingClientRect() { return { left: 120.5, width: 900, top: 3, height: 4 }; } };
              globalThis.document = { querySelector(selector) { return selector === ".note-area.split" ? area : null; } };
              try {
                const found = ContextEditor.splitBox();
                globalThis.document = { querySelector() { return null; } };
                return [found, ContextEditor.splitBox()];
              } finally {
                delete globalThis.document;
              }
            })()
            """);

        Assert.Equal("[[120.5,900],[0,0]]", json);
    }

    // 806 AC-16: the committed bundle exports setSplit and splitBox; without a document they do nothing and don't throw.
    [Fact]
    public void Split_Exported_NoDocument_DoesNothing()
    {
        Assert.Equal("\"function\"", bundle.Json("typeof ContextEditor.setSplit"));
        Assert.Equal("\"function\"", bundle.Json("typeof ContextEditor.splitBox"));
        Assert.Equal("true", bundle.Json("ContextEditor.setSplit(50) === undefined"));
        Assert.Equal("[0,0]", bundle.Json("ContextEditor.splitBox()"));
    }

    // ---- 804: the middle column's scroll place ----

    // 804 AC-9: setRegionScrollTop sets the scroll top of the .current-region around the element for a finite value of
    // 0 or more and ignores NaN, Infinity, negative and non-number values.
    [Theory]
    [InlineData("420", "420")]
    [InlineData("0", "0")]
    [InlineData("12.5", "12.5")]
    [InlineData("NaN", "7")]
    [InlineData("Infinity", "7")]
    [InlineData("-Infinity", "7")]
    [InlineData("-1", "7")]
    [InlineData("\"420\"", "7")]
    [InlineData("undefined", "7")]
    public void SetRegionScrollTop_SetsFiniteNonNegativeOnly(string top, string expected)
    {
        string json = bundle.Json($$"""
            (() => {
              const region = { scrollTop: 7 };
              const inner = { closest: selector => selector === ".current-region" ? region : null };
              ContextEditor.setRegionScrollTop(inner, {{top}});
              return region.scrollTop;
            })()
            """);

        Assert.Equal(expected, json);
    }

    // 804 AC-9: regionScrollTop reads the region around the element (or the element itself, as closest matches it) and
    // returns 0 without a region, without closest, for no element and for a scroll top that is not a finite number.
    [Theory]
    [InlineData("{ closest: s => s === '.current-region' ? { scrollTop: 420 } : null }", "420")]
    [InlineData("(() => { const self = { scrollTop: 33, closest: s => s === '.current-region' ? self : null }; return self; })()", "33")]
    [InlineData("{ closest: () => null }", "0")]
    [InlineData("{ scrollTop: 5 }", "0")]
    [InlineData("null", "0")]
    [InlineData("undefined", "0")]
    [InlineData("{ closest: () => ({ scrollTop: NaN }) }", "0")]
    [InlineData("{ closest: () => ({ scrollTop: -3 }) }", "0")]
    public void RegionScrollTop_ZeroWithoutRegion(string element, string expected)
    {
        Assert.Equal(expected, bundle.Json($"ContextEditor.regionScrollTop({element})"));
    }

    // 1144 AC-10: the focus is lost when no element holds it: none, the body, or one no longer in the page.
    [Theory]
    [InlineData("null", "true")]
    [InlineData("body", "true")]
    [InlineData("{ isConnected: false }", "true")]
    [InlineData("{ isConnected: true }", "false")]
    public void FocusLost_OnlyWithoutAHolder(string active, string expected)
    {
        string json = bundle.Json($$"""
            (() => {
              const body = {};
              const before = globalThis.document;
              globalThis.document = { body };
              document.activeElement = {{active}};
              const lost = ContextEditor.focusLost();
              globalThis.document = before;
              return lost;
            })()
            """);

        Assert.Equal(expected, json);
    }

    // 1144 AC-1: while split, an element's own pane is what scrolls, not the column around both panes.
    [Fact]
    public void RegionScrollTop_InSplitPane_IsThePane()
    {
        string json = bundle.Json("""
            (() => {
              const column = { scrollTop: 7 };
              const pane = { scrollTop: 40 };
              const inner = { closest: s => s === ".note-pane" ? pane : s === ".current-region" ? column : null };
              const before = ContextEditor.regionScrollTop(inner);
              ContextEditor.setRegionScrollTop(inner, 90);
              return [before, pane.scrollTop, column.scrollTop];
            })()
            """);

        Assert.Equal("[40,90,7]", json);
    }

    // 804 AC-9: setRegionScrollTop without a region (no closest, no element) does nothing and doesn't throw.
    [Fact]
    public void SetRegionScrollTop_NoRegion_DoesNothing()
    {
        Assert.Equal("\"function\"", bundle.Json("typeof ContextEditor.setRegionScrollTop"));
        Assert.Equal("true", bundle.Json("ContextEditor.setRegionScrollTop({ scrollTop: 1 }, 40) === undefined"));
        Assert.Equal("true", bundle.Json("ContextEditor.setRegionScrollTop(null, 40) === undefined"));
        Assert.Equal("true", bundle.Json("ContextEditor.setRegionScrollTop({ closest: () => null }, 40) === undefined"));
    }

    // 341 AC-8: dark when data-theme is dark, or when there is none and the system prefers dark; otherwise default.
    [Theory]
    [InlineData("\"dark\"", "true", "dark")]
    [InlineData("\"dark\"", "false", "dark")]
    [InlineData("\"light\"", "true", "default")]
    [InlineData("\"light\"", "false", "default")]
    [InlineData("null", "true", "dark")]
    [InlineData("null", "false", "default")]
    [InlineData("undefined", "true", "dark")]
    [InlineData("\"\"", "true", "dark")]
    [InlineData("\"\"", "false", "default")]
    [InlineData("\"blue\"", "true", "default")]
    [InlineData("\"Dark\"", "false", "default")]
    [InlineData("\"cream\"", "true", "default")]
    [InlineData("\"cream\"", "false", "default")]
    public void MermaidTheme_EveryCombination(string dataTheme, string prefersDark, string expected)
    {
        Assert.Equal(Js(expected), bundle.Json($"ContextEditor.mermaidTheme({dataTheme}, {prefersDark})"));
    }

    // 341 AC-8: every render message carries the page's theme; the frame reconfigures Mermaid with the message's theme
    // for each render and takes only "dark", anything else as "default" (source and committed frame bundle).
    [Fact]
    public void Mermaid_RenderMessageCarriesTheme_FrameFallsBackToDefault()
    {
        string desktop = Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder);
        string mermaid = File.ReadAllText(Path.Combine(desktop, "editor", "src", "mermaid.js"));
        string frame = File.ReadAllText(Path.Combine(desktop, "editor", "src", "mermaid-frame.js"));
        string frameBundle = File.ReadAllText(Path.Combine(desktop, "wwwroot", "mermaid", "mermaid-frame.js"));
        string theme = File.ReadAllText(Path.Combine(desktop, "editor", "src", "theme.js"));

        Assert.Contains("const message = { type: \"render\", id, text, theme: currentMermaidTheme() };", mermaid, StringComparison.Ordinal);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(mermaid, @"type: ""render"""));
        Assert.Contains("return mermaidTheme(dataTheme, prefersDark);", theme, StringComparison.Ordinal);
        Assert.Contains("getAttribute(\"data-theme\")", theme, StringComparison.Ordinal);
        Assert.Contains("return value === \"dark\" ? \"dark\" : \"default\";", frame, StringComparison.Ordinal);
        Assert.Matches(@"async function render\(id, text, theme\) \{[^}]*configure\(theme\);", frame);
        Assert.Contains("render(data.id, data.text, theme)", frame, StringComparison.Ordinal);
        Assert.DoesNotContain("matchMedia", frame, StringComparison.Ordinal);
        Assert.Matches(@"return [a-zA-Z_$][\w$]*===""dark""\?""dark"":""default""", frameBundle);
        Assert.DoesNotContain("prefers-color-scheme", frameBundle, StringComparison.Ordinal);
    }

    // 1110 AC-15: an edit elsewhere in the note keeps every pro and con of a question as it was written.
    [Fact]
    public void Typed_ElsewhereInTheNote_KeepsProsAndCons()
    {
        const string Question = "?d ab12-42 Which database?\n\n- Postgres\n  - + we know it\n  - - needs a server\n"
            + "- SQLite\n  - + no server\n  - - one writer\n\n";

        Assert.Equal(Question + "Other text, edited\n", TypedAt(Question + "Other text⟦\n", ", edited"));
        Assert.Equal(
            Question.Replace("know it", "know it well", StringComparison.Ordinal),
            TypedAt(Question.Replace("know it", "know it⟦", StringComparison.Ordinal), " well").TrimEnd('\n') + "\n\n");
    }

    private string TypedAt(string markdown, string typed) =>
        JsonSerializer.Deserialize<string>(bundle.Json($"ContextEditor.typedAtMarkdown({Js(markdown)}, {Js(typed)})"))!;

    // An attribute of a node as text: "True"/"False" for a boolean, "null" for null or missing, else the string.
    private static string Attr(JsonElement node, string name)
    {
        if (!node.TryGetProperty("attrs", out JsonElement attrs) || !attrs.TryGetProperty(name, out JsonElement value))
        {
            return "null";
        }

        return value.ValueKind switch
        {
            JsonValueKind.True => "True",
            JsonValueKind.False => "False",
            JsonValueKind.Null => "null",
            _ => value.GetString()!,
        };
    }
}

// Job 584: outline notes in the bundled editor (AC-3 to AC-12, AC-14, AC-17), run in Jint over the DOM-free hooks. ⟦
// marks the caret; "type:<text>" in a key list types the text through the input rules.
public sealed class OutlineBundleTests : IClassFixture<EditorBundle>, IDisposable
{
    private readonly EditorBundle bundle;
    private readonly string parent;
    private readonly string root;

    public OutlineBundleTests(EditorBundle bundle)
    {
        this.bundle = bundle;
        parent = Path.Combine(Path.GetTempPath(), "context-outline-bundle-" + Guid.NewGuid().ToString("N"));
        root = Path.Combine(parent, "Context");
    }

    public void Dispose()
    {
        if (Directory.Exists(parent))
        {
            Directory.Delete(parent, recursive: true);
        }
    }

    // AC-3: an empty body or exactly one lossless bullet list after the title and the attribute block.
    [Theory]
    [InlineData("# N\n", true)]
    [InlineData("# N", true)]
    [InlineData("", true)]
    [InlineData("# N\n- a\n", true)]
    [InlineData("- a\n  - b\n", true)]
    [InlineData("# N\nstatus:: open\n\n- a\n", true)]
    [InlineData("# N\n- a\n\n  more\n", true)]
    [InlineData("# N\n- ## H\n  - child\n", true)]
    [InlineData("# N\n- a\n- ```js\n  x\n  ```\n", true)]
    [InlineData("# N\npara\n", false)]
    [InlineData("# N\n## H\n- a\n", false)]
    [InlineData("# N\n- a\n\n# h\n", false)]
    [InlineData("# N\n- a\n\npara\n", false)]
    [InlineData("# N\n1. a\n", false)]
    [InlineData("# N\n- a\n\n\n- b\n", false)]
    [InlineData("# N\n* a\n", false)]
    public void IsOutlineBody(string markdown, bool outline)
    {
        Assert.Equal(outline ? "true" : "false", bundle.Json($"ContextEditor.isOutlineBody({Js(markdown)}, \"N\")"));
    }

    // AC-3: a flagged note whose body is not one bullet list opens as prose, unchanged and clean.
    [Fact]
    public void Opened_FlaggedProse_OpensAsProse()
    {
        Opened opened = Open("# N\nprose\n", true);

        Assert.False(opened.Outline);
        Assert.Equal("# N\nprose\n", opened.Markdown);
        Assert.False(opened.Dirty);
    }

    // AC-3: a flagged bullet list opens in outline mode, an unflagged one as prose.
    [Fact]
    public void Opened_FlaggedList_OpensAsOutline_UnflaggedAsProse()
    {
        Assert.True(Open("# N\n- a\n  - b\n", true).Outline);
        Assert.False(Open("# N\n- a\n  - b\n", false).Outline);
        Assert.Equal("# N\n- a\n  - b\n", Open("# N\n- a\n  - b\n", true).Markdown);
    }

    // AC-4: an empty outline note shows one empty bullet with the caret in it; unchanged it saves the same bytes.
    [Theory]
    [InlineData("# N\n")]
    [InlineData("# N")]
    public void Opened_EmptyOutline_OneBullet_CaretInIt_Clean(string markdown)
    {
        Opened opened = Open(markdown, true);

        Assert.True(opened.Outline);
        Assert.Equal(1, opened.Bullets);
        Assert.True(opened.CaretInBullet);
        Assert.False(opened.Dirty);
        Assert.Equal(markdown, opened.Markdown);
    }

    // AC-5: Enter at the end makes an empty sibling, in the middle it splits; Shift-Enter breaks the line in the
    // bullet.
    [Theory]
    [InlineData("- a⟦\n", "Enter", "- a\n- \n")]
    [InlineData("- a⟦b\n", "Enter", "- a\n- b\n")]
    [InlineData("- x\n  - a⟦\n", "Enter", "- x\n  - a\n  - \n")]
    [InlineData("- a⟦b\n", "Shift-Enter", "- a\\\n  b\n")]
    public void Enter_MakesASibling(string markdown, string key, string expected)
    {
        KeyResult result = Keys(markdown, key);

        Assert.Equal([true], result.Handled);
        Assert.Equal(expected, result.Markdown);
    }

    // 727 AC-1, AC-5, AC-8: Enter on a task bullet of any kind gives a plain bullet: an empty plain sibling at the end, a
    // plain second half in the middle (the first half keeps its keyword), and at the start of the text an empty task
    // above with the text below as a plain bullet.
    [Theory]
    [InlineData("LATER")]
    [InlineData("NOW")]
    [InlineData("DONE")]
    [InlineData("GLATER")]
    [InlineData("GNOW")]
    [InlineData("GDONE")]
    [InlineData("[>]")]
    public void Enter_OnTaskBullet_GivesPlainBullet(string keyword)
    {
        KeyResult end = Keys($"- {keyword} a⟦\n", "Enter");
        Assert.Equal([true], end.Handled);
        Assert.Equal($"- {keyword} a\n- \n", end.Markdown);

        KeyResult middle = Keys($"- {keyword} a⟦c\n", "Enter");
        Assert.Equal([true], middle.Handled);
        Assert.Equal($"- {keyword} a\n- c\n", middle.Markdown);

        KeyResult start = Keys($"- {keyword} ⟦a\n", "Enter");
        Assert.Equal([true], start.Handled);
        Assert.Equal($"- {keyword} \n- a\n", start.Markdown);
    }

    // 727 AC-2, AC-9: Alt-Enter on a task bullet gives an unchecked task of the same kind at the end (done to open,
    // carried to local) and splits it into two tasks in the middle, where a done task's second half stays done.
    [Theory]
    [InlineData("- LATER a⟦\n", "- LATER a\n- LATER \n")]
    [InlineData("- NOW a⟦\n", "- NOW a\n- LATER \n")]
    [InlineData("- DONE a⟦\n", "- DONE a\n- LATER \n")]
    [InlineData("- GLATER a⟦\n", "- GLATER a\n- GLATER \n")]
    [InlineData("- GNOW a⟦\n", "- GNOW a\n- GLATER \n")]
    [InlineData("- GDONE a⟦\n", "- GDONE a\n- GLATER \n")]
    [InlineData("- [>] a⟦\n", "- [>] a\n- LATER \n")]
    [InlineData("- GLATER a⟦c\n", "- GLATER a\n- GLATER c\n")]
    [InlineData("- DONE a⟦c\n", "- DONE a\n- DONE c\n")]
    [InlineData("- GDONE a⟦c\n", "- GDONE a\n- GDONE c\n")]
    [InlineData("- NOW a⟦c\n", "- NOW a\n- LATER c\n")]
    [InlineData("- [>] a⟦c\n", "- [>] a\n- LATER c\n")]
    public void AltEnter_OnTaskBullet_GivesTask(string markdown, string expected)
    {
        KeyResult result = Keys(markdown, "Alt-Enter");

        Assert.Equal([true], result.Handled);
        Assert.Equal(expected, result.Markdown);
    }

    // 727 AC-2, AC-4, AC-6: on a plain bullet, in a code block and on an empty task bullet Alt-Enter does what Enter
    // does; Enter on an empty task bullet and Shift-Enter on a task keep their results from before job 727.
    [Theory]
    [InlineData("- a⟦\n", "- a\n- \n")]
    [InlineData("- a⟦b\n", "- a\n- b\n")]
    [InlineData("- a\n- ```js\n  x⟦\n  ```\n", "- a\n- ```js\n  x\n  \n  ```\n")]
    [InlineData("- LATER a\n- LATER ⟦\n", "- LATER a\n- LATER \n")]
    [InlineData("- a\n  - GLATER ⟦\n", "- a\n- GLATER \n")]
    public void AltEnter_OffATaskBullet_IsEnter(string markdown, string expected)
    {
        KeyResult enter = Keys(markdown, "Enter");
        KeyResult alt = Keys(markdown, "Alt-Enter");

        Assert.Equal(expected, enter.Markdown);
        Assert.Equal(enter.Markdown, alt.Markdown);
        Assert.Equal(enter.Handled, alt.Handled);
    }

    // 727 AC-4: Shift-Enter on a task bullet still breaks the line inside it.
    [Fact]
    public void ShiftEnter_OnTaskBullet_AsBefore()
    {
        Assert.Equal("- LATER a\\\n  b\n", Keys("- LATER a⟦b\n", "Shift-Enter").Markdown);
    }

    // AC-6: Tab and Shift-Tab move the bullet with its children; at the edges nothing changes but the key is handled.
    [Theory]
    [InlineData("- a\n- b⟦\n  - c\n", "Tab", "- a\n  - b\n    - c\n")]
    [InlineData("- a\n  - b⟦\n    - c\n", "Shift-Tab", "- a\n- b\n  - c\n")]
    [InlineData("- a⟦\n", "Tab", "- a\n")]
    [InlineData("- a\n  - b\n  - c⟦\n", "Tab", "- a\n  - b\n    - c\n")]
    [InlineData("- a⟦\n- b\n", "Shift-Tab", "- a\n- b\n")]
    // 644 AC-1, AC-2: the same on notes with chips (mention, tag, note link).
    [InlineData("- @[Ann]\n- a @[Ann]\n- b⟦\n", "Tab", "- @[Ann]\n- a @[Ann]\n  - b\n")]
    [InlineData("- a @[Ann] #work\n  - b [[N]]⟦\n", "Shift-Tab", "- a @[Ann] #work\n- b [[N]]\n")]
    [InlineData("- a⟦ @[Ann]\n- b\n", "Tab", "- a @[Ann]\n- b\n")]
    [InlineData("- a @[Ann]⟦\n- b\n", "Shift-Tab", "- a @[Ann]\n- b\n")]
    public void Tab_MovesTheSubtree(string markdown, string key, string expected)
    {
        KeyResult result = Keys(markdown, key);

        Assert.Equal([true], result.Handled);
        Assert.Equal(expected, result.Markdown);
        Assert.Equal(markdown.Replace("⟦", "", StringComparison.Ordinal), result.Undone);
    }

    // AC-6: inside a code block in a bullet, Tab and Shift-Tab still indent and outdent code (job 447).
    [Fact]
    public void Tab_InCodeInABullet_IndentsCode()
    {
        Assert.Equal("- a\n- ```js\n  x  \n  ```\n", Keys("- a\n- ```js\n  x⟦\n  ```\n", "Tab").Markdown);
        Assert.Equal("- a\n- ```js\n  x\n  ```\n", Keys("- a\n- ```js\n  \tx⟦\n  ```\n", "Shift-Tab").Markdown);
    }

    // AC-7: Enter on an empty indented bullet outdents it; on an empty top-level bullet it is handled and changes
    // nothing, so the list never ends.
    [Fact]
    public void Enter_OnEmptyBullet_OutdentsButNeverEndsTheList()
    {
        Assert.Equal("- a\n- \n", Keys("- a\n  - ⟦\n", "Enter").Markdown);

        KeyResult top = Keys("- a\n- ⟦\n", "Enter");
        Assert.Equal([true], top.Handled);
        Assert.Equal("- a\n- \n", top.Markdown);

        KeyResult typed = Keys("- ⟦\n", "type:x", "Enter", "type:y", "Tab", "Enter", "Enter", "Enter");
        Assert.Equal("- x\n  - y\n- \n", typed.Markdown);
    }

    // AC-8: Backspace at a bullet's start joins its text to the bullet above, its children stay; at a first bullet
    // that has text nothing changes.
    [Fact]
    public void Backspace_JoinsWithTheBulletAbove()
    {
        Assert.Equal("- ab\n  - c\n", Keys("- a\n- ⟦b\n  - c\n", "Backspace").Markdown);

        KeyResult first = Keys("- ⟦a\n- b\n", "Backspace");
        Assert.Equal([true], first.Handled);
        Assert.Equal("- a\n- b\n", first.Markdown);
    }

    // 1072 AC-1, AC-6: Backspace at the start of a task bullet of any kind makes it a plain bullet with the same text, as
    // one undo step; the caret stays at the start of the text.
    [Theory]
    [InlineData("LATER")]
    [InlineData("NOW")]
    [InlineData("DONE")]
    [InlineData("GLATER")]
    [InlineData("GNOW")]
    [InlineData("GDONE")]
    [InlineData("[>]")]
    public void Backspace_OnTaskBullet_MakesItPlain(string keyword)
    {
        KeyResult first = Keys($"- {keyword} ⟦a\n", "Backspace");
        Assert.Equal([true], first.Handled);
        Assert.Equal("- a\n", first.Markdown);
        Assert.Equal($"- {keyword} a\n", first.Undone);

        KeyResult later = Keys($"- a\n- {keyword} ⟦b\n", "Backspace");
        Assert.Equal([true], later.Handled);
        Assert.Equal("- a\n- b\n", later.Markdown);
        Assert.Equal($"- a\n- {keyword} b\n", later.Undone);

        Assert.Equal("- a\n- xb\n", Keys($"- a\n- {keyword} ⟦b\n", "Backspace", "type:x").Markdown);
    }

    // 1072 AC-2, AC-3: the same on an empty task bullet (alone it leaves the empty note), with children, whose own
    // checkboxes stay, and on a nested bullet, which keeps its level.
    [Theory]
    [InlineData("- a\n- LATER ⟦\n", "- a\n- \n")]
    [InlineData("- LATER ⟦\n", "")]
    [InlineData("- LATER ⟦a\n  - LATER c\n", "- a\n  - LATER c\n")]
    [InlineData("- a\n  - LATER ⟦b\n", "- a\n  - b\n")]
    public void Backspace_OnTaskBullet_KeepsChildrenAndLevel(string markdown, string expected)
    {
        KeyResult result = Keys(markdown, "Backspace");

        Assert.Equal([true], result.Handled);
        Assert.Equal(expected, result.Markdown);
        Assert.Equal(markdown.Replace("⟦", "", StringComparison.Ordinal), result.Undone);
    }

    // 1072 AC-4: on a first plain bullet with text or children, and on an empty only bullet, Backspace is handled and
    // changes nothing (a plain bullet below another one joins it, see Backspace_JoinsWithTheBulletAbove).
    [Theory]
    [InlineData("- ⟦a\n- b\n", "- a\n- b\n")]
    [InlineData("- ⟦\n  - c\n- b\n", "- \n  - c\n- b\n")]
    [InlineData("- ⟦\n", "")]
    public void Backspace_OnFirstPlainBullet_ChangesNothing(string markdown, string expected)
    {
        KeyResult result = Keys(markdown, "Backspace");

        Assert.Equal([true], result.Handled);
        Assert.Equal(expected, result.Markdown);
    }

    // 1072 AC-5, AC-6: Backspace removes an empty plain first bullet with a bullet after it, as one undo step, and the
    // caret goes to the start of the next bullet, which keeps its checkbox and children.
    [Theory]
    [InlineData("- ⟦\n- b\n", "- b\n", "- xb\n")]
    [InlineData("- ⟦\n- LATER b\n  - c\n", "- LATER b\n  - c\n", "- LATER xb\n  - c\n")]
    [InlineData("- ⟦\n- \n- b\n", "- \n- b\n", "- x\n- b\n")]
    public void Backspace_OnEmptyFirstBullet_RemovesIt(string markdown, string expected, string typed)
    {
        KeyResult result = Keys(markdown, "Backspace");

        Assert.Equal([true], result.Handled);
        Assert.Equal(expected, result.Markdown);
        Assert.Equal(markdown.Replace("⟦", "", StringComparison.Ordinal), result.Undone);
        Assert.Equal(typed, Keys(markdown, "Backspace", "type:x").Markdown);
    }

    // 1072 AC-6: two Backspaces in quick succession are two undo steps.
    [Theory]
    [InlineData("- a\n- LATER ⟦b\n", "- ab\n", "- a\n- b\n")]
    [InlineData("- LATER ⟦\n- b\n", "- b\n", "- \n- b\n")]
    public void Backspace_Twice_IsTwoUndoSteps(string markdown, string expected, string undone)
    {
        KeyResult result = Keys(markdown, "Backspace", "Backspace");
        Assert.Equal([true, true], result.Handled);
        Assert.Equal(expected, result.Markdown);
        Assert.Equal(undone, result.Undone);

        KeyResult both = Keys(markdown, "Backspace", "Backspace", "Mod-z");
        Assert.Equal(markdown.Replace("⟦", "", StringComparison.Ordinal), both.Undone);
    }

    // 1072 AC-7: a caret inside the text or in a code block is left to the editor's own Backspace, and a selection is
    // deleted; the checkbox stays each time.
    [Fact]
    public void Backspace_ElsewhereInTaskBullet_KeepsTheCheckbox()
    {
        KeyResult inside = Keys("- LATER a⟦b\n", "Backspace");
        Assert.Equal([false], inside.Handled);
        Assert.Equal("- LATER ab\n", inside.Markdown);

        KeyResult selection = Keys("- LATER ⟦a⟧b\n", "Backspace");
        Assert.Equal([true], selection.Handled);
        Assert.Equal("- LATER b\n", selection.Markdown);

        KeyResult code = Keys("- LATER a\n\n  ```js\n  x⟦y\n  ```\n", "Backspace");
        Assert.Equal([false], code.Handled);
        Assert.Equal("- LATER a\n\n  ```js\n  xy\n  ```\n", code.Markdown);
    }

    // 1072 AC-8: prose notes keep their Backspace on a first and a later task item (results from before the job).
    [Theory]
    [InlineData("- LATER ⟦a\n- b\n", "a\n\n- b\n")]
    [InlineData("- a\n- LATER ⟦b\n", "- a\n\n  b\n")]
    public void Backspace_OnTaskItem_InProse_AsBefore(string markdown, string expected)
    {
        KeyResult result = ProseKeys(markdown, "Backspace");

        Assert.Equal([true], result.Handled);
        Assert.Equal(expected, result.Markdown);
    }

    // AC-9: Alt-Up / Alt-Down swap the bullet with its children; at the first / last sibling nothing changes; each move
    // is one undo step.
    [Fact]
    public void AltArrows_SwapSiblings_OneUndoStepEach()
    {
        KeyResult up = Keys("- a\n- b\n- c⟦\n", "Alt-ArrowUp", "Alt-ArrowUp");
        Assert.Equal([true, true], up.Handled);
        Assert.Equal("- c\n- a\n- b\n", up.Markdown);
        Assert.Equal("- a\n- c\n- b\n", up.Undone);

        KeyResult down = Keys("- a⟦\n  - c\n- b\n", "Alt-ArrowDown");
        Assert.Equal("- b\n- a\n  - c\n", down.Markdown);
        Assert.Equal("- a\n  - c\n- b\n", down.Undone);

        Assert.Equal("- a\n- b\n", Keys("- ⟦a\n- b\n", "Alt-ArrowUp").Markdown);
        Assert.Equal("- a\n- b\n", Keys("- a\n- ⟦b\n", "Alt-ArrowDown").Markdown);
    }

    // AC-10: n non-empty pasted lines are n sibling bullets at the caret's level; markers are not doubled.
    [Theory]
    [InlineData("- a\n  - ⟦\n", "x\n\n- y\n", "- a\n  - x\n  - y\n")]
    [InlineData("- a⟦\n", "x\ny\n", "- a\n- x\n- y\n")]
    [InlineData("- a⟦\n", "- x\r\n* y\r\n+ z\r\n", "- a\n- x\n- y\n- z\n")]
    public void Paste_LinesBecomeSiblings(string markdown, string text, string expected)
    {
        Assert.Equal(Js(expected), bundle.Json($"ContextEditor.outlinePastedMarkdown({Js(markdown)}, {Js(text)})"));
    }

    // AC-10: a single line is left to the usual paste.
    [Fact]
    public void Paste_OneLine_IsTheUsualPaste()
    {
        Assert.Equal("null", bundle.Json($"ContextEditor.outlinePastedMarkdown({Js("- a⟦\n")}, \"x\")"));
    }

    // AC-11: typed block syntax stays inside the bullet; the note stays one bullet list.
    [Theory]
    [InlineData("type:# x", "- a\n- ## x\n")]
    [InlineData("type:```js ", "- a\n- ```js\n  \n  ```\n")]
    [InlineData("type:| a | b |", "- a\n- | a | b |\n")]
    [InlineData("type:[ ] x", "- a\n- LATER x\n")]
    [InlineData("type:- [ ] x", "- a\n- LATER x\n")]
    [InlineData("type:LATER x", "- a\n- LATER x\n")]
    [InlineData("type:- GLATER x", "- a\n- GLATER x\n")]
    [InlineData("type:> ", "- a\n- > \n")]
    public void Typed_BlockSyntax_StaysInTheBullet(string key, string expected)
    {
        Assert.Equal(expected, Keys("- a\n- ⟦\n", key).Markdown);
        Assert.Equal("true", bundle.Json($"ContextEditor.isOutlineBody({Js("# N\n" + expected)}, \"N\")"));
    }

    // AC-11: a fence typed in a bullet, Mermaid too, keeps its content under the bullet.
    [Theory]
    [InlineData("```js")]
    [InlineData("```mermaid")]
    public void Typed_Fence_StaysInTheBullet(string fence)
    {
        KeyResult result = Keys("- a\n- ⟦\n", "type:" + fence, "Enter", "type:x");

        Assert.Equal("- a\n- " + fence + "\n  x\n  ```\n", result.Markdown);
    }

    // AC-11: a heading bullet with a child round-trips byte for byte.
    [Fact]
    public void HeadingBullet_RoundTrips()
    {
        Assert.Equal("- ## H\n  - child\n", bundle.Call("roundTrip", "- ## H\n  - child\n"));
    }

    // AC-12: prose notes keep today's keys: Enter on an empty bullet ends the list, Alt-Up is not handled.
    [Fact]
    public void Prose_KeysUnchanged()
    {
        Assert.Equal("- a\n", ProseKeys("- a\n- ⟦\n", "Enter").Markdown);

        KeyResult alt = ProseKeys("- a\n- b⟦\n", "Alt-ArrowUp");
        Assert.Equal([false], alt.Handled);
        Assert.Equal("- a\n- b\n", alt.Markdown);
    }

    // AC-14: a new daily note's bullet form is one bullet list that round-trips in the editor.
    [Fact]
    public void DailyNote_Format_IsAnOutlineBody()
    {
        Directory.CreateDirectory(root);
        string text = DailyNote.Compose(
            new TodoStore(root), new CalendarStore(root, TimeZoneInfo.Utc), null, new DateOnly(2026, 11, 14));

        AssertOutline(text, "2026-11-14");
    }

    // AC-17: after the day's end and the standup the new daily note is still one bullet list that round-trips.
    [Fact]
    public void DailyNote_AfterCloseDayAndStandup_IsAnOutlineBody()
    {
        DateOnly day = new DateOnly(2026, 11, 14);
        DateTime clock = new DateTime(2026, 11, 1, 9, 0, 0, DateTimeKind.Utc);
        TodoStore todos = new TodoStore(root, () => clock = clock.AddMinutes(1));
        CalendarStore calendar = new CalendarStore(root, TimeZoneInfo.Utc);
        DayEnd dayEnd = new DayEnd(new NoteStore(root), todos, calendar, null);
        DailyNote.Ensure(new NoteStore(root), day, () => DailyNote.Compose(todos, calendar, null, day));
        todos.Add("Task", day);

        Assert.Equal(DayEndKind.Done, dayEnd.CloseDay(day).Kind);
        Assert.Equal(DayEndKind.Done, dayEnd.RefreshStandup(day, TimeZoneInfo.Utc).Kind);

        string text = File.ReadAllText(Path.Combine(root, "2026-11-14.md"));
        Assert.DoesNotContain("Worked", text, StringComparison.Ordinal);
        Assert.Contains("- ## Moved to tomorrow\n  - Task\n", text, StringComparison.Ordinal);
        Assert.Contains("- ## Standup\n", text, StringComparison.Ordinal);
        AssertOutline(text, "2026-11-14");
        AssertOutline(File.ReadAllText(Path.Combine(root, "2026-11-15.md")), "2026-11-15");
    }

    private void AssertOutline(string text, string name)
    {
        Assert.Equal("true", bundle.Json($"ContextEditor.isOutlineBody({Js(text)}, {Js(name)})"));
        Assert.Equal(text, JsonSerializer.Deserialize<string>(bundle.Json($"ContextEditor.roundTrip({Js(text)}, {Js(name)})")));
        Opened opened = Open(text, true, name);
        Assert.True(opened.Outline);
        Assert.Equal(text, opened.Markdown);
        Assert.False(opened.Dirty);
    }

    private sealed record KeyResult(List<bool> Handled, string Markdown, string Undone);

    private sealed record Opened(bool Outline, string Markdown, int Bullets, bool CaretInBullet, bool Dirty);

    private KeyResult Keys(string markdown, params string[] keys) => Sequence("outlineKeySequenceMarkdown", markdown, keys);

    private KeyResult ProseKeys(string markdown, params string[] keys) => Sequence("keySequenceMarkdown", markdown, keys);

    private KeyResult Sequence(string hook, string markdown, string[] keys)
    {
        using JsonDocument doc = JsonDocument.Parse(bundle.Json(
            $"ContextEditor.{hook}({Js(markdown)}, {JsonSerializer.Serialize(keys)})"));
        JsonElement result = doc.RootElement;
        return new KeyResult(
            result.GetProperty("handled").EnumerateArray().Select(e => e.GetBoolean()).ToList(),
            result.GetProperty("markdown").GetString()!,
            result.GetProperty("undone").GetString()!);
    }

    private Opened Open(string markdown, bool outline, string name = "N")
    {
        string json = JsonSerializer.Deserialize<string>(bundle.Json(
            $"ContextEditor.openedJson({Js(markdown)}, {Js(name)}, {(outline ? "true" : "false")})"))!;
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement result = doc.RootElement;
        return new Opened(
            result.GetProperty("outline").GetBoolean(),
            result.GetProperty("markdown").GetString()!,
            result.GetProperty("bullets").GetInt32(),
            result.GetProperty("caretInBullet").GetBoolean(),
            result.GetProperty("dirty").GetBoolean());
    }

    private static string Js(string text) => JsonSerializer.Serialize(text);
}

/// <summary>Job 596: Del on an empty line above a list removes only that line and keeps the list.</summary>
public sealed class ForwardDeleteBundleTests : IClassFixture<EditorBundle>
{
    private readonly EditorBundle bundle;

    public ForwardDeleteBundleTests(EditorBundle bundle)
    {
        this.bundle = bundle;
    }

    // AC-1: the empty line goes, the bullet list stays as it was.
    [Fact]
    public void Delete_EmptyLineAboveBullets_KeepsList()
    {
        Assert.Equal("- a\n- b", Delete("⟦\n\n- a\n- b"));
    }

    // AC-2: the caret ends at the start of the first item's text.
    [Fact]
    public void Delete_EmptyLineAboveBullets_CaretAtFirstItem()
    {
        Assert.Equal("- xa\n- b", Delete("⟦\n\n- a\n- b", "x"));
    }

    // AC-3: with text above, only the empty line goes; ordered and task lists keep their markers and boxes.
    [Theory]
    [InlineData("p\n\n⟦\n\n- a\n- b", "p\n\n- a\n- b")]
    [InlineData("p\n\n⟦\n\n1. a\n2. b", "p\n\n1. a\n2. b")]
    [InlineData("p\n\n⟦\n\n- LATER a\n- LATER b", "p\n\n- LATER a\n- LATER b")]
    public void Delete_EmptyLineBetweenTextAndList_RemovesOnlyTheLine(string markdown, string expected)
    {
        Assert.Equal(expected, Delete(markdown));
    }

    // AC-4: Del is handled and one undo brings the empty line back.
    [Fact]
    public void Delete_EmptyLine_UndoRestoresIt()
    {
        using JsonDocument pressed = Sequence("keySequenceMarkdown", "⟦\n\n- a\n- b", "Delete");
        using JsonDocument untouched = Sequence("keySequenceMarkdown", "⟦\n\n- a\n- b");

        Assert.Equal([true], pressed.RootElement.GetProperty("handled").EnumerateArray().Select(e => e.GetBoolean()));
        Assert.Equal("- a\n- b", pressed.RootElement.GetProperty("markdown").GetString());
        Assert.Equal(
            untouched.RootElement.GetProperty("markdown").GetString(),
            pressed.RootElement.GetProperty("undone").GetString());
    }

    // AC-5: every other Del case keeps baseKeymap's result, as recorded from the bundle before job 596.
    [Theory]
    [InlineData("a⟦\n\nb", "ab")]
    [InlineData("a⟦b", "ab")]
    [InlineData("⟦ab⟧\n\n- c", "\n- c")]
    [InlineData("p\n\n⟦", "p")]
    [InlineData("```\n⟦\n```\n\n- a", "```\n\n```\n\na")]
    public void Delete_OtherCases_Unchanged(string markdown, string expected)
    {
        Assert.Equal(expected, Delete(markdown));
    }

    // AC-6: outline notes keep their Del result, as recorded from the bundle before job 596.
    [Fact]
    public void Delete_Outline_Unchanged()
    {
        using JsonDocument result = Sequence("outlineKeySequenceMarkdown", "- a\n- ⟦\n- b", "Delete");

        Assert.Equal("- a\n- \n\n  b", result.RootElement.GetProperty("markdown").GetString());
    }

    // AC-7: an empty paragraph in a list item is never removed by the new rule, in prose and in outline mode.
    [Fact]
    public void Delete_EmptyParagraphInListItem_Unchanged()
    {
        Assert.Equal("- \n\n  c", Delete("- ⟦\n  - c"));

        using JsonDocument result = Sequence("outlineKeySequenceMarkdown", "- ⟦\n  - c", "Delete");
        Assert.Equal("- \n\n  c", result.RootElement.GetProperty("markdown").GetString());
    }

    private string Delete(string markdown, string? typed = null)
    {
        string call = typed == null
            ? $"ContextEditor.commandMarkdown({Js(markdown)}, \"Delete\")"
            : $"ContextEditor.commandMarkdown({Js(markdown)}, \"Delete\", {Js(typed)})";
        return JsonSerializer.Deserialize<string>(bundle.Json(call))!;
    }

    private JsonDocument Sequence(string hook, string markdown, params string[] keys) =>
        JsonDocument.Parse(bundle.Json($"ContextEditor.{hook}({Js(markdown)}, {JsonSerializer.Serialize(keys)})"));

    private static string Js(string text) => JsonSerializer.Serialize(text);
}

/// <summary>
/// Job 644: on notes with chips, Tab and Shift-Tab only indent and outdent (never left to the browser outside a code
/// block after Esc), and Enter on a node-selected chip opens it.
/// </summary>
public sealed class ChipTabBundleTests : IClassFixture<EditorBundle>
{
    private readonly EditorBundle bundle;

    public ChipTabBundleTests(EditorBundle bundle)
    {
        this.bundle = bundle;
    }

    // AC-1: Tab sinks "- b" under "- a @[Ann]"; Shift-Tab lifts it back.
    [Fact]
    public void Tab_OnNoteWithMentions_SinksAndLifts()
    {
        const string Note = "@[Ann]\n\n- a @[Ann]\n- ⟦b";

        Assert.Equal("@[Ann]\n\n- a @[Ann]\n  - b", Keys(Note, "Tab").Markdown);
        KeyResult back = Keys(Note, "Tab", "Shift-Tab");
        Assert.Equal([true, true], back.Handled);
        Assert.Equal("@[Ann]\n\n- a @[Ann]\n- b", back.Markdown);
    }

    // AC-2: where nothing can move, the key changes no text and is handled, so focus never moves on to a chip.
    [Theory]
    [InlineData("- ⟦a @[Ann]\n- b", "Tab")]
    [InlineData("⟦x @[Ann] #work [[N]]", "Tab")]
    [InlineData("⟦x @[Ann] #work [[N]]", "Shift-Tab")]
    [InlineData("- a @[Ann]⟦\n- b", "Shift-Tab")]
    public void Tab_WhereNothingMoves_IsHandledAndChangesNothing(string markdown, string key)
    {
        KeyResult result = Keys(markdown, key);

        Assert.Equal([true], result.Handled);
        Assert.Equal(markdown.Replace("⟦", "", StringComparison.Ordinal), result.Markdown);
    }

    // AC-4: Enter with a chip node-selected opens it (the .NET call with its raw text) and changes no text, in a page
    // and in an outline note.
    [Theory]
    [InlineData("x⟦ @[Ann] y", "OnPerson", "@[Ann]", false)]
    [InlineData("x⟦ #work y", "OnTag", "#work", false)]
    [InlineData("x⟦ [[N]] y", "OnLink", "[[N]]", false)]
    [InlineData("x⟦ [[C# notes]] y", "OnLink", "[[C# notes]]", false)]
    [InlineData("- x⟦ @[Ann] y\n", "OnPerson", "@[Ann]", true)]
    [InlineData("- x⟦ #work y\n", "OnTag", "#work", true)]
    public void Enter_OnSelectedChip_OpensIt(string markdown, string method, string raw, bool outline)
    {
        ChipKey result = ChipKeys(markdown, "Enter", true, outline);

        Assert.True(result.Handled);
        Assert.Equal([(method, raw)], result.Calls);
        Assert.Equal(markdown.Replace("⟦", "", StringComparison.Ordinal), result.Markdown);
    }

    // 937 AC-2, AC-4: when the last keydown was an auto-repeat of a held Enter, Enter on a node-selected chip is still
    // handled (so it does not fall through to the next Enter binding) but opens nothing and changes no text.
    [Theory]
    [InlineData("x⟦ @[Ann] y", false)]
    [InlineData("x⟦ #work y", false)]
    [InlineData("x⟦ [[N]] y", false)]
    [InlineData("- x⟦ @[Ann] y\n", true)]
    [InlineData("- x⟦ #work y\n", true)]
    [InlineData("- x⟦ [[N]] y\n", true)]
    public void Enter_OnSelectedChip_WhenRepeat_OpensNothing(string markdown, bool outline)
    {
        ChipKey result = ChipKeys(markdown, "Enter", true, outline, repeat: true);

        Assert.True(result.Handled);
        Assert.Empty(result.Calls);
        Assert.Equal(markdown.Replace("⟦", "", StringComparison.Ordinal), result.Markdown);
    }

    // AC-4: with a text selection (a caret in front of the chip), Enter does what it did before and opens nothing.
    [Fact]
    public void Enter_WithTextSelection_SplitsAsBefore()
    {
        const string Note = "x⟦ @[Ann] y";
        ChipKey result = ChipKeys(Note, "Enter", false, false);
        string before = JsonSerializer.Deserialize<string>(bundle.Json($"ContextEditor.commandMarkdown({Js(Note)}, \"Enter\")"))!;

        Assert.True(result.Handled);
        Assert.Empty(result.Calls);
        Assert.Equal(before, result.Markdown);
        Assert.NotEqual("x @[Ann] y", result.Markdown);
    }

    // AC-4: a node-selected chip turns only Enter into an open; Tab there is still the indent key.
    [Fact]
    public void Tab_OnSelectedChip_OpensNothing()
    {
        ChipKey result = ChipKeys("- a\n- b⟦ @[Ann]", "Tab", true, false);

        Assert.True(result.Handled);
        Assert.Empty(result.Calls);
        Assert.Equal("- a\n  - b @[Ann]", result.Markdown);
    }

    // AC-6: a click on a chip still opens it; a click on text opens nothing.
    [Theory]
    [InlineData("x⟦ @[Ann]", "OnPerson", "@[Ann]")]
    [InlineData("x⟦ #work", "OnTag", "#work")]
    [InlineData("x⟦ [[N]]", "OnLink", "[[N]]")]
    public void Click_OnChip_OpensIt(string markdown, string method, string raw)
    {
        using JsonDocument doc = JsonDocument.Parse(
            JsonSerializer.Deserialize<string>(bundle.Json($"ContextEditor.clickedChipJson({Js(markdown)})"))!);

        Assert.True(doc.RootElement.GetProperty("opened").GetBoolean());
        Assert.Equal([(method, raw)], Calls(doc.RootElement));
        using JsonDocument text = JsonDocument.Parse(
            JsonSerializer.Deserialize<string>(bundle.Json($"ContextEditor.clickedChipJson({Js("x @[Ann] ⟦y")})"))!);
        Assert.False(text.RootElement.GetProperty("opened").GetBoolean());
        Assert.Empty(Calls(text.RootElement));
    }

    // 1144 AC-4: a click tells .NET whether the platform's key (Ctrl here, Cmd on macOS) was held; the other platform's
    // key alone, no key and Enter mean the active pane.
    [Theory]
    [InlineData("x⟦ @[Ann]")]
    [InlineData("x⟦ #work")]
    [InlineData("x⟦ [[N]]")]
    public void Click_OnChip_SaysOtherPane(string markdown)
    {
        Assert.False(OtherOf($"ContextEditor.clickedChipJson({Js(markdown)})"));
        Assert.False(OtherOf($"ContextEditor.clickedChipJson({Js(markdown)}, {{ ctrlKey: false, metaKey: false }})"));
        Assert.True(OtherOf($"ContextEditor.clickedChipJson({Js(markdown)}, {{ ctrlKey: true, metaKey: false }})"));
        Assert.False(OtherOf($"ContextEditor.clickedChipJson({Js(markdown)}, {{ ctrlKey: false, metaKey: true }})"));

        using JsonDocument enter = JsonDocument.Parse(
            JsonSerializer.Deserialize<string>(bundle.Json($"ContextEditor.chipKeyJson({Js(markdown)}, \"Enter\", true, false)"))!);
        Assert.False(enter.RootElement.GetProperty("calls")[0][2].GetBoolean());
    }

    private bool OtherOf(string call)
    {
        using JsonDocument doc = JsonDocument.Parse(JsonSerializer.Deserialize<string>(bundle.Json(call))!);
        return doc.RootElement.GetProperty("calls")[0][2].GetBoolean();
    }

    private sealed record KeyResult(List<bool> Handled, string Markdown);

    private sealed record ChipKey(bool Handled, List<(string, string)> Calls, string Markdown);

    private KeyResult Keys(string markdown, params string[] keys)
    {
        using JsonDocument doc = JsonDocument.Parse(bundle.Json(
            $"ContextEditor.keySequenceMarkdown({Js(markdown)}, {JsonSerializer.Serialize(keys)})"));
        JsonElement result = doc.RootElement;
        return new KeyResult(
            result.GetProperty("handled").EnumerateArray().Select(e => e.GetBoolean()).ToList(),
            result.GetProperty("markdown").GetString()!);
    }

    // 681 AC-8: the selected text for the search shortcut keeps block breaks as spaces; a collapsed selection gives "".
    [Theory]
    [InlineData("a\u27e6b\n\nc\u27e7d\n", "b c")]
    [InlineData("one \u27e6two three\u27e7 four\n", "two three")]
    [InlineData("- \u27e6x\n- y\u27e7\n", "x y")]
    [InlineData("a\u27e6bc\n", "")]
    public void SelectedTextFor_BlockBreaksAsSpaces(string markdown, string expected) =>
        Assert.Equal(expected, bundle.Call("selectedTextFor", markdown));

    // 681 (review-security nit 1): a long selection is cut to 1000 chars in the bundle, after leading whitespace and
    // whitespace runs became one space.
    [Fact]
    public void SelectedTextFor_LongSelection_CutTo1000()
    {
        string spaced = "a\u27e6" + new string(' ', 1500) + "x" + string.Concat(Enumerable.Repeat("y  ", 1000)) + "\u27e7\n";
        string cut = bundle.Call("selectedTextFor", spaced);
        Assert.Equal(1000, cut.Length);
        Assert.StartsWith("xy y y ", cut, StringComparison.Ordinal);
        Assert.Equal(new string('z', 1000), bundle.Call("selectedTextFor", "\u27e6" + new string('z', 3000) + "\u27e7\n"));
    }

    private ChipKey ChipKeys(string markdown, string key, bool nodeSelected, bool outline, bool repeat = false)
    {
        string call = $"ContextEditor.chipKeyJson({Js(markdown)}, {Js(key)}, {Bool(nodeSelected)}, {Bool(outline)}, {Bool(repeat)})";
        using JsonDocument doc = JsonDocument.Parse(JsonSerializer.Deserialize<string>(bundle.Json(call))!);
        JsonElement result = doc.RootElement;
        return new ChipKey(result.GetProperty("handled").GetBoolean(), Calls(result), result.GetProperty("markdown").GetString()!);
    }

    private static List<(string, string)> Calls(JsonElement result) =>
        result.GetProperty("calls").EnumerateArray().Select(c => (c[0].GetString()!, c[1].GetString()!)).ToList();

    // 683 AC-7: the page function and its hook exist in the bundle.
    [Fact]
    public void Bundle_HasLineFunctions()
    {
        Assert.Equal("[\"function\",\"function\"]", bundle.Json(
            "[typeof ContextEditor.scrollToLine, typeof ContextEditor.lineBlockText]"));
    }

    // 683 AC-7: a line gives the text of the paragraph, heading or list item that starts on it; a blank line, or a line
    // inside a block after its first, gives the next block's text.
    [Theory]
    [InlineData(1, "Plan")]
    [InlineData(2, "call Bob")]
    [InlineData(3, "call Bob")]
    [InlineData(4, "first\nsecond")]
    [InlineData(5, "first\nsecond")]
    [InlineData(6, "after")]
    [InlineData(8, "after")]
    [InlineData(9, "code")]
    [InlineData(10, "code")]
    public void LineBlockText_GivesBlockOnOrAfterLine(int line, string expected)
    {
        string markdown = "# Plan\n\n- GLATER call Bob\n\nfirst\nsecond\n\nafter\n\n```\ncode\n```\n";

        Assert.Equal(Js(expected), bundle.Json($"ContextEditor.lineBlockText({Js(markdown)}, {line})"));
    }

    // 683 AC-7: a line past the last block's start, 0, a negative or a non-integer line gives null.
    [Theory]
    [InlineData("4")]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("1.5")]
    [InlineData("\"2\"")]
    [InlineData("null")]
    public void LineBlockText_NoBlock_Null(string line)
    {
        Assert.Equal("null", bundle.Json($"ContextEditor.lineBlockText({Js("# Plan\n\nfirst\n\n")}, {line})"));
    }

    // 683 AC-7: for a note with a heading, a blank line and a todo, the todo's line as NoteTodoParser reports it gives
    // the todo's block.
    [Fact]
    public void LineBlockText_NoteTodoLine_GivesTodoBlock()
    {
        string markdown = "# Plan\n\n- GLATER call Bob\n";
        ParsedNoteTodo todo = Assert.Single(NoteTodoParser.Parse(markdown));

        Assert.Equal(3, todo.Line);
        Assert.Equal(Js("call Bob"), bundle.Json($"ContextEditor.lineBlockText({Js(markdown)}, {todo.Line})"));
    }

    // 683 AC-7: attribute lines at the top are counted, an empty list item is a block of its own.
    [Fact]
    public void LineBlockText_AttributesAndEmptyItem_Counted()
    {
        string markdown = "type:: project\n\n- \n- second\n";

        Assert.Equal(Js(""), bundle.Json($"ContextEditor.lineBlockText({Js(markdown)}, 3)"));
        Assert.Equal(Js(""), bundle.Json($"ContextEditor.lineBlockText({Js(markdown)}, 1)"));
        Assert.Equal(Js("second"), bundle.Json($"ContextEditor.lineBlockText({Js(markdown)}, 4)"));
    }

    private static string Bool(bool value) => value ? "true" : "false";

    private static string Js(string text) => JsonSerializer.Serialize(text);
}
