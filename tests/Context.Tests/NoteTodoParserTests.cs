namespace Context.Tests;

// 201 AC-1, AC-2: NoteTodoParser finds open "- GLATER text" lines outside fences, with an optional due:yyyy-MM-dd token.
// 329 AC-1, 602 AC-1: the todo keyword is "GLATER"; "- LATER text" is a note checkbox (ParseCheckboxes), never a todo.
public sealed class NoteTodoParserTests
{
    private static string Day(DateOnly? due) =>
        due?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) ?? "-";

    [Theory]
    [InlineData("- GLATER call Anna", "call Anna")]
    [InlineData("* GLATER call Anna", "call Anna")]
    [InlineData("+ GLATER call Anna", "call Anna")]
    [InlineData("    - GLATER call Anna", "call Anna")]
    [InlineData("\t- GLATER call Anna", "call Anna")]
    [InlineData("- GLATER   call    Anna   ", "call Anna")]
    [InlineData("- GLATER call\tAnna", "call Anna")]
    public void Parse_OpenTodoLine_GivesItsText(string line, string text)
    {
        ParsedNoteTodo todo = Assert.Single(NoteTodoParser.Parse(line));

        Assert.Equal(1, todo.Line);
        Assert.Equal(text, todo.Text);
        Assert.Equal(line, todo.Raw);
        Assert.Null(todo.Due);
    }

    [Theory]
    [InlineData("- GDONE done")]
    [InlineData("- { } old box")]
    [InlineData("- LATER x")]
    [InlineData("- DONE x")]
    [InlineData("- glater x")]
    [InlineData("* LATER call Anna due:2026-11-20")]
    [InlineData("- [] call")]
    [InlineData("- GLATERx call")]
    [InlineData("- GLATER")]
    [InlineData("- GLATER ")]
    [InlineData("- GLATER      ")]
    [InlineData("- GLATER due:2026-11-20")]
    [InlineData("- GLATER  due:2026-11-20  ")]
    [InlineData("1. GLATER call")]
    [InlineData("-  GLATER call")]
    [InlineData("-\tGLATER call")]
    [InlineData("- GLATER\tcall")]
    [InlineData("-GLATER call")]
    [InlineData("> - GLATER call")]
    [InlineData("call - GLATER Anna")]
    [InlineData("")]
    public void Parse_NotAnOpenTodo_GivesNothing(string line)
    {
        Assert.Empty(NoteTodoParser.Parse(line));
    }

    [Fact]
    public void Parse_LinesInAFence_GiveNothing_AndLinesAreNumberedFromOne()
    {
        string markdown = "# Plan\n```\n- GLATER in fence\n```\n- GLATER after\n  ```cs\n- GLATER second fence\n";

        ParsedNoteTodo todo = Assert.Single(NoteTodoParser.Parse(markdown));

        Assert.Equal(5, todo.Line);
        Assert.Equal("after", todo.Text);
    }

    [Fact]
    public void Parse_CrlfInput_RawHasNoLineEnd()
    {
        IReadOnlyList<ParsedNoteTodo> todos = NoteTodoParser.Parse("intro\r\n- GLATER one\r\n- GDONE two\r\n- GLATER three\r\n");

        Assert.Equal([(2, "one", "- GLATER one"), (4, "three", "- GLATER three")], todos.Select(t => (t.Line, t.Text, t.Raw)));
    }

    [Theory]
    [InlineData("- GLATER call Anna due:2026-11-20", "call Anna", "2026-11-20")]
    [InlineData("- GLATER due:2026-11-20 call Anna", "call Anna", "2026-11-20")]
    [InlineData("- GLATER call due:2026-11-20 Anna", "call Anna", "2026-11-20")]
    [InlineData("- GLATER call due:2026-11-20 due:2026-12-01", "call due:2026-12-01", "2026-11-20")]
    [InlineData("- GLATER call due:2026-13-01 due:2026-12-01", "call due:2026-13-01", "2026-12-01")]
    [InlineData("- GLATER a `x` due:2026-02-28", "a `x`", "2026-02-28")]
    [InlineData("- GLATER call due:2026-13-01", "call due:2026-13-01", "-")]
    [InlineData("- GLATER call due:2026-02-30", "call due:2026-02-30", "-")]
    [InlineData("- GLATER call due:tomorrow", "call due:tomorrow", "-")]
    [InlineData("- GLATER call Due:2026-11-20", "call Due:2026-11-20", "-")]
    [InlineData("- GLATER call due:26-11-20", "call due:26-11-20", "-")]
    [InlineData("- GLATER call due:2026-11-20x", "call due:2026-11-20x", "-")]
    [InlineData("- GLATER call xdue:2026-11-20", "call xdue:2026-11-20", "-")]
    [InlineData("- GLATER call due:２026-11-20", "call due:２026-11-20", "-")]
    [InlineData("- GLATER see `due:2026-11-20` later", "see `due:2026-11-20` later", "-")]
    [InlineData("- GLATER see ` due:2026-11-20 ` later", "see ` due:2026-11-20 ` later", "-")]
    public void Parse_DueToken(string line, string text, string due)
    {
        ParsedNoteTodo todo = Assert.Single(NoteTodoParser.Parse(line));

        Assert.Equal(text, todo.Text);
        Assert.Equal(due, Day(todo.Due));
        Assert.Equal(line, todo.Raw);
    }

    [Fact]
    public void Parse_LongText_IsCutTo1000()
    {
        string line = "- GLATER " + new string('a', 1200);

        ParsedNoteTodo todo = Assert.Single(NoteTodoParser.Parse(line));

        Assert.Equal(NoteTodoParser.MaxTextLength, todo.Text.Length);
        Assert.Equal(line, todo.Raw);
    }

    [Fact]
    public void Parse_LongText_NeverSplitsASurrogatePair()
    {
        string line = "- GLATER " + new string('a', 999) + "\U0001F600" + "tail";

        ParsedNoteTodo todo = Assert.Single(NoteTodoParser.Parse(line));

        Assert.Equal(new string('a', 999), todo.Text);
    }

    [Fact]
    public void Parse_LongText_KeepsAWholePairAtTheEnd()
    {
        string line = "- GLATER " + new string('a', 998) + "\U0001F600" + "tail";

        ParsedNoteTodo todo = Assert.Single(NoteTodoParser.Parse(line));

        Assert.Equal(new string('a', 998) + "\U0001F600", todo.Text);
    }

    [Fact]
    public void ToString_IsTheTypeNameOnly()
    {
        ParsedNoteTodo todo = Assert.Single(NoteTodoParser.Parse("- GLATER secret"));

        Assert.Equal(nameof(ParsedNoteTodo), todo.ToString());
        Assert.Equal(nameof(NoteTodo), new NoteTodo("Plan", 1, "secret", null, "- GLATER secret").ToString());
        Assert.Equal(nameof(TodoEntry), new TodoEntry(new NoteTodo("Plan", 1, "secret", null, "- GLATER secret")).ToString());
    }

    // 253 AC-2: a topic line is no note todo (nor a checkbox); an ordinary todo mentioning the person still is.
    // 329, 602: a topic is written with "LATER", so "- GLATER next: @[X] t" is a todo.
    [Fact]
    public void Parse_TopicLine_IsNoTodo()
    {
        Assert.Empty(NoteTodoParser.Parse("- LATER next: @[Ann Lee] budget"));
        Assert.Empty(NoteTodoParser.ParseCheckboxes("- LATER next: @[Ann Lee] budget"));
        Assert.Empty(NoteTodoParser.ParseCheckboxes("  * LATER NEXT:@[Ann Lee] budget"));
        Assert.Equal("next: @[Ann Lee] budget", Assert.Single(NoteTodoParser.Parse("- GLATER next: @[Ann Lee] budget")).Text);

        ParsedNoteTodo todo = Assert.Single(NoteTodoParser.Parse("- GLATER call @[Ann Lee]"));
        Assert.Equal("call @[Ann Lee]", todo.Text);

        // Not a topic (no text after the mention), so it stays a todo.
        Assert.Single(NoteTodoParser.Parse("- GLATER next: @[Ann Lee]"));
    }

    // 329 AC-1: the "GLATER" todo keeps the due rule; a "LATER" line on its own is a checkbox, with the same shape rules.
    [Fact]
    public void Parse_BothKinds_TodoOnlyBraces()
    {
        string markdown = "- LATER a\n- GLATER call Anna due:2026-11-20\n```\n- GLATER in fence\n```\n1. GLATER x\n";

        ParsedNoteTodo todo = Assert.Single(NoteTodoParser.Parse(markdown));
        Assert.Equal((2, "call Anna", "2026-11-20"), (todo.Line, todo.Text, Day(todo.Due)));
        ParsedNoteTodo box = Assert.Single(NoteTodoParser.ParseCheckboxes(markdown));
        Assert.Equal((1, "a", "- LATER a"), (box.Line, box.Text, box.Raw));
        Assert.Empty(NoteTodoParser.ParseCheckboxes("- DONE a\n- LATERx a\n- LATER \n- GLATER b\n"));
    }

    // 330 AC-1: a "[>]" line (-, * or +, indented or not) is read by ParseCarried only; never in a fence, never a todo
    // or a checkbox.
    [Theory]
    [InlineData("- [>] carry me", "carry me")]
    [InlineData("* [>] carry me", "carry me")]
    [InlineData("+ [>] carry me", "carry me")]
    [InlineData("  \t- [>] carry me", "carry me")]
    public void ParseCarried_CarryLine_OnlyThere(string line, string text)
    {
        string markdown = "# N\n" + line + "\n";

        ParsedNoteTodo carried = Assert.Single(NoteTodoParser.ParseCarried(markdown));
        Assert.Equal((2, text, line), (carried.Line, carried.Text, carried.Raw));
        Assert.Empty(NoteTodoParser.Parse(markdown));
        Assert.Empty(NoteTodoParser.ParseCheckboxes(markdown));
        Assert.Equal("[>]", NoteTodoParser.CarryBox);
    }

    // 330 AC-1: no carried line inside a fence, without text, or with another box.
    [Theory]
    [InlineData("```\n- [>] fenced\n```\n")]
    [InlineData("- [>] \n")]
    [InlineData("- [>]\n")]
    [InlineData("- [>]x a\n")]
    [InlineData("-[>] a\n")]
    [InlineData("- LATER a\n- GLATER b\n- DONE c\n")]
    [InlineData("1. [>] numbered\n")]
    public void ParseCarried_NotACarryLine_None(string markdown)
    {
        Assert.Empty(NoteTodoParser.ParseCarried(markdown));
    }

    // 578 AC-7, 602 AC-2: ParseDone finds "GDONE" todo lines (due token removed), not an open todo, a fenced line or a
    // ticked checkbox; Parse and ParseCheckboxes give the same as before on the same text.
    [Fact]
    public void ParseDone_DoneTodoLines_Only()
    {
        string markdown = "- GDONE a\n* GDONE b due:2026-12-01\n- GLATER c\n```\n- GDONE fenced\n```\n- DONE d\n- LATER e\n";

        IReadOnlyList<ParsedNoteTodo> done = NoteTodoParser.ParseDone(markdown);

        Assert.Equal([(1, "a", "- GDONE a"), (2, "b", "* GDONE b due:2026-12-01")], done.Select(t => (t.Line, t.Text, t.Raw)));
        Assert.Equal(new DateOnly(2026, 12, 1), done[1].Due);
        Assert.Equal([(3, "c")], NoteTodoParser.Parse(markdown).Select(t => (t.Line, t.Text)));
        Assert.Equal([(8, "e")], NoteTodoParser.ParseCheckboxes(markdown).Select(t => (t.Line, t.Text)));
    }

    // 578 AC-7: lines that are no done todo.
    [Theory]
    [InlineData("- GDONE")]
    [InlineData("- GDONE ")]
    [InlineData("- GDONE due:2026-12-01")]
    [InlineData("- {y} a")]
    [InlineData("-GDONE a")]
    [InlineData("- GDONEa")]
    [InlineData("1. GDONE a")]
    [InlineData("- DONE a")]
    public void ParseDone_NotADoneTodo_GivesNothing(string line)
    {
        Assert.Empty(NoteTodoParser.ParseDone(line));
    }

    // PR #33 nit (round-1 review-code 2): the one-, two- and many-marker forms of MarkerStart find the same marker.
    [Theory]
    [InlineData("- LATER a", 2, 5)]
    [InlineData("\t  * NOW a", 5, 3)]
    [InlineData("+ NOW a", 2, 3)]
    [InlineData("- LATERa", -1, 0)]
    [InlineData("- DONE a", -1, 0)]
    [InlineData("-LATER a", -1, 0)]
    [InlineData("- LATER", -1, 0)]
    public void MarkerStart_EveryForm_SameResult(string line, int at, int length)
    {
        Assert.Equal(at, NoteTodoParser.MarkerStart(line, out int two, NoteTodoParser.Later, NoteTodoParser.Now));
        Assert.Equal(length, two);
        Assert.Equal(at, NoteTodoParser.MarkerStart(line, out int many, [NoteTodoParser.Later, NoteTodoParser.Now]));
        Assert.Equal(length, many);
        string marker = line.Contains("NOW", StringComparison.Ordinal) ? NoteTodoParser.Now : NoteTodoParser.Later;
        int one = NoteTodoParser.MarkerStart(line, out int oneLength, marker);
        Assert.Equal(at, one);
        Assert.Equal(length, oneLength);
    }

    // 675: a todo's children as "depth:text", in order.
    private static string[] Kids(ParsedNoteTodo todo) =>
        todo.Children.Select(c => c.Depth + ":" + c.Text).ToArray();

    // 675 AC-1: nested bullets under a todo are its children with their depth; a bullet at the todo's indent is not.
    [Fact]
    public void Parse_NestedBullets_AreChildrenWithDepth()
    {
        ParsedNoteTodo todo = Assert.Single(NoteTodoParser.Parse("- GLATER a\n  - b\n    - c\n  - d\n- e"));

        Assert.Equal("a", todo.Text);
        Assert.Equal(["1:b", "2:c", "1:d"], Kids(todo));
    }

    // 675 AC-1: CRLF line ends give the same children.
    [Fact]
    public void Parse_NestedBullets_Crlf_SameChildren()
    {
        ParsedNoteTodo todo = Assert.Single(NoteTodoParser.Parse("- GLATER a\r\n  - b\r\n    - c\r\n  - d\r\n- e\r\n"));

        Assert.Equal(["1:b", "2:c", "1:d"], Kids(todo));
    }

    // 675 AC-2: a tab counts as an indent.
    [Fact]
    public void Parse_TabIndent_GivesChild()
    {
        ParsedNoteTodo todo = Assert.Single(NoteTodoParser.Parse("\t- GNOW a\n\t\t- b"));

        Assert.True(todo.Now);
        Assert.Equal(["1:b"], Kids(todo));
    }

    // 675 AC-2: a blank line inside the block doesn't end it; an indented line that is no bullet is skipped.
    [Fact]
    public void Parse_BlankAndPlainLines_InsideBlock()
    {
        ParsedNoteTodo todo = Assert.Single(NoteTodoParser.Parse("- GLATER a\n  - b\n\n   \n  just text\n  - c\n"));

        Assert.Equal(["1:b", "1:c"], Kids(todo));
    }

    // 675 AC-2: a non-blank line at the todo's indent or less ends the block, also when it is no bullet.
    [Theory]
    [InlineData("  - GLATER a\n    - b\n  text\n    - c")]
    [InlineData("  - GLATER a\n    - b\nheading\n    - c")]
    [InlineData("  - GLATER a\n    - b\n  - next\n    - c")]
    public void Parse_LineAtTodoIndent_EndsBlock(string markdown)
    {
        ParsedNoteTodo todo = Assert.Single(NoteTodoParser.Parse(markdown));

        Assert.Equal(["1:b"], Kids(todo));
    }

    // 675 AC-2: a fence line ends the block, and lines inside a fence are never children.
    [Fact]
    public void Parse_Fence_EndsBlock_FencedLinesNoChildren()
    {
        ParsedNoteTodo todo = Assert.Single(NoteTodoParser.Parse("- GLATER a\n  - b\n  ```\n  - fenced\n  ```\n  - after"));

        Assert.Equal(["1:b"], Kids(todo));
    }

    // 675 AC-3: a nested todo is a child of the outer todo (keyword kept) and also a todo of its own.
    [Fact]
    public void Parse_NestedTodo_IsChildAndOwnTodo()
    {
        IReadOnlyList<ParsedNoteTodo> todos = NoteTodoParser.Parse("- GLATER a\n  - GLATER x\n    - y");

        Assert.Equal(2, todos.Count);
        Assert.Equal(["1:GLATER x", "2:y"], Kids(todos[0]));
        Assert.Equal("x", todos[1].Text);
        Assert.Equal(["1:y"], Kids(todos[1]));
    }

    // 675 AC-3: the other parses never carry children.
    [Fact]
    public void ParseOthers_HaveNoChildren()
    {
        Assert.Empty(Assert.Single(NoteTodoParser.ParseCheckboxes("- LATER a\n  - b")).Children);
        Assert.Empty(Assert.Single(NoteTodoParser.ParseCarried("- [>] a\n  - b")).Children);
        Assert.Empty(Assert.Single(NoteTodoParser.ParseDone("- GDONE a\n  - b")).Children);
        Assert.Empty(NoteTodoParser.ParseLine(1, "- GLATER a")!.Children);
    }

    // 675 AC-4: at most 50 children, the first ones kept.
    [Fact]
    public void Parse_ManyChildren_KeepsFirst50()
    {
        string markdown = "- GLATER a\n" + string.Concat(Enumerable.Range(1, 60).Select(n => "  - c" + n + "\n"));

        ParsedNoteTodo todo = Assert.Single(NoteTodoParser.Parse(markdown));

        Assert.Equal(NoteTodoParser.MaxChildren, todo.Children.Count);
        Assert.Equal(50, NoteTodoParser.MaxChildren);
        Assert.Equal("c1", todo.Children[0].Text);
        Assert.Equal("c50", todo.Children[49].Text);
    }

    // 675 AC-4: depth is capped at 6.
    [Fact]
    public void Parse_DeepNesting_CapsDepthAt6()
    {
        string markdown = "- GLATER a\n" + string.Concat(Enumerable.Range(1, 8).Select(n => new string(' ', 2 * n) + "- d" + n + "\n"));

        ParsedNoteTodo todo = Assert.Single(NoteTodoParser.Parse(markdown));

        Assert.Equal(["1:d1", "2:d2", "3:d3", "4:d4", "5:d5", "6:d6", "6:d7", "6:d8"], Kids(todo));
    }

    // 675 AC-4: a long child text is cut to 1000 characters; an empty bullet is no child.
    [Fact]
    public void Parse_LongAndEmptyChildren()
    {
        string markdown = "- GLATER a\n  - \n  -\n  - " + new string('x', 1500) + "\n  -    \n";

        ParsedNoteTodo todo = Assert.Single(NoteTodoParser.Parse(markdown));

        NoteTodoChild child = Assert.Single(todo.Children);
        Assert.Equal(1, child.Depth);
        Assert.Equal(NoteTodoParser.MaxTextLength, child.Text.Length);
    }

    // 675: the child text is collapsed and a child formats as its type name only.
    [Fact]
    public void Parse_ChildText_CollapsedAndHidden()
    {
        ParsedNoteTodo todo = Assert.Single(NoteTodoParser.Parse("- GLATER a\n  *   spaced    out  "));

        NoteTodoChild child = Assert.Single(todo.Children);
        Assert.Equal("spaced out", child.Text);
        Assert.Equal(nameof(NoteTodoChild), child.ToString());
    }

    // 675 AC-6: parsed todos compare their children element by element.
    [Fact]
    public void ParsedNoteTodo_Equality_ComparesChildren()
    {
        ParsedNoteTodo first = Assert.Single(NoteTodoParser.Parse("- GLATER a\n  - b"));
        ParsedNoteTodo second = Assert.Single(NoteTodoParser.Parse("- GLATER a\n  - b"));
        ParsedNoteTodo other = Assert.Single(NoteTodoParser.Parse("- GLATER a\n  - c"));

        Assert.Equal(first, second);
        Assert.Equal(first.GetHashCode(), second.GetHashCode());
        Assert.NotEqual(first, other);
    }

    // 1122 AC-9: an escaped backtick before a code span hides neither the todo nor its date.
    [Fact]
    public void Parse_DueAfterEscapedBacktick_KeepsDate()
    {
        ParsedNoteTodo todo = Assert.Single(NoteTodoParser.Parse("- GLATER press \\` due:2026-11-20 then `x`"));

        Assert.Equal(new DateOnly(2026, 11, 20), todo.Due);
    }
}
