using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components.Web;

namespace Context.Tests;

// 660: the Sources box under the editor (SourcesPanel, DesktopState.Sources) and DesktopActions.OpenSource, with
// FakeUrlLauncher and FakeOutlookSource.
public sealed class SourcesPanelTests : IDisposable
{
    // The panel loads behind Task.Run; every wait passes this bounded timeout.
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);

    private const string Mixed = "# Plan\n\nsource:: see ticket\nsource:: #12\nsource:: mail: Doe, Jane, 2026-11-02 09:15\n"
        + "source:: https://ex.com/a\n";

    private readonly DesktopFixture data = new();

    private readonly List<string> opened = [];

    public void Dispose() => data.Dispose();

    private void OutlookOn() => new SettingsStore(data.Root).SaveOutlook(true);

    private async Task<IRenderedComponent<SourcesPanel>> Render(string name, bool sensitive = false)
    {
        await data.RefreshAsync();
        IRenderedComponent<SourcesPanel> cut = data.Bunit.Render<SourcesPanel>(p => p
            .Add(s => s.Name, name)
            .Add(s => s.Sensitive, sensitive)
            .Add(s => s.OnOpen, (string page) => opened.Add(page)));
        cut.WaitForAssertion(() => Assert.False(cut.Find(".sources-panel").HasAttribute("aria-busy")), Wait);
        return cut;
    }

    private static IElement Row(IRenderedComponent<SourcesPanel> cut, string kind) =>
        cut.FindAll(".source-row").First(r => r.QuerySelector(".source-kind")!.TextContent == kind);

    private static Task OpenRow(IRenderedComponent<SourcesPanel> cut, string kind) =>
        StaleClick.FireAsync(cut, () => Row(cut, kind).QuerySelector("button.source-open")!, e => e.ClickAsync(new MouseEventArgs()));

    // AC-2: one row per source in note order with its grey kind label, one cut line with title, and Open buttons on
    // the link, the work item and (Outlook on) the mail; the section shows.
    [Fact]
    public async Task Render_Rows_InOrderWithKindsAndButtons()
    {
        data.WriteNote("Plan", Mixed);
        OutlookOn();

        IRenderedComponent<SourcesPanel> cut = await Render("Plan");

        IElement section = cut.Find("section.sources-panel");
        Assert.False(section.HasAttribute("hidden"));
        Assert.Equal("Sources", cut.Find("section.sources-panel h2").TextContent);
        IReadOnlyList<IElement> rows = cut.FindAll("li.source-row");
        Assert.Equal(["Text", "Work item", "Mail", "Link"], rows.Select(r => r.QuerySelector(".source-kind")!.TextContent).ToArray());
        Assert.All(rows, r => Assert.True(r.QuerySelector(".source-kind")!.ClassList.Contains("grey")));
        Assert.Equal(
            ["see ticket", "#12", "Doe, Jane · 2026-11-02 09:15", "https://ex.com/a"],
            rows.Select(r => r.QuerySelector(".source-text")!.TextContent).ToArray());
        Assert.All(rows, r => Assert.Equal(r.QuerySelector(".source-text")!.TextContent, r.QuerySelector(".source-text")!.GetAttribute("title")));
        Assert.All(rows, r => Assert.True(r.QuerySelector(".source-text")!.ClassList.Contains("cut")));
        Assert.Equal(
            ["", "Open #12", "Open Doe, Jane · 2026-11-02 09:15", "Open https://ex.com/a"],
            rows.Select(r => r.QuerySelector("button.source-open")?.GetAttribute("aria-label") ?? "").ToArray());
        Assert.All(cut.FindAll("button.source-open"), b => Assert.Equal(("button", "Open"), (b.GetAttribute("type"), b.TextContent)));
        Assert.Empty(cut.FindAll(".sources-status"));
    }

    // AC-2: with Outlook off a mail row has no Open button.
    [Fact]
    public async Task Render_OutlookOff_MailRowHasNoButton()
    {
        data.WriteNote("Plan", Mixed);

        IRenderedComponent<SourcesPanel> cut = await Render("Plan");

        Assert.Null(Row(cut, "Mail").QuerySelector("button.source-open"));
        Assert.Equal(2, cut.FindAll("button.source-open").Count);
    }

    // AC-2: a note without sources and a sensitive note keep the section hidden.
    [Fact]
    public async Task Render_NoSources_Hidden()
    {
        data.WriteNote("Plan", "# Plan\n\nrole:: #12\n");

        IRenderedComponent<SourcesPanel> cut = await Render("Plan");

        Assert.True(cut.Find("section.sources-panel").HasAttribute("hidden"));
        Assert.Empty(cut.FindAll(".source-row"));
    }

    // AC-2: a sensitive note is never read and the section stays hidden.
    [Fact]
    public async Task Render_Sensitive_Hidden()
    {
        data.Keys = FakeKeyStore.Ready();
        data.WriteSensitive("Secret", "# Secret\n\nsource:: #12\n");

        IRenderedComponent<SourcesPanel> cut = await Render("Secret", sensitive: true);

        Assert.True(cut.Find("section.sources-panel").HasAttribute("hidden"));
        Assert.Empty(cut.FindAll(".source-row"));
    }

    // 932 AC-8: the unreadable view has no mail, and a sensitive or missing note never asks to turn on Outlook.
    [Fact]
    public async Task MailNeedsOutlook_SensitiveOrUnreadable_False()
    {
        Assert.False(SourcesView.Unreadable.HasMail);
        data.Keys = FakeKeyStore.Ready();
        data.WriteSensitive("Secret", "# Secret\n\nsource:: mail: Anna, 2026-11-02 09:15\n");

        IRenderedComponent<SourcesPanel> secret = await Render("Secret", sensitive: true);
        IRenderedComponent<SourcesPanel> gone = await Render("Gone");

        Assert.False(secret.Instance.MailNeedsOutlook);
        Assert.False(gone.Instance.MailNeedsOutlook);
    }

    // 932 AC-6, AC-7: a mail with Outlook off needs Outlook; with Outlook on, or without a mail, it doesn't.
    [Theory]
    [InlineData("# Plan\n\nsource:: mail: Anna, 2026-11-02 09:15\n", false, true)]
    [InlineData("# Plan\n\nsource:: mail: Anna, 2026-11-02 09:15\n", true, false)]
    [InlineData("# Plan\n\nsource:: see ticket\n", false, false)]
    public async Task MailNeedsOutlook_FollowsMailAndOutlook(string text, bool outlookOn, bool expected)
    {
        data.WriteNote("Plan", text);
        if (outlookOn)
        {
            OutlookOn();
        }

        IRenderedComponent<SourcesPanel> cut = await Render("Plan");

        Assert.Equal(expected, cut.Instance.MailNeedsOutlook);
    }

    // Scope: at most 20 rows, then a grey "+N more".
    [Fact]
    public async Task Render_ManySources_TwentyRowsAndMore()
    {
        data.WriteNote("Plan", "# Plan\n\n" + string.Concat(Enumerable.Range(1, 23).Select(i => $"source:: note {i}\n")));

        IRenderedComponent<SourcesPanel> cut = await Render("Plan");

        Assert.Equal(20, cut.FindAll(".source-row").Count);
        IElement more = cut.Find(".source-more");
        Assert.Equal("+3 more", more.TextContent);
        Assert.True(more.ClassList.Contains("grey"));
    }

    // Scope: a note that can't be read shows the red line.
    [Fact]
    public async Task Render_MissingNote_RedLine()
    {
        IRenderedComponent<SourcesPanel> cut = await Render("Gone");

        Assert.False(cut.Find("section.sources-panel").HasAttribute("hidden"));
        IElement line = cut.Find("section.sources-panel p.red");
        Assert.Equal("Can't read the sources.", line.TextContent);
    }

    // AC-3: Open on a link passes exactly its Uri to the launcher, with no status line.
    [Fact]
    public async Task OpenLink_PassesUri()
    {
        data.WriteNote("Plan", Mixed);
        IRenderedComponent<SourcesPanel> cut = await Render("Plan");

        await OpenRow(cut, "Link");

        Uri uri = Assert.Single(data.UrlLauncher.Opened);
        Assert.Equal("https://ex.com/a", uri.OriginalString);
        Assert.Empty(cut.FindAll(".sources-status"));
        Assert.Empty(opened);
    }

    // AC-3: a launcher that throws shows the red line.
    [Fact]
    public async Task OpenLink_LauncherThrows_RedLine()
    {
        data.WriteNote("Plan", Mixed);
        data.UrlLauncher.Throws = new InvalidOperationException("secret");
        IRenderedComponent<SourcesPanel> cut = await Render("Plan");

        await OpenRow(cut, "Link");

        cut.WaitForAssertion(() => Assert.Equal("Can't open this link.", cut.Find("p.sources-status").TextContent), Wait);
        Assert.True(cut.Find("p.sources-status").ClassList.Contains("red"));
        Assert.DoesNotContain("secret", cut.Markup, StringComparison.Ordinal);
    }

    // AC-4: Open on a work item creates items/<n> when it is missing and hands the page to OnOpen.
    [Fact]
    public async Task OpenWorkItem_CreatesPageAndOpens()
    {
        data.WriteNote("Plan", Mixed);
        IRenderedComponent<SourcesPanel> cut = await Render("Plan");

        await OpenRow(cut, "Work item");

        Assert.Equal(["items/12"], opened);
        Assert.True(File.Exists(Path.Combine(data.Root, "items", "12.md")));
        Assert.Empty(cut.FindAll(".sources-status"));
    }

    // AC-5: Open on a mail with Outlook on calls OpenMail once with the sender and the UTC time (09:15 at UTC+1 is
    // 08:15 UTC); found shows no line.
    [Fact]
    public async Task OpenMail_Found_CallsOnceNoLine()
    {
        data.WriteNote("Plan", Mixed);
        OutlookOn();
        IRenderedComponent<SourcesPanel> cut = await Render("Plan");

        await OpenRow(cut, "Mail");

        (string sender, DateTime utc) = Assert.Single(data.Outlook.OpenCalls);
        Assert.Equal("Doe, Jane", sender);
        Assert.Equal(new DateTime(2026, 11, 2, 8, 15, 0, DateTimeKind.Utc), utc);
        Assert.Equal(DateTimeKind.Utc, utc.Kind);
        Assert.Empty(cut.FindAll(".sources-status"));
    }

    // AC-5: every other answer is its red line.
    [Theory]
    [InlineData("missing", "Can't find this mail in Outlook.")]
    [InlineData("NotRunning", "Outlook isn't running. Start it to open this mail.")]
    [InlineData("Denied", "Can't open this mail in Outlook.")]
    [InlineData("Failed", "Can't open this mail in Outlook.")]
    [InlineData("throws", "Can't open this mail in Outlook.")]
    public async Task OpenMail_Answers_RedLine(string answer, string text)
    {
        data.WriteNote("Plan", Mixed);
        OutlookOn();
        switch (answer)
        {
            case "missing":
                data.Outlook.OpenFound = false;
                break;
            case "throws":
                data.Outlook.Throws = new InvalidOperationException("secret");
                break;
            default:
                data.Outlook.OpenKind = Enum.Parse<OutlookReadKind>(answer);
                break;
        }

        IRenderedComponent<SourcesPanel> cut = await Render("Plan");

        await OpenRow(cut, "Mail");

        cut.WaitForAssertion(() => Assert.Equal(text, cut.Find("p.sources-status").TextContent), Wait);
        Assert.True(cut.Find("p.sources-status").ClassList.Contains("red"));
        Assert.Single(data.Outlook.OpenCalls);
        Assert.DoesNotContain("secret", cut.Markup, StringComparison.Ordinal);
    }

    // AC-5: a call that doesn't return within the state's OutlookTimeout is the failure line.
    [Fact]
    public async Task OpenMail_Timeout_RedLine()
    {
        data.WriteNote("Plan", Mixed);
        OutlookOn();
        data.OutlookTimeout = TimeSpan.FromMilliseconds(50);
        data.Outlook.Block();
        IRenderedComponent<SourcesPanel> cut = await Render("Plan");

        await OpenRow(cut, "Mail");

        cut.WaitForAssertion(() => Assert.Equal("Can't open this mail in Outlook.", cut.Find("p.sources-status").TextContent), Wait);
        Assert.Single(data.Outlook.OpenCalls);
        data.Outlook.Release();
    }

    // AC-5 (review nit): Outlook turned off while the open call runs answers as Outlook off, not as a shown mail.
    [Fact]
    public async Task OpenSource_OutlookTurnedOffDuringCall_RefusedAsOff()
    {
        data.WriteNote("Plan", Mixed);
        OutlookOn();
        data.CreateState();
        data.Outlook.Block();
        NoteSource mail = NoteSources.Classify("mail: Doe, Jane, 2026-11-02 09:15");

        Task<ActionResult> opening = data.Actions!.OpenSource(mail);
        await data.Outlook.OpenEntered.Task.WaitAsync(Wait);
        new SettingsStore(data.Root).SaveOutlook(false);
        data.Outlook.Release();
        ActionResult result = await opening.WaitAsync(Wait);

        Assert.Equal((ActionKind.Refused, "Turn on Outlook in Settings to open mail."), (result.Kind, result.Text));
    }

    // AC-5: with Outlook off, opening a mail source is refused and Outlook is never asked.
    [Fact]
    public async Task OpenSource_MailOutlookOff_RefusedNoCall()
    {
        data.WriteNote("Plan", Mixed);
        data.CreateState();
        NoteSource mail = NoteSources.Classify("mail: Doe, Jane, 2026-11-02 09:15");

        ActionResult result = await data.Actions!.OpenSource(mail);

        Assert.Equal((ActionKind.Refused, "Turn on Outlook in Settings to open mail."), (result.Kind, result.Text));
        Assert.Empty(data.Outlook.OpenCalls);
    }

    // Scope: a text source is refused.
    [Fact]
    public async Task OpenSource_Text_Refused()
    {
        data.CreateState();

        ActionResult result = await data.Actions!.OpenSource(NoteSources.Classify("see ticket"));

        Assert.Equal((ActionKind.Refused, "This source can't be opened."), (result.Kind, result.Text));
        Assert.Empty(data.UrlLauncher.Opened);
    }

    // AC-6: a text value shows through OneLine (a control char as U+FFFD) and its HTML stays text.
    [Fact]
    public async Task Render_TextValue_CleanedAndEncoded()
    {
        data.WriteNote("Plan", "# Plan\n\nsource:: <b>x</b>\nsource:: a\u0001b\n");

        IRenderedComponent<SourcesPanel> cut = await Render("Plan");

        Assert.Equal(["<b>x</b>", "a�b"], cut.FindAll(".source-text").Select(t => t.TextContent).ToArray());
        Assert.Equal("&lt;b&gt;x&lt;/b&gt;", cut.FindAll(".source-text")[0].InnerHtml);
        Assert.Empty(cut.FindAll(".sources-panel b"));
        Assert.Empty(cut.FindAll("button.source-open"));
    }
}
