using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;

namespace Context.Tests;

// 998: the vacation handover note on the desktop: DesktopActions.CreateHandover and the form on the day appointments
// panel, against real files and the fixture's fixed local clock (Thursday 2026-10-29).
public sealed class HandoverPanelTests : IDisposable
{
    private const string Sealed = "{\"v\":1,\"text\":\"c2VhbGVk\"}";

    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private static readonly DateOnly From = new(2026, 10, 29);
    private static readonly DateOnly To = new(2026, 11, 2);

    private readonly DesktopFixture data = new();

    public void Dispose() => data.Dispose();

    private string PagePath(string title) => Path.Combine(data.Root, "handover", title + ".md");

    // AC-4, AC-8: From after To, and a range over 42 days, are Refused with fixed texts and write nothing.
    [Theory]
    [InlineData("2026-11-02", "2026-10-29", "From must be on or before To.")]
    [InlineData("2026-10-01", "2026-11-12", "Pick at most 42 days.")]
    public async Task CreateHandover_BadRange_RefusedWritesNothing(string from, string to, string text)
    {
        await data.RefreshAsync();
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root);

        ActionResult result = await data.Actions!.CreateHandover(
            DateOnly.Parse(from, System.Globalization.CultureInfo.InvariantCulture),
            DateOnly.Parse(to, System.Globalization.CultureInfo.InvariantCulture));

