using System.Text.Json;
using System.Text.RegularExpressions;

namespace Context.Tests;

// 686 AC-1 to AC-7: ~~strikethrough~~ in the editor, run in Jint through the DOM-free hooks docJson, isLossless,
// roundTrip, typedAtJson, typedAtMarkdown, outlineKeySequenceMarkdown, commandMarkdown and taskClassesJson. ⟦ marks the
// caret, ⟦ ⟧ a selection.
public sealed class StrikethroughBundleTests : IClassFixture<EditorBundle>
{
    private readonly EditorBundle bundle;

    public StrikethroughBundleTests(EditorBundle bundle)
    {
        this.bundle = bundle;
    }

    // AC-1: ~~gone~~ is struck text without tildes, the text after it plain.
    [Fact]
    public void Parse_Paragraph_StruckTextWithoutTildes()
    {
        List<string> runs = Runs(bundle.Call("docJson", "~~gone~~ kept\n"));

        Assert.Equal(["gone|strikethrough", " kept|"], runs);
    }

    // AC-1: the same in a heading, a bullet and a task line, which keeps its task attrs.
    [Theory]
    [InlineData("# ~~a~~\n")]
    [InlineData("- ~~a~~\n")]
    [InlineData("- LATER ~~a~~ b\n")]
    public void Parse_HeadingBulletTask_StruckText(string markdown)
    {
        string json = bundle.Call("docJson", markdown);
        List<string> runs = Runs(json);

        Assert.Contains("a|strikethrough", runs);
        Assert.DoesNotContain(runs, run => run.Contains('~', StringComparison.Ordinal));
        if (markdown.StartsWith("- LATER", StringComparison.Ordinal))
        {
            Assert.Equal(" b|", runs[^1]);
            JsonElement attrs = FirstItemAttrs(json);
            Assert.False(attrs.GetProperty("checked").GetBoolean());
            Assert.Equal("local", attrs.GetProperty("kind").GetString());
            Assert.False(attrs.GetProperty("now").GetBoolean());
        }
    }

    // AC-2: open and save gives the same bytes, for struck text and for tildes that stay text.
    [Theory]
    [InlineData("~~a~~\n")]
    [InlineData("x ~~a b~~ y\n")]
    [InlineData("- ~~a~~\n")]
    [InlineData("# ~~a~~\n")]
    [InlineData("- LATER ~~a~~ b\n")]
    [InlineData("- DONE ~~a~~\n")]
    [InlineData("~~a *b* c~~\n")]
    [InlineData("**~~a~~**\n")]
    [InlineData("~~a~~ **b**\n")]
    [InlineData("~~`code`~~")]
    [InlineData("~a~\n")]
    [InlineData("~~ a ~~\n")]
    [InlineData("a ~~~ b\n")]
    [InlineData("~~~\ncode\n~~~\n")]
    public void RoundTrip_IsLossless(string markdown)
    {
        Assert.Equal("true", bundle.Json($"ContextEditor.isLossless({Js(markdown)})"));
        Assert.Equal(markdown, JsonSerializer.Deserialize<string>(bundle.Json($"ContextEditor.roundTrip({Js(markdown)}, \"N\")")));
    }

    // AC-2: tildes that make no strikethrough stay in the text.
    [Theory]
    [InlineData("~a~\n", "~a~|")]
    [InlineData("~~ a ~~\n", "~~ a ~~|")]
    [InlineData("a ~~~ b\n", "a ~~~ b|")]
    public void Parse_PlainTildes_StayText(string markdown, string run)
    {
        Assert.Equal([run], Runs(bundle.Call("docJson", markdown)));
    }

