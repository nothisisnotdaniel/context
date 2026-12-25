using System.Text.Json;

namespace Context.Tests;

// Job 977 AC-1 to AC-9: reference-style links ([a][ref], [a][] and [a]) and their [ref]: url "title" definitions in
// the bundled editor.js keep their source on open and save, run in Jint through the DOM-free hooks.
public sealed class ReferenceLinkBundleTests : IClassFixture<EditorBundle>
{
    // The three forms with their definitions, the note AC-1 and AC-3 open and save.
    private const string ThreeForms =
        "See [a][ref], [b][] and [c] here.\n"
        + "\n"
        + "[ref]: https://example.com/ref \"Ref title\"\n"
        + "[b]: https://example.com/b \"B title\"\n"
        + "[c]: https://example.com/c \"C title\"\n";

    private readonly EditorBundle bundle;

    public ReferenceLinkBundleTests(EditorBundle bundle)
    {
        this.bundle = bundle;
    }

    // AC-1: the three forms and their definitions save byte for byte unchanged.
    [Fact]
    public void ThreeForms_SaveByteForByte()
    {
        Assert.Equal(ThreeForms, bundle.Call("roundTrip", ThreeForms));
        Assert.Equal("true", bundle.Call("isLossless", ThreeForms));
    }

    // AC-1/AC-5: each listed note is lossless on its own: each definition shape, a title on the next line, another
    // case, a duplicate, a definition in a list item and in a quote, marks in the text, and a definition followed
    // straight by a paragraph or at the end of a file without a newline.
    [Theory]
    [InlineData("[a][ref]\n\n[ref]: <https://a b>\n")]
    [InlineData("[a][ref]\n\n[ref]: https://a\n")]
    [InlineData("[a][ref]\n\n[ref]: https://a\n  \"T\"\n")]
    [InlineData("[A][REF]\n\n[ref]: https://a\n")]
    [InlineData("[a][dup]\n\n[dup]: https://first\n[dup]: https://second\n")]
    [InlineData("- [a][ref]\n- [ref]: https://a \"T\"\n")]
    [InlineData("> [a][ref]\n>\n> [ref]: https://a\n")]
    [InlineData("[**B** x][ref]\n\n[ref]: https://a\n")]
    [InlineData("[ref]: https://a\nText after [a][ref].\n")]
    [InlineData("[a][ref]\n\n[ref]: https://a")]
    public void ListedNotes_Lossless(string markdown)
    {
        Assert.Equal(markdown, bundle.Call("roundTrip", markdown));
        Assert.Equal("true", bundle.Call("isLossless", markdown));
    }

    // AC-5: the fixture holds every listed case and is lossless (Lossless_RoundTripsByteForByte runs it too).
    [Fact]
    public void Fixture_HoldsTheCasesAndIsLossless()
    {
        string markdown = Fixture();
        string[] needed =
        [
            "[a][ref]", "[b][]", "[c] ", "]: https://example.com/ref \"Ref title\"", "]: <https://example.com/b c>",
            "[c]: https://example.com/c\n", "[next]: https://example.com/next\n  \"Next title\"", "[A][REF]",
            "[dup]: https://example.com/first\n[dup]: https://example.com/second", "- [inlist]: ", "> [quoted]: ",
            "[**B** x][ref]", "[x][nope]", "[y][]", "[z]",
        ];

        Assert.All(needed, n => Assert.Contains(n, markdown, StringComparison.Ordinal));
        Assert.Equal(markdown, bundle.Call("roundTrip", markdown));
        Assert.Equal("true", bundle.Call("isLossless", markdown));
    }

    // AC-2: a reference link with no definition stays the same plain text on save, with no link mark.
    [Fact]
    public void Undefined_StaysPlainText()
    {
        const string Markdown = "See [x][nope], [y][] and [z].\n";

        Assert.Equal(Markdown, bundle.Call("roundTrip", Markdown));
        Assert.Equal(["See [x][nope], [y][] and [z].|"], Runs(bundle.Call("docJson", Markdown)));
    }

    // AC-3: typing in a paragraph of its own, or before a link's paragraph text, leaves the links and definitions as
    // they were.
    [Fact]
    public void EditElsewhere_LeavesLinksAndDefinitions()
    {
        string note = "Intro ⟦here.\n\n" + ThreeForms;
        Assert.Equal("Intro xyzhere.\n\n" + ThreeForms, TypedAt(note, "xyz"));

        string before = "⟦" + ThreeForms;
        Assert.Equal("xyz" + ThreeForms, TypedAt(before, "xyz"));
    }

    // AC-4: docs/desktop-editor.md says reference links and their definitions are kept as typed.
    [Fact]
    public void Docs_SayReferenceLinksAreKeptAsTyped()
    {
        string doc = File.ReadAllText(Path.Combine(RepoFiles.Root(), "docs", "desktop-editor.md"));

        Assert.Contains("[a][ref]", doc, StringComparison.Ordinal);
        Assert.Contains("definition", doc, StringComparison.Ordinal);
        Assert.Contains("kept as typed", doc, StringComparison.Ordinal);
    }

