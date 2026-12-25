using System.Text.Json;

namespace Context.Tests;

// 957 AC-5, AC-8, AC-10: the editor bundle's escaped note links (markdown.js) and the [[ note link picker
// (notelinkpicker.js), run on the bundled editor.js in Jint (no browser, no DOM).
public sealed class EditorNoteLinkBundleTests : IClassFixture<EditorBundle>
{
    private readonly EditorBundle bundle;

    public EditorNoteLinkBundleTests(EditorBundle bundle)
    {
        this.bundle = bundle;
    }

    // The JSON text a ContextEditor function that returns JSON text gives for args.
    private JsonElement Call(string function, params object?[] args)
    {
        string call = $"ContextEditor.{function}({string.Join(", ", args.Select(a => JsonSerializer.Serialize(a)))})";
        string text = JsonDocument.Parse(bundle.Json(call)).RootElement.GetString()!;
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    private static (string Raw, string Target)[] Links(JsonElement found) =>
        found.GetProperty("links").EnumerateArray()
            .Select(l => (l.GetProperty("raw").GetString()!, l.GetProperty("target").GetString()!))
            .ToArray();

    // AC-10, AC-8: an escaped link is one noteLink with the decoded target and is written back byte for byte; any
    // other backslash stays literal.
    [Theory]
    [InlineData("See [[Plan \\[draft\\]]]\n", "[[Plan \\[draft\\]]]", "Plan [draft]")]
    [InlineData("[[a\\b]]\n", "[[a\\b]]", "a\\b")]
    [InlineData("[[a\\\\b]]\n", "[[a\\\\b]]", "a\\b")]
    [InlineData("[[Plan \\[draft\\]#Intro]]\n", "[[Plan \\[draft\\]#Intro]]", "Plan [draft]#Intro")]
    public void Targets_EscapedLink_DecodedAndLossless(string markdown, string raw, string target)
    {
        JsonElement found = Call("noteLinkTargetsJson", markdown);

        Assert.Equal([(raw, target)], Links(found));
        Assert.True(found.GetProperty("lossless").GetBoolean());
    }

    // AC-1 (editor side): an unescaped bracket inside is still no link, and [[a\]] no longer is one.
    [Theory]
    [InlineData("[[Plan [draft]]]\n")]
    [InlineData("[[a\\]]\n")]
    public void Targets_UnescapedBracket_NoLink(string markdown) =>
        Assert.Empty(Links(Call("noteLinkTargetsJson", markdown)));

    // AC-5: picking "Plan [draft]" after "[[" replaces "[[Pla" with the escaped link.
    [Fact]
    public void Pick_BracketName_InsertsEscapedLink()
    {
        JsonElement picked = Call("noteLinkPickJson", "see [[Pla", 9, "Plan [draft]");

        Assert.Equal(
            (4, 9, "[[Plan \\[draft\\]]]", "Plan [draft]", "see [[Plan \\[draft\\]]]"),
            (picked.GetProperty("from").GetInt32(), picked.GetProperty("to").GetInt32(), picked.GetProperty("raw").GetString(),
                picked.GetProperty("target").GetString(), picked.GetProperty("markdown").GetString()));
        Assert.Equal(
            "[[Plan]]",
            Call("noteLinkPickJson", "[[", 2, "Plan").GetProperty("raw").GetString());
    }

    // AC-5: no picker opens after a tag's or person's "[[", inside a code span or with a bracket in the query.
    [Theory]
    [InlineData("#[[Pla", 6)]
    [InlineData("@[[Pla", 6)]
    [InlineData("`[[Pla` x", 6)]
    [InlineData("[[a]b", 5)]
    [InlineData("no link", 7)]
    public void Pick_NoPicker_Null(string text, int pos) =>
        Assert.Equal(JsonValueKind.Null, Call("noteLinkPickJson", text, pos, "Plan").ValueKind);
}