    // AC-3: typing ~~word~~x strikes word in a paragraph, a heading and a bullet item (top level and nested).
    [Theory]
    [InlineData("⟦\n", "~~word~~x\n")]
    [InlineData("## ⟦\n", "## ~~word~~x\n")]
    [InlineData("- a ⟦\n", "- a ~~word~~x\n")]
    [InlineData("- a\n  - ⟦\n", "- a\n  - ~~word~~x\n")]
    public void Typed_Strikethrough_StrikesWord(string markdown, string saved)
    {
        List<string> runs = Runs(TypedJson(markdown, "~~word~~x"));

        Assert.Contains("word|strikethrough", runs);
        Assert.Equal("x|", runs[^1]);
        Assert.DoesNotContain(runs, run => run.Contains('~', StringComparison.Ordinal));
        Assert.Equal(saved, TypedMarkdown(markdown, "~~word~~x"));
    }

    // AC-3: the same in outline mode.
    [Theory]
    [InlineData("- a\n- ⟦\n", "- a\n- ~~word~~x\n")]
    [InlineData("- a\n  - ⟦\n", "- a\n  - ~~word~~x\n")]
    public void Typed_Strikethrough_InOutlineMode(string markdown, string saved)
    {
        List<string> runs = Runs(TypedJson(markdown, "~~word~~x", outline: true));

        Assert.Contains("word|strikethrough", runs);
        Assert.Equal("x|", runs[^1]);
        Assert.Equal(saved, OutlineTyped(markdown, "~~word~~x"));
    }

    // AC-4: spaces inside the tildes, an escape, single or triple tildes and a URL being typed stay plain text.
    [Theory]
    [InlineData("~~ word~~")]
    [InlineData("~~word ~~")]
    [InlineData("\\~~word~~")]
    [InlineData("~word~")]
    [InlineData("~~~word~~")]
    [InlineData("[x](https://a.b/?q=~~y~~")]
    public void Typed_NoStrike_StaysPlain(string typed)
    {
        Assert.Equal([typed + "|"], Runs(TypedJson("⟦", typed)));
        Assert.Equal(typed, TypedMarkdown("⟦", typed));
    }

    // AC-4: no strikethrough in a code block or inside inline code.
    [Theory]
    [InlineData("```\n⟦\n```\n", "```\n~~a~~\n```\n")]
    [InlineData("- x `co⟦de`\n", "- x `co~~a~~de`\n")]
    public void Typed_InCode_StaysAsTyped(string markdown, string saved)
    {
        Assert.DoesNotContain("\"strikethrough\"", TypedJson(markdown, "~~a~~"), StringComparison.Ordinal);
        Assert.Equal(saved, TypedMarkdown(markdown, "~~a~~"));
    }

    // AC-5: Shift-Mod-x strikes a selection, clears a struck one, and with an empty selection strikes what is typed next.
    [Theory]
    [InlineData("a⟦bc⟧d\n", "", "a~~bc~~d\n")]
    [InlineData("a⟦~~bc~~⟧d\n", "", "abcd\n")]
    [InlineData("⟦\n", "xy", "~~xy~~\n")]
    public void ShiftModX_TogglesStrikethrough(string markdown, string typed, string saved)
    {
        Assert.Equal(saved, Command(markdown, "Shift-Mod-x", typed));
    }

    // AC-6: Mod-b and Mod-i still toggle strong and em.
    [Theory]
    [InlineData("Mod-b", "a**bc**d\n")]
    [InlineData("Mod-i", "a*bc*d\n")]
    public void BoldItalicKeys_Unchanged(string key, string saved)
    {
        Assert.Equal(saved, Command("a⟦bc⟧d\n", key, ""));
    }

    // AC-6: Ctrl/Cmd+Shift+X was free: the editor sources bind it once (Shift-Mod-x), and no page shortcut in
    // Main.razor or NotesPanel.razor checks for an X key.
    [Fact]
    public void ShiftX_BoundOnlyToStrikethrough()
    {
        string desktop = Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder);
        List<string> bindings = [];
        foreach (string path in Directory.GetFiles(Path.Combine(desktop, "editor", "src"), "*.js"))
        {
            string source = File.ReadAllText(path);
            foreach (Match match in Regex.Matches(source, "\"(?:[A-Za-z]+-)+[xX]\""))
            {
                bindings.Add(match.Value);
            }
        }

