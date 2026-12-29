using System.Text.Json;

namespace Context.Tests;

/// <summary>
/// Job 1102: a suggested todo added right below a line of a note, on the bundled editor.js in Jint (no browser, no DOM).
/// Every text is checked whole: before the add, after it, undone and redone.
/// </summary>
public sealed class TodoLineBundleTests : IClassFixture<EditorBundle>
{
    private const string Todo = "- GLATER x due:2027-01-15";
    private const string Head = "# Plan\n\n";

    private readonly EditorBundle bundle;

    public TodoLineBundleTests(EditorBundle bundle)
    {
        this.bundle = bundle;
    }

    // AC-2, AC-7, AC-8: one note per place; T stands for the added line.
    [Theory]
    // Below a paragraph or a heading: a bullet of its own, or the first item of a bulleted list that follows.
    [InlineData("a\n", 3, "a\n\nT\n")]
    [InlineData("a\n\nb", 3, "a\n\nT\n\nb")]
    [InlineData("a\n\nb", 5, "a\n\nb\n\nT")]
    [InlineData("## H\n\nb\n", 3, "## H\n\nT\n\nb\n")]
    [InlineData("a\n\n- p\n- q\n", 3, "a\n\nT\n- p\n- q\n")]
    [InlineData("a\n\n- p\n\n- q\n", 3, "a\n\nT\n\n- p\n\n- q\n")]
    [InlineData("a\n\n1. p\n2. q\n", 3, "a\n\nT\n\n1. p\n2. q\n")]
    [InlineData("a\n\n---\n\nb\n", 3, "a\n\nT\n\n---\n\nb\n")]
    // Below a list item: its first child, above the ones it has.
    [InlineData("- p\n- q\n", 3, "- p\n  T\n- q\n")]
    [InlineData("- p\n  - c\n- q\n", 3, "- p\n  T\n  - c\n- q\n")]
    [InlineData("- p\n  - c\n- q\n", 4, "- p\n  - c\n    T\n- q\n")]
    [InlineData("- p\n  1. c\n- q\n", 3, "- p\n  T\n  1. c\n- q\n")]
    [InlineData("- p\n\n- q\n", 3, "- p\n\n  T\n\n- q\n")]
    [InlineData("1. p\n2. q\n", 4, "1. p\n2. q\n   T\n")]
    [InlineData("- ## Meeting\n  - k\n- q\n", 3, "- ## Meeting\n  T\n  - k\n- q\n")]
    [InlineData("- p\n\n  more\n\n  last\n", 5, "- p\n\n  more\n\n  T\n\n  last\n")]
    [InlineData("- DONE p\n- q\n", 3, "- DONE p\n  T\n- q\n")]
    // Among lines that are the same todo already.
    [InlineData("a\n\n" + Todo + "\n" + Todo + "\n", 3, "a\n\nT\nT\nT\n")]
    [InlineData(Todo + "\n" + Todo + "\n" + Todo + "\n", 4, "T\nT\n  T\nT\n")]
    // A paragraph with more lines is split; a tight list stays tight.
    [InlineData("a\nb\nc\n", 3, "a\n\nT\n\nb\nc\n")]
    [InlineData("a\nb\nc\n", 4, "a\nb\n\nT\n\nc\n")]
    [InlineData("a\nb\nc\n", 5, "a\nb\nc\n\nT\n")]
    [InlineData("- one\n- alpha\n  beta\n- two\n", 4, "- one\n- alpha\n  T\n\n  beta\n- two\n")]
    [InlineData("a\\\nb\n", 3, "a\\\n\nT\n\nb\n")]
    [InlineData("a #t **b** [[N]]\nc **d** @[E]\n", 3, "a #t **b** [[N]]\n\nT\n\nc **d** @[E]\n")]
    // Formatting or a link over the line break keeps every character.
    [InlineData("a **b\nc** d\n", 3, "a **b\n\nT\n\nc** d\n")]
    [InlineData("- a [b\n  c](http://x) d\n- q\n", 3, "- a [b\n  T\n\n  c](http://x) d\n- q\n")]
    // Below the whole table, code block, link definition or quote.
    [InlineData("| a | b |\n| - | - |\n| c | d |\n\nz\n", 3, "| a | b |\n| - | - |\n| c | d |\n\nT\n\nz\n")]
    [InlineData("- | a | b |\n  | - | - |\n  | c | d |\n- q\n", 5, "- | a | b |\n  | - | - |\n  | c | d |\n  T\n- q\n")]
    [InlineData("```js\nfoo\nbar\n```\n\nz\n", 4, "```js\nfoo\nbar\n```\n\nT\n\nz\n")]
    [InlineData("[a]: http://x\n[b]: http://y\nz\n", 3, "[a]: http://x\nT\n\n[b]: http://y\nz\n")]
    [InlineData("[a]: http://x\n[b]: http://y\nz\n", 5, "[a]: http://x\n[b]: http://y\nz\n\nT\n")]
    [InlineData("> a\n> b\n>\n> - c\n>   - d\n\nz\n", 3, "> a\n> b\n>\n> - c\n>   - d\n\nT\n\nz\n")]
    [InlineData("> a\n> b\n>\n> - c\n>   - d\n\nz\n", 7, "> a\n> b\n>\n> - c\n>   - d\n\nT\n\nz\n")]
    [InlineData("- p\n\n  > a\n  > b\n\n- q\n", 5, "- p\n\n  > a\n  > b\n\n  T\n\n- q\n")]
    // The title line and the attribute lines: the first thing in the body.
    [InlineData("z\n", 1, "T\n\nz\n")]
    [InlineData("- z\n", 1, "T\n- z\n")]
    [InlineData("", 1, "T\n")]
    [InlineData("key:: v\nkind:: w\n\nz\n", 4, "key:: v\nkind:: w\n\nT\n\nz\n")]
    [InlineData("key:: v\nz\n", 3, "key:: v\nT\n\nz\n")]
    [InlineData("key:: v", 3, "key:: v\n\nT\n")]
    public void Prose_RightBelowTheLine_OneUndo(string body, int line, string after)
    {
        Added added = Add(Head + body, outline: false, line);

        Assert.False(added.Outline);
        AssertAdded(Head + body, Head + after, added);
    }

