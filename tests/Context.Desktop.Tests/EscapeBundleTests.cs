using System.Text.Json;

namespace Context.Tests;

// 659: the editor stops an Escape it uses itself (an open completion list closes, or the caret is in a code block),
// so focus mode's Escape on .note-editor never sees it; every other Escape bubbles on. Run on the committed editor.js in
// Jint through the DOM-free hook escapeStoppedJson (⟦ marks the caret).
public sealed class EscapeBundleTests : IClassFixture<EditorBundle>
{
    private readonly EditorBundle bundle;

    public EscapeBundleTests(EditorBundle bundle)
    {
        this.bundle = bundle;
    }

    // AC-5: the caret in a code block, or ending a #!d text or a move marker (a completion list opens there): stopped.
    [Theory]
    [InlineData("```\nline⟦ 1\n```", "")]
    [InlineData("```js\n⟦\n```", "")]
    [InlineData("see ⟦", "#!d")]
    [InlineData("see #!d⟦", "x")]
    [InlineData("- LATER Call Bob ⟦", "[=>P")]
    public void EditorUsesEscape_Stops(string markdown, string typed)
    {
        Assert.True(Stopped(markdown, typed), markdown + " + " + typed);
    }

    // AC-5: plain text, a heading, a list item, inline code or a closed marker: the Escape bubbles on to the page.
    [Theory]
    [InlineData("plain text⟦", "")]
    [InlineData("## Heading⟦", "")]
    [InlineData("- item⟦", "")]
    [InlineData("`code⟦` x", "")]
    [InlineData("before ⟦", "words")]
    [InlineData("- DONE Call Bob ⟦", "[=>P")]
    public void OtherEscape_BubblesOn(string markdown, string typed)
    {
        Assert.False(Stopped(markdown, typed), markdown + " + " + typed);
    }

    private bool Stopped(string markdown, string typed)
    {
        string call = $"ContextEditor.escapeStoppedJson({Js(markdown)}, {Js(typed)})";
        using JsonDocument doc = JsonDocument.Parse(JsonSerializer.Deserialize<string>(bundle.Json(call))!);
        return doc.RootElement.GetProperty("stopped").GetBoolean();
    }

    private static string Js(string text) => JsonSerializer.Serialize(text);
}
