using System.Text.Json;

namespace Context.Tests;

// 689: the Copy button after every inline code span, run on the committed editor.js in Jint (no browser, no DOM)
// through the DOM-free hooks inlineCodeCopiesJson (the widgets of a document) and inlineCodeTabJson (Tab inside a
// span, ⟦ ⟧ mark the selection, a lone ⟦ is a caret). The copy itself goes through copyText with recording fakes,
// never the real clipboard.
public sealed class InlineCodeCopyBundleTests : IClassFixture<EditorBundle>
{
    private readonly EditorBundle bundle;

    public InlineCodeCopyBundleTests(EditorBundle bundle)
    {
        this.bundle = bundle;
    }

    // AC-1: one widget per span, right after its last character, in document order; bold inside code (code marks on
    // both sides of strong) is still one span.
    [Theory]
    [InlineData("a `x` b `y`", "x@3|y@7")]
    [InlineData("`a`**`b`**`c`", "abc@3")]
    [InlineData("`a**b**c`", "a**b**c@7")]
    [InlineData("## Head `cmd`", "cmd@8")]
    [InlineData("- item `one`\n- `two` and `three`", "one@8|two@3|three@13")]
    [InlineData("`a`\n`b`", "a@1|b@3")]
    public void Spans_GetOneWidgetEach(string markdown, string expected)
    {
        Assert.Equal(expected, string.Join("|", Copies(markdown).Select(c => c.Text + "@" + c.Offset)));
    }

    // AC-1: code blocks (Mermaid too) and notes without inline code get no widget.
    [Theory]
    [InlineData("```\ngit pull\n```")]
    [InlineData("```js\nconst a = `x`;\n```")]
    [InlineData("```mermaid\ngraph TD\n  A --> B\n```")]
    [InlineData("plain text with no code")]
    [InlineData("")]
    public void NoInlineCode_NoWidget(string markdown)
    {
        Assert.Empty(Copies(markdown));
    }

    // AC-2: the copied text is the span's text exactly, without backticks.
    [Theory]
    [InlineData("run `git pull --rebase` now", "git pull --rebase")]
    [InlineData("`a\\b`", "a\\b")]
    [InlineData("`` a`b ``", "a`b")]
    public void CopiedText_IsTheSpansText(string markdown, string expected)
    {
        Assert.Equal(expected, Assert.Single(Copies(markdown)).Text);
    }

    // AC-2: the widget's text goes through copyText: clipboard first, execCommand fallback, recorded by fakes.
    [Theory]
    [InlineData("resolves", "Copied", "w")]
    [InlineData("rejects", "Copied", "w,e")]
    public void Copy_GoesThroughCopyText(string writeText, string label, string calls)
    {
        string write = writeText == "resolves"
            ? "t => { calls.push(\"w\"); texts.push(t); return Promise.resolve(); }"
            : "t => { calls.push(\"w\"); texts.push(t); return Promise.reject(new Error(\"denied\")); }";
        string markdown = "see `git pull --rebase` here";

        using JsonDocument result = JsonDocument.Parse(bundle.Settled($$"""
            (() => {
              const calls = [];
              const texts = [];
              const copies = JSON.parse(ContextEditor.inlineCodeCopiesJson({{Js(markdown)}}));
              const exec = t => { calls.push("e"); texts.push(t); return true; };
              return ContextEditor.copyText(copies[0].text, { writeText: {{write}}, execCopy: exec })
                .then(label => JSON.stringify({ label, calls: calls.join(","), texts }));
            })()
            """));

        Assert.Equal(label, result.RootElement.GetProperty("label").GetString());
        Assert.Equal(calls, result.RootElement.GetProperty("calls").GetString());
        Assert.All(result.RootElement.GetProperty("texts").EnumerateArray(),
            t => Assert.Equal("git pull --rebase", t.GetString()));
    }

    // AC-3: a type="button" widget that is not editable, with its class, label and title, drawn after the span's last
    // character (side 1) and ignoring the selection.
    [Fact]
    public void Widget_HasTheButtonAttributes()
    {
        using JsonDocument doc = JsonDocument.Parse(bundle.Call("inlineCodeCopiesJson", "a `x`"));
        JsonElement copy = Assert.Single(doc.RootElement.EnumerateArray());
        JsonElement attrs = copy.GetProperty("attrs");

        Assert.Equal("button", attrs.GetProperty("type").GetString());
        Assert.Equal("inline-code-copy", attrs.GetProperty("class").GetString());
        Assert.Equal("Copy code", attrs.GetProperty("aria-label").GetString());
        Assert.Equal("Copy", attrs.GetProperty("title").GetString());
        Assert.Equal("false", attrs.GetProperty("contentEditable").GetString());
        Assert.Equal("Copy", attrs.GetProperty("text").GetString());
        Assert.Equal(1, copy.GetProperty("side").GetInt32());
        Assert.True(copy.GetProperty("ignoreSelection").GetBoolean());
    }