    // AC-7, AC-8: the same in an outline note, which stays one, also when it is opened again.
    [Theory]
    [InlineData("- a\n- b\n", 1, "- a\n  T\n- b\n")]
    [InlineData("- a\n  - c\n- b\n", 1, "- a\n  T\n  - c\n- b\n")]
    [InlineData("- a\n  - c\n- b\n", 2, "- a\n  - c\n    T\n- b\n")]
    [InlineData("- ## Meeting\n  - k\n", 1, "- ## Meeting\n  T\n  - k\n")]
    [InlineData("- a\n\n- b\n  c\n", 3, "- a\n\n- b\n\n  T\n\n  c\n")]
    [InlineData("- a\n- > b\n- c\n", 2, "- a\n- > b\n  T\n- c\n")]
    [InlineData("# Plan\n\n- a\n", 1, "# Plan\n\nT\n- a\n")]
    [InlineData("# Plan\n\n", 1, "# Plan\n\nT\n")]
    [InlineData("key:: v\n\n- a\n", 1, "key:: v\n\nT\n- a\n")]
    public void Outline_RightBelowTheLine_StaysOutline(string note, int line, string after)
    {
        Added added = Add(note, outline: true, line);

        Assert.True(added.Outline);
        AssertAdded(note, after, added);
        Assert.Equal("true", bundle.Json($"ContextEditor.isOutlineBody({JsonSerializer.Serialize(added.Markdown)}, 'Plan')"));
    }

    // AC-7, AC-8: a tight list with a wrapped item in an outline note gets the same text as in a prose note.
    [Fact]
    public void Outline_WrappedItem_ListStaysTight()
    {
        const string Note = "- one\n- alpha\n  beta\n- two\n";

        Added added = Add(Note, outline: true, 2);

        Assert.True(added.Outline);
        AssertAdded(Note, "- one\n- alpha\n  T\n\n  beta\n- two\n", added);
    }

    // AC-8: what was typed before the add stays when it is undone, and the text before is the one the editor would save.
    [Fact]
    public void AfterTyping_OnlyTheAddIsUndone()
    {
        Added added = Json(Head + "* a\n* b\n", outline: false, typed: "x", (3, Todo));

        Assert.Equal(Head + "- a\n- bx\n", added.Typed);
        Assert.Equal(Head + "- a\n  " + Todo + "\n- bx\n", added.Markdown);
        Assert.Equal(added.Typed, added.Undone);
        Assert.Equal(added.Markdown, added.Again);
    }

