using System.Text.Json;

namespace Context.Tests;

// 594 AC-1 to AC-5 and AC-7 (the editor's part): bold, italic and quotes typed in bullet items and paragraphs, run in
// Jint through the DOM-free hooks typedAtJson, typedAtMarkdown, outlineKeySequenceMarkdown, docJson, roundTrip and
// isOutlineBody. ⟦ marks the caret.
public sealed class ListStylingBundleTests : IClassFixture<EditorBundle>
{
    private readonly EditorBundle bundle;

    public ListStylingBundleTests(EditorBundle bundle)
    {
        this.bundle = bundle;
    }

    // AC-1: **word** and __word__ become strong text in a paragraph and in a bullet item (top level and nested); the
    // delimiters go, the next character is plain, and the note saves as **word**.
    [Theory]
    [InlineData("⟦\n", "**word**x", "**word**x\n")]
    [InlineData("⟦\n", "__word__x", "**word**x\n")]
    [InlineData("- a ⟦\n", "**word**x", "- a **word**x\n")]
    [InlineData("- a\n  - ⟦\n", "**word**x", "- a\n  - **word**x\n")]
    [InlineData("- a\n  - ⟦\n", "__word__x", "- a\n  - **word**x\n")]
    public void Typed_Strong_InParagraphAndBullet(string markdown, string typed, string saved)
    {
        List<string> runs = Runs(TypedJson(markdown, typed));

        Assert.Contains("word|strong", runs);
        Assert.Equal("x|", runs[^1]);
        Assert.Equal(saved, TypedMarkdown(markdown, typed));
    }

    // AC-1, AC-2: the same in outline mode.
    [Theory]
    [InlineData("- a\n- ⟦\n", "**word**x", "word|strong", "- a\n- **word**x\n")]
    [InlineData("- a\n  - ⟦\n", "__word__x", "word|strong", "- a\n  - **word**x\n")]
    [InlineData("- a\n- ⟦\n", "*word*x", "word|em", "- a\n- *word*x\n")]
    [InlineData("- a\n  - ⟦\n", "_word_x", "word|em", "- a\n  - *word*x\n")]
    public void Typed_Marks_InOutlineMode(string markdown, string typed, string run, string saved)
    {
        List<string> runs = Runs(TypedJson(markdown, typed, outline: true));

        Assert.Contains(run, runs);
        Assert.Equal("x|", runs[^1]);
        Assert.Equal(saved, OutlineTyped(markdown, typed));
    }

    // AC-2: *word* and _word_ become em text in a paragraph and in a bullet item; saved as *word*.
    [Theory]
    [InlineData("⟦\n", "*word*x", "*word*x\n")]
    [InlineData("⟦\n", "_word_x", "*word*x\n")]
    [InlineData("- a ⟦\n", "*word*x", "- a *word*x\n")]
    [InlineData("- a\n  - ⟦\n", "_word_x", "- a\n  - *word*x\n")]
    public void Typed_Em_InParagraphAndBullet(string markdown, string typed, string saved)
    {
        List<string> runs = Runs(TypedJson(markdown, typed));

        Assert.Contains("word|em", runs);
        Assert.Equal("x|", runs[^1]);
        Assert.Equal(saved, TypedMarkdown(markdown, typed));
    }

    // AC-2: the second * of ** makes no em, snake_case names and a multiplication with spaces stay plain text.
    [Theory]
    [InlineData("**word*")]
    [InlineData("snake_case_name")]
    [InlineData("2 * 3 * 4")]
    [InlineData("a * b*")]
    [InlineData("[x](https://a.b/?q=*y*")]
    [InlineData("see https://a.b/_y_")]
    public void Typed_NoMark_StaysPlain(string typed)
    {
        Assert.Equal([typed + "|"], Runs(TypedJson("⟦", typed)));
        Assert.Equal(["a " + typed + "|"], Runs(TypedJson("- a ⟦\n", typed)));
    }

