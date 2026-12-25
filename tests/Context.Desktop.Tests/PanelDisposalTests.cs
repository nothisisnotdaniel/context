using System.Reflection;
using Bunit;

namespace Context.Tests;

// 228 AC-2: a tags or links panel that is disposed while a reload waits on the index asks for no render once the load
// returns; the check is counted in StateComponent.SkippedRenders, per component, since Blazor ignores such a render.
public sealed class PanelDisposalTests : IDisposable
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private readonly DesktopFixture data = new();

    public void Dispose() => data.Dispose();

    [Fact]
    public async Task DisposedMidLoad_SkipsTheRenderAfterTheLoad()
    {
        (IRenderedComponent<TagsPanel> tags, IRenderedComponent<LinksPanel> links) = await RenderBoth();
        TagsPanel tagsPanel = tags.Instance;
        LinksPanel linksPanel = links.Instance;
        int tagsCalls = data.State!.TagsCalls;
        int linksCalls = data.State.LinksCalls;
        Task settled;

        using (GateHold.Take(DesktopFixture.IndexGate(data.State)))
        {
            RaiseChanged();
            settled = data.State.ReloadsSettled();

            // The renderer runs both reloads up to their index load before this empty dispatch.
            await tags.InvokeAsync(() => { });
            Assert.Equal(tagsCalls + 1, data.State.TagsCalls);
            Assert.Equal(linksCalls + 1, data.State.LinksCalls);
            Assert.False(settled.IsCompleted);

            await data.Bunit.DisposeComponentsAsync();
            Assert.True(tagsPanel.Disposed);
            Assert.True(linksPanel.Disposed);
        }

        await settled.WaitAsync(Wait);

        Assert.Equal(1, tagsPanel.SkippedRenders);
        Assert.Equal(1, linksPanel.SkippedRenders);
    }

    [Fact]
    public async Task NotDisposed_ReloadRenders_SkipsNothing()
    {
        (IRenderedComponent<TagsPanel> tags, IRenderedComponent<LinksPanel> links) = await RenderBoth();

        await data.State!.Refresh();
        await data.State.ReloadsSettled().WaitAsync(Wait);
        await tags.InvokeAsync(() => { });

        Assert.False(tags.Instance.Disposed);
        Assert.False(links.Instance.Disposed);
        Assert.Equal(0, tags.Instance.SkippedRenders);
        Assert.Equal(0, links.Instance.SkippedRenders);
        Assert.Equal(["Other"], links.FindAll(".link-row .name").Select(n => n.TextContent).ToArray());
    }

    // Both panels with their first rows rendered.
    private async Task<(IRenderedComponent<TagsPanel> Tags, IRenderedComponent<LinksPanel> Links)> RenderBoth()
    {
        data.WriteNote("Plan", "#work [[Other]]\n");
        data.WriteNote("Other", "#work\n");
        await data.RefreshAsync();
        IRenderedComponent<TagsPanel> tags = data.Bunit.Render<TagsPanel>();
        IRenderedComponent<LinksPanel> links = data.Bunit.Render<LinksPanel>(p => p.Add(l => l.Name, "Plan"));
        tags.WaitForAssertion(() => Assert.Equal(["#work"], tags.FindAll(".tag-list button").Select(b => b.TextContent).ToArray()), Wait);
        links.WaitForAssertion(() => Assert.Equal(["Other"], links.FindAll(".link-row .name").Select(n => n.TextContent).ToArray()), Wait);
        return (tags, links);
    }

    private void RaiseChanged() =>
        typeof(DesktopState).GetMethod("RaiseChanged", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(data.State, null);
}
