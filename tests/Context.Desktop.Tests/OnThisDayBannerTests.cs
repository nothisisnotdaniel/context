using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;

namespace Context.Tests;

// 1005 AC-2, AC-4, AC-7, AC-9: the On this day banner, rendered on its own over DesktopFixture's snapshot (fixed local
// clock 2026-10-29) and through Main (the start-up offer and the top bar's button). Nothing here waits on time.
public sealed class OnThisDayBannerTests : IDisposable
{
    // Main's loads and the opened note run behind Task.Run; every wait passes this bounded timeout.
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    // Seven matches of 2026-10-29, newest first.
    private static readonly string[] Seven =
        ["2026-09-29", "2026-07-29", "2026-04-29", "2025-10-29", "2024-10-29", "2023-10-29", "2022-10-29"];

    private readonly DesktopFixture data = new();
    private readonly List<string> opened = [];
    private int mores;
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

    private IRenderedComponent<OnThisDayBanner> Render() =>
        data.Bunit.Render<OnThisDayBanner>(p => p
            .Add(c => c.OnOpen, EventCallback.Factory.Create<string>(this, name => opened.Add(name)))
            .Add(c => c.OnMore, EventCallback.Factory.Create(this, () => mores++))
            .Add(c => c.OnClose, EventCallback.Factory.Create(this, () => closes++)));

