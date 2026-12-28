using AngleSharp.Dom;

namespace Context.Tests;

// 675: the checks every list that shows a note todo's sub-bullets shares.
internal static class TodoChildrenAssert
{
    /// <summary>The note text of AC-1: a todo "a" with children b (c under it) and d, then a plain bullet e.</summary>
    public const string Note = "- GLATER a\n  - b\n    - c\n  - d\n- e\n";

    /// <summary>
    /// Asserts that <paramref name="row"/> holds AC-1's tree: one top-level <c>ul.todo-children</c> with two
    /// <c>li.todo-child</c> (b, d), b holding a nested list with c; each text in its title; e is no child.
    /// </summary>
    public static void Tree(IElement row)
    {
        IElement top = Assert.Single(row.Children, c => c.ClassList.Contains("todo-children"));
        Assert.Equal("UL", top.TagName);
        IElement[] items = top.Children.Where(c => c.ClassList.Contains("todo-child")).ToArray();
        Assert.Equal(["b", "d"], items.Select(Own).ToArray());
        Assert.All(items, i => Assert.Equal("LI", i.TagName));
        IElement nested = Assert.Single(items[0].Children, c => c.ClassList.Contains("todo-children"));
        Assert.Equal(["c"], nested.Children.Select(Own).ToArray());
        Assert.Empty(items[1].QuerySelectorAll("ul.todo-children"));
        Assert.Equal(3, row.QuerySelectorAll("li.todo-child").Length);
        Assert.All(row.QuerySelectorAll(".todo-child-text"), t => Assert.Equal(t.TextContent, t.GetAttribute("title")));
        Assert.Empty(row.QuerySelectorAll(".todo-line ul.todo-children"));
        Assert.DoesNotContain("e", row.QuerySelectorAll(".todo-child-text").Select(t => t.TextContent));
    }

    // The child's own text, without its nested children.
    private static string Own(IElement item) => item.QuerySelector(".todo-child-text")!.TextContent;
}
