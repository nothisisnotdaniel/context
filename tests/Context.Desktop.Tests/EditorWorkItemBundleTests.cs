using System.Text.Json;

namespace Context.Tests;

// 1012 AC-1, AC-6, AC-7: the editor bundle's work item references (workitems.js and the view's work item plugin), run
// on the bundled editor.js in Jint (no browser, no DOM).
public sealed class EditorWorkItemBundleTests : IClassFixture<EditorBundle>
{
    private readonly EditorBundle bundle;

    public EditorWorkItemBundleTests(EditorBundle bundle)
    {
        this.bundle = bundle;
    }

    // The decorations of markdown with the hover on and tips ([[item, text, failed], ...]) as setWorkItemTip takes them.
    private List<(string Text, int Item, string? Title, bool Grey)> Decorations(string markdown, string tipsJson = "[]")
    {
        using JsonDocument document = JsonDocument.Parse(bundle.Json(
            "JSON.parse(ContextEditor.workItemDecorationsJson(" + JsonSerializer.Serialize(markdown) + ", "
                + JsonSerializer.Serialize(tipsJson) + "))"));
        return document.RootElement.EnumerateArray()
            .Select(d => (
                d.GetProperty("text").GetString()!,
                d.GetProperty("item").GetInt32(),
                d.GetProperty("title").ValueKind == JsonValueKind.Null ? null : d.GetProperty("title").GetString(),
                d.GetProperty("grey").GetBoolean()))
            .ToList();
    }

    // AC-1: #1234 and AB#1234 get a hover target; a code span, a fence, a tag and a note link don't.
    [Fact]
    public void Decorations_References_NotInCodeTagsOrLinks()
    {
        List<(string Text, int Item, string? Title, bool Grey)> found = Decorations(
            "# N\n\nsee #1234 and AB#1234, `#55`, #tag #[1234] [[#1234]]\n\n```\n#77\n```\n");

        Assert.Equal([("#1234", 1234, null, false), ("AB#1234", 1234, null, false)], found);
    }

    // AC-1: in a list, a heading and after a hard break the rule is the same; ab# in any case.
    [Fact]
    public void Decorations_ListsHeadingsAndCase()
    {
        List<(string Text, int Item, string? Title, bool Grey)> found = Decorations(
            "# N\n\n## Step #12\n\n- ab#7 and Ab#8\n- [ ] #9\n");

        Assert.Equal(["#12", "ab#7", "Ab#8", "#9"], found.Select(f => f.Text));
        Assert.Equal([12, 7, 8, 9], found.Select(f => f.Item));
    }

    // AC-7: WorkItemParser's rule: no leading 0, no letter, digit, - or # after, a boundary before, at most 9 digits.
    [Theory]
    [InlineData("#0123")]
    [InlineData("#1234x")]
    [InlineData("#1234-5")]
    [InlineData("#1234_5")]
    [InlineData("#12#34")]
    [InlineData("x#1234")]
    [InlineData("xAB#1234")]
    [InlineData("#1234567890")]
    [InlineData("#tag")]
    [InlineData("#")]
    [InlineData("AB#")]
    public void Decorations_NotReferences_NoSpan(string text)
    {
        Assert.Empty(Decorations("# N\n\n" + text + "\n"));
    }

    // AC-7: #1 and a 9-digit number are references; punctuation after the digits ends one.
    [Theory]
    [InlineData("#1", 1)]
    [InlineData("#123456789", 123456789)]
    [InlineData("#1234.", 1234)]
    [InlineData("(x) #1234, more", 1234)]
    public void Decorations_References_Span(string text, int item)
    {
        (string _, int found, string? _, bool _) = Assert.Single(Decorations("# N\n\n" + text + "\n"));
        Assert.Equal(item, found);
    }

    // AC-2, AC-6: a tip becomes the title of every reference to its item (AB# too); a failed one draws it grey; a
    // malformed tip (0, a non-boolean flag, text over 2000 chars) is refused and draws nothing.
    [Fact]
    public void Tips_TitleAndGrey()
    {
        string tips = JsonSerializer.Serialize(new object[]
        {
            new object[] { 1234, "#1234 Fix — Active — Anna", false },
            new object[] { 55, "Azure DevOps refused the token.", true },
            new object[] { 0, "zero", false },
            new object[] { 77, "flag", "no" },
            new object[] { 78, new string('x', 2001), false },
        });

        List<(string Text, int Item, string? Title, bool Grey)> found = Decorations(
            "# N\n\n#1234, AB#1234 and #55 and #77 #78\n", tips);

        Assert.Equal(
            [
                ("#1234", 1234, "#1234 Fix — Active — Anna", false),
                ("AB#1234", 1234, "#1234 Fix — Active — Anna", false),
                ("#55", 55, "Azure DevOps refused the token.", true),
                ("#77", 77, null, false),
                ("#78", 78, null, false),
            ],
            found);
    }

    // AC-6: tips are attributes only: the text with markup stays text in the title, never nodes.
    [Fact]
    public void Tips_MarkupStaysTitleText()
    {
        string tips = JsonSerializer.Serialize(new object[] { new object[] { 5, "#5 <b>x</b> — New — Unassigned", false } });

        (string text, int _, string? title, bool _) = Assert.Single(Decorations("# N\n\n#5\n", tips));

        Assert.Equal("#5", text);
        Assert.Equal("#5 <b>x</b> — New — Unassigned", title);
    }

    // The hover and its tips change no text and add no undo step; turning it off drops every span.
    [Fact]
    public void Transactions_KeepTextAndUndo_OffDropsSpans()
    {
        string tips = JsonSerializer.Serialize(new object[] { new object[] { 1234, "t", false } });
        using JsonDocument result = JsonDocument.Parse(bundle.Json(
            "JSON.parse(ContextEditor.workItemMetaJson(\"# N\\n\\n#1234 and #1234\\n\", " + JsonSerializer.Serialize(tips) + "))"));
        JsonElement root = result.RootElement;

        Assert.Equal(2, root.GetProperty("spans").GetInt32());
        Assert.True(root.GetProperty("sameDoc").GetBoolean());
        Assert.Equal(root.GetProperty("undoBefore").GetInt32(), root.GetProperty("undoAfter").GetInt32());
        Assert.Equal(0, root.GetProperty("spansOff").GetInt32());
    }

    // The bundle exports the two calls the page makes.
    [Fact]
    public void Bundle_HasHoverApi()
    {
        Assert.Equal("function", bundle.Json("typeof ContextEditor.setWorkItemHover").Trim('"'));
        Assert.Equal("function", bundle.Json("typeof ContextEditor.setWorkItemTip").Trim('"'));
    }
}
