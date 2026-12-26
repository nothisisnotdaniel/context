using System.Net;
using Bunit;

namespace Context.Tests;

// 1012 AC-2, AC-3, AC-5, AC-6: the note editor's side of the work item hover, with the page's editor mocked through
// bunit's JS interop (EditorJs). The lookup runs on Task.Run behind a fake handler (DevOpsHttp) and a fake key store
// (DevOpsToken) on the fixture's clock; every wait passes this bounded timeout.
public sealed class NoteEditorWorkItemTests : IDisposable
{
    private const string Token = "patTok5d3e9a1b7c";

    private const string Url = "https://dev.azure.com/org/proj";

    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);

    private readonly DesktopFixture data = new();

    public void Dispose() => data.Dispose();

    // The setting on (or off), the URL and the token (none for null) stored, and the lookup over handler; then the state.
    private void Arrange(HttpMessageHandler handler, bool on = true, string? token = Token)
    {
        data.DevOpsHttp = handler;
        if (token is not null)
        {
            Assert.True(DevOpsUrl.TryParse(Url, out Uri address));
            data.DevOpsToken.Stored = DevOpsTokenEntry.Format(address, token);
        }

        SettingsStore settings = new SettingsStore(data.Root);
        settings.SaveDevOpsUrl(Url);
        settings.SaveDevOpsEnabled(on);
        data.CreateState();
    }

    private static string Json(string title = "Fix the login", string assignee = "{\"displayName\":\"Anna Berg\"}") =>
        "{\"fields\":{\"System.Title\":\"" + title + "\",\"System.State\":\"Active\""
        + (assignee.Length == 0 ? string.Empty : ",\"System.AssignedTo\":" + assignee) + "}}";

    // Renders the note and waits until the editor is ready and got the hover setting.
    private async Task<IRenderedComponent<NoteEditor>> Render(EditorJs js, bool on = true)
    {
        data.WriteNote("Plan", "# Plan\n\nsee #1234 and AB#1234\n");
        await data.RefreshAsync();
        IRenderedComponent<NoteEditor> cut = data.Bunit.Render<NoteEditor>(p => p.Add(e => e.Name, "Plan"));
        cut.WaitForAssertion(() => Assert.True(cut.Instance.IsReady), Wait);
        cut.WaitForAssertion(() => Assert.Equal([on], js.WorkItemHovers()), Wait);
        return cut;
    }

    // Hovers item (as the page's OnWorkItemHover does) and waits for the hover's own lookup to end.
    private static async Task Hover(EditorJs js, IRenderedComponent<NoteEditor> cut, int item)
    {
        EditorInterop page = js.Page();
        await cut.InvokeAsync(() => page.OnWorkItemHover(item));
        await cut.Instance.LastWorkItemHover.WaitAsync(Wait);
    }

    // AC-2, AC-6: the tip is '#1234 Title — State — Assignee', not failed, from one request; AB#1234's hover reports
    // the same number, so its tip starts "#1234 " too.
    [Fact]
    public async Task Hover_Found_TitleStateAssignee()
    {
        FakeHttpHandler http = FakeHttpHandler.Json(Json());
        Arrange(http);
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<NoteEditor> cut = await Render(js);

        await Hover(js, cut, 1234);

        cut.WaitForAssertion(
            () => Assert.Equal([(1234, "#1234 Fix the login — Active — Anna Berg", false)], js.WorkItemTips()),
            Wait);
        Assert.Equal(1, http.Requests);
        Assert.StartsWith("#1234 ", js.WorkItemTips()[0].Text, StringComparison.Ordinal);
    }

    // AC-6: a missing assignee shows Unassigned; control characters and a line break in the title are cleaned to one
    // line (OneLine), and markup stays text (the editor sets it only as the title attribute).
    [Fact]
    public async Task Hover_Unassigned_TitleCleaned()
    {
        Arrange(FakeHttpHandler.Json(Json("<b>x</b>\\u0007\\nnext", assignee: string.Empty)));
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<NoteEditor> cut = await Render(js);

        await Hover(js, cut, 1234);

        cut.WaitForAssertion(
            () => Assert.Equal([(1234, "#1234 <b>x</b>\uFFFD next — Active — Unassigned", false)], js.WorkItemTips()),
            Wait);
    }

    // AC-2: a failed lookup sends its fixed reason, drawn grey (failed); no server text.
    [Fact]
    public async Task Hover_Refused_GreyReason()
    {
        Arrange(FakeHttpHandler.Status(HttpStatusCode.Unauthorized));
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<NoteEditor> cut = await Render(js);

        await Hover(js, cut, 1234);

        cut.WaitForAssertion(
            () => Assert.Equal([(1234, "Azure DevOps refused the token.", true)], js.WorkItemTips()),
            Wait);
    }

    // AC-2: no token stored is the grey Settings hint, and nothing is sent.
    [Fact]
    public async Task Hover_NoToken_GreyReason_NoRequest()
    {
        FakeHttpHandler http = FakeHttpHandler.Json(Json());
        Arrange(http, token: null);
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<NoteEditor> cut = await Render(js);

        await Hover(js, cut, 1234);

        cut.WaitForAssertion(
            () => Assert.Equal(
                [(1234, "Set an Azure DevOps token in Settings to see this item's status.", true)],
                js.WorkItemTips()),
            Wait);
        Assert.Equal(0, http.Requests);
    }

    // AC-3: a second hover within 5 minutes answers from the cache: the same tip, no second request.
    [Fact]
    public async Task Hover_Twice_WithinFiveMinutes_OneRequest()
    {
        FakeHttpHandler http = FakeHttpHandler.Json(Json());
        Arrange(http);
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<NoteEditor> cut = await Render(js);
        DateTime start = data.UtcNow;

        await Hover(js, cut, 1234);
        cut.WaitForAssertion(() => Assert.Single(js.WorkItemTips()), Wait);
        data.UtcNow = start.AddMinutes(4);
        await Hover(js, cut, 1234);

        cut.WaitForAssertion(() => Assert.Equal(2, js.WorkItemTips().Count), Wait);
        Assert.Equal(js.WorkItemTips()[0], js.WorkItemTips()[1]);
        Assert.Equal(1, http.Requests);
        Assert.Equal(1, data.DevOpsToken.Reads);
    }

    // AC-5: with the setting off the editor gets setWorkItemHover(false); a hover sends nothing, reads no key store
    // and sets no tip.
    [Fact]
    public async Task Off_HoverOff_NoRequestNoTip()
    {
        FakeHttpHandler http = FakeHttpHandler.Json(Json());
        Arrange(http, on: false);
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<NoteEditor> cut = await Render(js, on: false);

        await Hover(js, cut, 1234);
        await data.State!.ReloadsSettled().WaitAsync(Wait);

        Assert.Equal(0, http.Requests);
        Assert.Equal(0, data.DevOpsToken.Reads);
        Assert.Empty(js.WorkItemTips());
        Assert.All(js.WorkItemHovers(), on => Assert.False(on));
    }

    // AC-5: the setting turned off after the mount: the hover turns the editor's hover off and sets no tip.
    [Fact]
    public async Task TurnedOffAfterMount_HoverTurnsItOff()
    {
        FakeHttpHandler http = FakeHttpHandler.Json(Json());
        Arrange(http);
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<NoteEditor> cut = await Render(js);
        new SettingsStore(data.Root).SaveDevOpsEnabled(false);

        await Hover(js, cut, 1234);

        cut.WaitForAssertion(() => Assert.Equal([true, false], js.WorkItemHovers()), Wait);
        Assert.Empty(js.WorkItemTips());
        Assert.Equal(0, http.Requests);
    }

    // AC-8: the event is raised only for 1 to 999999999.
    [Theory]
    [InlineData(0, 0)]
    [InlineData(-5, 0)]
    [InlineData(1000000000, 0)]
    [InlineData(int.MinValue, 0)]
    [InlineData(1, 1)]
    [InlineData(999999999, 1)]
    public async Task OnWorkItemHover_RaisesOnlyForItems(int item, int raised)
    {
        EditorInterop interop = new EditorInterop(null!);
        List<int> seen = [];
        interop.WorkItemHovered += n =>
        {
            seen.Add(n);
            return Task.CompletedTask;
        };

        await interop.OnWorkItemHover(item);

        Assert.Equal(raised, seen.Count);
    }

    // The tip text (DesktopText.DevOpsHoverTip): Found, each failure's fixed line, and none for Off.
    [Fact]
    public void HoverTip_Texts()
    {
        Assert.Equal(
            ("#7 T — S — A", false),
            DesktopText.DevOpsHoverTip(new DevOpsStatus(DevOpsStatusKind.Found, 7, "T", "S", "A")));
        Assert.Equal(
            ("#7 T — S — Unassigned", false),
            DesktopText.DevOpsHoverTip(new DevOpsStatus(DevOpsStatusKind.Found, 7, "T", "S")));
        Assert.Equal(
            ("Azure DevOps has no work item #7.", true),
            DesktopText.DevOpsHoverTip(new DevOpsStatus(DevOpsStatusKind.NotFound, 7)));
        Assert.Equal(
            (DesktopText.DevOpsTimeoutText, true),
            DesktopText.DevOpsHoverTip(new DevOpsStatus(DevOpsStatusKind.Timeout, 7)));
        Assert.Null(DesktopText.DevOpsHoverTip(new DevOpsStatus(DevOpsStatusKind.Off, 7)));
    }

    // A line over the editor's limit is cut with an ellipsis, so the tip is not refused. Fields are capped at 500
    // chars, so only tabs (each shown as 4 spaces) reach the limit.
    [Fact]
    public void HoverTip_OverLimit_Cut()
    {
        string Tip(string title, string state) =>
            DesktopText.DevOpsHoverTip(new DevOpsStatus(DevOpsStatusKind.Found, 7, title, state, "A"))!.Value.Text;

        string cut = Tip(new string('\t', 500), "S");
        Assert.Equal(DesktopText.MaxHoverTipLength, cut.Length);
        Assert.EndsWith(" …", cut, StringComparison.Ordinal);

        // "#7 " (3), 1600 spaces, " — " (3) and 392 spaces put the pair across the cut.
        string pair = Tip(new string('\t', 400), new string('\t', 98) + "\U0001F600");
        Assert.Equal(DesktopText.MaxHoverTipLength - 1, pair.Length);
        Assert.EndsWith(" …", pair, StringComparison.Ordinal);
    }
}
