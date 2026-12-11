using System.Text.Json;

namespace Context.Tests;

// 599 AC-2, AC-8, AC-9: the editor bundle's todomove.js (the picker's query, rows, keys and attributes, and the save's
// line removal) and the picker over a document, run on the bundled editor.js in Jint (no browser, no DOM).
public sealed class EditorTodoMoveBundleTests : IClassFixture<EditorBundle>
{
    private readonly EditorBundle bundle;

    public EditorTodoMoveBundleTests(EditorBundle bundle)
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

    private static string Targets(params string[] names) => JsonSerializer.Serialize(names);

    // AC-9: the query is the text after the last "[=>" before the cursor, preceded by whitespace; it may hold spaces,
    // never a bracket, and ends at 200 chars or in a code span.
    [Theory]
    [InlineData("Call Bob [=>", 12, 9, "")]
    [InlineData("Call Bob [=>My Pa", 17, 9, "My Pa")]
    [InlineData("Call Bob [=>My Page", 14, 9, "My")]
    [InlineData("a [=>x b [=>Weekly Sync", 23, 9, "Weekly Sync")]
    [InlineData("x `a` [=>P", 10, 6, "P")]
    public void MoveQuery_Found(string text, int pos, int start, string query)
    {
        JsonElement found = Call("moveQueryJson", text, pos);
        Assert.Equal((start, query), (found.GetProperty("start").GetInt32(), found.GetProperty("query").GetString()));
    }

    [Theory]
    [InlineData("[=>P", 4)]
    [InlineData("x[=>P", 5)]
    [InlineData("x [=>P]", 7)]
    [InlineData("x [=>a[b", 8)]
    [InlineData("x `[=>P", 7)]
    [InlineData("x `[=>P`", 7)]
    [InlineData("no marker", 9)]
    public void MoveQuery_None(string text, int pos) =>
        Assert.Equal(JsonValueKind.Null, Call("moveQueryJson", text, pos).ValueKind);

    [Fact]
    public void MoveQuery_AtMost200()
    {
        Assert.Equal(JsonValueKind.Object, Call("moveQueryJson", "x [=>" + new string('a', 200), 205).ValueKind);
        Assert.Equal(JsonValueKind.Null, Call("moveQueryJson", "x [=>" + new string('a', 201), 206).ValueKind);
    }

    // AC-9: rows keep .NET's order, contain the query ignoring case, stop at 20; with none, one unselectable row.
    [Fact]
    public void MoveRows_FilterOrderAndCap()
    {
        JsonElement rows = Call("moveRowsJson", Targets("@next", "Sync@next", "Projects/Alpha", "Plan"), " SYNC ");
        Assert.Equal(["Sync@next"], rows.EnumerateArray().Select(r => r.GetProperty("name").GetString()));

        string[] many = [.. Enumerable.Range(0, 30).Select(i => $"Note {i}")];
        JsonElement all = Call("moveRowsJson", Targets(many), "");
        Assert.Equal(many.Take(20), all.EnumerateArray().Select(r => r.GetProperty("text").GetString()));
        Assert.All(all.EnumerateArray(), r => Assert.True(r.GetProperty("selectable").GetBoolean()));

        JsonElement none = Call("moveRowsJson", Targets("Plan", "bad]name"), "name");
        JsonElement row = Assert.Single(none.EnumerateArray());
        Assert.Equal("No matching pages.", row.GetProperty("text").GetString());
        Assert.False(row.GetProperty("selectable").GetBoolean());
        Assert.Equal(JsonValueKind.Null, row.GetProperty("name").ValueKind);
    }

