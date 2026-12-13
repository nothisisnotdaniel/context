namespace Context.Tests;

/// <summary>The command bar's routing and completion rules (job 282, AC-1, AC-6; job 632 AC-10).</summary>
public sealed class CommandBarRouterTests
{
    // AC-1: Context's three words go to Context with the trimmed line, ignoring case.
    [Theory]
    [InlineData("todo today x", "todo today x")]
    [InlineData("  NOTE  hello  ", "NOTE  hello")]
    [InlineData("Capture some text", "Capture some text")]
    [InlineData("todo", "todo")]
    [InlineData("note\tx", "note\tx")]
    public void Route_ContextWords_GoToContext(string line, string expected)
    {
        CommandBarRoute route = CommandBarRouter.Route(line);

        Assert.Equal(CommandBarTarget.Context, route.Target);
        Assert.Equal(expected, route.ContextLine);
        Assert.Empty(route.Error);
    }

    // 632 AC-10: every other line is refused with the unknown text and runs nothing.
    [Theory]
    [InlineData("a")]
    [InlineData("tm a")]
    [InlineData("times status")]
    [InlineData("status")]
    [InlineData("cp 1 x")]
    [InlineData("checkpoint 1234 review")]
    [InlineData("tm todo x")]
    [InlineData("todos x")]
    public void Route_OtherLines_AreRefused(string line)
    {
        CommandBarRoute route = CommandBarRouter.Route(line);

        Assert.Equal(CommandBarTarget.None, route.Target);
        Assert.Equal(CommandBarRouter.UnknownText, route.Error);
        Assert.Equal("Type todo, note or capture.", route.Error);
        Assert.Empty(route.ContextLine);
    }

    // AC-1: an empty line or one that is too long runs nothing.
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void Route_EmptyLines_RunNothing(string? line)
    {
        CommandBarRoute route = CommandBarRouter.Route(line);

        Assert.Equal(CommandBarTarget.None, route.Target);
        Assert.Equal(CommandBarRouter.EmptyText, route.Error);
    }

    [Fact]
    public void Route_OverMaxLength_IsTooLong()
    {
        string atMax = "note " + new string('x', CommandBarRouter.MaxLineLength - 5);
        string over = atMax + "x";

        Assert.Equal(CommandBarTarget.Context, CommandBarRouter.Route("  " + atMax + "  ").Target);
        CommandBarRoute route = CommandBarRouter.Route(over);
        Assert.Equal(CommandBarTarget.None, route.Target);
        Assert.Equal(CommandBarRouter.TooLongText, route.Error);
    }

    // 632 AC-10: the bar knows exactly the three Context commands.
    [Fact]
    public void Commands_AreTodoNoteCapture()
    {
        Assert.Equal(["todo", "note", "capture"], CommandBarRouter.ContextCommands.Select(c => c.Name));
    }

    // AC-6: names while there is no space; an exact name first; only the three Context commands.
    [Theory]
    [InlineData("TO", "todo ")]
    [InlineData("not", "note ")]
    [InlineData("cap", "capture ")]
    [InlineData("todo", "todo ")]
    public void Complete_Names_FirstRow(string line, string first)
    {
        IReadOnlyList<CommandBarSuggestion> rows = CommandBarRouter.Suggest(line);

        Assert.Equal(first, rows[0].Line);
        Assert.Equal(first.TrimEnd(), rows[0].Label);
        Assert.All(rows, r => Assert.Contains(r.Label, new[] { "todo", "note", "capture" }));
    }

    [Fact]
    public void Complete_EveryRow_IsAContextCommand_OnceEach()
    {
        foreach (string line in new[] { "t", "o", "c", "e", "n", "a", "p" })
        {
            IReadOnlyList<CommandBarSuggestion> rows = CommandBarRouter.Suggest(line);
            Assert.All(rows, r => Assert.Contains(r.Label, new[] { "todo", "note", "capture" }));
            Assert.Equal(rows.Count, rows.Select(r => r.Label).Distinct().Count());
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("zzzz")]
    [InlineData("todo ")]
    [InlineData("todo x")]
    [InlineData("tm a")]
    [InlineData("cp ")]
    [InlineData("cp 12")]
    [InlineData("status")]
    public void Complete_NothingToSuggest(string line)
    {
        Assert.Empty(CommandBarRouter.Suggest(line));
    }

    [Fact]
    public void Complete_OverMaxLength_SuggestsNothing()
    {
        Assert.Empty(CommandBarRouter.Suggest(new string('a', CommandBarRouter.MaxLineLength + 1)));
    }
}
