using System.Text.Json;

namespace Context.Tests;

// Job 692 AC-1 to AC-7: the table preview in the bundled editor.js, run in Jint (no browser, no DOM) through the
// tableRows, tablePreviewJson, tableKeyJson and tableWidgetTest hooks, and the sources and built files it needs.
public sealed class TablePreviewBundleTests : IClassFixture<EditorBundle>
{
    private const string Table = "| a | b |\n|---|---|\n| 1 | 2 |";

    private readonly EditorBundle bundle;

    public TablePreviewBundleTests(EditorBundle bundle)
    {
        this.bundle = bundle;
    }

    private sealed record Shown(string Text, string State, string[] Align, string[] Header, string[][] Rows);

    private sealed record Preview(Shown[] Tables, string Markdown, bool Dirty);

    private sealed record KeyResult(bool Handled, string CaretText, int CaretOffset, string[] Shown);

    // The parsed table tableRows gives for text, or null.
    private (string[] Align, string[] Header, string[][] Rows)? Rows(string text)
    {
        using JsonDocument doc = JsonDocument.Parse(bundle.Json("ContextEditor.tableRows(" + JsonSerializer.Serialize(text) + ")"));
        JsonElement root = doc.RootElement;
        if (root.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        return (Align(root.GetProperty("align")), Strings(root.GetProperty("header")),
            root.GetProperty("rows").EnumerateArray().Select(Strings).ToArray());
    }

    private Preview PreviewOf(string markdown)
    {
        using JsonDocument outer = JsonDocument.Parse(bundle.Json("ContextEditor.tablePreviewJson(" + JsonSerializer.Serialize(markdown) + ")"));
        using JsonDocument doc = JsonDocument.Parse(outer.RootElement.GetString()!);
        JsonElement root = doc.RootElement;
        Shown[] tables = root.GetProperty("tables").EnumerateArray()
            .Select(t => new Shown(
                t.GetProperty("text").GetString()!,
                t.GetProperty("shown").GetString()!,
                Align(t.GetProperty("align")),
                Strings(t.GetProperty("header")),
                t.GetProperty("rows").EnumerateArray().Select(Strings).ToArray()))
            .ToArray();
        return new Preview(tables, root.GetProperty("markdown").GetString()!, root.GetProperty("dirty").GetBoolean());
    }

    private KeyResult Key(string markdown, string key)
    {
        string call = "ContextEditor.tableKeyJson(" + JsonSerializer.Serialize(markdown) + ", " + JsonSerializer.Serialize(key) + ")";
        using JsonDocument outer = JsonDocument.Parse(bundle.Json(call));
        using JsonDocument doc = JsonDocument.Parse(outer.RootElement.GetString()!);
        JsonElement root = doc.RootElement;
        return new KeyResult(
            root.GetProperty("handled").GetBoolean(),
            root.GetProperty("caretText").GetString()!,
            root.GetProperty("caretOffset").GetInt32(),
            Strings(root.GetProperty("shown")));
    }

    private static string[] Strings(JsonElement array) => array.EnumerateArray().Select(e => e.GetString()!).ToArray();

    // A column without alignment (null) reads as "none".
    private static string[] Align(JsonElement array) => array.EnumerateArray().Select(e => e.GetString() ?? "none").ToArray();

    // AC-1: header, rows and alignment, with and without outer pipes; \| is a pipe in a cell; short rows are padded and
    // long ones cut to the header's cell count.
    [Fact]
    public void TableRows_ParsesHeaderRowsAndAlignment()
    {
        (string[] Align, string[] Header, string[][] Rows) table = Rows("| a | b |\n|:--|--:|\n| 1 | 2 |")!.Value;
        Assert.Equal(["left", "right"], table.Align);
        Assert.Equal(["a", "b"], table.Header);
        Assert.Equal([["1", "2"]], table.Rows);

        (string[] Align, string[] Header, string[][] Rows) bare = Rows("a | b\n:-: | ---\n1 | 2")!.Value;
        Assert.Equal(["center", "none"], bare.Align);
        Assert.Equal(["a", "b"], bare.Header);
        Assert.Equal([["1", "2"]], bare.Rows);

        (string[] Align, string[] Header, string[][] Rows) escaped = Rows("| a \\| b | c |\n|---|---|\n| x\\|y | z |")!.Value;
        Assert.Equal(["a | b", "c"], escaped.Header);
        Assert.Equal([["x|y", "z"]], escaped.Rows);

        (string[] Align, string[] Header, string[][] Rows) uneven = Rows("| a | b |\n|---|---|\n| 1 |\n| 1 | 2 | 3 |")!.Value;
        Assert.Equal([["1", ""], ["1", "2"]], uneven.Rows);
    }

    // AC-2: no table for one line, a second line that is no delimiter row, differing cell counts, a header without a
    // pipe, more than 501 lines or more than 50 cells; the limits themselves still are tables.
    [Theory]
    [InlineData("| a | b |")]
    [InlineData("| a |\n| b |")]
    [InlineData("| a | b |\n|---|")]
    [InlineData("| a | b | c |\n|---|---|")]
    [InlineData("a\n|---|")]
    [InlineData("| a |\n---")]
    [InlineData("| a |\n|-x-|")]
    public void TableRows_NullForNoTable(string text)
    {
        Assert.Null(Rows(text));
    }

    [Fact]
    public void TableRows_LineAndCellLimits()
    {
        string Lines(int count) => "| a |\n|---|" + string.Concat(Enumerable.Repeat("\n| x |", count - 2));
        string Cells(int count) => "|" + string.Concat(Enumerable.Repeat(" a |", count)) + "\n|" + string.Concat(Enumerable.Repeat("---|", count));

        Assert.Equal(499, Rows(Lines(501))!.Value.Rows.Length);
        Assert.Null(Rows(Lines(502)));
        Assert.Equal(50, Rows(Cells(50))!.Value.Header.Length);
        Assert.Null(Rows(Cells(51)));
    }

    // AC-3: a table paragraph is drawn as a table unless the caret or either end of a selection is inside it.
    [Theory]
    [InlineData("Before⟦\n\n" + Table + "\n", "table")]
    [InlineData("| a⟦ | b |\n|---|---|\n| 1 | 2 |\n", "source")]
    [InlineData("⟦| a | b |\n|---|---|\n| 1 | 2 |\n", "source")]
    [InlineData("| a | b |\n|---|---|\n| 1 | 2 |⟦\n", "source")]
    [InlineData("Be⟦fore\n\n| a⟧ | b |\n|---|---|\n| 1 | 2 |\n", "source")]
    [InlineData("| a⟦ | b |\n|---|---|\n| 1 | 2 |\n\nAfter⟧\n", "source")]
    [InlineData("Be⟦fore\n\n" + Table + "\n\nAfter⟧\n", "table")]
    public void Preview_ShownUnlessTheSelectionIsInside(string markdown, string shown)
    {
        Preview preview = PreviewOf(markdown);

        Shown table = Assert.Single(preview.Tables);
        Assert.Equal(shown, table.State);
        Assert.Equal(["a", "b"], table.Header);
        Assert.Equal([["1", "2"]], table.Rows);
        Assert.Equal(Table, table.Text);
    }

    [Fact]
    public void Preview_TwoTables_JudgedEachOnItsOwn()
    {
        Preview preview = PreviewOf("| a⟦ | b |\n|---|---|\n\nText\n\n| c | d |\n|:-:|---|\n| 3 | 4 |\n");

        Assert.Equal(["source", "table"], preview.Tables.Select(t => t.State));
        Assert.Equal(["c", "d"], preview.Tables[1].Header);
        Assert.Equal(["center", "none"], preview.Tables[1].Align);
    }

    [Theory]
    [InlineData("- x⟦\n- | a | b |\n  |---|---|\n")]
    [InlineData("x⟦\n\n> | a | b |\n> |---|---|\n")]
    public void Preview_InListItemAndBlockquote(string markdown)
    {
        Preview preview = PreviewOf(markdown);

        Shown table = Assert.Single(preview.Tables);
        Assert.Equal("table", table.State);
        Assert.Equal(["a", "b"], table.Header);
    }

    [Fact]
    public void Preview_NeverInACodeBlock()
    {
        Assert.Empty(PreviewOf("x⟦\n\n```\n| a | b |\n|---|---|\n```\n").Tables);
    }

    // AC-4: the preview changes no text: the Markdown stays byte for byte and the editor clean, caret in or out.
    [Fact]
    public void Preview_ChangesNoText()
    {
        string fixture = File.ReadAllText(Path.Combine(RepoFiles.Root(), "tests", "Context.Desktop.Tests", "RoundTrip", "lossless", "table.md"))
            .ReplaceLineEndings("\n");
        string two = "| a | b |\n|:--|--:|\n| 1 | 2 |\n\nText\n\nc | d\n--- | :-:\n3 | 4\n";
        (string Markdown, string Expected)[] cases =
        [
            (fixture.Insert(fixture.IndexOf(" b", StringComparison.Ordinal), "⟦"), fixture),
            ("Intro⟦\n\n" + fixture, "Intro\n\n" + fixture),
            (two.Insert(two.IndexOf(" b", StringComparison.Ordinal), "⟦"), two),
            (two.Insert(two.IndexOf("Text", StringComparison.Ordinal), "⟦"), two),
            (two.Insert(two.IndexOf("d\n", StringComparison.Ordinal), "⟦"), two),
        ];

        foreach ((string markdown, string expected) in cases)
        {
            Preview preview = PreviewOf(markdown);
            Assert.NotEmpty(preview.Tables);
            Assert.Equal(expected, preview.Markdown);
            Assert.False(preview.Dirty);
        }
    }

    // AC-5: the arrow keys into a previewed table's hidden source from the block before and after it.
    [Theory]
    [InlineData("ArrowDown")]
    [InlineData("ArrowRight")]
    public void Key_DownOrRight_AtTheEndBefore_GoesToTheTableStart(string key)
    {
        KeyResult result = Key("Before⟦\n\n" + Table + "\n", key);

        Assert.True(result.Handled);
        Assert.Equal(Table, result.CaretText);
        Assert.Equal(0, result.CaretOffset);
        Assert.Equal(["source"], result.Shown);
    }

    [Theory]
    [InlineData("ArrowUp")]
    [InlineData("ArrowLeft")]
    public void Key_UpOrLeft_AtTheStartAfter_GoesToTheTableEnd(string key)
    {
        KeyResult result = Key(Table + "\n\n⟦After\n", key);

        Assert.True(result.Handled);
        Assert.Equal(Table, result.CaretText);
        Assert.Equal(Table.Length, result.CaretOffset);
        Assert.Equal(["source"], result.Shown);
    }

    [Theory]
    [InlineData("Bef⟦ore\n\n" + Table + "\n", "ArrowDown")]
    [InlineData("Bef⟦ore\n\n" + Table + "\n", "ArrowRight")]
    [InlineData("Before⟦\n\n" + Table + "\n", "ArrowUp")]
    [InlineData("Before⟦\n\n" + Table + "\n", "ArrowLeft")]
    [InlineData("Before⟦\n\nPlain\n", "ArrowDown")]
    [InlineData(Table + "\n\nAf⟦ter\n", "ArrowUp")]
    [InlineData(Table + "\n\nAf⟦ter\n", "ArrowLeft")]
    [InlineData(Table + "\n\n⟦After\n", "ArrowDown")]
    [InlineData("Plain\n\n⟦After\n", "ArrowUp")]
    [InlineData("| a | b |\n|---|---|\n| 1 | 2 |⟦\n\nAfter\n", "ArrowDown")]
    [InlineData("Before\n\n⟦| a | b |\n|---|---|\n", "ArrowUp")]
    public void Key_Elsewhere_NotHandled(string markdown, string key)
    {
        Assert.False(Key(markdown, key).Handled);
    }

    // AC-6: the widget is a table built from text only, not editable, with one mousedown listener that puts the caret
    // at the table paragraph's start.
    [Fact]
    public void Widget_IsATableOfTextWithOneMouseDown()
    {
        string markdown = "Before⟦\n\n| a | <b>x</b> |\n|:--|--:|\n| 1 | 2 |\n| 3 | 4 |\n";
        string json = bundle.Json("""
            (() => {
              const element = tag => ({
                tagName: tag.toUpperCase(), className: "", contentEditable: "inherit", textContent: "", children: [],
                listeners: [],
                appendChild(child) { this.children.push(child); return child; },
                addEventListener(type, listener) { this.listeners.push({ type, listener }); },
              });
              globalThis.document = { createElement: element };
              try {
                return ContextEditor.tableWidgetTest(
            """ + JsonSerializer.Serialize(markdown) + """
            , 0);
              } finally {
                delete globalThis.document;
              }
            })()
            """);

        using JsonDocument outer = JsonDocument.Parse(json);
        using JsonDocument doc = JsonDocument.Parse(outer.RootElement.GetString()!);
        JsonElement root = doc.RootElement;
        JsonElement div = root.GetProperty("dom");
        Assert.Equal("DIV", div.GetProperty("tag").GetString());
        Assert.Equal("table-preview", div.GetProperty("className").GetString());
        Assert.Equal("false", div.GetProperty("contentEditable").GetString());
        Assert.Equal(["mousedown"], Strings(div.GetProperty("listeners")));
        JsonElement table = Assert.Single(div.GetProperty("children").EnumerateArray());
        Assert.Equal("TABLE", table.GetProperty("tag").GetString());
        Assert.Equal(["THEAD", "TBODY"], table.GetProperty("children").EnumerateArray().Select(c => c.GetProperty("tag").GetString()));

        JsonElement headRow = Assert.Single(table.GetProperty("children")[0].GetProperty("children").EnumerateArray());
        Assert.Equal("TR", headRow.GetProperty("tag").GetString());
        JsonElement[] heads = headRow.GetProperty("children").EnumerateArray().ToArray();
        Assert.Equal(["TH", "TH"], heads.Select(c => c.GetProperty("tag").GetString()));
        Assert.Equal(["a", "<b>x</b>"], heads.Select(c => c.GetProperty("textContent").GetString()));
        Assert.Equal(["align-left", "align-right"], heads.Select(c => c.GetProperty("className").GetString()));
        Assert.All(heads, c => Assert.Empty(c.GetProperty("children").EnumerateArray()));

        JsonElement[] rows = table.GetProperty("children")[1].GetProperty("children").EnumerateArray().ToArray();
        Assert.Equal(2, rows.Length);
        JsonElement[] cells = rows.SelectMany(r => r.GetProperty("children").EnumerateArray()).ToArray();
        Assert.Equal(["1", "2", "3", "4"], cells.Select(c => c.GetProperty("textContent").GetString()));
        Assert.All(cells, c => Assert.Equal("TD", c.GetProperty("tag").GetString()));
        Assert.Equal(["align-left", "align-right", "align-left", "align-right"], cells.Select(c => c.GetProperty("className").GetString()));

        Assert.Equal(1, root.GetProperty("prevented").GetInt32());
        Assert.Equal(1, root.GetProperty("focused").GetInt32());
        Assert.Equal("| a | <b>x</b> |\n|:--|--:|\n| 1 | 2 |\n| 3 | 4 |", root.GetProperty("caretText").GetString());
        Assert.Equal(0, root.GetProperty("caretOffset").GetInt32());
        Assert.Equal(["source"], Strings(root.GetProperty("shown")));
        Assert.Equal("\"undefined\"", bundle.Json("typeof document"));
    }

    // AC-7: the sources and the built files hold the preview: the CSS rules (unscoped, no OS theme query), the hook in
    // the committed bundle, and no forbidden DOM call in table.js.
    [Fact]
    public void Sources_HoldThePreview()
    {
        string desktop = Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder);
        string Read(params string[] parts) => File.ReadAllText(Path.Combine([desktop, .. parts]));
        foreach (string css in new[] { Read("editor", "src", "editor.css"), Read("wwwroot", "editor", "editor.css") })
        {
            Assert.Contains(".note-editor-body .table-source-hidden {\n  display: none;\n}", css.ReplaceLineEndings("\n"), StringComparison.Ordinal);
            Assert.Contains(".note-editor-body .table-preview {", css, StringComparison.Ordinal);
            Assert.Contains(".note-editor-body .table-preview .align-right {", css, StringComparison.Ordinal);
        }

        Assert.Contains("tablePreviewJson", Read("wwwroot", "editor", "editor.js"), StringComparison.Ordinal);
        string table = Read("editor", "src", "table.js");
        foreach (string forbidden in new[] { "innerHTML", "outerHTML", "insertAdjacentHTML", "document.", "eval(", "new Function" })
        {
            Assert.DoesNotContain(forbidden, table, StringComparison.Ordinal);
        }
    }
}