    // AC-9: arrows move within the rows, Enter and Tab insert "<name>] " over the query (also with spaces), the
    // no-match row inserts nothing, Esc closes, every other key (space included) passes.
    [Fact]
    public void MoveKey_Keys()
    {
        string state = JsonSerializer.Serialize(new
        {
            rows = new[] { new { text = "My Page", name = "My Page", selectable = true }, new { text = "B", name = "B", selectable = true } },
            selected = 0,
            from = 10,
            to = 13,
        });

        Assert.Equal(1, Call("moveKeyJson", state, "ArrowDown").GetProperty("selected").GetInt32());
        Assert.Equal(0, Call("moveKeyJson", state, "ArrowUp").GetProperty("selected").GetInt32());
        foreach (string key in new[] { "Enter", "Tab" })
        {
            JsonElement insert = Call("moveKeyJson", state, key);
            Assert.Equal(
                ("insert", 10, 13, "My Page] "),
                (insert.GetProperty("action").GetString(), insert.GetProperty("from").GetInt32(),
                    insert.GetProperty("to").GetInt32(), insert.GetProperty("insert").GetString()));
        }

        Assert.Equal("close", Call("moveKeyJson", state, "Escape").GetProperty("action").GetString());
        Assert.Equal("close", Call("moveKeyJson", state, "Esc").GetProperty("action").GetString());
        Assert.Equal("pass", Call("moveKeyJson", state, " ").GetProperty("action").GetString());
        Assert.Equal("pass", Call("moveKeyJson", state, "a").GetProperty("action").GetString());

        string none = JsonSerializer.Serialize(new
        {
            rows = new[] { new { text = "No matching pages.", name = (string?)null, selectable = false } },
            selected = 0,
            from = 1,
            to = 1,
        });
        Assert.Equal("none", Call("moveKeyJson", none, "Enter").GetProperty("action").GetString());
    }

    [Fact]
    public void MoveAttrs_ListboxMoveTo()
    {
        JsonElement attrs = Call("moveAttrsJson");
        Assert.Equal(
            ("todo-move-picker", "listbox", "Move to"),
            (attrs.GetProperty("class").GetString(), attrs.GetProperty("role").GetString(), attrs.GetProperty("label").GetString()));
    }

    // AC-9: over a document, the picker opens only in the first paragraph of an open local task item, outside code;
    // Enter puts the name with a space in it and "] " over the query, and one undo takes it back.
    [Fact]
    public void Picker_InsertsInOneUndoStep()
    {
        JsonElement result = Call("todoMoveJson", "- LATER Call Bob [=>my p\n", "[=>my p", Targets("Plan", "My Page"), "Enter");

        Assert.Equal("my p", result.GetProperty("range").GetProperty("query").GetString());
        Assert.Equal("- LATER Call Bob [=>My Page] \n", result.GetProperty("markdown").GetString());
        Assert.Equal("- LATER Call Bob [=>my p\n", result.GetProperty("undo").GetString());
    }

    [Theory]
    [InlineData("- DONE Call Bob [=>P\n")]
    [InlineData("- GLATER Call Bob [=>P\n")]
    [InlineData("- Call Bob [=>P\n")]
    [InlineData("Call Bob [=>P\n")]
    [InlineData("- LATER Call Bob `[=>P`\n")]
    [InlineData("```\n- LATER Call Bob [=>P\n```\n")]
    public void Picker_ClosedOutsideOpenLocalTasks(string markdown)
    {
        JsonElement result = Call("todoMoveJson", markdown, "[=>P", Targets("Plan"), null);
        Assert.Equal(JsonValueKind.Null, result.GetProperty("range").ValueKind);
    }

    // AC-2, AC-8: the save's lines leave the text by content (the one nearest its index), each with its line end; a
    // line that is gone already is skipped; malformed moves give null.
    [Fact]
    public void ApplyTodoMovesText_RemovesTheMovedLines()
    {
        string moves = "{\"lines\":[[2,\"- LATER a [=>P]\"],[4,\"- LATER gone [=>P]\"]]}";
        Assert.Equal(
            "# A\n\n  - child\n- LATER a [=>P]\ntyped\n",
            Call2("applyTodoMovesText", "# A\n\n- LATER a [=>P]\n  - child\n- LATER a [=>P]\ntyped\n", moves));
        Assert.Equal("x\r\n", Call2("applyTodoMovesText", "x\r\n- LATER a [=>P]\r\n", moves));
        Assert.Equal("null", bundle.Json("ContextEditor.applyTodoMovesText(\"x\", \"{bad\")"));
        Assert.Equal("null", bundle.Json("ContextEditor.applyTodoMovesText(\"x\", \"{\\\"lines\\\":[[-1,\\\"x\\\"]]}\")"));
    }

    private string Call2(string function, string a, string b) =>
        JsonDocument.Parse(bundle.Json($"ContextEditor.{function}({JsonSerializer.Serialize(a)}, {JsonSerializer.Serialize(b)})"))
            .RootElement.GetString()!;
}