    // Renders Main and waits until every load the page starts by itself has rendered.
    private async Task<IRenderedComponent<Main>> RenderMainAsync()
    {
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await data.State!.ReloadsSettled().WaitAsync(Wait);
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Find(".layout").TextContent, StringComparison.Ordinal), Wait);
        return cut;
    }

    // AC-2, AC-9: over 5 matches the banner shows the 5 newest as button rows (name, full name in title, grey ago) and
    // a grey link-styled "and 2 more"; a row, the more link and Close call their callbacks; nothing is written.
    [Fact]
    public async Task SevenMatches_FiveRowsAndTwoMore()
    {
        WriteNotes(7);
        await data.RefreshAsync();
        SortedDictionary<string, string> before = Files();

        IRenderedComponent<OnThisDayBanner> cut = Render();

        IElement section = cut.Find("section.on-this-day");
        Assert.Equal("On this day", section.GetAttribute("aria-label"));
        Assert.Equal("On this day", section.QuerySelector("h3")!.TextContent);
        IReadOnlyList<IElement> rows = cut.FindAll("ul.on-this-day-rows > li > button.on-this-day-row");
        Assert.Equal(Seven.Take(5), rows.Select(r => r.QuerySelector("span.name")!.TextContent));
        Assert.Equal(Seven.Take(5), rows.Select(r => r.GetAttribute("title")));
        Assert.Equal(
            ["1 month ago", "3 months ago", "6 months ago", "1 year ago", "2 years ago"],
            rows.Select(r => r.QuerySelector("span.ago.grey")!.TextContent));
        IElement more = cut.Find("button.on-this-day-more");
        Assert.Equal("and 2 more", more.TextContent.Trim());
        Assert.True(more.ClassList.Contains("grey"));
        Assert.All(cut.FindAll("button"), b => Assert.Equal("button", b.GetAttribute("type")));
        IElement close = cut.Find("button.on-this-day-close");
        Assert.Equal("Close", close.GetAttribute("aria-label"));

        await StaleClick.ClickAsync(cut, "button.on-this-day-row[title='2026-07-29']");
        await StaleClick.ClickAsync(cut, "button.on-this-day-more");
        await StaleClick.ClickAsync(cut, "button.on-this-day-close");

        Assert.Equal(["2026-07-29"], opened);
        Assert.Equal((1, 1), (mores, closes));
        Assert.Equal(before, Files());
    }

    // AC-2, AC-9: with 5 matches or fewer there is no "and N more".
    [Theory]
    [InlineData(5)]
    [InlineData(1)]
    public async Task FiveOrFewer_NoMore(int count)
    {
        WriteNotes(count);
        await data.RefreshAsync();

        IRenderedComponent<OnThisDayBanner> cut = Render();

        Assert.Equal(count, cut.FindAll("button.on-this-day-row").Count);
        Assert.Empty(cut.FindAll("button.on-this-day-more"));
    }

    // AC-9: before the first snapshot the banner shows a grey Loading….
    [Fact]
    public void NoSnapshot_Loading()
    {
        data.CreateState();

        IRenderedComponent<OnThisDayBanner> cut = Render();

        Assert.Equal("Loading…", cut.Find("section.on-this-day p.grey").TextContent);
    }

    // AC-9: the "… ago" texts.
    [Theory]
    [InlineData("Months", 1, "1 month ago")]
    [InlineData("Months", 3, "3 months ago")]
    [InlineData("Months", 6, "6 months ago")]
    [InlineData("Years", 1, "1 year ago")]
    [InlineData("Years", 12, "12 years ago")]
    public void AgoText(string kind, int count, string expected) =>
        Assert.Equal(expected, OnThisDayBanner.AgoText(new OnThisDayAgo(Enum.Parse<OnThisDayAgoKind>(kind), count)));

    // AC-3, AC-9: a taken start-up offer shows the banner first in the main card; a row opens that note through Main's
    // open flow and closes the banner; nothing is written.
    [Fact]
    public async Task Main_OfferShowsBanner_RowOpensNote()
    {
        WriteNotes(2);
        EditorJs js = new EditorJs(data.Bunit);
        await data.RefreshAsync();
        data.State!.OfferOnThisDay();
        IRenderedComponent<Main> cut = await RenderMainAsync();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("main.current-region > section.on-this-day")), Wait);
        Assert.Equal("on-this-day", cut.Find("main.current-region").FirstElementChild!.ClassName);
        Assert.False(data.State.TakeOnThisDay());
        SortedDictionary<string, string> before = Files();

        await StaleClick.ClickAsync(cut, "button.on-this-day-row[title='2026-07-29']");

        cut.WaitForAssertion(() => Assert.Equal("2026-07-29", cut.Find(".note-title").TextContent), Wait);
        cut.WaitForAssertion(() => Assert.True(cut.FindComponent<NoteEditor>().Instance.IsReady), Wait);
        Assert.Empty(cut.FindAll("section.on-this-day"));
        Assert.Single(js.Calls("ContextEditor.mount"));
        Assert.Equal(before, Files());
    }

    // AC-9: with unsaved changes that can't be saved, a row asks through the discard dialog first.
    [Fact]
    public async Task Main_RowWithUnsavedChanges_AsksFirst()
    {
        WriteNotes(2);
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await RenderMainAsync();
        await NoteOpener.OpenAsync(cut, "Plan");
        cut.WaitForAssertion(() => Assert.True(cut.FindComponent<NoteEditor>().Instance.IsReady), Wait);
        js.EditUnsavable("# Plan\n\nUnsaved\n");
        await StaleClick.ClickAsync(cut, "button.on-this-day-open");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("section.on-this-day")), Wait);

        await StaleClick.ClickAsync(cut, "button.on-this-day-row[title='2026-07-29']");

        cut.WaitForAssertion(() => Assert.Equal("Discard changes to Plan?", cut.Find("[role=dialog] .question").TextContent), Wait);
        Assert.Equal("Plan", cut.Find(".note-title").TextContent);
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");
        cut.WaitForAssertion(() => Assert.Equal("2026-07-29", cut.Find(".note-title").TextContent), Wait);
    }

    // AC-4, AC-7: with the setting off and no offer, the top bar's button shows the banner; Close hides it again, and
    // neither writes anything.
    [Fact]
    public async Task Main_ButtonWithSettingOff_ShowsBanner_CloseHides()
    {
        WriteNotes(1);
        data.WriteFile(SettingsStore.FileName, "{\"onThisDay\":{\"banner\":\"off\"}}");
        IRenderedComponent<Main> cut = await RenderMainAsync();
        Assert.Empty(cut.FindAll("section.on-this-day"));
        SortedDictionary<string, string> before = Files();

        await StaleClick.ClickAsync(cut, "button.on-this-day-open");

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("section.on-this-day")), Wait);
        await StaleClick.ClickAsync(cut, "button.on-this-day-close");
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("section.on-this-day")), Wait);
        Assert.Equal(before, Files());
    }

    // AC-4: with no matches there is no button and no banner.
    [Fact]
    public async Task Main_NoMatches_NoButton()
    {
        data.WriteNote("2026-09-28", "# no offset\n");
        IRenderedComponent<Main> cut = await RenderMainAsync();

        Assert.Empty(cut.FindAll("button.on-this-day-open"));
        Assert.Empty(cut.FindAll("section.on-this-day"));
    }
}
