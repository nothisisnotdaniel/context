using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;

namespace Context.Tests;

// 1092 AC-4, AC-8 to AC-11, AC-13: the question about thinning out note versions by age, on its own and through Main
// (banner, preview dialog, status line). Nothing here waits on time.
public sealed class HistoryThinBannerTests : IDisposable
{
    // The banner's check, Main's loads and the actions run behind Task.Run; every wait passes this bounded timeout.
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private const string Banner = "div.history-thin";

    private readonly DesktopFixture data = new();

    public void Dispose() => data.Dispose();

    // A note with `going` versions of one day long ago that go by age, one of that day that stays and one of today.
    private void WriteOld(string name, int going)
    {
        data.WriteNote(name, name + "\n");
        for (int i = 0; i <= going; i++)
        {
            data.WriteFile(Path.Combine(".history", name, $"20260910T08{i:00}00000Z.md"), $"old {i}\n");
        }

        data.WriteFile(Path.Combine(".history", name, "20261029T080000000Z.md"), "today\n");
    }

    private SortedDictionary<string, string> Files() =>
        FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName);

    private int VersionCount(string name) => Directory.GetFiles(Path.Combine(data.Root, ".history", name)).Length;

    // Renders Main and waits until every load the page starts by itself has rendered, the banner's check too.
    private async Task<IRenderedComponent<Main>> RenderMainAsync(DesktopFixture fixture)
    {
        IRenderedComponent<Main> cut = await fixture.RenderAsync<Main>();
        await fixture.State!.ReloadsSettled().WaitAsync(Wait);
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Find(".layout").TextContent, StringComparison.Ordinal), Wait);
        await cut.FindComponent<HistoryThinBanner>().Instance.Loaded.WaitAsync(Wait);
        return cut;
    }

    private async Task<IRenderedComponent<Main>> OpenPreviewAsync()
    {
        IRenderedComponent<Main> cut = await RenderMainAsync(data);
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(Banner)), Wait);
        await StaleClick.ClickAsync(cut, "button.history-thin-preview");
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".history-thin-details")), Wait);
        return cut;
    }

    private static Task ConfirmAsync(IRenderedComponent<Main> cut) =>
        StaleClick.FireAsync(cut, () => DialogButton(cut, "Thin out"), e => e.ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs()));

    private static IElement DialogButton(IRenderedComponent<Main> cut, string label) =>
        cut.FindAll(".dialog button").Single(b => b.TextContent == label);

    private static string[] Rows(IRenderedComponent<Main> cut) =>
        cut.FindAll("ul.history-thin-notes li").Select(li => string.Join("|", li.Children.Select(c => c.TextContent))).ToArray();

    // AC-8: the banner says how many versions in how many notes would go; its buttons call the parent; it writes nothing.
    [Theory]
    [InlineData(1, 0, "Old note versions can be thinned out by age: 1 version in 1 note.")]
    [InlineData(2, 3, "Old note versions can be thinned out by age: 5 versions in 2 notes.")]
    public async Task Banner_SaysHowMany(int plan, int work, string text)
    {
        WriteOld("Plan", plan);
        WriteOld("Work", work);
        await data.RefreshAsync();
        SortedDictionary<string, string> before = Files();
        int previews = 0;
        int laters = 0;

        IRenderedComponent<HistoryThinBanner> cut = data.Bunit.Render<HistoryThinBanner>(p => p
            .Add(b => b.OnPreview, EventCallback.Factory.Create(this, () => { previews++; }))
            .Add(b => b.OnNotNow, EventCallback.Factory.Create(this, () => { laters++; })));
        cut.WaitForAssertion(() => Assert.Equal(text, cut.Find(Banner + " .history-thin-text").TextContent), Wait);

        Assert.Equal(["Show preview", "Not now"], cut.FindAll("button").Select(b => b.TextContent));
        Assert.All(cut.FindAll("button"), b => Assert.Equal("button", b.GetAttribute("type")));
        await StaleClick.ClickAsync(cut, "button.history-thin-preview");
        await StaleClick.ClickAsync(cut, "button.history-thin-later");
        Assert.Equal((1, 1), (previews, laters));
        Assert.Equal(before, Files());
    }

    // AC-8: no banner when nothing would go, once answered, or while settings.json can't be read.
    [Theory]
    [InlineData(0, null)]
    [InlineData(2, "{\"history\":{\"thinByAge\":true}}")]
    [InlineData(2, "{\"history\":{\"thinByAge\":false}}")]
    [InlineData(2, "not json")]
    public async Task Banner_NotShown(int going, string? settings)
    {
        WriteOld("Plan", going);
        if (settings is not null)
        {
            data.WriteFile(SettingsStore.FileName, settings);
        }

        await data.RefreshAsync();
        SortedDictionary<string, string> before = Files();

        IRenderedComponent<HistoryThinBanner> cut = data.Bunit.Render<HistoryThinBanner>();
        await cut.Instance.Loaded.WaitAsync(Wait);

        Assert.Empty(cut.FindAll(Banner));
        Assert.Equal(before, Files());
    }

    // AC-4, AC-9: the preview states the rule and lists every affected note with its count, names on one line; Cancel
    // changes nothing and leaves the banner.
    [Fact]
    public async Task Preview_ListsEveryNote_CancelChangesNothing()
    {
        data.Keys = FakeKeyStore.Ready();
        WriteOld("Plan", 2);
        WriteOld("Odd\u202ename", 1);
        data.WriteSensitive("Secret", "s\n");
        data.WriteFile(Path.Combine(".history", "Secret", "20260910T080000000Z~Secret.ctxs"), "1");
        data.WriteFile(Path.Combine(".history", "Secret", "20260910T090000000Z~Secret.ctxs"), "2");
        IRenderedComponent<Main> cut = await OpenPreviewAsync();
        SortedDictionary<string, string> before = Files();

        Assert.Equal("Thin out old note versions by age? 4 versions in 3 notes would go now.", cut.Find(".dialog .question").TextContent.Trim());
        string details = cut.Find(".history-thin-details").TextContent;
        Assert.Contains("All versions of the last 7 days stay, one per day for 3 months and one per week before that.", details, StringComparison.Ordinal);
        Assert.Contains("Protected versions stay. Removed versions can't be brought back.", details, StringComparison.Ordinal);
        Assert.Equal(
            [DesktopText.OneLine("Odd\u202ename") + "|1 version", "Plan|2 versions", "Secret|sensitive|1 version"], Rows(cut));
        Assert.DoesNotContain("\u202e", details, StringComparison.Ordinal);
        Assert.Equal("0", cut.Find("ul.history-thin-notes").GetAttribute("tabindex"));

        await StaleClick.FireAsync(cut, () => DialogButton(cut, "Cancel"), e => e.ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs()));

        Assert.Empty(cut.FindAll(".history-thin-details"));
        Assert.NotEmpty(cut.FindAll(Banner));
        Assert.Equal(before, Files());
    }

    // AC-10: Thin out removes the counted versions, says so, and the banner goes.
    [Fact]
    public async Task ThinOut_Removes_AndTheBannerGoes()
    {
        WriteOld("Plan", 2);
        IRenderedComponent<Main> cut = await OpenPreviewAsync();

        await ConfirmAsync(cut);

        cut.WaitForAssertion(() => Assert.StartsWith("Removed 2 versions in 1 note.", cut.Find(".main-status").TextContent.Trim(), StringComparison.Ordinal), Wait);
        Assert.Contains("accent", cut.Find(".main-status").ClassList);
        Assert.Empty(cut.FindAll(".history-thin-details"));
        Assert.Empty(cut.FindAll(Banner));
        Assert.Equal(2, VersionCount("Plan"));
        Assert.True(new SettingsStore(data.Root).AgreedToThinByAge());
    }

    // AC-10: counts that changed since the preview come back in the dialog with a message; confirming those works.
    [Fact]
    public async Task ThinOut_CountsChanged_ShowsTheNewOnes()
    {
        WriteOld("Plan", 2);
        IRenderedComponent<Main> cut = await OpenPreviewAsync();
        WriteOld("Work", 1);
        await data.State!.Refresh();
        SortedDictionary<string, string> before = Files();

        await ConfirmAsync(cut);

        cut.WaitForAssertion(() => Assert.Equal(
            DesktopActions.ThinCountsChangedText, cut.Find(".history-thin-details [role=alert]").TextContent), Wait);
        Assert.Equal(["Plan|2 versions", "Work|1 version"], Rows(cut));
        Assert.Equal(before, Files());

        await ConfirmAsync(cut);
        cut.WaitForAssertion(() => Assert.StartsWith("Removed 3 versions in 2 notes.", cut.Find(".main-status").TextContent.Trim(), StringComparison.Ordinal), Wait);
    }

    // AC-10: when the answer can't be stored nothing goes, the status is red and the banner stays.
    [Fact]
    public async Task ThinOut_NotStored_KeepsTheBanner()
    {
        WriteOld("Plan", 2);
        IRenderedComponent<Main> cut = await OpenPreviewAsync();
        data.WriteFile(SettingsStore.FileName, "not json");

        await ConfirmAsync(cut);

        cut.WaitForAssertion(() => Assert.Contains("red", cut.Find(".main-status").ClassList), Wait);
        Assert.NotEmpty(cut.FindAll(Banner));
        Assert.Equal(4, VersionCount("Plan"));
    }

    // AC-11: the status line says how many versions went and, in red, how many notes could not be thinned.
    [Fact]
    public async Task ThinOut_OneNoteFails_SaysBoth()
    {
        WriteOld("Plan", 2);
        data.WriteNote("Work", "w\n");
        data.WriteFile(Path.Combine("Work", "Alpha.md"), "a\n");
        data.WriteFile(Path.Combine("Work", ".history", "Alpha", "20260910T080000000Z.md"), "1\n");
        data.WriteFile(Path.Combine("Work", ".history", "Alpha", "20260910T090000000Z.md"), "2\n");
        IRenderedComponent<Main> cut = await OpenPreviewAsync();
        string history = Path.Combine(data.Root, "Work", ".history");
        data.Actions!.BeforeHistoryThinning = () =>
        {
            Directory.Delete(history, recursive: true);
            File.WriteAllText(history, "in the way");
        };

        await ConfirmAsync(cut);

        cut.WaitForAssertion(() => Assert.Equal(
            "1 note could not be thinned out.", cut.Find(".main-status .line.red").TextContent), Wait);
        Assert.StartsWith("Removed 2 versions in 1 note.", cut.Find(".main-status .line.accent").TextContent, StringComparison.Ordinal);
        Assert.Equal(2, VersionCount("Plan"));
    }

    // AC-13: Not now is stored; the banner goes and doesn't come back at the next start.
    [Fact]
    public async Task NotNow_IsStored_NoBannerAtTheNextStart()
    {
        WriteOld("Plan", 2);
        IRenderedComponent<Main> cut = await RenderMainAsync(data);
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(Banner)), Wait);

        await StaleClick.ClickAsync(cut, "button.history-thin-later");

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(Banner)), Wait);
        Assert.Equal(false, new SettingsStore(data.Root).ReadThinByAge());
        Assert.Equal(4, VersionCount("Plan"));

        using DesktopFixture next = new DesktopFixture(data);
        IRenderedComponent<Main> again = await RenderMainAsync(next);
        Assert.Empty(again.FindAll(Banner));
    }
}