    // AC-6: the link mark has the definition's href and title; the definition is in the document as plain text; an
    // undefined link has no link mark.
    [Fact]
    public void Parse_LinkFromDefinition_DefinitionAsText()
    {
        string json = bundle.Call("docJson", "[a][ref] and [x][nope]\n\n[ref]: https://x.com \"T\"\n");
        JsonElement root = JsonDocument.Parse(json).RootElement;
        JsonElement link = Nodes(root)
            .Where(n => n.TryGetProperty("text", out JsonElement t) && t.GetString() == "a")
            .Single().GetProperty("marks")[0];

        Assert.Equal("link", link.GetProperty("type").GetString());
        Assert.Equal("https://x.com", link.GetProperty("attrs").GetProperty("href").GetString());
        Assert.Equal("T", link.GetProperty("attrs").GetProperty("title").GetString());
        Assert.Equal(["a|https://x.com", " and [x][nope]|", "[ref]: https://x.com \"T\"|"], Runs(json));
    }

    // AC-6: a definition carries no chips: a tag, note link or mention in it stays its text.
    [Fact]
    public void Parse_DefinitionHasNoChips()
    {
        string json = bundle.Call("docJson", "[a][ref]\n\n[ref]: https://x.com \"#tag [[Note]] @[Ann]\"\n");

        Assert.DoesNotContain(Nodes(JsonDocument.Parse(json).RootElement), n =>
            n.TryGetProperty("type", out JsonElement t) && t.GetString() is "tag" or "noteLink" or "mention");
        Assert.Contains("[ref]: https://x.com \"#tag [[Note]] @[Ann]\"|", Runs(json));
    }

    // AC-6: an edited definition is saved as edited.
    [Fact]
    public void EditedDefinition_SavedAsEdited()
    {
        Assert.Equal(
            "[a][ref]\n\n[ref]: https://x.com/new \"T\"\n",
            TypedAt("[a][ref]\n\n[ref]: https://x.com⟦ \"T\"\n", "/new"));
    }

    // AC-7: renaming the link text keeps the reference, with the label as written, and adds no "\".
    [Theory]
    [InlineData("[a][ref] x\n\n[ref]: https://x.com \"T\"\n", "[New][ref] x\n\n[ref]: https://x.com \"T\"\n")]
    [InlineData("[a][] x\n\n[a]: https://x.com \"T\"\n", "[New][a] x\n\n[a]: https://x.com \"T\"\n")]
    [InlineData("[a] x\n\n[a]: https://x.com \"T\"\n", "[New][a] x\n\n[a]: https://x.com \"T\"\n")]
    [InlineData("[A][REF] x\n\n[ref]: https://x.com\n", "[New][REF] x\n\n[ref]: https://x.com\n")]
    [InlineData("[a_b] x\n\n[a_b]: https://x.com\n", "[New][a_b] x\n\n[a_b]: https://x.com\n")]
    public void Rename_KeepsTheReference(string markdown, string expected)
    {
        Assert.Equal(expected, Renamed(markdown, "New"));
    }

    // AC-7: typing inside the text of a full reference link keeps its reference.
    [Fact]
    public void TypedInText_KeepsTheReference()
    {
        Assert.Equal(
            "[NaXme][ref] x\n\n[ref]: https://x.com \"T\"\n",
            TypedAt("[Na⟦me][ref] x\n\n[ref]: https://x.com \"T\"\n", "X"));
    }

    // AC-8: inline links are written as before: unchanged ones as typed, renamed ones as [text](dest).
    [Fact]
    public void InlineLinks_Unchanged()
    {
        Assert.Equal("[Name](https://url \"T\")\n", bundle.Call("roundTrip", "[Name](https://url \"T\")\n"));
        Assert.Equal("[NaXme](https://url \"T\")", TypedAt("[Na⟦me](https://url \"T\")", "X"));
    }

    private static string Fixture()
    {
        string path = Path.Combine(RepoFiles.Root(), "tests", "Context.Desktop.Tests", "RoundTrip", "lossless", "reference-links.md");
        return new System.Text.UTF8Encoding(false, true).GetString(File.ReadAllBytes(path));
    }

    private string TypedAt(string markdown, string text) =>
        JsonSerializer.Deserialize<string>(bundle.Json($"ContextEditor.typedAtMarkdown({Js(markdown)}, {Js(text)})"))!;

    private string Renamed(string markdown, string text) =>
        JsonSerializer.Deserialize<string>(bundle.Json($"ContextEditor.renamedLinkMarkdown({Js(markdown)}, {Js(text)})"))!;

    private static string Js(string text) => JsonSerializer.Serialize(text);

    private static IEnumerable<JsonElement> Nodes(JsonElement node)
    {
        yield return node;
        if (node.TryGetProperty("content", out JsonElement content))
        {
            foreach (JsonElement child in content.EnumerateArray())
            {
                foreach (JsonElement inner in Nodes(child))
                {
                    yield return inner;
                }
            }
        }
    }

    // Every text node of the doc in order, as "text|href" (href empty without a link mark).
    private static List<string> Runs(string docJson)
    {
        List<string> runs = [];
        foreach (JsonElement node in Nodes(JsonDocument.Parse(docJson).RootElement))
        {
            if (!node.TryGetProperty("text", out JsonElement text))
            {
                continue;
            }

            string href = "";
            if (node.TryGetProperty("marks", out JsonElement marks))
            {
                foreach (JsonElement mark in marks.EnumerateArray())
                {
                    if (mark.GetProperty("type").GetString() == "link")
                    {
                        href = mark.GetProperty("attrs").GetProperty("href").GetString()!;
                    }
                }
            }

            runs.Add(text.GetString() + "|" + href);
        }

        return runs;
    }
}
