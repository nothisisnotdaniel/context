using Bunit;

namespace Context.Tests;

// 583: Main and the window's own title bar (FakeTitleBar): one ContextTitleBar.start after the first render with the
// bar's inset, each reported layout turned into a caption plan and applied, an equal plan not applied again, and
// nothing at all for an inactive title bar. Reports are raised as titlebar.js would, through OnTitleBar.
public sealed class TitleBarMainTests : IDisposable
{
    // Main starts the title bar after its first-render loads; every wait passes this bounded timeout.
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private const string Start = "ContextTitleBar.start";

    // A 36px bar from x 48 to 700 (the right column fills the rest) with one button hole, in a 1000 CSS px wide window
    // at 100%, with readable colours.
    private const string Report =
        "{\"bar\":{\"x\":48,\"y\":8,\"width\":652,\"height\":36},"
        + "\"holes\":[{\"x\":400,\"y\":12,\"width\":30,\"height\":28}],"
        + "\"viewportWidth\":1000,\"devicePixelRatio\":1,"
        + "\"background\":\"rgb(13, 13, 15)\",\"text\":\"rgb(229, 229, 231)\"}";

    private readonly DesktopFixture data = new();
    private readonly SemaphoreSlim started = new SemaphoreSlim(0);

    public TitleBarMainTests()
    {
        data.Bunit.JSInterop.SetupVoid(Start, _ =>
        {
            started.Release();
            return true;
        }).SetVoidResult();
    }

    public void Dispose()
    {
        data.Dispose();
        started.Dispose();
    }

    // Renders Main and waits until every load the page starts by itself has rendered.
    private async Task<IRenderedComponent<Main>> RenderSettledAsync()
    {
        data.WriteNote("Plan", "# Plan\n");
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        Assert.True(await data.SidebarsSet.WaitAsync(Wait));
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup, StringComparison.Ordinal), Wait);
        await data.State!.ReloadsSettled().WaitAsync(Wait);
        await cut.InvokeAsync(() => { });
        return cut;
    }

    private static Task ReportAsync(IRenderedComponent<Main> cut, string json) =>
        cut.InvokeAsync(() => cut.Instance.ThemeInterop.OnTitleBar(json));

    // 583 AC-5: an active title bar is started once, with its inset and caption height, and a report reaches Apply as
    // the computed plan: the bar minus its button, and the frame strip right of the bar above the right column.
    [Fact]
    public async Task Active_StartsOnce_WithInset_AndAppliesThePlan()
    {
        data.TitleBar.Active = true;
        data.TitleBar.RightInset = 138;
        data.TitleBar.CaptionHeight = 48;

        IRenderedComponent<Main> cut = await RenderSettledAsync();
        Assert.True(await started.WaitAsync(Wait));

        List<JSRuntimeInvocation> starts = data.JsCalls(Start);
        Assert.Single(starts);
        Assert.Equal(138d, starts[0].Arguments[0]);
        Assert.Equal(48d, starts[0].Arguments[1]);
        Assert.NotNull(starts[0].Arguments[2]);

        await ReportAsync(cut, Report);
        Assert.True(await data.TitleBar.Applied.WaitAsync(Wait));

        CaptionPlan expected = CaptionLayout.Plan(TitleBarLayout.TryParse(Report)!, 138, 48);
        CaptionPlan applied = Assert.Single(data.TitleBar.Plans);
        Assert.Equal(expected, applied);
        Assert.Equal(
            [new PixelRect(48, 8, 352, 36), new PixelRect(430, 8, 270, 36), new PixelRect(700, 0, 162, 48)],
            applied.Rects);
        Assert.NotNull(applied.Colours);
        Assert.Single(data.JsCalls(Start));
    }

    // 583 AC-5: an identical second layout is not applied again; a changed one is.
    [Fact]
    public async Task EqualPlan_IsNotAppliedAgain()
    {
        data.TitleBar.Active = true;
        data.TitleBar.RightInset = 138;
        IRenderedComponent<Main> cut = await RenderSettledAsync();
        Assert.True(await started.WaitAsync(Wait));

        await ReportAsync(cut, Report);
        Assert.True(await data.TitleBar.Applied.WaitAsync(Wait));
        await ReportAsync(cut, Report);
        await ReportAsync(cut, Report.Replace("\"width\":652", "\"width\":600", StringComparison.Ordinal));
        Assert.True(await data.TitleBar.Applied.WaitAsync(Wait));

        Assert.Equal(2, data.TitleBar.Plans.Count);
        Assert.NotEqual(data.TitleBar.Plans[0], data.TitleBar.Plans[1]);
    }

    // 583 AC-5: an inactive title bar (macOS, or a failed setup) never calls ContextTitleBar and never applies a plan,
    // even when a report comes in.
    [Fact]
    public async Task Inactive_NeverStarts_AndNeverApplies()
    {
        IRenderedComponent<Main> cut = await RenderSettledAsync();

        await ReportAsync(cut, Report);
        await cut.InvokeAsync(() => { });

        Assert.Empty(data.JsCalls(Start));
        Assert.Empty(data.TitleBar.Plans);
    }

    // 583: a report TryParse refuses raises nothing, so nothing is applied.
    [Fact]
    public async Task UnreadableReport_IsIgnored()
    {
        data.TitleBar.Active = true;
        IRenderedComponent<Main> cut = await RenderSettledAsync();
        Assert.True(await started.WaitAsync(Wait));

        await ReportAsync(cut, "{\"bar\":");
        await ReportAsync(cut, "[]");
        await cut.InvokeAsync(() => { });

        Assert.Empty(data.TitleBar.Plans);
    }
}
