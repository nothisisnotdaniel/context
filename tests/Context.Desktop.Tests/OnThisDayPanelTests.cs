using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;

namespace Context.Tests;

// 1005 AC-7, AC-13: the On this day page, rendered on its own over DesktopFixture's snapshot (fixed local clock
// 2026-10-29) and through Main from the banner's "and N more". Nothing here waits on time.
public sealed class OnThisDayPanelTests : IDisposable
{
    // Main's loads and the opened note run behind Task.Run; every wait passes this bounded timeout.
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    // Seven matches of 2026-10-29, newest first.
    private static readonly string[] Seven =
        ["2026-09-29", "2026-07-29", "2026-04-29", "2025-10-29", "2024-10-29", "2023-10-29", "2022-10-29"];

    private readonly DesktopFixture data = new();
    private readonly List<string> opened = [];
    private int closes;

    public void Dispose() => data.Dispose();

    private void WriteNotes(int count)
    {
        foreach (string name in Seven.Take(count))
        {
            data.WriteNote(name, "# " + name + "\n");
        }

        data.WriteNote("Plan", "# Plan\n");
    }

    private SortedDictionary<string, string> Files() =>
        FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName);

    private IRenderedComponent<OnThisDayPanel> Render() =>
        data.Bunit.Render<OnThisDayPanel>(p => p
            .Add(c => c.OnOpen, EventCallback.Factory.Create<string>(this, name => opened.Add(name)))
            .Add(c => c.OnClose, EventCallback.Factory.Create(this, () => closes++)));

    // Renders Main, waits until every load the page starts by itself has rendered, shows the banner through the top
    // bar's button and opens the page through "and N more".
    private async Task<IRenderedComponent<Main>> OpenPageAsync()
    {
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await data.State!.ReloadsSettled().WaitAsync(Wait);
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Find(".layout").TextContent, StringComparison.Ordinal), Wait);
        await StaleClick.ClickAsync(cut, "button.on-this-day-open");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("button.on-this-day-more")), Wait);
        await StaleClick.ClickAsync(cut, "button.on-this-day-more");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("section.on-this-day-panel")), Wait);
        return cut;
    }

    // AC-13: every match (no cap), newest first, each row a button with name, title and grey ago; the page bar has
    // its h2 and the icon-only Close; a row and Close call their callbacks; nothing is written.
    [Fact]
    public async Task SevenMatches_AllRows()
    {
        WriteNotes(7);
        await data.RefreshAsync();
        SortedDictionary<string, string> before = Files();

        IRenderedComponent<OnThisDayPanel> cut = Render();

        IElement section = cut.Find("section.page.on-this-day-panel");
        Assert.Equal("On this day", section.GetAttribute("aria-label"));
        Assert.Equal("On this day", cut.Find(".panel-bar h2").TextContent);
        IElement close = cut.Find(".panel-bar button.close");
        Assert.Equal(("Close", "Close", string.Empty), (close.GetAttribute("aria-label"), close.GetAttribute("title"), close.TextContent.Trim()));
        IReadOnlyList<IElement> rows = cut.FindAll("ul.on-this-day-all > li > button.on-this-day-row");
        Assert.Equal(Seven, rows.Select(r => r.QuerySelector("span.name")!.TextContent));
        Assert.Equal(Seven, rows.Select(r => r.GetAttribute("title")));
        Assert.Equal("4 years ago", rows[6].QuerySelector("span.ago.grey")!.TextContent);
        Assert.All(cut.FindAll("button"), b => Assert.Equal("button", b.GetAttribute("type")));

        await StaleClick.ClickAsync(cut, "button.on-this-day-row[title='2022-10-29']");
        await StaleClick.ClickAsync(cut, ".panel-bar button.close");

        Assert.Equal(["2022-10-29"], opened);
        Assert.Equal(1, closes);
        Assert.Equal(before, Files());
    }

    // AC-13: before the first snapshot a grey Loading…, with no matches a grey "No notes from this day.".
    [Fact]
    public async Task LoadingThenEmpty()
    {
        data.WriteNote("Plan", "# Plan\n");
        data.CreateState();

        IRenderedComponent<OnThisDayPanel> cut = Render();

        Assert.Equal("Loading…", cut.Find("p.grey[role=status]").TextContent);
        await data.State!.Refresh();
        cut.WaitForAssertion(() => Assert.Equal("No notes from this day.", cut.Find("p.grey[role=status]").TextContent), Wait);
        Assert.Empty(cut.FindAll("ul.on-this-day-all"));
    }

    // AC-7, AC-13: a data folder that can't be listed shows the red "Can't read the notes." (off Windows, where a mode
    // can block it).
    [Fact]
    public async Task Unreadable_Red()
    {
        WriteNotes(1);
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        data.CreateState();
        UnixFileMode mode = File.GetUnixFileMode(data.Root);
        File.SetUnixFileMode(data.Root, UnixFileMode.None);
        try
        {
            await data.State!.Refresh();
        }
        finally
        {
            File.SetUnixFileMode(data.Root, mode);
        }

        IRenderedComponent<OnThisDayPanel> cut = Render();

        Assert.True(data.State.Snapshot!.OnThisDay.Unreadable);
        Assert.Equal("Can't read the notes.", cut.Find("p.red[role=status]").TextContent);
    }

    // AC-13: through Main, "and N more" closes the banner and shows the page in place of the note area; a row opens
    // that note and the page closes as other pages do; nothing is written.
    [Fact]
    public async Task Main_More_ShowsPage_RowOpensNote()
    {
        WriteNotes(7);
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await OpenPageAsync();
        SortedDictionary<string, string> before = LayoutSnapshot.Take(cut, data.Root, TagIndex.FileName, RecentNotesStore.FileName);

        Assert.Empty(cut.FindAll("section.on-this-day"));
        Assert.Single(cut.FindAll(".page"));
        Assert.Equal(7, cut.FindAll("ul.on-this-day-all button.on-this-day-row").Count);

        await StaleClick.ClickAsync(cut, "button.on-this-day-row[title='2022-10-29']");

        cut.WaitForAssertion(() => Assert.Equal("2022-10-29", cut.Find(".note-title").TextContent), Wait);
        cut.WaitForAssertion(() => Assert.True(cut.FindComponent<NoteEditor>().Instance.IsReady), Wait);
        Assert.Empty(cut.FindAll("section.on-this-day-panel"));
        Assert.Single(js.Calls("ContextEditor.mount"));
        Assert.Equal(before, LayoutSnapshot.Take(cut, data.Root, TagIndex.FileName, RecentNotesStore.FileName));
    }

    // AC-13: with unsaved changes that can't be saved, a row asks through the discard dialog first.
    [Fact]
    public async Task Main_RowWithUnsavedChanges_AsksFirst()
    {
        WriteNotes(7);
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await data.State!.ReloadsSettled().WaitAsync(Wait);
        await NoteOpener.OpenAsync(cut, "Plan");
        cut.WaitForAssertion(() => Assert.True(cut.FindComponent<NoteEditor>().Instance.IsReady), Wait);
        js.EditUnsavable("# Plan\n\nUnsaved\n");
        await StaleClick.ClickAsync(cut, "button.on-this-day-open");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("button.on-this-day-more")), Wait);
        await StaleClick.ClickAsync(cut, "button.on-this-day-more");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("section.on-this-day-panel")), Wait);

        await StaleClick.ClickAsync(cut, "button.on-this-day-row[title='2024-10-29']");

        cut.WaitForAssertion(() => Assert.Equal("Discard changes to Plan?", cut.Find("[role=dialog] .question").TextContent), Wait);
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");
        cut.WaitForAssertion(() => Assert.Equal("2024-10-29", cut.Find(".note-title").TextContent), Wait);
    }

    // AC-13: Close returns to no page; another page replaces it as it replaces other pages (a note opening closes it
    // in Main_More_ShowsPage_RowOpensNote). Today is not used here: Main drops it while another action still runs.
    [Fact]
    public async Task Main_CloseAndAnotherPage_ClosePage()
    {
        WriteNotes(7);
        IRenderedComponent<Main> cut = await OpenPageAsync();

        await StaleClick.ClickAsync(cut, "section.on-this-day-panel .panel-bar button.close");
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".page")), Wait);
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("button.on-this-day-open")), Wait);

        await StaleClick.ClickAsync(cut, "button.on-this-day-open");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("button.on-this-day-more")), Wait);
        await StaleClick.ClickAsync(cut, "button.on-this-day-more");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("section.on-this-day-panel")), Wait);
        await StaleClick.ClickAsync(cut, "button.settings-open");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".settings-panel")), Wait);
        Assert.Empty(cut.FindAll("section.on-this-day-panel"));
    }

    // AC-13: the page names no Actions. (it writes nothing).
    [Fact]
    public void Source_NamesNoActions()
    {
        string razor = File.ReadAllText(Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "OnThisDayPanel.razor"));
        string banner = File.ReadAllText(Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "OnThisDayBanner.razor"));

        Assert.DoesNotContain("Actions.", razor, StringComparison.Ordinal);
        Assert.DoesNotContain("Actions.", banner, StringComparison.Ordinal);
    }

    // AC-5: docs/on-this-day.md describes the feature and CLAUDE.md's Docs index names it.
    [Fact]
    public void Docs_DescribeTheFeature()
    {
        string root = RepoFiles.Root();
        string doc = File.ReadAllText(Path.Combine(root, "docs", "on-this-day.md"));
        string claude = File.ReadAllText(Path.Combine(root, "CLAUDE.md"));

        foreach (string part in new[] { "# On this day", "OnThisDay.Find", "\"onThisDay\"", "AutoOnThisDay", "button.on-this-day-open", "and <N> more" })
        {
            Assert.Contains(part, doc, StringComparison.Ordinal);
        }

        Assert.Contains("  - [docs/on-this-day.md](docs/on-this-day.md):", claude, StringComparison.Ordinal);
    }
}