    // AC-5, AC-4: Tab strictly inside a span is handled, names the span and changes nothing: same markdown, no
    // transaction with a doc change, no undo step; in a list item the item is not sunk, in prose and outline notes.
    [Theory]
    [InlineData("run `gi⟦t pull` now", false, 0, "run `git pull` now")]
    [InlineData("`a` and `b⟦c`", false, 1, "`a` and `bc`")]
    [InlineData("`a`**`b`**⟦`c`", false, 0, "`a`**`b`**`c`")]
    [InlineData("- a\n- `gi⟦t`", false, 0, "- a\n- `git`")]
    [InlineData("- a\n  - x `y⟦z`", false, 0, "- a\n  - x `yz`")]
    [InlineData("- a\n- `gi⟦t`\n", true, 0, "- a\n- `git`\n")]
    public void Tab_InsideASpan_MovesToItsButton(string markdown, bool outline, int span, string expected)
    {
        TabResult result = Tab(markdown, "Tab", outline);

        Assert.True(result.Handled);
        Assert.Equal(span, result.Span);
        Assert.Equal(expected, result.Markdown);
        Assert.Equal(0, result.DocChanges);
        Assert.Equal(0, result.UndoDepth);
        Assert.DoesNotContain("Copy", result.Markdown, StringComparison.Ordinal);
    }

    // AC-5: at a span's start or end, outside inline code, with a selection, or Shift-Tab: exactly what the editor's
    // keys do today (commandMarkdown runs them without the new rule), and no span.
    [Theory]
    [InlineData("- a\n- `git`⟦", "Tab")]
    [InlineData("- a\n- ⟦`git`", "Tab")]
    [InlineData("- a\n- x⟦ `git`", "Tab")]
    [InlineData("- a\n- `g⟦it⟧`", "Tab")]
    [InlineData("- a\n  - `gi⟦t`", "Shift-Tab")]
    [InlineData("run `gi⟦t` now", "Shift-Tab")]
    [InlineData("```\nab⟦c\n```", "Tab")]
    public void Tab_ElsewhereInProse_IsUnchanged(string markdown, string key)
    {
        TabResult result = Tab(markdown, key, false);

        Assert.Null(result.Span);
        Assert.True(result.Handled);
        string today = JsonSerializer.Deserialize<string>(
            bundle.Json($"ContextEditor.commandMarkdown({Js(markdown)}, {Js(key)})"))!;
        Assert.Equal(today, result.Markdown);
    }

    // AC-5: the same in an outline note, against the outline keys as they run today.
    [Theory]
    [InlineData("- a\n- `git`⟦\n", "Tab")]
    [InlineData("- a\n- ⟦`git`\n", "Tab")]
    [InlineData("- a\n  - `gi⟦t`\n", "Shift-Tab")]
    public void Tab_ElsewhereInOutline_IsUnchanged(string markdown, string key)
    {
        TabResult result = Tab(markdown, key, true);
        using JsonDocument today = JsonDocument.Parse(
            bundle.Json($"ContextEditor.outlineKeySequenceMarkdown({Js(markdown)}, [{Js(key)}])"));

        Assert.Null(result.Span);
        Assert.Equal(today.RootElement.GetProperty("handled")[0].GetBoolean(), result.Handled);
        Assert.Equal(today.RootElement.GetProperty("markdown").GetString(), result.Markdown);
    }

    private IReadOnlyList<(string Text, int Offset)> Copies(string markdown)
    {
        using JsonDocument doc = JsonDocument.Parse(bundle.Call("inlineCodeCopiesJson", markdown));
        return doc.RootElement.EnumerateArray()
            .Select(c => (c.GetProperty("text").GetString()!, c.GetProperty("offset").GetInt32()))
            .ToList();
    }

    private TabResult Tab(string markdown, string key, bool outline)
    {
        string call = $"ContextEditor.inlineCodeTabJson({Js(markdown)}, {Js(key)}, {(outline ? "true" : "false")})";
        using JsonDocument doc = JsonDocument.Parse(JsonSerializer.Deserialize<string>(bundle.Json(call))!);
        JsonElement root = doc.RootElement;
        JsonElement span = root.GetProperty("span");
        return new TabResult(
            root.GetProperty("handled").GetBoolean(),
            span.ValueKind == JsonValueKind.Null ? null : span.GetInt32(),
            root.GetProperty("markdown").GetString()!,
            root.GetProperty("docChanges").GetInt32(),
            root.GetProperty("undoDepth").GetInt32());
    }

    private static string Js(string text) => JsonSerializer.Serialize(text);

    private sealed class TabResult
    {
        public TabResult(bool handled, int? span, string markdown, int docChanges, int undoDepth)
        {
            Handled = handled;
            Span = span;
            Markdown = markdown;
            DocChanges = docChanges;
            UndoDepth = undoDepth;
        }

        public bool Handled { get; }

        public int? Span { get; }

        public string Markdown { get; }

        public int DocChanges { get; }

        public int UndoDepth { get; }
    }
}