    // AC-3: no mark in a code block, inside inline code, over a chip or after a backslash; the text stays as typed.
    [Theory]
    [InlineData("```\n⟦\n```\n", "**a**", "```\n**a**\n```\n")]
    [InlineData("- x `co⟦de`\n", "*a*", "- x `co*a*de`\n")]
    [InlineData("- x *[[Note]]⟦\n", "*", "- x *[[Note]]*\n")]
    [InlineData("- x **#tag ⟦\n", "**", "- x **#tag **\n")]
    [InlineData("- x \\⟦\n", "*a*", "- x \\*a*\n")]
    [InlineData("x \\⟦\n", "**a**", "x \\**a**\n")]
    public void Typed_InCodeChipOrEscaped_StaysAsTyped(string markdown, string typed, string saved)
    {
        string json = TypedJson(markdown, typed);

        Assert.DoesNotContain("\"strong\"", json);
        Assert.DoesNotContain("\"em\"", json);
        Assert.Equal(saved, TypedMarkdown(markdown, typed));
    }

    // AC-4: "> " at the start of a bullet item's first paragraph quotes it inside the item, in prose and outline mode.
    [Theory]
    [InlineData("- a\n- ⟦\n")]
    [InlineData("- ⟦\n")]
    public void Typed_QuoteInBullet_WrapsInBlockquote(string markdown)
    {
        string json = TypedJson(markdown, "> text");
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement items = doc.RootElement.GetProperty("content")[0].GetProperty("content");
        JsonElement last = items[items.GetArrayLength() - 1];
        Assert.Equal("list_item", last.GetProperty("type").GetString());
        Assert.Equal("blockquote", last.GetProperty("content")[0].GetProperty("type").GetString());

        string saved = markdown.Replace("⟦", "> text", StringComparison.Ordinal);
        Assert.Equal(saved, TypedMarkdown(markdown, "> text"));
        Assert.Equal(saved, OutlineTyped(markdown, "> text"));
        Assert.Contains("\"blockquote\"", TypedJson(markdown, "> text", outline: true));
    }

    // AC-4: "- " and "1. " at a bullet's start still stay text.
    [Theory]
    [InlineData("- x")]
    [InlineData("1. x")]
    public void Typed_ListMarkerInBullet_StaysText(string typed)
    {
        string json = TypedJson("- ⟦\n", typed);

        Assert.Single(System.Text.RegularExpressions.Regex.Matches(json, "\"bullet_list\""));
        Assert.DoesNotContain("\"ordered_list\"", json);
        Assert.Equal([typed + "|"], Runs(json));
    }

    // AC-5: bold, italic, inline code and a link in a list item open with the same marks as in a paragraph and save
    // byte for byte; an outline note holding them and a quoted bullet is still an outline body.
    [Fact]
    public void ListItemMarks_SameAsParagraph_RoundTrip()
    {
        const string Line = "a **b** *c* `d` [e](https://x.y)";
        List<string> paragraph = Runs(bundle.Call("docJson", Line + "\n"));
        List<string> item = Runs(bundle.Call("docJson", "- " + Line + "\n"));
        Assert.Equal(paragraph, item);
        Assert.Contains("b|strong", item);
        Assert.Contains("c|em", item);
        Assert.Contains("d|code", item);
        Assert.Contains("e|link", item);

        string body = "- " + Line + "\n  - > q\n- > q\n";
        Assert.Equal(body, JsonSerializer.Deserialize<string>(bundle.Json($"ContextEditor.roundTrip({Js(body)}, \"N\")")));
        Assert.Equal("true", bundle.Json($"ContextEditor.isOutlineBody({Js(body)}, \"N\")"));
        Assert.Equal("true", bundle.Json($"ContextEditor.isOutlineBody({Js("- a `b` *c*\n- > q\n")}, \"N\")"));
    }

    // AC-7: typed strong and em in a heading work as in a paragraph, and the existing inline code rule still runs.
    [Fact]
    public void Typed_HeadingAndInlineCode_Unchanged()
    {
        Assert.Contains("word|strong", Runs(TypedJson("## ⟦\n", "**word**")));
        Assert.Contains("d|code", Runs(TypedJson("- ⟦\n", "`d`")));
    }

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