    // AC-8, AC-9: two todos from one line: the later one on top, and one undo takes only that one out.
    [Theory]
    [InlineData("a\nb\n", false, "a\n\nU\nT\n\nb\n", "a\n\nT\n\nb\n")]
    [InlineData("- a\n  - c\n", true, "- a\n  U\n  T\n  - c\n", "- a\n  T\n  - c\n")]
    public void TwoFromOneLine_UndoTakesTheSecond(string note, bool outline, string both, string first)
    {
        const string Box = "- LATER y";
        Added added = Json(note, outline, string.Empty, (1, Todo), (1, Box));

        string Full(string text) => text.Replace("T", Todo, StringComparison.Ordinal).Replace("U", Box, StringComparison.Ordinal);
        Assert.Equal([true, true], added.Done);
        Assert.Equal(Full(both), added.Markdown);
        Assert.Equal(Full(first), added.Undone);
        Assert.Equal(added.Markdown, added.Again);
    }

    // AC-6, AC-11: the text goes in as it was written, and Markdown in it opens nothing of its own.
    [Theory]
    [InlineData("- LATER __x__ **b** #tag #[two words] [[Note]] @[Anna B] [l](http://x \"t\")")]
    [InlineData("- LATER a  b")]
    [InlineData("- LATER [a]: http://x")]
    [InlineData("- LATER - y")]
    [InlineData("- LATER # h")]
    [InlineData("- LATER ```")]
    [InlineData("- LATER x\\")]
    [InlineData("- GLATER `a due:2027-01-15")]
    [InlineData("- LATER <b>x</b> &amp; \\*")]
    [InlineData("- LATER GLATER x")]
    public void Text_AsWritten(string todo)
    {
        Added added = Json(Head + "a\n\nb\n", outline: false, string.Empty, (3, todo));

        Assert.Equal(Head + "a\n\n" + todo + "\n\nb\n", added.Markdown);
        Assert.Equal(added.Typed, added.Undone);
    }

    // AC-3, AC-8: a line that isn't there or is blank, or a text that is no such todo line, changes nothing.
    [Theory]
    [InlineData(99, Todo)]
    [InlineData(4, Todo)]
    [InlineData(0, Todo)]
    [InlineData(-1, Todo)]
    [InlineData(3, "x")]
    [InlineData(3, "- x")]
    [InlineData(3, "- LATER ")]
    [InlineData(3, "- LATER x\n- y")]
    public void NoSuchLineOrTodo_NothingChanges(int line, string todo)
    {
        Added added = Json(Head + "a\n\nb\n", outline: false, string.Empty, (line, todo));

        Assert.Equal([false], added.Done);
        Assert.Equal(added.Typed, added.Markdown);
    }

    // The page's own function does nothing without an editor on the element.
    [Fact]
    public void WithoutAnEditor_False() =>
        Assert.Equal("false", bundle.Json("ContextEditor.addTodoLine({}, 'a', 1, '- LATER x')"));

    private static void AssertAdded(string before, string after, Added added)
    {
        Assert.Equal([true], added.Done);
        Assert.Equal(before, added.Typed);
        Assert.Equal(after.Replace("T", Todo, StringComparison.Ordinal), added.Markdown);
        Assert.Equal(before, added.Undone);
        Assert.Equal(added.Markdown, added.Again);
    }

    private Added Add(string note, bool outline, int line) => Json(note, outline, string.Empty, (line, Todo));

    private Added Json(string note, bool outline, string typed, params (int Line, string Todo)[] adds)
    {
        string list = JsonSerializer.Serialize(adds.Select(a => new object[] { a.Line, a.Todo }));
        string call = $"ContextEditor.addedTodoLinesJson({JsonSerializer.Serialize(note)}, 'Plan', "
            + $"{(outline ? "true" : "false")}, {JsonSerializer.Serialize(typed)}, {JsonSerializer.Serialize(list)})";
        using JsonDocument json = JsonDocument.Parse(JsonSerializer.Deserialize<string>(bundle.Json(call))!);
        JsonElement root = json.RootElement;
        string Of(string name) => root.GetProperty(name).GetString()!;
        return new Added(
            root.GetProperty("outline").GetBoolean(),
            root.GetProperty("added").EnumerateArray().Select(a => a.GetBoolean()).ToList(),
            Of("typed"),
            Of("markdown"),
            Of("undone"),
            Of("again"));
    }

    private sealed record Added(bool Outline, IReadOnlyList<bool> Done, string Typed, string Markdown, string Undone, string Again);
}