        Assert.Equal(["\"Shift-Mod-x\""], bindings);
        foreach (string name in new[] { "Main.razor", "NotesPanel.razor" })
        {
            string razor = File.ReadAllText(Path.Combine(desktop, name));
            Assert.DoesNotMatch(new Regex("Key\\s*(?:,|==)\\s*\"x\"", RegexOptions.IgnoreCase), razor);
            Assert.DoesNotContain("Shift+X", razor, StringComparison.OrdinalIgnoreCase);
        }
    }

    // AC-7: a DONE line with struck text is still a ticked local task with the done class.
    [Fact]
    public void DoneTask_WithStruckText_KeepsDoneLook()
    {
        string json = bundle.Call("docJson", "- DONE ~~a~~ b\n");
        JsonElement attrs = FirstItemAttrs(json);

        Assert.True(attrs.GetProperty("checked").GetBoolean());
        Assert.Equal("local", attrs.GetProperty("kind").GetString());
        Assert.Equal(["a|strikethrough", " b|"], Runs(json));
        Assert.Equal(["task local done"],
            JsonSerializer.Deserialize<string[]>(bundle.Call("taskClassesJson", "- DONE ~~a~~ b\n"))!);
    }

    private string Command(string markdown, string key, string typed) =>
        JsonSerializer.Deserialize<string>(bundle.Json(
            $"ContextEditor.commandMarkdown({Js(markdown)}, {Js(key)}, {Js(typed)})"))!;

    private string TypedJson(string markdown, string typed, bool outline = false) =>
        JsonSerializer.Deserialize<string>(bundle.Json(
            $"ContextEditor.typedAtJson({Js(markdown)}, {Js(typed)}, {(outline ? "true" : "false")})"))!;

    private string TypedMarkdown(string markdown, string typed) =>
        JsonSerializer.Deserialize<string>(bundle.Json($"ContextEditor.typedAtMarkdown({Js(markdown)}, {Js(typed)})"))!;

    private string OutlineTyped(string markdown, string typed)
    {
        using JsonDocument doc = JsonDocument.Parse(bundle.Json(
            $"ContextEditor.outlineKeySequenceMarkdown({Js(markdown)}, {JsonSerializer.Serialize(new[] { "type:" + typed })})"));
        return doc.RootElement.GetProperty("markdown").GetString()!;
    }

    // The attrs of the first list item of the document.
    private static JsonElement FirstItemAttrs(string docJson)
    {
        using JsonDocument doc = JsonDocument.Parse(docJson);
        JsonElement item = doc.RootElement.GetProperty("content")[0].GetProperty("content")[0];
        Assert.Equal("list_item", item.GetProperty("type").GetString());
        return item.GetProperty("attrs").Clone();
    }

    // Each text node as "text|mark,mark" (mark type names in order), in document order.
    private static List<string> Runs(string docJson)
    {
        List<string> runs = [];
        using JsonDocument doc = JsonDocument.Parse(docJson);
        Collect(doc.RootElement, runs);
        return runs;
    }

    private static void Collect(JsonElement node, List<string> runs)
    {
        if (node.TryGetProperty("text", out JsonElement text))
        {
            List<string> marks = [];
            if (node.TryGetProperty("marks", out JsonElement list))
            {
                foreach (JsonElement mark in list.EnumerateArray())
                {
                    marks.Add(mark.GetProperty("type").GetString()!);
                }
            }

            runs.Add(text.GetString() + "|" + string.Join(",", marks));
        }

        if (node.TryGetProperty("content", out JsonElement content))
        {
            foreach (JsonElement child in content.EnumerateArray())
            {
                Collect(child, runs);
            }
        }
    }

    private static string Js(string text) => JsonSerializer.Serialize(text);
}