        Assert.Equal((ActionKind.Refused, ActionReason.Invalid, text), (result.Kind, result.Reason, result.Text));
        Assert.False(Directory.Exists(Path.Combine(data.Root, "handover")));
        Assert.Equal(before, FileSnapshot.Take(data.Root));
    }

    // AC-1, AC-11: the note holds the todos, the calendar file's, the feed cache's and Outlook's meetings; the
    // calendar files, the cache and todos.json keep their bytes, and no launcher, URL launcher or notifier is called.
    [Fact]
    public async Task CreateHandover_Created_ReadsSourcesWritesOnlyTheNote()
    {
        data.AddTodo("call Anna", new DateOnly(2026, 10, 30));
        data.WriteCalendar("work.ics", DesktopFixture.Calendar(
            DesktopFixture.Event("From file", "20261030T090000Z", "20261030T100000Z")));
        data.SaveLink(FakeHttpHandler.Link);
        data.WriteCache(
            DesktopFixture.Calendar(DesktopFixture.Event("From feed", "20261031T090000Z", "20261031T100000Z")),
            new DateTime(2026, 10, 29, 7, 30, 0, DateTimeKind.Utc));
        new SettingsStore(data.Root).SaveOutlook(true);
        data.Outlook.Days[new DateOnly(2026, 11, 2)] =
        [
            new Appointment("From Outlook", null, new DateTime(2026, 11, 2, 9, 0, 0), new DateTime(2026, 11, 2, 9, 30, 0), false, []),
        ];
        await data.RefreshAsync();
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root);

        ActionResult result = await data.Actions!.CreateHandover(From, To);

        Assert.Equal(
            (ActionKind.Done, ActionReason.None, "handover/2026-10-29-2026-11-02"),
            (result.Kind, result.Reason, result.Text));
        string text = File.ReadAllText(PagePath("2026-10-29-2026-11-02"));
        Assert.Contains("\n## Open todos\n- call Anna (due 2026-10-30)\n", text, StringComparison.Ordinal);
        Assert.Contains("From file", text, StringComparison.Ordinal);
        Assert.Contains("From feed", text, StringComparison.Ordinal);
        Assert.Contains("- 2026-11-02 09:00\u201309:30 From Outlook\n", text, StringComparison.Ordinal);
        SortedDictionary<string, string> after = FileSnapshot.Take(data.Root);
        foreach (string kept in new[] { CalendarStore.FolderName + "/work.ics", CalendarFeed.CacheFileName, TodoStore.FileName })
        {
            string key = Assert.Single(before.Keys, k => k.EndsWith(kept, StringComparison.Ordinal));
            Assert.Equal(before[key], after[key]);
        }

        Assert.Empty(data.Launcher.Launched);
        Assert.Empty(data.UrlLauncher.Opened);
        Assert.Empty(data.Notifier.Shown);
    }

    // AC-3, AC-9: an existing page is Done/Unchanged with its name; its bytes and last-write time stay.
    [Fact]
    public async Task CreateHandover_Existing_Unchanged()
    {
        data.WriteNote("handover", "# handover\n");
        Directory.CreateDirectory(Path.Combine(data.Root, "handover"));
        data.WriteNote("handover/2026-10-29-2026-11-02", "# 2026-10-29-2026-11-02\nmine\n");
        string page = PagePath("2026-10-29-2026-11-02");
        DateTime written = new(2026, 10, 1, 8, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(page, written);
        byte[] bytes = File.ReadAllBytes(page);
        await data.RefreshAsync();

        ActionResult result = await data.Actions!.CreateHandover(From, To);

        Assert.Equal(
            (ActionKind.Done, ActionReason.Unchanged, "handover/2026-10-29-2026-11-02"),
            (result.Kind, result.Reason, result.Text));
        Assert.Equal(bytes, File.ReadAllBytes(page));
        Assert.Equal(written, File.GetLastWriteTimeUtc(page));
    }

    // AC-10: a sensitive top-level handover note is Refused with a fixed text; nothing is written.
    [Fact]
    public async Task CreateHandover_SensitiveFolder_Refused()
    {
        data.WriteFile("handover" + NoteStore.SensitiveExtension, Sealed);
        await data.RefreshAsync();
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root);

        ActionResult result = await data.Actions!.CreateHandover(From, To);

        Assert.Equal(
            (ActionKind.Refused, ActionReason.Locked, "handover is sensitive, so no handover note can be written."),
            (result.Kind, result.Reason, result.Text));
        Assert.Equal(before, FileSnapshot.Take(data.Root));
    }

    // AC-10: a folder that can't be written gives Failed with the fixed text, never the exception message.
    [Fact]
    public async Task CreateHandover_WriteFails_FixedText()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        data.WriteNote("Plan", "# Plan\n");
        await data.RefreshAsync();
        UnixFileMode mode = File.GetUnixFileMode(data.Root);
        File.SetUnixFileMode(data.Root, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        ActionResult result;
        try
        {
            result = await data.Actions!.CreateHandover(From, To);
        }
        finally
        {
            File.SetUnixFileMode(data.Root, mode);
        }

        Assert.Equal(
            (ActionKind.Failed, ActionReason.WriteFailed, "Can't write handover/2026-10-29-2026-11-02."),
            (result.Kind, result.Reason, result.Text));
    }

    // Waits until the panel's own load and the editor have rendered.
    private static void WaitForPanel(IRenderedComponent<Main> cut) =>
        cut.WaitForAssertion(() =>
        {
            IElement panel = cut.Find("section.day-appointments");
            Assert.DoesNotContain("Loading…", panel.TextContent, StringComparison.Ordinal);
            Assert.Single(panel.QuerySelectorAll("button.handover-open"));
        }, Wait);

    // AC-5: the button sits on the day appointments panel, before Today, with type=button.
    [Fact]
    public async Task Panel_Button_OnTheDayPage()
    {
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        WaitForPanel(cut);

        IElement button = cut.Find("section.day-appointments button.handover-open");
        Assert.Equal("Vacation handover…", button.TextContent);
        Assert.Equal("button", button.GetAttribute("type"));
        Assert.Equal("false", button.GetAttribute("aria-expanded"));
        Assert.Empty(cut.FindAll(".handover-form"));
        Assert.Contains("docs/desktop-features.md has the section", DocsLine(), StringComparison.Ordinal);
    }

    private static string DocsLine()
    {
        string folder = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(folder, "docs", "desktop-features.md")))
        {
            folder = Path.GetDirectoryName(folder)!;
        }

        string text = File.ReadAllText(Path.Combine(folder, "docs", "desktop-features.md"));
        return text.Contains("\n## Vacation handover\n", StringComparison.Ordinal)
            && text.Contains("Vacation handover…", StringComparison.Ordinal)
            ? "docs/desktop-features.md has the section"
            : "missing";
    }

    // AC-9: the form starts at the shown day; Create writes the note, the form closes and the note opens.
    [Fact]
    public async Task Panel_Create_OpensNewNote_ClosesForm()
    {
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        WaitForPanel(cut);

        await StaleClick.ClickAsync(cut, "button.handover-open");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".handover-form")), Wait);
        Assert.Equal("2026-10-29", cut.Find("input.handover-from").GetAttribute("value"));
        Assert.Equal("2026-10-29", cut.Find("input.handover-to").GetAttribute("value"));
        await StaleClick.ChangeAsync(cut, "input.handover-to", new ChangeEventArgs { Value = "2026-11-02" });
        await StaleClick.ClickAsync(cut, "button.handover-create");

        cut.WaitForAssertion(() => Assert.Equal("2026-10-29-2026-11-02", cut.Find(".note-title").TextContent), Wait);
        cut.WaitForAssertion(() => Assert.Single(js.Calls("ContextEditor.mount")), Wait);
        Assert.Empty(cut.FindAll(".handover-form"));
        Assert.True(File.Exists(PagePath("2026-10-29-2026-11-02")));
    }

    // AC-3, AC-9: an existing note opens unchanged.
    [Fact]
    public async Task Panel_Existing_OpensUnchanged()
    {
        data.WriteNote("handover", "# handover\n");
        Directory.CreateDirectory(Path.Combine(data.Root, "handover"));
        data.WriteNote("handover/2026-10-29-2026-10-29", "# 2026-10-29-2026-10-29\nmine\n");
        string page = PagePath("2026-10-29-2026-10-29");
        byte[] bytes = File.ReadAllBytes(page);
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        WaitForPanel(cut);

        await StaleClick.ClickAsync(cut, "button.handover-open");
        await StaleClick.ClickAsync(cut, "button.handover-create");

        cut.WaitForAssertion(() => Assert.Equal("2026-10-29-2026-10-29", cut.Find(".note-title").TextContent), Wait);
        cut.WaitForAssertion(() => Assert.Single(js.Calls("ContextEditor.mount")), Wait);
        Assert.Equal(bytes, File.ReadAllBytes(page));
    }

    // AC-4, AC-8: From after To shows the fixed text in red, keeps the form open and writes nothing.
    [Fact]
    public async Task Panel_FromAfterTo_RedTextFormStays()
    {
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        WaitForPanel(cut);

        await StaleClick.ClickAsync(cut, "button.handover-open");
        await StaleClick.ChangeAsync(cut, "input.handover-from", new ChangeEventArgs { Value = "2026-11-02" });
        await StaleClick.ClickAsync(cut, "button.handover-create");

        cut.WaitForAssertion(
            () => Assert.Equal("From must be on or before To.", cut.Find(".handover-form p.red").TextContent), Wait);
        Assert.Single(cut.FindAll(".handover-form"));
        Assert.False(Directory.Exists(Path.Combine(data.Root, "handover")));
    }

    // An emptied date box gives the panel's own fixed text and calls nothing.
    [Fact]
    public async Task Panel_EmptyDate_FixedText()
    {
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        WaitForPanel(cut);

        await StaleClick.ClickAsync(cut, "button.handover-open");
        await StaleClick.ChangeAsync(cut, "input.handover-to", new ChangeEventArgs { Value = string.Empty });
        await StaleClick.ClickAsync(cut, "button.handover-create");

        cut.WaitForAssertion(
            () => Assert.Equal("Pick a From and a To date.", cut.Find(".handover-form p.red").TextContent), Wait);
        Assert.False(Directory.Exists(Path.Combine(data.Root, "handover")));
    }

    // The Cancel button closes the form.
    [Fact]
    public async Task Panel_Cancel_ClosesForm()
    {
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        WaitForPanel(cut);

        await StaleClick.ClickAsync(cut, "button.handover-open");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".handover-form")), Wait);
        await StaleClick.ClickAsync(cut, "button.handover-cancel");

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".handover-form")), Wait);
    }
}
