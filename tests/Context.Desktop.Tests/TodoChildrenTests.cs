using AngleSharp.Dom;
using Bunit;

namespace Context.Tests;

// 675: TodoChildren.Render draws the flat child list as a nested tree.
public sealed class TodoChildrenTests : IDisposable
{
    private readonly BunitContext context = new();

    public void Dispose() => context.Dispose();

    // 675 AC-7: the depths become nesting; an index row that jumps more than one level nests one level only.
    [Fact]
    public void Render_DepthsBecomeNesting_JumpNestsOneLevel()
    {
        IRenderedComponent<Bunit.Rendering.ContainerFragment> cut = context.Render(TodoChildren.Render(
            [new NoteTodoChild(1, "a"), new NoteTodoChild(3, "b"), new NoteTodoChild(2, "c"), new NoteTodoChild(1, "d")]));

        IElement top = cut.Find("ul.todo-children");
        IElement[] roots = top.Children.ToArray();
        Assert.Equal(2, roots.Length);
        Assert.Equal(["b", "c"], roots[0].QuerySelectorAll(":scope > ul.todo-children > li > .todo-child-text").Select(e => e.TextContent));
        Assert.Empty(roots[1].QuerySelectorAll("ul"));
        Assert.Equal(4, cut.FindAll("li.todo-child").Count);
    }

    // 675 AC-7: no children, no list.
    [Fact]
    public void Render_NoChildren_Nothing()
    {
        IRenderedComponent<Bunit.Rendering.ContainerFragment> cut = context.Render(TodoChildren.Render([]));

        Assert.Empty(cut.FindAll("ul"));
    }
}
