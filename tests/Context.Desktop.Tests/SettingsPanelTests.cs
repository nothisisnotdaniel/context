using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;

namespace Context.Tests;

// 138: the settings page: the Exchange calendar link and the key of sensitive notes.
public sealed class SettingsPanelTests : IDisposable
{
    private const string Marker = "MARKER-138";
    private const string MarkerLink = "https://outlook.example/owa/" + Marker + "/calendar.ics?k=" + Marker;
    private const string OtherMarkerLink = "https://other.example/owa/" + Marker + "/b.ics?k=" + Marker;
    private const string Masked = "https://" + FakeHttpHandler.Host + "/…";
    private const string OtherLink = "https://other.example/owa/otherTok51/calendar.ics?k=otherTok51";
    private const string InvalidText = "The calendar link must be an https:// or webcal:// address. Type the link again.";
    private const string ReplaceQuestion = "Replace the calendar link? The downloaded calendar copy is deleted too.";
    private const string RemoveQuestion = "Remove the calendar link? The downloaded calendar copy is deleted too.";

    // 175: Load awaits two Task.Run hops (the calendar link, then the key), so no wait relies on bUnit's 1 s default.
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private static readonly DateTime CacheTime = new(2026, 10, 29, 7, 30, 0, DateTimeKind.Utc);

    private readonly DesktopFixture data = new();

    private IRenderedComponent<StatusBarView>? bar;

    // 455: feedback goes to the status bar, which Main renders; tests render the bar next to the panel.
    private IRenderedComponent<StatusBarView> Bar => bar ??= data.Bunit.Render<StatusBarView>();

    public void Dispose() => data.Dispose();

    private string LinkPath => Path.Combine(data.Root, CalendarLink.FileName);

    private string CachePath => Path.Combine(data.Root, CalendarFeed.CacheFileName);

    // AC-1, AC-2, AC-3: heading, both sections, the grey empty line and the masked field; rendering changes no file
    // and sends no request. 986: the Teams calls section sits between Outlook and Pasting.
    [Fact]
    public async Task Render_NoLink_HeadingSectionsGreyLineAndField()
    {
        data.WriteNote("Plan", "# Plan\n");
        await data.RefreshAsync();
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root);

        IRenderedComponent<SettingsPanel> cut = await Show();

        Assert.Equal("Settings", cut.Find(".panel-bar h2").TextContent);
        IElement close = cut.Find(".page > .panel-bar button.close");
        Assert.Equal(string.Empty, close.TextContent);
        Assert.Equal("Close", close.GetAttribute("aria-label"));
        Assert.Equal("Close", close.GetAttribute("title"));
        Assert.NotNull(close.QuerySelector("svg"));
        Assert.Equal(["Appearance", "Exchange calendar", "Outlook", "Teams calls", "On this day", "Meeting notes", "Pasting", "Screenshots", "Command bar", "Key bindings", "Repository folders", "Azure DevOps", "AI", "Graphs", "Backup", "Habits", "Sensitive notes", "Context Pro", "Version"], cut.FindAll("h3").Select(h => h.TextContent).ToArray());
        IElement line = cut.Find(".calendar-link-state");
        Assert.Equal("No calendar link set.", line.TextContent);
        Assert.True(line.ClassList.Contains("grey"));
        Assert.Empty(cut.FindAll("button.calendar-link-remove"));
        Assert.Equal(string.Empty, data.StatusBar.Text);
        Assert.Empty(cut.FindAll(".settings-result"));
        Assert.All(cut.FindAll("button"), b => Assert.Equal("button", b.GetAttribute("type")));
        Assert.Equal(before, FileSnapshot.Take(data.Root));
        Assert.Equal(0, data.Http.Requests);
    }

    // AC-3: one password field, labelled, no saved passwords offered (997: autocomplete new-password), at most 2048
    // characters, never a value; Save link is disabled while the field is empty.
    [Fact]
    public async Task Field_IsAMaskedInputWithoutAValue_SaveDisabledWhileEmpty()
    {
        // 217: without Outlook here the Outlook section has no checkbox, so (244: besides the Pasting checkbox) the link
        // field is the only input (260: besides the screenshot folder field; 280: and the repository folder field; 367: and
        // the licence key field; 666: and the graph name field; 992: and the Azure DevOps URL and token fields;
        // 1087: and the Claude API key field; 1094: and the AI budget and price fields; 1182: and the habit name
        // field).
        data.Outlook.Available = OutlookAvailability.Unsupported;
        IRenderedComponent<SettingsPanel> cut = await Show();

        Assert.Single(cut.FindAll("input[type=checkbox]"), i => i.ClassList.Contains("fetch-titles"));
        IElement field = Assert.Single(
            cut.FindAll("input"),
            i => i.GetAttribute("type") != "checkbox" && !i.ClassList.Contains("screenshot-folder-field")
                && !i.ClassList.Contains("repository-field") && !i.ClassList.Contains("graph-name-field")
                && !i.ClassList.Contains("pro-key") && !i.ClassList.Contains("devops-url")
                && !i.ClassList.Contains("devops-token") && !i.ClassList.Contains("ai-key")
                && !i.ClassList.Contains("ai-budget") && !i.ClassList.Contains("ai-price")
                && !i.ClassList.Contains("habit-name-field"));
        Assert.Equal("password", field.GetAttribute("type"));
        Assert.Equal("Calendar link", field.GetAttribute("aria-label"));
        Assert.Equal("new-password", field.GetAttribute("autocomplete"));
        Assert.Equal("2048", field.GetAttribute("maxlength"));
        Assert.False(field.HasAttribute("value"));
        Assert.Empty(cut.FindAll("button.calendar-link-save"));
        Assert.Equal("https:// or webcal:// link", field.GetAttribute("placeholder"));

        await Type(cut, FakeHttpHandler.Link);

        Assert.False(cut.Find("input").HasAttribute("value"));
        Assert.DoesNotContain(FakeHttpHandler.PathToken, cut.Markup, StringComparison.Ordinal);

        await Type(cut, string.Empty);

        await StaleClick.KeyDownAsync(cut, "input", new KeyboardEventArgs { Key = "Enter" });
        Assert.False(Directory.Exists(data.Root));
    }

    // AC-3: while an action runs the field and the buttons are disabled.
    [Fact]
    public async Task Save_WhileTheActionRuns_FieldAndButtonsDisabled()
    {
        IRenderedComponent<SettingsPanel> cut = await Show();
        using ManualResetEventSlim entered = new ManualResetEventSlim();
        using ManualResetEventSlim release = new ManualResetEventSlim();
        data.Actions!.BeforeWrite = () =>
        {
            entered.Set();
            release.Wait(TimeSpan.FromSeconds(10));
        };
        await Type(cut, FakeHttpHandler.Link);

        Task click = StaleClick.KeyDownAsync(cut, ".calendar-link-field", new KeyboardEventArgs { Key = "Enter" });
        Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));

        cut.WaitForAssertion(() => Assert.True(cut.Find("input").HasAttribute("disabled")), Wait);
        Assert.True(cut.Find("input").HasAttribute("disabled"));
        Assert.True(cut.Find("button.close").HasAttribute("disabled"));
        release.Set();
        await click;

        cut.WaitForAssertion(() => Assert.False(cut.Find("input").HasAttribute("disabled")), Wait);
        Assert.True(File.Exists(LinkPath));
    }

    // AC-2: a stored link is shown masked (accent) with "not downloaded yet", then with the copy's time in the
    // calendar's zone after the state changed.
    [Fact]
    public async Task Render_LinkStored_MaskedWithDownloadTime_ReloadsOnStateChange()
    {
        data.SaveLink(FakeHttpHandler.Link);
        await data.RefreshAsync();

        IRenderedComponent<SettingsPanel> cut = await Show();

        IElement line = cut.Find(".calendar-link-state");
        Assert.Equal($"Calendar link: {Masked} (not downloaded yet)", line.TextContent);
        Assert.Equal(Masked, line.QuerySelector(".accent")!.TextContent);
        Assert.Equal("(not downloaded yet)", line.QuerySelector(".grey")!.TextContent);
        Assert.Equal("Remove link", cut.Find("button.calendar-link-remove").TextContent);

        data.WriteCache(DesktopFixture.Calendar(), CacheTime);
        await data.State!.Refresh();

        // 07:30 UTC is 08:30 in the fixture's zone (UTC+1).
        cut.WaitForAssertion(() => Assert.Equal(
            $"Calendar link: {Masked} (last download 2026-10-29 08:30)", cut.Find(".calendar-link-state").TextContent), Wait);
        Assert.DoesNotContain(FakeHttpHandler.PathToken, cut.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain(FakeHttpHandler.QueryToken, cut.Markup, StringComparison.Ordinal);
    }

    // AC-2: an unreadable link file gives the red line; Remove link is offered.
    [Fact]
    public async Task Render_UnreadableLinkFile_RedLineAndRemove()
    {
        data.WriteFile(CalendarLink.FileName, "not a link\n");

        IRenderedComponent<SettingsPanel> cut = await Show();

        IElement line = cut.Find(".calendar-link-state");
        Assert.Equal("Can't read calendar-link.txt. Set the link again or remove it.", line.TextContent);
        Assert.True(line.ClassList.Contains("red"));
        Assert.Single(cut.FindAll("button.calendar-link-remove"));
    }

    // AC-4: Save link writes the link, shows the masked result in the status line and leaves a new, empty field.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Save_NoLinkStored_SavesShowsMaskedAndClearsTheField(bool enter)
    {
        IRenderedComponent<SettingsPanel> cut = await Show();
        await Type(cut, FakeHttpHandler.Link);
        string? fieldBefore = cut.Find("input").GetAttribute("blazor:oninput");

        if (enter)
        {
            await StaleClick.KeyDownAsync(cut, "input", new KeyboardEventArgs { Key = "Enter" });
        }
        else
        {
            await StaleClick.KeyDownAsync(cut, ".calendar-link-field", new KeyboardEventArgs { Key = "Enter" });
        }

        IElement status = Bar.Find(".main-status");
        Assert.Equal($"Calendar link saved ({Masked}).", status.TextContent);
        Assert.True(status.ClassList.Contains("accent"));
        Assert.Equal(FakeHttpHandler.Link + "\n", File.ReadAllText(LinkPath));
        Assert.Empty(cut.FindAll("[role=dialog]"));
        cut.WaitForAssertion(() => Assert.Equal(
            $"Calendar link: {Masked} (not downloaded yet)", cut.Find(".calendar-link-state").TextContent), Wait);

        // The field is a new element (its handler id changed), without a value, and the component kept no copy:
        // Save is disabled again and Enter saves nothing more.
        IElement field = cut.Find("input");
        Assert.NotEqual(fieldBefore, field.GetAttribute("blazor:oninput"));
        Assert.False(field.HasAttribute("value"));
        Assert.Equal(string.Empty, TypedCopy(cut));
        Assert.DoesNotContain(FakeHttpHandler.PathToken, cut.Markup, StringComparison.Ordinal);
    }

    // AC-5: an invalid value shows the red line; nothing is written and no dialog opens, also with a link stored.
    [Theory]
    [InlineData("off", true)]
    [InlineData("http://outlook.example/calendar.ics", false)]
    [InlineData("https://user@outlook.example/calendar.ics", true)]
    public async Task Save_InvalidValue_RedLineNoDialogNothingWritten(string value, bool stored)
    {
        if (stored)
        {
            data.SaveLink(FakeHttpHandler.Link);
            data.WriteCache(DesktopFixture.Calendar(), CacheTime);
        }

        IRenderedComponent<SettingsPanel> cut = await Show();
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root);
        await Type(cut, value);

        await StaleClick.KeyDownAsync(cut, ".calendar-link-field", new KeyboardEventArgs { Key = "Enter" });

        IElement status = Bar.Find(".main-status");
        Assert.Equal(InvalidText, status.TextContent);
        Assert.True(status.ClassList.Contains("red"));
        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Equal(before, FileSnapshot.Take(data.Root));

        // Typing again clears the line.
        await Type(cut, value + "x");
        Assert.Equal(string.Empty, data.StatusBar.Text);
    }

    // AC-6: with a link stored Save asks first; Cancel keeps the old link and its copy byte for byte.
    [Fact]
    public async Task Save_LinkStored_AsksToReplace_CancelKeepsEverything()
    {
        data.SaveLink(FakeHttpHandler.Link);
        data.WriteCache(DesktopFixture.Calendar(), CacheTime);
        IRenderedComponent<SettingsPanel> cut = await Show();
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root);
        await Type(cut, OtherLink);

        await StaleClick.KeyDownAsync(cut, ".calendar-link-field", new KeyboardEventArgs { Key = "Enter" });

        Assert.Equal(ReplaceQuestion, cut.Find("[role=dialog] .question").TextContent);
        Assert.Equal("Replace", cut.Find("[role=dialog] button.confirm").TextContent);
        Assert.Equal(string.Empty, data.StatusBar.Text);
        Assert.Equal(before, FileSnapshot.Take(data.Root));

        await StaleClick.ClickAsync(cut, "[role=dialog] button.cancel");

        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Equal(before, FileSnapshot.Take(data.Root));
        Assert.Equal(FakeHttpHandler.Link + "\n", File.ReadAllText(LinkPath));
        Assert.DoesNotContain("otherTok51", cut.Markup, StringComparison.Ordinal);
    }

    // AC-6: confirmed, the new link is saved and the old copy deleted.
    [Fact]
    public async Task Save_LinkStored_ConfirmReplaces()
    {
        data.SaveLink(FakeHttpHandler.Link);
        data.WriteCache(DesktopFixture.Calendar(), CacheTime);
        IRenderedComponent<SettingsPanel> cut = await Show();
        await Type(cut, OtherLink);

        await StaleClick.KeyDownAsync(cut, "input", new KeyboardEventArgs { Key = "Enter" });
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");

        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Equal("Calendar link saved (https://other.example/…).", data.StatusBar.Text);
        Assert.Equal(OtherLink + "\n", File.ReadAllText(LinkPath));
        Assert.False(File.Exists(CachePath));
        cut.WaitForAssertion(() => Assert.Equal(
            "Calendar link: https://other.example/… (not downloaded yet)", cut.Find(".calendar-link-state").TextContent), Wait);
        Assert.Equal(string.Empty, TypedCopy(cut));
        Assert.DoesNotContain("otherTok51", cut.Markup, StringComparison.Ordinal);
    }

    // AC-7: Remove link asks; Cancel removes nothing, confirm deletes the link and the copy.
    [Fact]
    public async Task Remove_AsksFirst_CancelKeeps_ConfirmDeletes()
    {
        data.SaveLink(FakeHttpHandler.Link);
        data.WriteCache(DesktopFixture.Calendar(), CacheTime);
        IRenderedComponent<SettingsPanel> cut = await Show();
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root);

        await StaleClick.ClickAsync(cut, "button.calendar-link-remove");

        Assert.Equal(RemoveQuestion, cut.Find("[role=dialog] .question").TextContent);
        Assert.Equal("Remove", cut.Find("[role=dialog] button.confirm").TextContent);
        await StaleClick.ClickAsync(cut, "[role=dialog] button.cancel");
        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Equal(before, FileSnapshot.Take(data.Root));

        await StaleClick.ClickAsync(cut, "button.calendar-link-remove");
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");

        IElement status = Bar.Find(".main-status");
        Assert.Equal("Calendar link removed.", status.TextContent);
        Assert.True(status.ClassList.Contains("accent"));
        Assert.False(File.Exists(LinkPath));
        Assert.False(File.Exists(CachePath));
        cut.WaitForAssertion(() => Assert.Equal("No calendar link set.", cut.Find(".calendar-link-state").TextContent), Wait);
        Assert.Empty(cut.FindAll("button.calendar-link-remove"));
    }

    // AC-7: a delete that fails shows the fixed red text and keeps the files.
    [Fact]
    public async Task Remove_DeleteFails_RedLine()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        data.SaveLink(FakeHttpHandler.Link);
        IRenderedComponent<SettingsPanel> cut = await Show();
        await StaleClick.ClickAsync(cut, "button.calendar-link-remove");
        UnixFileMode mode = File.GetUnixFileMode(data.Root);
        File.SetUnixFileMode(data.Root, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");
        }
        finally
        {
            File.SetUnixFileMode(data.Root, mode);
        }

        IElement status = Bar.Find(".main-status");
        Assert.Equal("Can't remove the calendar link. Check that the Context folder is writable.", status.TextContent);
        Assert.True(status.ClassList.Contains("red"));
        Assert.True(File.Exists(LinkPath));
    }

    // AC-10: the sensitive section's three fixed lines.
    [Theory]
    [InlineData("unsupported", "Sensitive notes need macOS or Windows.", "grey")]
    [InlineData("none", "Sensitive notes are not set up.", "grey")]
    [InlineData("throws", "Can't read the key.", "red")]
    public async Task SensitiveSection_NoKeyToShow_FixedLine(string store, string text, string cssClass)
    {
        data.Keys = new FakeKeyStore { Supported = store != "unsupported", DetailsThrow = store == "throws" };

        IRenderedComponent<SettingsPanel> cut = await Show();

        IElement line = cut.Find(".sensitive-key-state");
        Assert.Equal(text, line.TextContent);
        Assert.True(line.ClassList.Contains(cssClass));
        Assert.Empty(cut.FindAll(".key-details"));
        Assert.Equal(0, data.Keys.Agrees);
        Assert.Equal(0, data.Keys.MachineKeysCreated);
    }

    // AC-10: name (on one line), the whole thumbprint and the expiry day in UTC; no private-key call, no new key.
    [Fact]
    public async Task SensitiveSection_Certificate_NameThumbprintAndUtcExpiry()
    {
        const string Thumbprint = "0123456789ABCDEF0123456789ABCDEF01234567";
        data.Keys = FakeKeyStore.Ready();
        byte[] recovery = data.Keys.RecoveryPublicKey()!;
        data.Keys.Details = new KeyDetails(
            "Context\nsensitive notes", Thumbprint, new DateTime(2076, 11, 12, 23, 30, 0, DateTimeKind.Utc));

        IRenderedComponent<SettingsPanel> cut = await Show();

        Assert.Equal(["Name", "Thumbprint", "Expires"], cut.FindAll(".key-details th").Select(h => h.TextContent).ToArray());
        Assert.All(cut.FindAll(".key-details th"), h => Assert.Equal("row", h.GetAttribute("scope")));
        Assert.Equal("Context sensitive notes", cut.Find(".key-name").TextContent);
        Assert.Equal(Thumbprint, cut.Find(".key-thumbprint").TextContent);
        Assert.False(cut.Find(".key-thumbprint").ClassList.Contains("cut"));
        Assert.Equal("2076-11-12", cut.Find(".key-expires").TextContent);
        Assert.Empty(cut.FindAll(".sensitive-key-state"));
        Assert.Equal(0, data.Keys.Agrees);
        Assert.Equal(0, data.Keys.MachineKeysCreated);
        Assert.Same(recovery, data.Keys.RecoveryPublicKey());
    }

    // AC-10: a key without a certificate (macOS): the 64-character fingerprint and "Does not expire"; the section
    // reloads when the state changes.
    [Fact]
    public async Task SensitiveSection_KeyWithoutCertificate_DoesNotExpire_ReloadsOnStateChange()
    {
        IRenderedComponent<SettingsPanel> cut = await Show();
        Assert.Equal("Sensitive notes are not set up.", cut.Find(".sensitive-key-state").TextContent);

        data.Keys.CreateMachineKey();
        await data.State!.Refresh();

        cut.WaitForAssertion(() => Assert.Equal("Does not expire", cut.Find(".key-expires").TextContent), Wait);
        Assert.Equal("Context sensitive notes", cut.Find(".key-name").TextContent);
        Assert.Equal(64, cut.Find(".key-thumbprint").TextContent.Length);
        Assert.Equal(SealedNote.KeyId(data.Keys.MachinePublicKey()!), cut.Find(".key-thumbprint").TextContent, ignoreCase: true);
        Assert.Equal(0, data.Keys.Agrees);
    }

    // AC-10: the thumbprint is not cut by CSS and can be selected.
    [Fact]
    public void AppCss_ThumbprintWrapsAndIsSelectable()
    {
        string css = File.ReadAllText(Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "wwwroot", "app.css"));
        int start = css.IndexOf(".key-details td {", StringComparison.Ordinal);
        Assert.True(start >= 0);
        string rule = css[start..css.IndexOf('}', start)];

        Assert.Contains("user-select: text;", rule, StringComparison.Ordinal);
        Assert.Contains("overflow-wrap: anywhere;", rule, StringComparison.Ordinal);
        Assert.Contains("white-space: normal;", rule, StringComparison.Ordinal);
        Assert.DoesNotContain("ellipsis", rule, StringComparison.Ordinal);
    }

    // 997 AC-2, AC-7: disposing the panel (Main hides it without Close) drops the typed link.
    [Fact]
    public async Task Dispose_ClearsTypedLink()
    {
        IRenderedComponent<SettingsPanel> cut = await Show();
        await Type(cut, FakeHttpHandler.Link);
        Assert.Equal(FakeHttpHandler.Link, TypedCopy(cut));

        cut.Instance.Dispose();

        Assert.Equal(string.Empty, TypedCopy(cut));
        Assert.False(File.Exists(LinkPath));
    }

    // 997 AC-2, AC-3, AC-6, AC-7: while Replace is asked the field and Remove link are locked; Cancel drops the typed
    // link, rebuilds the field empty and unlocks both; Enter in the new field then opens no dialog and writes nothing.
    [Fact]
    public async Task ReplaceCancel_ClearsTypedLink_LocksWhileAsked()
    {
        data.SaveLink(FakeHttpHandler.Link);
        data.WriteCache(DesktopFixture.Calendar(), CacheTime);
        IRenderedComponent<SettingsPanel> cut = await Show();
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root);
        await Type(cut, OtherLink);
        string? handlerBefore = cut.Find(".calendar-link-field").GetAttribute("blazor:oninput");

        await StaleClick.KeyDownAsync(cut, ".calendar-link-field", new KeyboardEventArgs { Key = "Enter" });

        Assert.Equal(ReplaceQuestion, cut.Find("[role=dialog] .question").TextContent);
        Assert.True(cut.Find(".calendar-link-field").HasAttribute("disabled"));
        Assert.True(cut.Find("button.calendar-link-remove").HasAttribute("disabled"));

        await StaleClick.ClickAsync(cut, "[role=dialog] button.cancel");

        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Equal(string.Empty, TypedCopy(cut));
        IElement field = cut.Find(".calendar-link-field");
        Assert.False(field.HasAttribute("disabled"));
        Assert.False(field.HasAttribute("value"));
        Assert.NotEqual(handlerBefore, field.GetAttribute("blazor:oninput"));
        Assert.False(cut.Find("button.calendar-link-remove").HasAttribute("disabled"));
        Assert.DoesNotContain("otherTok51", cut.Markup, StringComparison.Ordinal);

        await StaleClick.KeyDownAsync(cut, ".calendar-link-field", new KeyboardEventArgs { Key = "Enter" });

        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Equal(before, FileSnapshot.Take(data.Root));
        Assert.Equal(FakeHttpHandler.Link + "\n", File.ReadAllText(LinkPath));
    }

    // 997 AC-4, AC-5, AC-7: a refused save shows the hint, rebuilds the field empty and moves the focus back to it.
    [Fact]
    public async Task RefusedSave_ClearsTheFieldAndFocusesIt()
    {
        IRenderedComponent<SettingsPanel> cut = await Show();
        await Type(cut, "http://outlook.example/calendar.ics");
        string? handlerBefore = cut.Find(".calendar-link-field").GetAttribute("blazor:oninput");

        await StaleClick.KeyDownAsync(cut, ".calendar-link-field", new KeyboardEventArgs { Key = "Enter" });

        Bar.WaitForAssertion(() => Assert.Equal(InvalidText, Bar.Find(".main-status").TextContent), Wait);
        Assert.EndsWith("Type the link again.", data.StatusBar.Text, StringComparison.Ordinal);
        await cut.InvokeAsync(() => { });
        Assert.Equal(string.Empty, TypedCopy(cut));
        IElement field = cut.Find(".calendar-link-field");
        Assert.False(field.HasAttribute("value"));
        Assert.NotEqual(handlerBefore, field.GetAttribute("blazor:oninput"));
        Assert.Equal(LinkFieldId(cut), LastFocusId());
    }

    // 997 AC-4, AC-5, AC-7: a failed save on a confirmed Replace (read-only folder) shows the hint, rebuilds the field
    // empty and moves the focus back to it.
    [Fact]
    public async Task FailedSave_ClearsTheFieldAndFocusesIt()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        data.SaveLink(FakeHttpHandler.Link);
        IRenderedComponent<SettingsPanel> cut = await Show();
        await Type(cut, OtherLink);
        await StaleClick.KeyDownAsync(cut, ".calendar-link-field", new KeyboardEventArgs { Key = "Enter" });
        Assert.Equal(ReplaceQuestion, cut.Find("[role=dialog] .question").TextContent);
        UnixFileMode mode = File.GetUnixFileMode(data.Root);
        File.SetUnixFileMode(data.Root, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");
        }
        finally
        {
            File.SetUnixFileMode(data.Root, mode);
        }

        Bar.WaitForAssertion(() => Assert.Equal(
            DesktopActions.CalendarLinkNotSavedText, Bar.Find(".main-status").TextContent), Wait);
        Assert.EndsWith("Type the link again.", data.StatusBar.Text, StringComparison.Ordinal);
        await cut.InvokeAsync(() => { });
        Assert.Equal(string.Empty, TypedCopy(cut));
        Assert.False(cut.Find(".calendar-link-field").HasAttribute("value"));
        Assert.False(cut.Find(".calendar-link-field").HasAttribute("disabled"));
        Assert.DoesNotContain("otherTok51", cut.Markup, StringComparison.Ordinal);
        Assert.Equal(LinkFieldId(cut), LastFocusId());
        Assert.Equal(FakeHttpHandler.Link + "\n", File.ReadAllText(LinkPath));
    }

    // AC-1: Close reports to the parent and drops what was typed.
    [Fact]
    public async Task Close_CallsOnClose_AndDropsTheTypedLink()
    {
        int closed = 0;
        data.CreateState();
        IRenderedComponent<SettingsPanel> cut = data.Bunit.Render<SettingsPanel>(p => p.Add(s => s.OnClose, () => closed++));
        await Type(cut, FakeHttpHandler.Link);

        await StaleClick.ClickAsync(cut, "button.close");

        Assert.Equal(1, closed);
        Assert.Equal(string.Empty, TypedCopy(cut));
        Assert.False(Directory.Exists(data.Root));
    }

    // AC-8: the link's secret part is in no markup of Main at any step, in no result, snapshot or view text and in
    // no file except calendar-link.txt; the only requests are the feed's GETs to the link itself.
    [Fact]
    public async Task Secrecy_TheLinkNeverLeavesTheLinkFile()
    {
        data.WriteNote("Plan", "# Plan\n");
        List<ActionResult> results = [];
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        void Clean()
        {
            // Opening or closing the page saves the layout in the background, through a temp file.
            LayoutSnapshot.WaitSaved(cut);
            Assert.DoesNotContain(Marker, cut.Markup, StringComparison.Ordinal);
            foreach (string path in Directory.EnumerateFiles(data.Root, "*", SearchOption.AllDirectories))
            {
                if (Path.GetFileName(path) != CalendarLink.FileName)
                {
                    Assert.DoesNotContain(Marker, File.ReadAllText(path), StringComparison.Ordinal);
                    Assert.DoesNotContain(Marker, path, StringComparison.Ordinal);
                }

                Assert.False(path.EndsWith(".tmp", StringComparison.Ordinal), path);
            }

            DesktopSnapshot snapshot = data.State!.Snapshot!;
            Assert.Equal("DesktopSnapshot", snapshot.ToString());
            Assert.DoesNotContain(Marker, snapshot.Folder, StringComparison.Ordinal);
            Assert.DoesNotContain(Marker, snapshot.Current?.Reason ?? string.Empty, StringComparison.Ordinal);
        }

        await StaleClick.ClickAsync(cut, "button.settings-open");
        cut.WaitForAssertion(() => Assert.Equal("No calendar link set.", cut.Find(".calendar-link-state").TextContent), Wait);

        // Typing and saving.
        await Type(cut, MarkerLink);
        Clean();
        await StaleClick.KeyDownAsync(cut, ".calendar-link-field", new KeyboardEventArgs { Key = "Enter" });
        Assert.Equal("Calendar link saved (https://outlook.example/…).", data.StatusBar.Text);
        Assert.Equal(MarkerLink + "\n", File.ReadAllText(LinkPath));
        cut.WaitForAssertion(() => Assert.StartsWith("Calendar link: https://outlook.example/…", cut.Find(".calendar-link-state").TextContent), Wait);
        Clean();
        await Views();

        // Refused: an invalid value that holds the marker.
        await Type(cut, "http://outlook.example/" + Marker);
        await StaleClick.KeyDownAsync(cut, ".calendar-link-field", new KeyboardEventArgs { Key = "Enter" });
        Assert.Equal(InvalidText, data.StatusBar.Text);
        Clean();

        // Replaced: asked, cancelled, asked again, confirmed.
        await Type(cut, OtherMarkerLink);
        await StaleClick.KeyDownAsync(cut, ".calendar-link-field", new KeyboardEventArgs { Key = "Enter" });
        Assert.Equal(ReplaceQuestion, cut.Find("[role=dialog] .question").TextContent);
        Clean();
        await StaleClick.ClickAsync(cut, "[role=dialog] button.cancel");
        Clean();
        // 997: the cancel dropped the typed link, so it is typed again.
        await Type(cut, OtherMarkerLink);
        await StaleClick.KeyDownAsync(cut, ".calendar-link-field", new KeyboardEventArgs { Key = "Enter" });
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");
        Assert.Equal("Calendar link saved (https://other.example/…).", data.StatusBar.Text);
        Assert.Equal(OtherMarkerLink + "\n", File.ReadAllText(LinkPath));
        Clean();
        await Views();

        // Failed: the folder can't be written.
        if (!OperatingSystem.IsWindows())
        {
            await Type(cut, MarkerLink);
            await StaleClick.KeyDownAsync(cut, ".calendar-link-field", new KeyboardEventArgs { Key = "Enter" });
            UnixFileMode mode = File.GetUnixFileMode(data.Root);
            File.SetUnixFileMode(data.Root, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            try
            {
                await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");
            }
            finally
            {
                File.SetUnixFileMode(data.Root, mode);
            }

            Assert.Equal(
                "Can't save the calendar link. Check that the Context folder is writable. Type the link again.",
                data.StatusBar.Text);
            Assert.Equal(OtherMarkerLink + "\n", File.ReadAllText(LinkPath));
            Clean();
        }

        // The actions' own answers for every step.
        results.Add(await data.Actions!.SetCalendarLink(MarkerLink, null));
        results.Add(await data.Actions!.SetCalendarLink("http://outlook.example/" + Marker, null));
        results.Add(await data.Actions!.SetCalendarLink(MarkerLink + new string('a', 2048), null));
        results.Add(await data.Actions!.SetCalendarLink(MarkerLink, new Confirmation()));
        Assert.Equal(
            [ActionKind.Refused, ActionKind.Refused, ActionKind.Refused, ActionKind.Done],
            results.Select(r => r.Kind).ToArray());
        Assert.Equal(ActionReason.NotConfirmed, results[0].Reason);
        Clean();

        // Removed.
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("button.calendar-link-remove")), Wait);
        await StaleClick.ClickAsync(cut, "button.calendar-link-remove");
        Clean();
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");
        Assert.Equal("Calendar link removed.", data.StatusBar.Text);
        Assert.False(File.Exists(LinkPath));
        Clean();
        await StaleClick.ClickAsync(cut, ".settings-panel button.close");
        Clean();

        Assert.All(results, r =>
        {
            Assert.DoesNotContain(Marker, r.Text, StringComparison.Ordinal);
            Assert.Equal("ActionResult", r.ToString());
        });
        Assert.NotEmpty(data.Http.Uris);
        Assert.All(data.Http.Uris, u => Assert.Contains(u, new[] { new Uri(MarkerLink), new Uri(OtherMarkerLink) }));

        async Task Views()
        {
            CalendarLinkView view = await data.State!.CalendarLinkSetting();
            Assert.Equal(CalendarLinkViewKind.Shown, view.Kind);
            Assert.DoesNotContain(Marker, view.Masked!, StringComparison.Ordinal);
            Assert.Equal("CalendarLinkView", view.ToString());
        }
    }

    // Builds the state and renders the panel once both sections have loaded.
    // 217 AC-2: without Outlook here the section says why, in grey, with no checkbox.
    [Theory]
    [InlineData("Unsupported", "Outlook is only available on Windows.")]
    [InlineData("NotInstalled", "Classic Outlook isn't installed. The new Outlook can't be read; use a calendar link instead.")]
    public async Task Outlook_NotAvailable_GreyLine_NoCheckbox(string availability, string text)
    {
        data.Outlook.Available = Enum.Parse<OutlookAvailability>(availability);

        IRenderedComponent<SettingsPanel> cut = await Show();

        IElement line = cut.Find(".outlook-state");
        Assert.Equal(text, line.TextContent);
        Assert.Contains("grey", line.ClassList);
        Assert.Empty(cut.FindAll("input.outlook-enabled"));
        Assert.Empty(cut.FindAll(".outlook-hint"));
    }

    // 217 AC-2: with classic Outlook the checkbox shows the stored value, with the grey hint.
    [Theory]
    [InlineData(null, false)]
    [InlineData("{\"outlook\":{\"enabled\":false}}", false)]
    [InlineData("{\"outlook\":{\"enabled\":true}}", true)]
    public async Task Outlook_Available_CheckboxShowsTheStoredValue(string? settings, bool expected)
    {
        if (settings is not null)
        {
            data.WriteFile(SettingsStore.FileName, settings);
        }

        IRenderedComponent<SettingsPanel> cut = await Show();

        IElement box = cut.Find("label.outlook-line input.outlook-enabled");
        Assert.Equal("checkbox", box.GetAttribute("type"));
        Assert.Equal(expected, box.HasAttribute("checked"));
        Assert.Equal("Read calendar from Outlook", cut.Find("label.outlook-line").TextContent.Trim());
        IElement hint = cut.Find(".outlook-hint");
        Assert.Equal(
            "Outlook may ask whether Context may access it. "
            + "The morning briefing saves today's appointments in a file in the briefings folder.",
            hint.TextContent);
        Assert.Contains("grey", hint.ClassList);
        Assert.Empty(cut.FindAll(".outlook-state"));
        Assert.Equal(0, data.Outlook.AppointmentCalls);
    }

    // 217 AC-2: toggling calls SetOutlookEnabled; Done shows Outlook on./off. in the accent colour and the box follows.
    [Fact]
    public async Task Outlook_Toggle_OnThenOff()
    {
        IRenderedComponent<SettingsPanel> cut = await Show();

        await StaleClick.ChangeAsync(cut, "input.outlook-enabled", new ChangeEventArgs { Value = true });

        Bar.WaitForAssertion(() =>
        {
            Assert.Equal("Outlook on.", data.StatusBar.Text);
        }, Wait);
        cut.WaitForAssertion(() =>
        {
            Assert.True(cut.Find("input.outlook-enabled").HasAttribute("checked"));
        }, Wait);
        Assert.Equal("accent", data.StatusBar.Css);
        Assert.Empty(cut.FindAll(".outlook-result"));
        Assert.True(new SettingsStore(data.Root).ReadOutlook());

        await StaleClick.ChangeAsync(cut, "input.outlook-enabled", new ChangeEventArgs { Value = false });

        Bar.WaitForAssertion(() =>
        {
            Assert.Equal("Outlook off.", data.StatusBar.Text);
        }, Wait);
        cut.WaitForAssertion(() =>
        {
            Assert.False(cut.Find("input.outlook-enabled").HasAttribute("checked"));
        }, Wait);
        Assert.False(new SettingsStore(data.Root).ReadOutlook());
    }

    // 217 AC-2: a broken settings.json shows the Failed text in red and stays as it is.
    [Fact]
    public async Task Outlook_Toggle_BrokenSettings_RedFailedText()
    {
        data.WriteFile(SettingsStore.FileName, "{\"savedSearches\":5}");
        string path = Path.Combine(data.Root, SettingsStore.FileName);
        byte[] before = File.ReadAllBytes(path);
        IRenderedComponent<SettingsPanel> cut = await Show();

        await StaleClick.ChangeAsync(cut, "input.outlook-enabled", new ChangeEventArgs { Value = true });

        cut.WaitForAssertion(
            () => Assert.Equal("Can't read settings.json. Nothing was saved.", data.StatusBar.Text),
            Wait);
        Assert.Equal("red", data.StatusBar.Css);
        Assert.False(cut.Find("input.outlook-enabled").HasAttribute("checked"));
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    // 244 AC-9: the Pasting section: the checkbox shows the stored value (unchecked by default and for an unreadable
    // file), with its label and the grey hint; showing it asks for no page title.
    [Theory]
    [InlineData(null, false)]
    [InlineData("{\"paste\":{\"fetchTitles\":false}}", false)]
    [InlineData("{\"paste\":{\"fetchTitles\":true}}", true)]
    [InlineData("not json", false)]
    public async Task Pasting_CheckboxShowsTheStoredValue(string? settings, bool expected)
    {
        if (settings is not null)
        {
            data.WriteFile(SettingsStore.FileName, settings);
        }

        IRenderedComponent<SettingsPanel> cut = await Show();

        IElement box = cut.Find("label.fetch-titles-line input.fetch-titles");
        Assert.Equal("checkbox", box.GetAttribute("type"));
        Assert.Equal(expected, box.HasAttribute("checked"));
        Assert.Equal("Fetch page titles for pasted links", cut.Find("label.fetch-titles-line").TextContent.Trim());
        IElement hint = cut.Find(".fetch-titles-hint");
        Assert.Equal("When on, Context downloads a pasted link's page to read its title.", hint.TextContent);
        Assert.Contains("grey", hint.ClassList);
        Assert.Equal(string.Empty, data.StatusBar.Text);
        Assert.Empty(cut.FindAll(".fetch-titles-result"));
        Assert.Equal(0, data.PageTitles.Calls);
    }

    // 986 AC-4: the Teams calls section: the checkbox shows the stored value (unchecked by default and for an unreadable
    // file), with its label and the grey hint; showing it writes nothing.
    [Theory]
    [InlineData(null, false)]
    [InlineData("{\"calls\":{\"notify\":false}}", false)]
    [InlineData("{\"calls\":{\"notify\":true}}", true)]
    [InlineData("not json", false)]
    public async Task TeamsCalls_CheckboxShowsTheStoredValue(string? settings, bool expected)
    {
        if (settings is not null)
        {
            data.WriteFile(SettingsStore.FileName, settings);
        }

        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root);
        IRenderedComponent<SettingsPanel> cut = await Show();

        IElement box = cut.Find("label.call-notify-line input.call-notify");
        Assert.Equal("checkbox", box.GetAttribute("type"));
        Assert.Equal(expected, box.HasAttribute("checked"));
        Assert.Equal("Notify when a Teams call starts", cut.Find("label.call-notify-line").TextContent.Trim());
        IElement hint = cut.Find(".call-notify-hint");
        Assert.Equal("Uses the start time of appointments with a Teams link. Context doesn't watch Teams.", hint.TextContent);
        Assert.Contains("grey", hint.ClassList);
        Assert.Contains(cut.FindAll(".settings-panel h3"), h => h.TextContent == "Teams calls");
        Assert.Equal(before, FileSnapshot.Take(data.Root));
    }

    // 986 AC-4: toggling saves "calls":{"notify":...} through SetCallNotify (other properties kept); the status bar
    // says so and the box follows; a broken file is not changed and the box stays unchecked.
    [Fact]
    public async Task TeamsCalls_Toggle_OnThenOff_KeepsOthers()
    {
        data.WriteFile(SettingsStore.FileName, "{\"theme\":\"dark\",\"paste\":{\"fetchTitles\":true}}");
        IRenderedComponent<SettingsPanel> cut = await Show();

        await StaleClick.ChangeAsync(cut, "input.call-notify", new ChangeEventArgs { Value = true });

        Bar.WaitForAssertion(() => Assert.Equal(DesktopActions.CallNotifyOnText, data.StatusBar.Text), Wait);
        cut.WaitForAssertion(() => Assert.True(cut.Find("input.call-notify").HasAttribute("checked")), Wait);
        SettingsStore store = new SettingsStore(data.Root);
        Assert.True(store.ReadCallNotify());
        Assert.True(store.ReadFetchTitles());
        Assert.Contains("\"theme\": \"dark\"", File.ReadAllText(Path.Combine(data.Root, SettingsStore.FileName)), StringComparison.Ordinal);

        await StaleClick.ChangeAsync(cut, "input.call-notify", new ChangeEventArgs { Value = false });

        Bar.WaitForAssertion(() => Assert.Equal(DesktopActions.CallNotifyOffText, data.StatusBar.Text), Wait);
        cut.WaitForAssertion(() => Assert.False(cut.Find("input.call-notify").HasAttribute("checked")), Wait);
        Assert.False(store.ReadCallNotify());
        Assert.True(store.ReadFetchTitles());
    }

    [Fact]
    public async Task TeamsCalls_Toggle_BrokenSettings_Unchanged_BoxBack()
    {
        data.WriteFile(SettingsStore.FileName, "{\"savedSearches\":5}");
        byte[] before = File.ReadAllBytes(Path.Combine(data.Root, SettingsStore.FileName));
        IRenderedComponent<SettingsPanel> cut = await Show();

        await StaleClick.ChangeAsync(cut, "input.call-notify", new ChangeEventArgs { Value = true });

        Bar.WaitForAssertion(() => Assert.Equal("Can't read settings.json. Nothing was saved.", data.StatusBar.Text), Wait);
        cut.WaitForAssertion(() => Assert.False(cut.Find("input.call-notify").HasAttribute("checked")), Wait);
        Assert.Equal(before, File.ReadAllBytes(Path.Combine(data.Root, SettingsStore.FileName)));
    }

    // 1005 AC-5, AC-11: the On this day section has three aria-pressed buttons (Off, Once a day, Every start), the
    // stored choice pressed (Once a day by default and for a file that can't be read), and the grey hint; showing it
    // writes nothing.
    [Theory]
    [InlineData(null, "on-this-day-daily")]
    [InlineData("{\"onThisDay\":{\"banner\":\"off\"}}", "on-this-day-off")]
    [InlineData("{\"onThisDay\":{\"banner\":\"always\"}}", "on-this-day-always")]
    [InlineData("not json", "on-this-day-daily")]
    public async Task OnThisDay_ShowsTheStoredChoice(string? settings, string pressed)
    {
        if (settings is not null)
        {
            data.WriteFile(SettingsStore.FileName, settings);
        }

        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root);
        IRenderedComponent<SettingsPanel> cut = await Show();

        IReadOnlyList<IElement> buttons = cut.FindAll(".on-this-day-choice[role=group] button");
        Assert.Equal(["Off", "Once a day", "Every start"], buttons.Select(b => b.TextContent).ToArray());
        Assert.Equal(["on-this-day-off", "on-this-day-daily", "on-this-day-always"], buttons.Select(b => b.ClassName ?? string.Empty).ToArray());
        Assert.Equal(
            buttons.Select(b => b.ClassName == pressed ? "true" : "false").ToArray(),
            buttons.Select(b => b.GetAttribute("aria-pressed")).ToArray());
        Assert.All(buttons, b => Assert.Equal("button", b.GetAttribute("type")));
        IElement hint = cut.Find(".on-this-day-hint");
        Assert.Equal(SettingsPanel.OnThisDayHintText, hint.TextContent);
        Assert.Contains("grey", hint.ClassList);
        Assert.Equal(before, FileSnapshot.Take(data.Root));
    }

    // 1005 AC-11: a click saves through SaveOnThisDayBanner (lastShown and other properties kept), moves the pressed
    // state and shows "On this day banner: <choice>." in the accent colour.
    [Fact]
    public async Task OnThisDay_Click_SavesAndMovesPressed()
    {
        data.WriteFile(SettingsStore.FileName, "{\"theme\":\"dark\",\"onThisDay\":{\"lastShown\":\"2026-10-29\"}}");
        IRenderedComponent<SettingsPanel> cut = await Show();

        await StaleClick.ClickAsync(cut, "button.on-this-day-always");

        Bar.WaitForAssertion(() => Assert.Equal("On this day banner: Every start.", data.StatusBar.Text), Wait);
        Assert.Equal("accent", data.StatusBar.Css);
        cut.WaitForAssertion(() => Assert.Equal("true", cut.Find("button.on-this-day-always").GetAttribute("aria-pressed")), Wait);
        Assert.Equal("false", cut.Find("button.on-this-day-daily").GetAttribute("aria-pressed"));
        Assert.Equal(
            new OnThisDaySetting(OnThisDayBannerChoice.Always, new DateOnly(2026, 10, 29)),
            new SettingsStore(data.Root).ReadOnThisDay());
        Assert.Contains("\"theme\": \"dark\"", File.ReadAllText(Path.Combine(data.Root, SettingsStore.FileName)), StringComparison.Ordinal);

        await StaleClick.ClickAsync(cut, "button.on-this-day-off");

        Bar.WaitForAssertion(() => Assert.Equal("On this day banner: Off.", data.StatusBar.Text), Wait);
        cut.WaitForAssertion(() => Assert.Equal("true", cut.Find("button.on-this-day-off").GetAttribute("aria-pressed")), Wait);
        Assert.Equal(OnThisDayBannerChoice.Off, new SettingsStore(data.Root).ReadOnThisDay().Banner);
    }

    // 1005 AC-11: a broken file is not changed, the status bar shows the red text and the pressed state stays.
    [Fact]
    public async Task OnThisDay_Click_BrokenSettings_RedUnchanged()
    {
        data.WriteFile(SettingsStore.FileName, "{\"savedSearches\":5}");
        byte[] before = File.ReadAllBytes(Path.Combine(data.Root, SettingsStore.FileName));
        IRenderedComponent<SettingsPanel> cut = await Show();

        await StaleClick.ClickAsync(cut, "button.on-this-day-off");

        Bar.WaitForAssertion(() => Assert.Equal("Can't read settings.json. Nothing was saved.", data.StatusBar.Text), Wait);
        Assert.Equal("red", data.StatusBar.Css);
        cut.WaitForAssertion(() => Assert.Equal("true", cut.Find("button.on-this-day-daily").GetAttribute("aria-pressed")), Wait);
        Assert.Equal("false", cut.Find("button.on-this-day-off").GetAttribute("aria-pressed"));
        Assert.Equal(before, File.ReadAllBytes(Path.Combine(data.Root, SettingsStore.FileName)));
    }

    // 244 AC-9: toggling saves through SetFetchTitles (other properties kept); Done shows Page titles on./off. in the
    // accent colour and the box follows.
    [Fact]
    public async Task Pasting_Toggle_OnThenOff_KeepsOthers()
    {
        data.WriteFile(SettingsStore.FileName, "{\"theme\":\"dark\",\"outlook\":{\"enabled\":true},\"savedSearches\":[{\"name\":\"Work\",\"query\":\"#work\"}]}");
        IRenderedComponent<SettingsPanel> cut = await Show();

        await StaleClick.ChangeAsync(cut, "input.fetch-titles", new ChangeEventArgs { Value = true });

        Bar.WaitForAssertion(() =>
        {
            Assert.Equal("Page titles on.", data.StatusBar.Text);
        }, Wait);
        cut.WaitForAssertion(() =>
        {
            Assert.True(cut.Find("input.fetch-titles").HasAttribute("checked"));
        }, Wait);
        Assert.Equal("accent", data.StatusBar.Css);
        SettingsStore store = new SettingsStore(data.Root);
        Assert.True(store.ReadFetchTitles());
        Assert.True(store.ReadOutlook());
        Assert.Single(store.ReadSavedSearches());
        Assert.Contains("\"theme\": \"dark\"", File.ReadAllText(Path.Combine(data.Root, SettingsStore.FileName)), StringComparison.Ordinal);

        await StaleClick.ChangeAsync(cut, "input.fetch-titles", new ChangeEventArgs { Value = false });

        Bar.WaitForAssertion(() =>
        {
            Assert.Equal("Page titles off.", data.StatusBar.Text);
        }, Wait);
        cut.WaitForAssertion(() =>
        {
            Assert.False(cut.Find("input.fetch-titles").HasAttribute("checked"));
        }, Wait);
        Assert.False(store.ReadFetchTitles());
        Assert.True(store.ReadOutlook());
        Assert.Equal(0, data.PageTitles.Calls);
    }

    // 244 AC-9: a broken settings.json shows the red text, the box stays unchecked, and the file is not changed.
    [Fact]
    public async Task Pasting_Toggle_BrokenSettings_RedText_BoxBack()
    {
        data.WriteFile(SettingsStore.FileName, "{\"savedSearches\":5}");
        string path = Path.Combine(data.Root, SettingsStore.FileName);
        byte[] before = File.ReadAllBytes(path);
        IRenderedComponent<SettingsPanel> cut = await Show();

        await StaleClick.ChangeAsync(cut, "input.fetch-titles", new ChangeEventArgs { Value = true });

        cut.WaitForAssertion(
            () => Assert.Equal("Can't save settings.json.", data.StatusBar.Text), Wait);
        Assert.Equal("red", data.StatusBar.Css);
        Assert.False(cut.Find("input.fetch-titles").HasAttribute("checked"));
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    // 244 AC-9: a folder that can't be written: the red text, and the box goes back to the stored (checked) value.
    [Fact]
    public async Task Pasting_Toggle_ReadOnlyFolder_RedText_BoxBack()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        data.WriteFile(SettingsStore.FileName, "{\"paste\":{\"fetchTitles\":true}}");
        string path = Path.Combine(data.Root, SettingsStore.FileName);
        byte[] before = File.ReadAllBytes(path);
        IRenderedComponent<SettingsPanel> cut = await Show();
        File.SetUnixFileMode(data.Root, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            if (CanWriteIn(data.Root))
            {
                // Running as root: the folder stays writable, nothing to check.
                return;
            }

            await StaleClick.ChangeAsync(cut, "input.fetch-titles", new ChangeEventArgs { Value = false });

            cut.WaitForAssertion(
                () => Assert.Equal("Can't save settings.json.", data.StatusBar.Text), Wait);
            Assert.Equal("red", data.StatusBar.Css);
            Assert.True(cut.Find("input.fetch-titles").HasAttribute("checked"));
            Assert.Equal(before, File.ReadAllBytes(path));
        }
        finally
        {
            File.SetUnixFileMode(data.Root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    // ---- 341: the theme ----

    private string SettingsPath => Path.Combine(data.Root, SettingsStore.FileName);

    private static readonly string[] ThemeButtons = ["button.theme-system", "button.theme-light", "button.theme-dark", "button.theme-cream"];

    // The aria-pressed values of System, Light, Dark and Cream (575), in order.
    private static string[] Pressed<T>(IRenderedComponent<T> cut)
        where T : IComponent =>
        ThemeButtons.Select(b => cut.Find(b).GetAttribute("aria-pressed") ?? "missing").ToArray();

    // 341 AC-3: Appearance is the first section: its heading, then a labelled group of plain buttons in order (575: four,
    // Cream last), exactly the saved one pressed, an empty status line and no new input.
    [Theory]
    [InlineData(null, 0)]
    [InlineData("{\"appearance\":{\"theme\":\"system\"}}", 0)]
    [InlineData("{\"appearance\":{\"theme\":\"light\"}}", 1)]
    [InlineData("{\"appearance\":{\"theme\":\"dark\"}}", 2)]
    [InlineData("{\"appearance\":{\"theme\":\"cream\"}}", 3)]
    [InlineData("{\"appearance\":{\"theme\":\"Dark\"}}", 0)]
    [InlineData("{\"appearance\":{\"theme\":\"Cream\"}}", 0)]
    [InlineData("{\"appearance\":{\"theme\":\"preset:dim-cream\"}}", 4)]
    [InlineData("{\"appearance\":{\"theme\":\"preset:nope\"}}", 0)]
    [InlineData("not json", 0)]
    public async Task Appearance_Section_GroupButtonsAndPressedState(string? settings, int pressed)
    {
        data.Outlook.Available = OutlookAvailability.Unsupported;
        if (settings is not null)
        {
            data.WriteFile(SettingsStore.FileName, settings);
        }

        IRenderedComponent<SettingsPanel> cut = await Show();

        IElement heading = cut.FindAll("h3")[0];
        Assert.Equal("Appearance", heading.TextContent);
        IElement group = cut.Find("div.theme-choice");
        Assert.Equal("theme-choice", heading.NextElementSibling!.ClassName);
        Assert.Equal("group", group.GetAttribute("role"));
        Assert.False(string.IsNullOrEmpty(heading.Id));
        Assert.Equal(heading.Id, group.GetAttribute("aria-labelledby"));
        Assert.Single(cut.FindAll("#" + heading.Id));
        IElement[] buttons = group.Children.ToArray();
        Assert.Equal(["BUTTON", "BUTTON", "BUTTON", "BUTTON", "BUTTON"], buttons.Select(b => b.TagName).ToArray());
        Assert.Equal(
            ["theme-system", "theme-light", "theme-dark", "theme-cream", "theme-preset"],
            buttons.Select(b => b.ClassName ?? string.Empty).ToArray());
        Assert.Equal(["System", "Light", "Dark", "Cream", "Dim Cream"], buttons.Select(b => b.TextContent).ToArray());
        Assert.Equal("dim-cream", buttons[4].GetAttribute("data-slug"));
        Assert.All(buttons, b => Assert.Equal("button", b.GetAttribute("type")));
        Assert.All(buttons, b => Assert.False(b.HasAttribute("disabled")));
        string[] expected = ["false", "false", "false", "false", "false"];
        expected[pressed] = "true";
        Assert.Equal(expected, buttons.Select(b => b.GetAttribute("aria-pressed") ?? "missing").ToArray());
        IElement result = Bar.Find(".main-status");
        Assert.Empty(cut.FindAll(".theme-result"));
        Assert.Equal("status", result.GetAttribute("role"));
        Assert.Equal(string.Empty, result.TextContent);
        Assert.Empty(group.QuerySelectorAll("input"));
        Assert.Equal(
            ["calendar-link-field", "call-notify", "fetch-titles", "screenshot-folder-field", "repository-field", "devops-enabled",
                "devops-url", "devops-token", "ai-enabled", "ai-budget", .. Enumerable.Repeat("ai-price", 8), "ai-key",
                "graph-name-field", "habit-name-field", "pro-key"],
            cut.FindAll("input").Select(i => i.ClassName!.Split(' ')[0]).ToArray());
    }

    // 341 AC-3: while the settings load (the key read is held, so the panel's Load can't finish) the section shows grey
    // Loading… and no buttons; once it finishes the buttons replace it.
    [Fact]
    public void Appearance_WhileLoading_GreyLoadingNoButtons()
    {
        using ManualResetEventSlim hold = new ManualResetEventSlim();
        data.Keys.DetailsHold = hold;
        data.CreateState();
        IRenderedComponent<SettingsPanel> cut;
        try
        {
            cut = data.Bunit.Render<SettingsPanel>();

            IElement state = cut.Find("p.theme-state");
            Assert.Equal("Loading…", state.TextContent);
            Assert.Contains("grey", state.ClassList);
            Assert.Equal("Appearance", state.PreviousElementSibling!.TextContent);
            Assert.Empty(cut.FindAll("div.theme-choice"));
            Assert.Empty(cut.FindAll("button.theme-system"));
        }
        finally
        {
            hold.Set();
        }

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("div.theme-choice")), Wait);
        Assert.Empty(cut.FindAll("p.theme-state"));
    }

    // 341 AC-4: clicking Light then Dark then (575) Cream then System saves each through SetTheme (other properties
    // kept), moves the pressed state, shows the accent line and has Main call setTheme once per save with the fixed name.
    [Fact]
    public async Task Appearance_Click_SavesMovesPressedAndAppliesTheme()
    {
        data.WriteFile(SettingsStore.FileName, "{\"paste\":{\"fetchTitles\":true}}");
        IRenderedComponent<Main> cut = await OpenSettingsInMain();
        Assert.Equal(["system"], data.Themes());

        (string Button, string Name, string Text, string[] Pressed)[] steps =
        [
            ("button.theme-light", "light", "Theme: Light.", ["false", "true", "false", "false"]),
            ("button.theme-dark", "dark", "Theme: Dark.", ["false", "false", "true", "false"]),
            ("button.theme-cream", "cream", "Theme: Cream.", ["false", "false", "false", "true"]),
            ("button.theme-system", "system", "Theme: System.", ["true", "false", "false", "false"]),
        ];
        List<string> applied = ["system"];
        await Settled(cut);
        foreach ((string button, string name, string text, string[] pressed) in steps)
        {
            await StaleClick.ClickAsync(cut, button);

            Bar.WaitForAssertion(() => Assert.Equal(text, data.StatusBar.Text), Wait);
            Assert.Equal("accent", data.StatusBar.Css);
            Assert.Equal(pressed, Pressed(cut));
            applied.Add(name);
            Assert.Equal(applied, data.Themes());
            Assert.Equal(Enum.Parse<AppTheme>(name, ignoreCase: true), new SettingsStore(data.Root).ReadTheme());
            Assert.True(new SettingsStore(data.Root).ReadFetchTitles());

            // 363: the save goes on to render the page again (OnThemeChanged, Load() and the state's reload), so the
            // next click waits until the page is settled.
            await Settled(cut);
        }
    }

    // 341 AC-4: clicking the pressed button does nothing: no save, no line, no setTheme.
    [Fact]
    public async Task Appearance_ClickPressed_DoesNothing()
    {
        data.WriteFile(SettingsStore.FileName, "{\"appearance\":{\"theme\":\"dark\"}}");
        IRenderedComponent<Main> cut = await OpenSettingsInMain();
        // The open Settings page is saved as the layout in the background (job 1156).
        LayoutSnapshot.WaitSaved(cut);
        byte[] before = File.ReadAllBytes(SettingsPath);
        int builds = data.State!.Builds;

        await StaleClick.ClickAsync(cut, "button.theme-dark");

        Assert.Equal(string.Empty, data.StatusBar.Text);
        Assert.Equal(["false", "false", "true", "false"], Pressed(cut));
        Assert.Equal(["dark"], data.Themes());
        Assert.Equal(before, File.ReadAllBytes(SettingsPath));
        Assert.Equal(builds, data.State.Builds);
    }

    // 341 AC-4: a broken settings.json (Failed) shows the red line, keeps the saved theme pressed, leaves the file
    // and calls no setTheme.
    [Fact]
    public async Task Appearance_BrokenSettings_RedLine_PressedStays_NoSetTheme()
    {
        data.WriteFile(SettingsStore.FileName, "{\"savedSearches\":5,\"appearance\":{\"theme\":\"light\"}}");
        IRenderedComponent<Main> cut = await OpenSettingsInMain();
        byte[] before = File.ReadAllBytes(SettingsPath);

        await StaleClick.ClickAsync(cut, "button.theme-dark");

        cut.WaitForAssertion(
            () => Assert.Equal(DesktopActions.SettingsNotSavedText, data.StatusBar.Text), Wait);
        Assert.Equal("red", data.StatusBar.Css);
        Assert.Equal(["false", "true", "false", "false"], Pressed(cut));
        Assert.Equal(["light"], data.Themes());
        Assert.Equal(before, File.ReadAllBytes(SettingsPath));
    }

    // 341 AC-4: a file that would be over 64 KiB (Refused) shows the red line, keeps the pressed state, writes nothing.
    [Fact]
    public async Task Appearance_TooLarge_RedLine_PressedStays_NoSetTheme()
    {
        data.WriteFile(SettingsStore.FileName, "{\"padding\":\"" + new string('x', 65_516) + "\"}");
        IRenderedComponent<Main> cut = await OpenSettingsInMain();
        byte[] before = File.ReadAllBytes(SettingsPath);

        await StaleClick.ClickAsync(cut, "button.theme-light");

        cut.WaitForAssertion(
            () => Assert.Equal(DesktopActions.SettingsNotSavedText, data.StatusBar.Text), Wait);
        Assert.Equal("red", data.StatusBar.Css);
        Assert.Equal(["true", "false", "false", "false"], Pressed(cut));
        Assert.Equal(["system"], data.Themes());
        Assert.Equal(before, File.ReadAllBytes(SettingsPath));
    }

    // 341 AC-4: a folder that can't be written (Failed) shows the red line and keeps the saved theme pressed.
    [Fact]
    public async Task Appearance_ReadOnlyFolder_RedLine_PressedStays()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        data.WriteFile(SettingsStore.FileName, "{\"appearance\":{\"theme\":\"dark\"}}");
        IRenderedComponent<SettingsPanel> cut = await Show();
        byte[] before = File.ReadAllBytes(SettingsPath);
        File.SetUnixFileMode(data.Root, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            if (CanWriteIn(data.Root))
            {
                // Running as root: the folder stays writable, nothing to check.
                return;
            }

            await StaleClick.ClickAsync(cut, "button.theme-system");

            cut.WaitForAssertion(
                () => Assert.Equal(DesktopActions.SettingsNotSavedText, data.StatusBar.Text), Wait);
            Assert.Equal("red", data.StatusBar.Css);
            Assert.Equal(["false", "false", "true", "false"], Pressed(cut));
            Assert.Equal(before, File.ReadAllBytes(SettingsPath));
        }
        finally
        {
            File.SetUnixFileMode(data.Root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    // 341 AC-4: while SetTheme runs all the buttons are disabled; afterwards they are enabled again.
    [Fact]
    public async Task Appearance_WhileSaving_ButtonsDisabled()
    {
        IRenderedComponent<SettingsPanel> cut = await Show();
        using ManualResetEventSlim entered = new ManualResetEventSlim();
        using ManualResetEventSlim release = new ManualResetEventSlim();
        data.Actions!.BeforeWrite = () =>
        {
            entered.Set();
            release.Wait(Wait);
        };

        Task click = StaleClick.ClickAsync(cut, "button.theme-dark");
        try
        {
            Assert.True(entered.Wait(Wait));
            cut.WaitForAssertion(
                () => Assert.All(ThemeButtons, b => Assert.True(cut.Find(b).HasAttribute("disabled"), b)), Wait);
        }
        finally
        {
            release.Set();
        }

        await click;
        Bar.WaitForAssertion(() => Assert.Equal("Theme: Dark.", data.StatusBar.Text), Wait);
        Assert.All(ThemeButtons, b => Assert.False(cut.Find(b).HasAttribute("disabled"), b));
        Assert.Equal(["false", "false", "true", "false"], Pressed(cut));
    }

    // ---- 579: custom themes ----

    private void WriteTheme(string slug, string json) =>
        data.WriteFile(Path.Combine(ThemeStore.FolderName, slug + ".json"), json);

    private string ThemeFile(string slug) => Path.Combine(data.Root, ThemeStore.FolderName, slug + ".json");

    // The arguments of the latest ContextEditor.setTheme call as JSON, for example ["dark",{"colours":{…}}].
    private string LastThemeCall() =>
        System.Text.Json.JsonSerializer.Serialize(data.JsCalls("ContextEditor.setTheme")[^1].Arguments);

    // Waits (each setTheme call releases ThemeSet once, bounded by Wait) until the latest call matches.
    private async Task<string> WaitForTheme(Func<string, bool> match)
    {
        while (true)
        {
            string last = LastThemeCall();
            if (match(last))
            {
                return last;
            }

            Assert.True(await data.ThemeSet.WaitAsync(Wait), "waited for a setTheme call to match; the latest was " + last);
        }
    }

    // 579 AC-5: the custom themes follow the four built-ins as buttons with their cleaned names, the chosen one is
    // pressed and applied; clicking another saves it and the page applies its base and colours.
    [Fact]
    public async Task CustomThemes_ButtonsAfterBuiltIns_PressedAndClickApplies()
    {
        WriteTheme("ocean", "{\"name\":\"Ocean\",\"base\":\"dark\",\"colours\":{\"accent\":\"#00aaff\"}}");
        WriteTheme("bay", "{\"name\":\"Bay\\nside\",\"base\":\"light\",\"colours\":{\"text\":\"#101010\"}}");
        data.WriteFile(SettingsStore.FileName, "{\"appearance\":{\"theme\":\"custom:ocean\"}}");
        IRenderedComponent<Main> cut = await OpenSettingsInMain();
        await Settled(cut);

        IElement[] buttons = cut.Find("div.theme-choice").Children.ToArray();
        Assert.Equal(
            ["theme-system", "theme-light", "theme-dark", "theme-cream", "theme-preset", "theme-custom", "theme-custom"],
            buttons.Select(b => b.ClassName ?? string.Empty).ToArray());
        Assert.Equal(["Bay side", "Ocean"], buttons[5..].Select(b => b.TextContent).ToArray());
        Assert.Equal(
            ["false", "false", "false", "false", "false", "false", "true"],
            buttons.Select(b => b.GetAttribute("aria-pressed") ?? "missing").ToArray());
        Assert.Equal(["Bay side", "Ocean"], cut.FindAll("li.theme-row .theme-name").Select(n => n.TextContent).ToArray());
        Assert.Equal("[\"dark\",{\"colours\":{\"accent\":\"#00aaff\"}}]", LastThemeCall());

        await StaleClick.ClickAsync(cut, "button.theme-custom[data-slug=\"bay\"]");

        Bar.WaitForAssertion(() => Assert.Equal("Theme: Bay side.", data.StatusBar.Text), Wait);
        Assert.Equal("accent", data.StatusBar.Css);
        Assert.Equal("true", cut.Find("button.theme-custom[data-slug=\"bay\"]").GetAttribute("aria-pressed"));
        await WaitForTheme(c => c == "[\"light\",{\"colours\":{\"text\":\"#101010\"}}]");
        Assert.Equal(ThemeChoice.Custom("bay"), new SettingsStore(data.Root).ReadThemeChoice());
        await Settled(cut);

        await StaleClick.ClickAsync(cut, "button.theme-light");

        Bar.WaitForAssertion(() => Assert.Equal("Theme: Light.", data.StatusBar.Text), Wait);
        await WaitForTheme(c => c == "[\"light\"]");
    }

    // 580 AC-6: Dim Cream follows Cream; clicking it stores preset:dim-cream, presses it, shows its line and has the
    // page apply Cream with its card colours; Cream then applies plain Cream. It has no row in the theme list.
    [Fact]
    public async Task Preset_DimCream_AfterCream_ClickStoresAndApplies()
    {
        WriteTheme("ocean", "{\"name\":\"Ocean\",\"base\":\"dark\"}");
        IRenderedComponent<Main> cut = await OpenSettingsInMain();
        await Settled(cut);
        Assert.Equal("false", cut.Find("button.theme-preset[data-slug=\"dim-cream\"]").GetAttribute("aria-pressed"));
        Assert.Equal(["Ocean"], cut.FindAll("li.theme-row .theme-name").Select(n => n.TextContent).ToArray());

        await StaleClick.ClickAsync(cut, "button.theme-preset[data-slug=\"dim-cream\"]");

        Bar.WaitForAssertion(() => Assert.Equal("Theme: Dim Cream.", data.StatusBar.Text), Wait);
        Assert.Equal("accent", data.StatusBar.Css);
        cut.WaitForAssertion(
            () => Assert.Equal("true", cut.Find("button.theme-preset[data-slug=\"dim-cream\"]").GetAttribute("aria-pressed")), Wait);
        Assert.Equal(["false", "false", "false", "false"], Pressed(cut));
        Assert.Equal(ThemeChoice.Preset("dim-cream"), new SettingsStore(data.Root).ReadThemeChoice());
        await WaitForTheme(c => c.StartsWith("[\"cream\",{\"cardColours\":{\"background\":\"#eee9df\"", StringComparison.Ordinal));
        Assert.Empty(cut.FindAll("li.theme-row[data-slug=\"dim-cream\"]"));
        Assert.False(File.Exists(ThemeFile("dim-cream")));
        await Settled(cut);

        await StaleClick.ClickAsync(cut, "button.theme-cream");

        Bar.WaitForAssertion(() => Assert.Equal("Theme: Cream.", data.StatusBar.Text), Wait);
        await WaitForTheme(c => c == "[\"cream\"]");
    }

    // 580 AC-7: New theme… can start from Dim Cream: the editor opens on Cream with its card colours, and Save writes
    // a new custom theme holding them; the preset stays.
    [Fact]
    public async Task NewTheme_FromPreset_CopiesDimCream()
    {
        IRenderedComponent<Main> cut = await OpenSettingsInMain();
        await Settled(cut);
        await StaleClick.ClickAsync(cut, "button.theme-new");

        await StaleClick.ClickAsync(cut, "button.base-theme-preset[data-slug=\"dim-cream\"]");
        Assert.Equal("true", cut.Find("button.base-theme-preset").GetAttribute("aria-pressed"));
        Assert.Equal("Dim Cream", cut.Find("button.base-theme-preset").TextContent);
        await StaleClick.InputAsync(cut, "input.theme-name-field", new ChangeEventArgs { Value = "Evening" });
        await StaleClick.ClickAsync(cut, "button.theme-new-next");

        Assert.Equal("Based on Cream.", cut.Find("p.theme-editor-base").TextContent);
        Assert.Equal("#eee9df", cut.Find("input.theme-card-colour-field[data-key=\"background\"]").GetAttribute("value"));
        Assert.Equal("#9f362d", cut.Find("input.theme-card-colour-field[data-key=\"accent\"]").GetAttribute("value"));
        Assert.Equal("#1e1e20", cut.Find("input.theme-colour-field[data-key=\"panel\"]").GetAttribute("value"));
        Assert.Empty(cut.FindAll("p.theme-contrast"));

        await StaleClick.ClickAsync(cut, "button.theme-save");

        Bar.WaitForAssertion(() => Assert.Equal("Theme: Evening.", data.StatusBar.Text), Wait);
        CustomTheme saved = new ThemeStore(data.Root).Read("evening")!;
        Assert.Equal(AppTheme.Cream, saved.Base);
        Assert.Empty(saved.Colours);
        Assert.Equal(ThemePresets.Find("dim-cream")!.CardColours, saved.CardColours);
        Assert.Equal(ThemeChoice.Custom("evening"), new SettingsStore(data.Root).ReadThemeChoice());
        Assert.Equal("Dim Cream", ThemePresets.Find("dim-cream")!.Name);
    }

    // 579 AC-5/AC-4: a chosen theme whose file is gone shows System pressed and applied.
    [Fact]
    public async Task CustomThemes_ChosenFileMissing_ShowsSystem()
    {
        data.WriteFile(SettingsStore.FileName, "{\"appearance\":{\"theme\":\"custom:gone\"}}");
        IRenderedComponent<Main> cut = await OpenSettingsInMain();
        await Settled(cut);

        Assert.Equal(["true", "false", "false", "false"], Pressed(cut));
        Assert.Empty(cut.FindAll("button.theme-custom"));
        Assert.Equal(["system"], data.Themes());
    }

    // 579 AC-6/AC-7: New theme… starting from a custom theme copies its base and colours; the pickers start at its
    // values (else the built-in ones), each change shows at once, nothing is written until Save, and Save writes the
    // file and chooses the new theme.
    [Fact]
    public async Task NewTheme_FromCustom_CopiesColours_PreviewsAndSaves()
    {
        WriteTheme(
            "ocean",
            "{\"name\":\"Ocean\",\"base\":\"cream\",\"colours\":{\"accent\":\"#00aaff\"},\"cardColours\":{\"background\":\"#fffff0\"}}");
        IRenderedComponent<Main> cut = await OpenSettingsInMain();
        await Settled(cut);

        await StaleClick.ClickAsync(cut, "button.theme-new");

        IElement[] bases = cut.Find("div.theme-base-choice").Children.ToArray();
        Assert.Equal(
            ["base-theme-system", "base-theme-light", "base-theme-dark", "base-theme-cream", "base-theme-preset", "base-theme-custom"],
            bases.Select(b => b.ClassName ?? string.Empty).ToArray());
        Assert.Equal(["true", "false", "false", "false", "false", "false"], bases.Select(b => b.GetAttribute("aria-pressed") ?? "missing").ToArray());
        await StaleClick.ClickAsync(cut, "button.base-theme-custom[data-slug=\"ocean\"]");
        Assert.Equal("true", cut.Find("button.base-theme-custom").GetAttribute("aria-pressed"));
        await StaleClick.InputAsync(cut, "input.theme-name-field", new ChangeEventArgs { Value = "Copy" });
        await StaleClick.ClickAsync(cut, "button.theme-new-next");

        Assert.Equal("Theme: Copy", cut.Find("div.theme-editor h4").TextContent);
        Assert.Equal("Based on Cream.", cut.Find("p.theme-editor-base").TextContent);
        IElement[] fields = cut.FindAll("input.theme-colour-field").ToArray();
        Assert.Equal(ThemeColours.Keys, fields.Select(f => f.GetAttribute("data-key") ?? "missing").ToArray());
        Assert.All(fields, f => Assert.Equal("color", f.GetAttribute("type")));
        Assert.Equal("Links and focus", fields[9].ParentElement!.TextContent.Trim());
        Assert.Equal("#00aaff", cut.Find("input.theme-colour-field[data-key=\"accent\"]").GetAttribute("value"));
        Assert.Equal("#1e1e20", cut.Find("input.theme-colour-field[data-key=\"panel\"]").GetAttribute("value"));
        IElement[] cards = cut.FindAll("input.theme-card-colour-field").ToArray();
        Assert.Equal(ThemeColours.Keys, cards.Select(f => f.GetAttribute("data-key") ?? "missing").ToArray());
        Assert.Equal("Cards: Background", cards[0].ParentElement!.TextContent.Trim());
        Assert.Equal("#fffff0", cards[0].GetAttribute("value"));
        Assert.Equal("#111111", cut.Find("input.theme-card-colour-field[data-key=\"text\"]").GetAttribute("value"));
        await WaitForTheme(c => c.StartsWith("[\"cream\",{", StringComparison.Ordinal)
            && c.Contains("\"accent\":\"#00aaff\"", StringComparison.Ordinal)
            && c.Contains("\"background\":\"#fffff0\"", StringComparison.Ordinal));

        await StaleClick.InputAsync(cut, "input.theme-colour-field[data-key=\"text\"]", new ChangeEventArgs { Value = "#ABCDEF" });

        await WaitForTheme(c => c.Contains("\"text\":\"#abcdef\"", StringComparison.Ordinal));
        Assert.False(File.Exists(ThemeFile("copy")));

        await StaleClick.ClickAsync(cut, "button.theme-save");

        Bar.WaitForAssertion(() => Assert.Equal("Theme: Copy.", data.StatusBar.Text), Wait);
        Assert.Equal("accent", data.StatusBar.Css);
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("div.theme-editor")), Wait);
        CustomTheme saved = new ThemeStore(data.Root).Read("copy")!;
        Assert.Equal(AppTheme.Cream, saved.Base);
        Assert.Equal(new Dictionary<string, string> { ["text"] = "#abcdef", ["accent"] = "#00aaff" }, saved.Colours);
        Assert.Equal(new Dictionary<string, string> { ["background"] = "#fffff0" }, saved.CardColours);
        Assert.Equal(ThemeChoice.Custom("copy"), new SettingsStore(data.Root).ReadThemeChoice());
        cut.WaitForAssertion(
            () => Assert.Equal("true", cut.Find("button.theme-custom[data-slug=\"copy\"]").GetAttribute("aria-pressed")), Wait);
    }

    // 579 AC-3/AC-6: Edit colours with a name that is not 1 to 60 characters shows the red line and opens no editor.
    [Fact]
    public async Task NewTheme_BadName_RedLine_NoEditor()
    {
        IRenderedComponent<Main> cut = await OpenSettingsInMain();
        await Settled(cut);
        await StaleClick.ClickAsync(cut, "button.theme-new");

        await StaleClick.InputAsync(cut, "input.theme-name-field", new ChangeEventArgs { Value = "   " });
        await StaleClick.ClickAsync(cut, "button.theme-new-next");

        Assert.Equal(DesktopActions.ThemeNameInvalidText, data.StatusBar.Text);
        Assert.Equal("red", data.StatusBar.Css);
        Assert.Empty(cut.FindAll("div.theme-editor"));
        Assert.NotEmpty(cut.FindAll("input.theme-name-field"));
        Assert.False(Directory.Exists(Path.Combine(data.Root, ThemeStore.FolderName)));
    }

    // 579 AC-7: a System base starts at the light values with no card set; Cancel writes nothing and puts the saved
    // theme back.
    [Fact]
    public async Task Editor_SystemBase_LightValues_CancelRestores()
    {
        IRenderedComponent<Main> cut = await OpenSettingsInMain();
        await Settled(cut);
        await StaleClick.ClickAsync(cut, "button.theme-new");
        await StaleClick.InputAsync(cut, "input.theme-name-field", new ChangeEventArgs { Value = "Plain" });
        await StaleClick.ClickAsync(cut, "button.theme-new-next");

        Assert.Equal("Based on System.", cut.Find("p.theme-editor-base").TextContent);
        Assert.Equal("#ffffff", cut.Find("input.theme-colour-field[data-key=\"background\"]").GetAttribute("value"));
        Assert.Equal("#1d1d1f", cut.Find("input.theme-colour-field[data-key=\"text\"]").GetAttribute("value"));
        Assert.Empty(cut.FindAll("input.theme-card-colour-field"));
        await StaleClick.InputAsync(cut, "input.theme-colour-field[data-key=\"accent\"]", new ChangeEventArgs { Value = "#123456" });
        await WaitForTheme(c => c.StartsWith("[\"system\",{", StringComparison.Ordinal) && c.Contains("#123456", StringComparison.Ordinal));

        await StaleClick.ClickAsync(cut, "button.theme-cancel");

        await WaitForTheme(c => c == "[\"system\"]");
        Assert.Empty(cut.FindAll("div.theme-editor"));
        Assert.False(Directory.Exists(Path.Combine(data.Root, ThemeStore.FolderName)));
        // Only the open Settings page is saved (job 1156).
        LayoutSnapshot.WaitSaved(cut);
        Assert.Equal("{}", LayoutSnapshot.Settings(data.Root));
    }

    // 579 AC-7: leaving Settings while the editor previews colours puts the saved theme back.
    [Fact]
    public async Task Editor_LeavingSettings_RestoresSavedTheme()
    {
        data.WriteFile(SettingsStore.FileName, "{\"appearance\":{\"theme\":\"dark\"}}");
        IRenderedComponent<Main> cut = await OpenSettingsInMain();
        await Settled(cut);
        await StaleClick.ClickAsync(cut, "button.theme-new");
        await StaleClick.InputAsync(cut, "input.theme-name-field", new ChangeEventArgs { Value = "Plain" });
        await StaleClick.ClickAsync(cut, "button.theme-new-next");
        await StaleClick.InputAsync(cut, "input.theme-colour-field[data-key=\"accent\"]", new ChangeEventArgs { Value = "#123456" });
        await WaitForTheme(c => c.Contains("#123456", StringComparison.Ordinal));

        await StaleClick.ClickAsync(cut, ".settings-panel button.close");

        await WaitForTheme(c => c == "[\"dark\"]");
        Assert.False(Directory.Exists(Path.Combine(data.Root, ThemeStore.FolderName)));
    }

    // 579 AC-8: a pair below 4.5:1 shows a yellow line naming it and its ratio; Save stays enabled.
    [Fact]
    public async Task Editor_LowContrast_WarnsAndSaveStaysEnabled()
    {
        IRenderedComponent<Main> cut = await OpenSettingsInMain();
        await Settled(cut);
        await StaleClick.ClickAsync(cut, "button.theme-new");
        await StaleClick.ClickAsync(cut, "button.base-theme-light");
        await StaleClick.InputAsync(cut, "input.theme-name-field", new ChangeEventArgs { Value = "Low" });
        await StaleClick.ClickAsync(cut, "button.theme-new-next");
        Assert.Empty(cut.FindAll("p.theme-contrast"));

        await StaleClick.InputAsync(cut, "input.theme-colour-field[data-key=\"text\"]", new ChangeEventArgs { Value = "#888888" });

        // 583: the sidebar and todo text follow Text, so their pairs warn too.
        cut.WaitForAssertion(() => Assert.Equal(
            [
                "Low contrast: Text on Background 3.5:1 (needs 4.5:1).",
                "Low contrast: Text on Panel 3.2:1 (needs 4.5:1).",
                "Low contrast: Sidebar text on Background 3.5:1 (needs 4.5:1).",
                "Low contrast: Todo text on Background 3.5:1 (needs 4.5:1).",
            ],
            cut.FindAll("p.theme-contrast").Select(p => p.TextContent).ToArray()), Wait);
        Assert.All(cut.FindAll("p.theme-contrast"), p => Assert.Contains("yellow", p.ClassList));
        Assert.All(cut.FindAll("p.theme-contrast"), p =>
        {
            Assert.Equal("status", p.ParentElement?.GetAttribute("role"));
            Assert.Equal("polite", p.ParentElement?.GetAttribute("aria-live"));
        });
        Assert.False(cut.Find("button.theme-save").HasAttribute("disabled"));
    }

    // 583 AC-7: one picker per key in Keys order, frame and cards, with the new keys' labels; a yellow on the Light
    // base below 4.5:1 warns with its pair, on a line that keeps the class yellow.
    [Fact]
    public async Task Editor_NewKeys_LabelsInOrder_YellowWarns()
    {
        IRenderedComponent<Main> cut = await OpenSettingsInMain();
        await Settled(cut);
        await StaleClick.ClickAsync(cut, "button.theme-new");
        await StaleClick.ClickAsync(cut, "button.base-theme-cream");
        await StaleClick.InputAsync(cut, "input.theme-name-field", new ChangeEventArgs { Value = "Keys" });
        await StaleClick.ClickAsync(cut, "button.theme-new-next");

        IElement[] fields = cut.FindAll("input.theme-colour-field").ToArray();
        IElement[] cards = cut.FindAll("input.theme-card-colour-field").ToArray();
        Assert.Equal(ThemeColours.Keys, fields.Select(f => f.GetAttribute("data-key") ?? "missing").ToArray());
        Assert.Equal(ThemeColours.Keys, cards.Select(f => f.GetAttribute("data-key") ?? "missing").ToArray());
        string Label(IElement field) => field.ParentElement!.TextContent.Trim();
        (string Key, string Label)[] added =
        [
            ("sidebar-text", "Sidebar text"), ("todo-text", "Todo text"), ("red", "Red (errors)"), ("yellow", "Yellow (warnings)"),
        ];
        foreach ((string key, string label) in added)
        {
            Assert.Equal(label, Label(cut.Find($"input.theme-colour-field[data-key=\"{key}\"]")));
            Assert.Equal("Cards: " + label, Label(cut.Find($"input.theme-card-colour-field[data-key=\"{key}\"]")));
        }

        Assert.Equal("#8a6100", cut.Find("input.theme-card-colour-field[data-key=\"yellow\"]").GetAttribute("value"));
        Assert.Equal("#ff453a", cut.Find("input.theme-colour-field[data-key=\"red\"]").GetAttribute("value"));
        Assert.Empty(cut.FindAll("p.theme-contrast"));
        await StaleClick.ClickAsync(cut, "button.theme-cancel");
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("div.theme-editor")), Wait);

        await StaleClick.ClickAsync(cut, "button.theme-new");
        await StaleClick.ClickAsync(cut, "button.base-theme-light");
        await StaleClick.InputAsync(cut, "input.theme-name-field", new ChangeEventArgs { Value = "Bright" });
        await StaleClick.ClickAsync(cut, "button.theme-new-next");
        await StaleClick.InputAsync(cut, "input.theme-colour-field[data-key=\"yellow\"]", new ChangeEventArgs { Value = "#ffd60a" });

        cut.WaitForAssertion(() => Assert.Equal(
            ["Low contrast: Yellow on Background 1.4:1 (needs 4.5:1).", "Low contrast: Yellow on Panel 1.2:1 (needs 4.5:1)."],
            cut.FindAll("p.theme-contrast").Select(p => p.TextContent).ToArray()), Wait);
        Assert.All(cut.FindAll("p.theme-contrast"), p => Assert.Contains("yellow", p.ClassList));
    }

    // 583 AC-3: changing Text moves the untouched Sidebar text picker; once Sidebar text was changed it keeps its own
    // value. Saving writes text and the changed sidebar text, never the untouched todo text.
    [Fact]
    public async Task Editor_DerivedPickers_FollowTextUntilChanged_SaveWritesOnlyChanged()
    {
        IRenderedComponent<Main> cut = await OpenSettingsInMain();
        await Settled(cut);
        await StaleClick.ClickAsync(cut, "button.theme-new");
        await StaleClick.ClickAsync(cut, "button.base-theme-dark");
        await StaleClick.InputAsync(cut, "input.theme-name-field", new ChangeEventArgs { Value = "Follow" });
        await StaleClick.ClickAsync(cut, "button.theme-new-next");
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("div.theme-editor input.theme-colour-field")), Wait);
        string Value(string key) => cut.Find($"input.theme-colour-field[data-key=\"{key}\"]").GetAttribute("value") ?? "missing";
        Assert.Equal("#f5f5f7", Value("sidebar-text"));

        await StaleClick.InputAsync(cut, "input.theme-colour-field[data-key=\"text\"]", new ChangeEventArgs { Value = "#EEEEEE" });

        cut.WaitForAssertion(() => Assert.Equal(["#eeeeee", "#eeeeee"], new[] { Value("sidebar-text"), Value("todo-text") }), Wait);

        await StaleClick.InputAsync(cut, "input.theme-colour-field[data-key=\"sidebar-text\"]", new ChangeEventArgs { Value = "#cccccc" });
        cut.WaitForAssertion(() => Assert.Equal("#cccccc", Value("sidebar-text")), Wait);
        await StaleClick.InputAsync(cut, "input.theme-colour-field[data-key=\"text\"]", new ChangeEventArgs { Value = "#dddddd" });

        cut.WaitForAssertion(() => Assert.Equal("#dddddd", Value("todo-text")), Wait);
        Assert.Equal("#cccccc", Value("sidebar-text"));

        await StaleClick.ClickAsync(cut, "button.theme-save");

        Bar.WaitForAssertion(() => Assert.Equal("Theme: Follow.", data.StatusBar.Text), Wait);
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("div.theme-editor")), Wait);
        System.Text.Json.Nodes.JsonObject written = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(ThemeFile("follow")))!["colours"]!.AsObject();
        Assert.Equal(["text", "sidebar-text"], written.Select(p => p.Key).ToArray());
        Assert.Equal("#dddddd", (string?)written["text"]);
        Assert.Equal("#cccccc", (string?)written["sidebar-text"]);
    }

    // 583 AC-3: a theme whose only change is Text saves no derived key.
    [Fact]
    public async Task Editor_OnlyTextChanged_SavesNoDerivedKeys()
    {
        IRenderedComponent<Main> cut = await OpenSettingsInMain();
        await Settled(cut);
        await StaleClick.ClickAsync(cut, "button.theme-new");
        await StaleClick.ClickAsync(cut, "button.base-theme-light");
        await StaleClick.InputAsync(cut, "input.theme-name-field", new ChangeEventArgs { Value = "Text only" });
        await StaleClick.ClickAsync(cut, "button.theme-new-next");
        await StaleClick.InputAsync(cut, "input.theme-colour-field[data-key=\"text\"]", new ChangeEventArgs { Value = "#101010" });
        await WaitForTheme(c => c.Contains("\"sidebar-text\":\"#101010\"", StringComparison.Ordinal));

        await StaleClick.ClickAsync(cut, "button.theme-save");

        Bar.WaitForAssertion(() => Assert.Equal("Theme: Text only.", data.StatusBar.Text), Wait);
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("div.theme-editor")), Wait);
        Assert.Equal(new Dictionary<string, string> { ["text"] = "#101010" }, new ThemeStore(data.Root).Read("text-only")!.Colours);
        System.Text.Json.Nodes.JsonObject written = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(ThemeFile("text-only")))!["colours"]!.AsObject();
        Assert.Equal(["text"], written.Select(p => p.Key).ToArray());
    }

    // 579 nit: the rename field starts with the cleaned, one-line name, not the raw name from the file.
    [Fact]
    public async Task CustomTheme_Rename_StartsWithCleanedName()
    {
        WriteTheme("bay", "{\"name\":\"Bay\\nside\",\"base\":\"light\",\"colours\":{\"text\":\"#101010\"}}");
        IRenderedComponent<Main> cut = await OpenSettingsInMain();
        await Settled(cut);

        await StaleClick.ClickAsync(cut, "li.theme-row[data-slug=\"bay\"] button.theme-rename");

        Assert.Equal("Bay side", cut.Find("input.theme-rename-field").GetAttribute("value"));
    }

    // 579 AC-9: Edit opens the theme's colours; Rename changes the name and keeps slug and file; Delete asks, then
    // removes the file, leaves settings.json and shows System.
    [Fact]
    public async Task CustomTheme_EditRenameDelete()
    {
        WriteTheme("ocean", "{\"name\":\"Ocean\",\"base\":\"dark\",\"colours\":{\"accent\":\"#00aaff\"}}");
        data.WriteFile(SettingsStore.FileName, "{\"appearance\":{\"theme\":\"custom:ocean\"}}");
        IRenderedComponent<Main> cut = await OpenSettingsInMain();
        await Settled(cut);

        await StaleClick.ClickAsync(cut, "li.theme-row[data-slug=\"ocean\"] button.theme-rename");
        Assert.Equal("Ocean", cut.Find("input.theme-rename-field").GetAttribute("value"));
        await StaleClick.InputAsync(cut, "input.theme-rename-field", new ChangeEventArgs { Value = "Deep sea" });
        await StaleClick.KeyDownAsync(cut, "input.theme-rename-field", new KeyboardEventArgs { Key = "Enter" });

        Bar.WaitForAssertion(() => Assert.Equal("Renamed theme to Deep sea.", data.StatusBar.Text), Wait);
        cut.WaitForAssertion(() => Assert.Equal("Deep sea", cut.Find("li.theme-row .theme-name").TextContent), Wait);
        Assert.Equal("Deep sea", cut.Find("button.theme-custom[data-slug=\"ocean\"]").TextContent);
        Assert.Equal("Deep sea", new ThemeStore(data.Root).Read("ocean")!.Name);
        Assert.Equal(["ocean.json"], Directory.GetFiles(Path.Combine(data.Root, ThemeStore.FolderName)).Select(Path.GetFileName));
        await Settled(cut);

        await StaleClick.ClickAsync(cut, "li.theme-row[data-slug=\"ocean\"] button.theme-edit");
        Assert.Equal("Theme: Deep sea", cut.Find("div.theme-editor h4").TextContent);
        Assert.Equal("#00aaff", cut.Find("input.theme-colour-field[data-key=\"accent\"]").GetAttribute("value"));
        Assert.Equal("#242426", cut.Find("input.theme-colour-field[data-key=\"panel\"]").GetAttribute("value"));
        await StaleClick.ClickAsync(cut, "button.theme-cancel");
        await Settled(cut);

        byte[] settingsBefore = File.ReadAllBytes(SettingsPath);
        await StaleClick.ClickAsync(cut, "button.theme-delete");
        Assert.Equal("Delete the theme Deep sea? Its file is removed.", cut.Find("[role=dialog] .question").TextContent);
        await StaleClick.ClickAsync(cut, "[role=dialog] button.cancel");
        Assert.True(File.Exists(ThemeFile("ocean")));
        await StaleClick.ClickAsync(cut, "button.theme-delete");
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");

        Bar.WaitForAssertion(() => Assert.Equal("Deleted theme Deep sea.", data.StatusBar.Text), Wait);
        Assert.False(File.Exists(ThemeFile("ocean")));
        Assert.Equal(settingsBefore, File.ReadAllBytes(SettingsPath));
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("button.theme-custom")), Wait);
        Assert.Equal(["true", "false", "false", "false"], Pressed(cut));
        await WaitForTheme(c => c == "[\"system\"]");
    }

    // 579 AC-11: a theme file changed or added outside the app: after the state's refresh the list and the applied
    // colours follow it.
    [Fact]
    public async Task CustomTheme_FileChangedOutside_ListAndColoursFollow()
    {
        WriteTheme("ocean", "{\"name\":\"Ocean\",\"base\":\"dark\",\"colours\":{\"accent\":\"#00aaff\"}}");
        data.WriteFile(SettingsStore.FileName, "{\"appearance\":{\"theme\":\"custom:ocean\"}}");
        IRenderedComponent<Main> cut = await OpenSettingsInMain();
        await Settled(cut);

        WriteTheme("ocean", "{\"name\":\"Ocean\",\"base\":\"dark\",\"colours\":{\"accent\":\"#ff0000\"}}");
        WriteTheme("bay", "{\"name\":\"Bay\",\"base\":\"light\"}");
        await data.State!.Refresh();

        await WaitForTheme(c => c == "[\"dark\",{\"colours\":{\"accent\":\"#ff0000\"}}]");
        cut.WaitForAssertion(
            () => Assert.Equal(["Bay", "Ocean"], cut.FindAll("button.theme-custom").Select(b => b.TextContent).ToArray()), Wait);
    }

    // 663 AC-7: opening Main with a saved Cream theme gives the running icon Cream's accent, and only that one (Main
    // may apply the saved theme more than once).
    [Fact]
    public async Task AppIcon_SavedCream_ShowsCreamsAccent()
    {
        data.WriteFile(SettingsStore.FileName, "{\"appearance\":{\"theme\":\"cream\"}}");
        IRenderedComponent<Main> cut = await OpenSettingsInMain();

        await WaitForAccent("#ff6a5c");
        await Settled(cut);

        Assert.All(data.AppIcon.Accents, a => Assert.Equal("#ff6a5c", a));
    }

    // 663 AC-8: choosing Dark after Cream gives the icon #63b8ff; saving an edited custom theme gives its new accent; a
    // colour changed in the editor without saving (a preview) gives the icon nothing.
    [Fact]
    public async Task AppIcon_FollowsSavedThemes_NotPreviews()
    {
        WriteTheme("ocean", "{\"name\":\"Ocean\",\"base\":\"dark\",\"colours\":{\"accent\":\"#00aaff\"}}");
        data.WriteFile(SettingsStore.FileName, "{\"appearance\":{\"theme\":\"cream\"}}");
        IRenderedComponent<Main> cut = await OpenSettingsInMain();
        await WaitForAccent("#ff6a5c");
        await Settled(cut);

        await StaleClick.ClickAsync(cut, "button.theme-dark");

        Bar.WaitForAssertion(() => Assert.Equal("Theme: Dark.", data.StatusBar.Text), Wait);
        await WaitForAccent("#63b8ff");
        await Settled(cut);

        await StaleClick.ClickAsync(cut, "button.theme-custom[data-slug=\"ocean\"]");
        Bar.WaitForAssertion(() => Assert.Equal("Theme: Ocean.", data.StatusBar.Text), Wait);
        await WaitForAccent("#00aaff");
        await Settled(cut);

        await StaleClick.ClickAsync(cut, "li.theme-row[data-slug=\"ocean\"] button.theme-edit");
        await StaleClick.InputAsync(cut, "input.theme-colour-field[data-key=\"accent\"]", new ChangeEventArgs { Value = "#123456" });
        await WaitForTheme(c => c.Contains("#123456", StringComparison.Ordinal));
        await Settled(cut);
        Assert.DoesNotContain("#123456", data.AppIcon.Accents);
        Assert.Equal("#00aaff", data.AppIcon.Accents[^1]);

        await StaleClick.ClickAsync(cut, "button.theme-save");

        Bar.WaitForAssertion(() => Assert.Equal("Theme: Ocean.", data.StatusBar.Text), Wait);
        await WaitForAccent("#123456");
        Assert.Equal("#123456", new ThemeStore(data.Root).Read("ocean")!.Colours["accent"]);
    }

    // 663 AC-9: an icon that throws changes nothing on the page: the theme still applies and only the theme's own line
    // shows.
    [Fact]
    public async Task AppIcon_Throws_ThemeStillApplies_NoErrorLine()
    {
        data.AppIcon.Throws = new InvalidOperationException("no dock");
        data.WriteFile(SettingsStore.FileName, "{\"appearance\":{\"theme\":\"light\"}}");
        IRenderedComponent<Main> cut = await OpenSettingsInMain();
        Assert.True(await data.AppIcon.Calls.WaitAsync(Wait));
        await Settled(cut);
        Assert.Equal(string.Empty, data.StatusBar.Text);

        await StaleClick.ClickAsync(cut, "button.theme-dark");

        Bar.WaitForAssertion(() => Assert.Equal("Theme: Dark.", data.StatusBar.Text), Wait);
        await WaitForAccent("#63b8ff");
        await Settled(cut);
        Assert.Equal(["light", "dark"], data.Themes());
        Assert.Equal("Theme: Dark.", data.StatusBar.Text);
        Assert.Equal("accent", data.StatusBar.Css);
    }

    // Waits (each icon call releases FakeAppIcon.Calls once, bounded by Wait) until the latest accent is the given one.
    private async Task WaitForAccent(string accent)
    {
        while (data.AppIcon.Accents is not [.., string last] || last != accent)
        {
            Assert.True(
                await data.AppIcon.Calls.WaitAsync(Wait),
                "waited for the icon to show " + accent + "; it showed " + string.Join(", ", data.AppIcon.Accents));
        }
    }

    // 363: the theme buttons are enabled, nothing shows Loading…, every state reload has finished and the renderer has
    // nothing left queued.
    private async Task Settled(IRenderedComponent<Main> cut)
    {
        cut.WaitForAssertion(() =>
        {
            Assert.All(ThemeButtons, b => Assert.False(cut.Find(b).HasAttribute("disabled"), b));
            Assert.DoesNotContain("Loading…", cut.Markup, StringComparison.Ordinal);
        }, Wait);
        await data.State!.ReloadsSettled().WaitAsync(Wait);
        await cut.InvokeAsync(() => { });
    }

    // Renders Main, waits for its first setTheme and for every load of the page, then opens Settings and waits until
    // nothing on the page shows Loading….
    private async Task<IRenderedComponent<Main>> OpenSettingsInMain()
    {
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        Assert.True(await data.ThemeSet.WaitAsync(Wait));
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup, StringComparison.Ordinal), Wait);
        await StaleClick.ClickAsync(cut, "button.settings-open");
        cut.WaitForAssertion(() =>
        {
            Assert.NotEmpty(cut.FindAll(".settings-panel div.theme-choice"));
            Assert.DoesNotContain("Loading…", cut.Markup, StringComparison.Ordinal);
        }, Wait);
        return cut;
    }

    private static bool CanWriteIn(string folder)
    {
        string probe = Path.Combine(folder, "probe-" + Guid.NewGuid().ToString("N"));
        try
        {
            File.WriteAllText(probe, "x");
            File.Delete(probe);
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }
    }

    // 260 AC-10: on macOS the section names the hotkey; elsewhere it says the hotkey works on macOS only.
    [Theory]
    [InlineData(true, "Press Control+Option+Shift+S to add a screen area to the inbox.")]
    [InlineData(false, "The screenshot hotkey works on macOS. On Windows, set the folder to the Snipping Tool's screenshots folder.")]
    public async Task Screenshots_HotkeyLineFollowsTheOs(bool isMac, string text)
    {
        data.IsMac = isMac;

        IRenderedComponent<SettingsPanel> cut = await Show();

        IElement line = cut.Find(".screenshot-hotkey");
        Assert.Equal(text, line.TextContent);
        Assert.Contains("grey", line.ClassList);
    }

    // 282 AC-10: on macOS the section names the bar's hotkey; elsewhere it says the bar is only on macOS.
    [Theory]
    [InlineData(true, "Press Control+Option+Space anywhere to open the command bar.")]
    [InlineData(false, "The command bar is only on macOS.")]
    public async Task CommandBar_HotkeyLineFollowsTheOs(bool isMac, string text)
    {
        data.IsMac = isMac;

        IRenderedComponent<SettingsPanel> cut = await Show();

        cut.WaitForAssertion(() => Assert.Contains("Command bar", cut.FindAll("h3").Select(h => h.TextContent)), Wait);
        IElement line = cut.Find(".command-bar-hotkey");
        Assert.Equal(text, line.TextContent);
        Assert.Contains("grey", line.ClassList);
        Assert.Empty(cut.FindAll(".command-bar-times"));
    }

    // 260 AC-8, AC-9: no folder: the grey line, the field, Save folder and no Remove folder.
    [Fact]
    public async Task Screenshots_NoFolder_GreyLineFieldAndSave()
    {
        IRenderedComponent<SettingsPanel> cut = await Show();

        IElement line = cut.Find(".screenshot-folder-state");
        Assert.Equal(SettingsPanel.ScreenshotNotSetText, line.TextContent);
        Assert.Contains("grey", line.ClassList);
        IElement field = cut.Find("input.screenshot-folder-field");
        Assert.Equal("text", field.GetAttribute("type"));
        Assert.Equal("Screenshot folder", field.GetAttribute("aria-label"));
        Assert.Equal("1024", field.GetAttribute("maxlength"));
        Assert.Equal("Save folder", cut.Find("button.screenshot-folder-save").TextContent);
        Assert.Empty(cut.FindAll("button.screenshot-folder-remove"));
        Assert.Empty(cut.FindAll(".screenshot-result"));
    }

    // 260 AC-8: a broken screenshots value shows the red line.
    [Fact]
    public async Task Screenshots_BrokenSetting_RedLine()
    {
        data.WriteFile(SettingsStore.FileName, "{\"screenshots\":{\"folder\":42}}");

        IRenderedComponent<SettingsPanel> cut = await Show();

        IElement line = cut.Find(".screenshot-folder-state");
        Assert.Equal("Can't read the screenshot folder setting.", line.TextContent);
        Assert.Contains("red", line.ClassList);
        Assert.NotNull(cut.Find("button.screenshot-folder-remove"));
    }

    // 260 AC-9: a saved folder that is gone shows its path and the red Folder not found.; nothing creates it.
    [Fact]
    public async Task Screenshots_FolderGone_ShownNotFoundNotCreated()
    {
        string folder = data.Outside("gone");
        Directory.CreateDirectory(data.Root);
        new SettingsStore(data.Root).SaveScreenshotFolder(folder);

        IRenderedComponent<SettingsPanel> cut = await Show();

        Assert.Equal("Folder: " + folder, cut.Find(".screenshot-folder-state").TextContent);
        IElement missing = cut.Find(".screenshot-folder-missing");
        Assert.Equal("Folder not found.", missing.TextContent);
        Assert.Contains("red", missing.ClassList);
        Assert.Equal("status", missing.GetAttribute("role"));
        Assert.False(Directory.Exists(folder));
    }

    // 260 AC-8, AC-9: Save (button and Enter) stores the folder, shows it and clears the field; Remove takes it out.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Screenshots_SaveThenRemove(bool enter)
    {
        string folder = data.Outside("shots");
        Directory.CreateDirectory(folder);
        IRenderedComponent<SettingsPanel> cut = await Show();

        await StaleClick.InputAsync(cut, "input.screenshot-folder-field", new ChangeEventArgs { Value = folder });
        if (enter)
        {
            await StaleClick.KeyDownAsync(cut, "input.screenshot-folder-field", new KeyboardEventArgs { Key = "Enter" });
        }
        else
        {
            await StaleClick.ClickAsync(cut, "button.screenshot-folder-save");
        }

        Bar.WaitForAssertion(() =>
        {
            Assert.Equal("Screenshot folder saved.", data.StatusBar.Text);
        }, Wait);
        cut.WaitForAssertion(() =>
        {
            Assert.Equal("Folder: " + folder, cut.Find(".screenshot-folder-state").TextContent);
        }, Wait);
        Assert.Equal("accent", data.StatusBar.Css);
        Assert.Empty(cut.FindAll(".screenshot-folder-missing"));
        Assert.Equal(folder, new SettingsStore(data.Root).ReadScreenshotFolder());

        await StaleClick.ClickAsync(cut, "button.screenshot-folder-remove");

        Bar.WaitForAssertion(() =>
        {
            Assert.Equal("Screenshot folder removed.", data.StatusBar.Text);
        }, Wait);
        cut.WaitForAssertion(() =>
        {
            Assert.Equal(SettingsPanel.ScreenshotNotSetText, cut.Find(".screenshot-folder-state").TextContent);
        }, Wait);
        Assert.Null(new SettingsStore(data.Root).ReadScreenshotFolder());
    }

    // 260 AC-8: a refused folder shows its text in red and writes nothing.
    [Fact]
    public async Task Screenshots_RelativeFolder_RedTextNothingWritten()
    {
        IRenderedComponent<SettingsPanel> cut = await Show();

        await StaleClick.InputAsync(cut, "input.screenshot-folder-field", new ChangeEventArgs { Value = "relative/shots" });
        await StaleClick.ClickAsync(cut, "button.screenshot-folder-save");

        cut.WaitForAssertion(
            () => Assert.Equal("Type the folder's full path.", data.StatusBar.Text), Wait);
        Assert.Equal("red", data.StatusBar.Css);
        Assert.False(File.Exists(Path.Combine(data.Root, SettingsStore.FileName)));
    }

    // 396 AC-7, AC-10: without an UpdateStatus service the Version section shows the version and "Update status
    // unknown."; it is the last section, plain text only.
    [Fact]
    public async Task Version_NoUpdateStatus_ShowsVersionAndUnknown()
    {
        IRenderedComponent<SettingsPanel> cut = await Show();

        Assert.Equal("Version", cut.FindAll("h3")[^1].TextContent);
        Assert.Equal("Version", cut.Find("h3#version-heading").TextContent);
        string version = cut.Find("p.app-version").TextContent;
        Assert.Equal("Version " + StartupUpdate.ShownVersion(StartupUpdate.CurrentVersion), version);
        Assert.DoesNotContain('+', version);
        IElement mode = cut.Find("p.update-mode");
        Assert.Equal("Update status unknown.", mode.TextContent);
        Assert.True(mode.ClassList.Contains("grey"));
        Assert.Empty(cut.FindAll("p.update-last"));
        Assert.Empty(cut.FindAll("[role=dialog], [role=alertdialog], dialog"));
    }

    // 396 AC-8, AC-9: before the check: grey "Checking for updates…" and "No update check yet."; then the outcome
    // arrives while the panel is open and it re-renders without a reload.
    [Fact]
    public async Task Version_OutcomeArrivesAfterRender_ReRenders()
    {
        UpdateStatus status = new UpdateStatus();
        IRenderedComponent<SettingsPanel> cut = await Show(status);

        IElement mode = cut.Find("p.update-mode");
        Assert.Equal("Checking for updates…", mode.TextContent);
        Assert.True(mode.ClassList.Contains("grey"));
        IElement last = cut.Find("p.update-last");
        Assert.Equal("No update check yet.", last.TextContent);
        Assert.True(last.ClassList.Contains("grey"));
        Assert.Equal("status", last.GetAttribute("role"));

        // Set from another thread, as the update's pool thread does.
        await Task.Run(() =>
        {
            status.Installed = true;
            status.Last = new UpdateOutcome(
                new DateTime(2026, 11, 23, 8, 15, 30, DateTimeKind.Utc), "1.0.0", UpdateResultKind.Downloaded, "1.2.3", null);
        });

        string channel = StartupUpdate.IncludePrereleases(StartupUpdate.CurrentVersion) ? "develop" : "stable";
        cut.WaitForAssertion(
            () =>
            {
                Assert.Equal("Last check 2026-11-23 09:15: downloaded 1.2.3, applies on exit", cut.Find("p.update-last").TextContent);
                Assert.Equal($"Updates itself from the {channel} channel.", cut.Find("p.update-mode").TextContent);
            },
            Wait);
        Assert.DoesNotContain("Checking for updates…", cut.Markup, StringComparison.Ordinal);
        Assert.False(cut.Find("p.update-last").ClassList.Contains("red"));
        Assert.False(cut.Find("p.update-last").ClassList.Contains("grey"));
        Assert.Empty(cut.FindAll("[role=dialog], [role=alertdialog], dialog"));
    }

    // 396 AC-8, AC-9: a copy without the updater's parts, set before render; 1066 AC-11: Setup.exe is named off macOS only.
    [Fact]
    public async Task Version_NotInstalled_GreyLines()
    {
        UpdateStatus status = new UpdateStatus
        {
            Installed = false,
            Last = new UpdateOutcome(new DateTime(2026, 11, 23, 22, 59, 0, DateTimeKind.Utc), "1.0.0", UpdateResultKind.NotInstalled, null, null),
        };

        IRenderedComponent<SettingsPanel> cut = await Show(status);

        IElement mode = cut.Find("p.update-mode");
        Assert.Equal(
            OperatingSystem.IsMacOS()
                ? "This copy doesn't update itself."
                : "This copy doesn't update itself (not installed by Setup.exe).",
            mode.TextContent);
        Assert.True(mode.ClassList.Contains("grey"));
        Assert.Equal("Last check 2026-11-23 23:59: not installed", cut.Find("p.update-last").TextContent);
    }

    // 396 AC-3, AC-8, AC-9: IsInstalled threw: Installed stays null, Last is Failed; "Couldn't tell…" replaces
    // "Checking for updates…" and the failure is red, on one line.
    [Fact]
    public async Task Version_InstalledUnknownAndFailed_CouldntTellAndRed()
    {
        UpdateStatus status = new UpdateStatus();
        IRenderedComponent<SettingsPanel> cut = await Show(status);
        Assert.Equal("Checking for updates…", cut.Find("p.update-mode").TextContent);

        await Task.Run(() => status.Last = UpdateOutcome.Failure(
            new DateTime(2026, 11, 23, 8, 15, 30, DateTimeKind.Utc), "1.0.0", new IOException("disk\nbroken")));

        cut.WaitForAssertion(
            () => Assert.Equal("Last check 2026-11-23 09:15: failed: IOException: disk broken", cut.Find("p.update-last").TextContent),
            Wait);
        Assert.Null(status.Installed);
        IElement mode = cut.Find("p.update-mode");
        Assert.Equal("Couldn't tell whether this copy updates itself.", mode.TextContent);
        Assert.True(mode.ClassList.Contains("grey"));
        Assert.DoesNotContain("Checking for updates…", cut.Markup, StringComparison.Ordinal);
        Assert.True(cut.Find("p.update-last").ClassList.Contains("red"));
    }

    // 1066 AC-4, AC-11: an installed copy that can't be replaced says where to move the app, and the check's outcome too.
    [Fact]
    public async Task Version_CannotReplace_SaysToMoveTheApp()
    {
        UpdateStatus status = new UpdateStatus();
        IRenderedComponent<SettingsPanel> cut = await Show(status);

        await Task.Run(() =>
        {
            status.CanReplace = false;
            status.Installed = true;
            status.Last = new UpdateOutcome(
                new DateTime(2026, 11, 23, 8, 15, 30, DateTimeKind.Utc), "1.0.0", UpdateResultKind.CannotReplace, null, null);
        });

        cut.WaitForAssertion(
            () => Assert.Equal(
                "Last check 2026-11-23 09:15: can't replace itself here, move Context to Applications",
                cut.Find("p.update-last").TextContent),
            Wait);
        IElement mode = cut.Find("p.update-mode");
        Assert.Equal("Move Context to the Applications folder so that it can update itself.", mode.TextContent);
        Assert.False(mode.ClassList.Contains("grey"));
        Assert.False(cut.Find("p.update-last").ClassList.Contains("red"));
        Assert.Empty(cut.FindAll("[role=dialog], [role=alertdialog], dialog"));
    }

    // 1066 AC-11: the line per copy and OS; the Windows texts are the ones from before.
    [Theory]
    [InlineData(false, true, true, "This copy doesn't update itself.", "grey")]
    [InlineData(false, true, false, "This copy doesn't update itself (not installed by Setup.exe).", "grey")]
    [InlineData(true, false, true, "Move Context to the Applications folder so that it can update itself.", "")]
    [InlineData(true, true, true, null, "")]
    [InlineData(true, true, false, null, "")]
    [InlineData(null, true, true, "Checking for updates…", "grey")]
    [InlineData(null, true, false, "Checking for updates…", "grey")]
    public void Version_ModeLine(bool? installed, bool canReplace, bool macOs, string? expected, string css)
    {
        (string text, string shown) = SettingsPanel.UpdateModeLine(installed, canReplace, null, macOs);

        Assert.Equal(expected ?? SettingsPanel.UpdateChannelText(StartupUpdate.CurrentVersion), text);
        Assert.Equal(css, shown);
    }

    // 396 AC-8: the channel follows the version's prerelease label.
    [Theory]
    [InlineData("0.3.1-develop.12+abc", "Updates itself from the develop channel.")]
    [InlineData("1.0.0+abc", "Updates itself from the stable channel.")]
    [InlineData("", "Updates itself from the stable channel.")]
    public void Version_ChannelText(string version, string expected)
    {
        Assert.Equal(expected, SettingsPanel.UpdateChannelText(version));
    }

    // 396 AC-9: closing the panel stops listening; a later change raises nothing on it.
    [Fact]
    public async Task Version_Disposed_Unsubscribes()
    {
        UpdateStatus status = new UpdateStatus();
        IRenderedComponent<SettingsPanel> cut = await Show(status);
        System.Reflection.FieldInfo changed = typeof(UpdateStatus).GetField(
            "Changed", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        Assert.NotNull(changed.GetValue(status));

        cut.Instance.Dispose();

        Assert.Null(changed.GetValue(status));
        status.Installed = true;
    }

    // 1070: two old meeting notes, one linked from Other.
    private void WriteOldMeetings()
    {
        data.WriteNote("Meetings", "# Meetings\n");
        data.WriteFile(Path.Combine("Meetings", "Weekly.md"), "# Weekly\n");
        data.WriteFile(Path.Combine("Meetings", "Weekly", "2026-10-15.md"), "# 2026-10-15\n");
        data.WriteFile(Path.Combine("Meetings", "Weekly", "2026-10-22.md"), "# 2026-10-22\n");
        data.WriteNote("Other", "See [[Meetings/Weekly/2026-10-22#2026-10-22]]\n");
    }

    private static async Task CheckHeadings(IRenderedComponent<SettingsPanel> cut)
    {
        await StaleClick.ClickAsync(cut, "button.meeting-headings-check");
        cut.WaitForAssertion(
            () => Assert.Single(cut.FindAll("[role=dialog] .question, .meeting-headings-result")), Wait);
    }

    // 1070 AC-1, AC-11: opening Settings runs no check; Check headings asks with both counts; Cancel writes nothing.
    [Fact]
    public async Task MeetingHeadings_CheckAsks_CancelWritesNothing()
    {
        WriteOldMeetings();
        data.CreateState();
        int runs = 0;
        data.Actions!.BeforeWrite = () => Interlocked.Increment(ref runs);
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root);
        IRenderedComponent<SettingsPanel> cut = data.Bunit.Render<SettingsPanel>();
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup, StringComparison.Ordinal), Wait);
        Assert.Empty(cut.FindAll(".meeting-headings-result"));
        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Equal(0, Volatile.Read(ref runs));

        await CheckHeadings(cut);

        Assert.Equal(1, Volatile.Read(ref runs));
        Assert.Equal(
            "Change the heading of 2 meeting notes to title and date? Links in 1 note are updated too.",
            cut.Find("[role=dialog] .question").TextContent);
        Assert.True(cut.Find("button.meeting-headings-check").HasAttribute("disabled"));
        Assert.Equal(before, FileSnapshot.Take(data.Root));

        await StaleClick.ClickAsync(cut, "[role=dialog] button.cancel");

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[role=dialog]")), Wait);
        Assert.Empty(cut.FindAll(".meeting-headings-result"));
        Assert.Equal(1, Volatile.Read(ref runs));
        Assert.Equal(before, FileSnapshot.Take(data.Root));
    }

    // 1070 AC-4, AC-11: Change shows the result and tells the page; a second check finds nothing.
    [Fact]
    public async Task MeetingHeadings_Change_ResultThenNothingLeft()
    {
        WriteOldMeetings();
        data.CreateState();
        int guards = 0;
        int changed = 0;
        IRenderedComponent<SettingsPanel> cut = data.Bunit.Render<SettingsPanel>(p => p
            .Add(s => s.HeadingsGuard, () =>
            {
                guards++;
                return Task.FromResult<string?>(null);
            })
            .Add(s => s.OnHeadingsChanged, () => { changed++; }));
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup, StringComparison.Ordinal), Wait);

        await CheckHeadings(cut);
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");

        cut.WaitForAssertion(
            () => Assert.Equal(
                "Changed the heading of 2 meeting notes. Updated links in 1 note.",
                cut.Find(".meeting-headings-result").TextContent),
            Wait);
        cut.WaitForAssertion(() => Assert.False(cut.Find("button.meeting-headings-check").HasAttribute("disabled")), Wait);
        Assert.Equal(2, guards);
        Assert.Equal(1, changed);
        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Empty(cut.FindAll(".meeting-headings-skipped"));

        await StaleClick.ClickAsync(cut, "button.meeting-headings-check");

        cut.WaitForAssertion(
            () => Assert.Equal("No meeting note headings to change.", cut.Find(".meeting-headings-result").TextContent), Wait);
        Assert.Empty(cut.FindAll("[role=dialog]"));
    }

    // 1070 AC-9: every skipped note has its own line, however many there are.
    [Fact]
    public async Task MeetingHeadings_SkippedNotes_AllNamed()
    {
        string[] names = ["Big1", "Big2", "Big3", "Big4", "Big5"];
        foreach (string name in names)
        {
            data.WriteNote(name, new string('x', (int)DesktopActions.MaxNoteBytes + 1));
        }

        IRenderedComponent<SettingsPanel> cut = await Show();

        await CheckHeadings(cut);

        Assert.Equal(
            names.Select(n => $"Skipped {n}."),
            cut.FindAll(".meeting-headings-skipped").Select(l => l.TextContent).Order(StringComparer.Ordinal));
    }

    // 1070 AC-14: the page's guard holds the check back in red.
    [Fact]
    public async Task MeetingHeadings_GuardHolds_RedLine()
    {
        WriteOldMeetings();
        data.CreateState();
        IRenderedComponent<SettingsPanel> cut = data.Bunit.Render<SettingsPanel>(p => p
            .Add(s => s.HeadingsGuard, () => Task.FromResult<string?>("Save Plan first.")));
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup, StringComparison.Ordinal), Wait);

        await CheckHeadings(cut);

        IElement line = cut.Find(".meeting-headings-result");
        Assert.Equal("Save Plan first.", line.TextContent);
        Assert.True(line.ClassList.Contains("red"));
        Assert.Empty(cut.FindAll("[role=dialog]"));
    }

    // ---- 1079: Backup ----

    private string BackupTarget()
    {
        string target = data.Outside("backups");
        Directory.CreateDirectory(target);
        return target;
    }

    // 1079 AC-5, AC-12, AC-16: before the first backup the section has Back up now, no Change folder and No backup
    // yet.; a cancelled dialog changes nothing.
    [Fact]
    public async Task Backup_NoFolder_AsksForIt_CancelDoesNothing()
    {
        data.WriteNote("Plan", "# Plan\n");
        await data.RefreshAsync();
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root);
        IRenderedComponent<SettingsPanel> cut = await Show();

        Assert.Equal("Back up now", cut.Find("button.backup-now").TextContent);
        Assert.Equal("No backup yet.", cut.Find(".backup-last").TextContent);
        Assert.Equal(
            "The calendar link isn't in the backup. Paste it again after a restore.", cut.Find(".backup-hint.grey").TextContent);
        Assert.Empty(cut.FindAll(".backup-folder, .backup-change, .backup-result, .backup-running"));

        await StaleClick.ClickAsync(cut, "button.backup-now");

        Assert.Equal(1, data.Dialog.BackupFolderOpens);
        Assert.Equal(0, data.Dialog.FolderOpens);
        Assert.Equal(string.Empty, data.StatusBar.Text);
        Assert.Empty(cut.FindAll(".backup-folder, .backup-result"));
        Assert.Equal(before, FileSnapshot.Take(data.Root));
    }

    // 1079 AC-5, AC-12, AC-14, AC-16: the first backup remembers the picked folder; then the section shows it with
    // Change folder and the time, and the next backup asks nothing.
    [Fact]
    public async Task Backup_PickedFolder_BacksUpAndIsRemembered()
    {
        data.WriteNote("Plan", "# Plan\n");
        await data.RefreshAsync();
        string target = BackupTarget();
        data.Dialog.BackupFolder = target;
        data.LocalNow = new DateTime(2026, 12, 28, 8, 5, 0, DateTimeKind.Utc).ToLocalTime();
        IRenderedComponent<SettingsPanel> cut = await Show();

        await StaleClick.ClickAsync(cut, "button.backup-now");

        string zip = Path.GetFileName(Assert.Single(Directory.GetFiles(target)));
        cut.WaitForAssertion(() => Assert.EndsWith($" to {zip}.", cut.Find(".backup-result.accent").TextContent, StringComparison.Ordinal), Wait);
        Assert.Equal(cut.Find(".backup-result").TextContent, data.StatusBar.Text);
        cut.WaitForAssertion(() => Assert.Equal("Last backup: 2026-12-28 09:05", cut.Find(".backup-last").TextContent), Wait);
        Assert.Equal("Folder: " + target, cut.Find(".backup-folder").TextContent);
        Assert.Equal("Change folder", cut.Find("button.backup-change").TextContent);
        cut.WaitForAssertion(() => Assert.False(cut.Find("button.backup-now").HasAttribute("disabled")), Wait);

        await StaleClick.ClickAsync(cut, "button.backup-now");

        Assert.Equal(1, data.Dialog.BackupFolderOpens);
        Assert.Equal(2, Directory.GetFiles(target).Length);
    }

    // 1079 AC-12: Change folder only changes the folder; a folder inside the data folder is refused and the old one stays.
    [Fact]
    public async Task Backup_ChangeFolder_OnlyChangesTheFolder()
    {
        data.WriteNote("Plan", "# Plan\n");
        await data.RefreshAsync();
        string target = BackupTarget();
        new SettingsStore(data.Root).SaveBackupFolder(data.Outside("old"));
        data.Dialog.BackupFolder = target;
        IRenderedComponent<SettingsPanel> cut = await Show();

        await StaleClick.ClickAsync(cut, "button.backup-change");

        cut.WaitForAssertion(() => Assert.Equal("Folder: " + target, cut.Find(".backup-folder").TextContent), Wait);
        Assert.Equal("Backup folder saved.", cut.Find(".backup-result.accent").TextContent);
        Assert.Equal("No backup yet.", cut.Find(".backup-last").TextContent);
        Assert.Empty(Directory.GetFileSystemEntries(target));

        data.Dialog.BackupFolder = data.Root;
        cut.WaitForAssertion(() => Assert.False(cut.Find("button.backup-change").HasAttribute("disabled")), Wait);
        await StaleClick.ClickAsync(cut, "button.backup-change");

        cut.WaitForAssertion(
            () => Assert.Equal("Choose a folder outside the Context folder.", cut.Find(".backup-result.red").TextContent), Wait);
        Assert.Equal(target, new SettingsStore(data.Root).ReadBackup()!.Folder);
    }

    // 1079 AC-12: while a backup runs both buttons are disabled and Backing up… shows.
    [Fact]
    public async Task Backup_WhileItRuns_ButtonsDisabled()
    {
        data.WriteNote("Plan", "# Plan\n");
        await data.RefreshAsync();
        string target = BackupTarget();
        new SettingsStore(data.Root).SaveBackupFolder(target);
        IRenderedComponent<SettingsPanel> cut = await Show();
        using ManualResetEventSlim entered = new ManualResetEventSlim();
        using ManualResetEventSlim release = new ManualResetEventSlim();
        data.Actions!.BeforeWrite = () =>
        {
            entered.Set();
            release.Wait(Wait);
        };

        Task click = StaleClick.ClickAsync(cut, "button.backup-now");
        Assert.True(entered.Wait(Wait));

        cut.WaitForAssertion(() => Assert.Equal("Backing up…", cut.Find(".backup-running").TextContent), Wait);
        Assert.True(cut.Find("button.backup-now").HasAttribute("disabled"));
        Assert.True(cut.Find("button.backup-change").HasAttribute("disabled"));
        release.Set();
        await click;

        cut.WaitForAssertion(() => Assert.False(cut.Find("button.backup-now").HasAttribute("disabled")), Wait);
        Assert.Empty(cut.FindAll(".backup-running"));
        Assert.Single(Directory.GetFiles(target));
    }

    // 1079 AC-12: the first backup shows the folder it remembered while it still runs.
    [Fact]
    public async Task Backup_FirstRun_ShowsTheFolderWhileItRuns()
    {
        data.WriteNote("Plan", "# Plan\n");
        await data.RefreshAsync();
        string target = BackupTarget();
        data.Dialog.BackupFolder = target;
        IRenderedComponent<SettingsPanel> cut = await Show();
        using ManualResetEventSlim entered = new ManualResetEventSlim();
        using ManualResetEventSlim release = new ManualResetEventSlim();
        data.Actions!.BeforeWrite = () =>
        {
            // Holds the backup, not the saving of the folder before it.
            if (new SettingsStore(data.Root).ReadBackup()?.Folder is not null)
            {
                entered.Set();
                release.Wait(Wait);
            }
        };

        Task click = StaleClick.ClickAsync(cut, "button.backup-now");
        Assert.True(entered.Wait(Wait));

        cut.WaitForAssertion(() => Assert.Equal("Folder: " + target, cut.Find(".backup-folder").TextContent), Wait);
        Assert.True(cut.Find("button.backup-change").HasAttribute("disabled"));
        Assert.Equal("Backing up…", cut.Find(".backup-running").TextContent);
        release.Set();
        await click;

        cut.WaitForAssertion(() => Assert.False(cut.Find("button.backup-now").HasAttribute("disabled")), Wait);
        Assert.Single(Directory.GetFiles(target));
    }

    // ---- 1088: Restore from backup ----

    // A chosen ZIP and a chosen empty folder; one entry can't be restored when bad is set.
    private string RestoreTarget(string? bad = null)
    {
        (string, string)[] files = [("Plan.md", "old plan"), ("Sub/Page.md", "page")];
        data.Dialog.BackupFile = data.WriteZip(
            "Context-work-2026-12-28-0905.zip", bad is null ? files : [.. files, (bad, "bad")]);
        string target = data.Outside("restored");
        Directory.CreateDirectory(target);
        data.Dialog.RestoreFolder = target;
        return target;
    }

    private static async Task OpenRestore(IRenderedComponent<SettingsPanel> cut)
    {
        await StaleClick.ClickAsync(cut, "button.backup-restore");
        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[role=dialog] .restore-name-field")), Wait);
        Assert.Empty(cut.FindAll(".backup-running"));
    }

    // 1088 AC-13: the dialog shows the ZIP, folder, counts and prefilled name; Cancel and Esc write nothing and leave the
    // folder's mode alone.
    [Fact]
    public async Task Restore_Dialog_ShowsTheBackup_CancelWritesNothing()
    {
        data.WriteNote("Plan", "# Plan\n");
        await data.RefreshAsync();
        string target = RestoreTarget();
        UnixFileMode? mode = OperatingSystem.IsWindows() ? null : File.GetUnixFileMode(target);
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root);
        IRenderedComponent<SettingsPanel> cut = await Show();
        Assert.Equal("Restore from backup", cut.Find("button.backup-restore").TextContent);

        await OpenRestore(cut);

        Assert.Equal(
            "Restore Context-work-2026-12-28-0905.zip into a new graph?", cut.Find("[role=dialog] .question").TextContent);
        Assert.Equal("Folder: " + target, cut.Find(".restore-folder").TextContent);
        Assert.Equal("2 files, 12 bytes unpacked", cut.Find(".restore-counts").TextContent);
        Assert.Equal("work-restored", cut.Find(".restore-name-field").GetAttribute("value"));
        Assert.Equal("32", cut.Find(".restore-name-field").GetAttribute("maxlength"));
        Assert.Equal("Restore", cut.Find("[role=dialog] button.confirm").TextContent);
        Assert.Empty(cut.FindAll(".restore-problems, .restore-error"));
        Assert.All(cut.FindAll("[role=dialog] button"), b => Assert.Equal("button", b.GetAttribute("type")));

        await StaleClick.ClickAsync(cut, "[role=dialog] button.cancel");
        Assert.Empty(cut.FindAll("[role=dialog]"));
        await OpenRestore(cut);
        await StaleClick.KeyDownAsync(cut, "[role=dialog]", new KeyboardEventArgs { Key = "Escape" });
        Assert.Empty(cut.FindAll("[role=dialog]"));

        Assert.Empty(Directory.GetFileSystemEntries(target));
        Assert.Equal(mode, OperatingSystem.IsWindows() ? null : File.GetUnixFileMode(target));
        Assert.Equal(before, FileSnapshot.Take(data.Root));
        Assert.Equal(string.Empty, data.StatusBar.Text);
    }

    // 1088 AC-13: cancelling a picker does nothing; without a ZIP no folder is asked for.
    [Fact]
    public async Task Restore_PickerCancelled_NothingHappens()
    {
        IRenderedComponent<SettingsPanel> cut = await Show();

        await StaleClick.ClickAsync(cut, "button.backup-restore");
        Assert.Equal((1, 0), (data.Dialog.BackupFileOpens, data.Dialog.RestoreFolderOpens));
        data.Dialog.BackupFile = data.Outside("gone.zip");
        await StaleClick.ClickAsync(cut, "button.backup-restore");

        Assert.Equal((2, 1), (data.Dialog.BackupFileOpens, data.Dialog.RestoreFolderOpens));
        Assert.Empty(cut.FindAll("[role=dialog], .backup-result, .backup-running"));
        Assert.Equal(string.Empty, data.StatusBar.Text);
    }

    // 1088 AC-3, AC-13, AC-15: an entry that can't be restored is named on one line with its reason, and Restore the rest
    // restores the others.
    [Fact]
    public async Task Restore_Problems_NamedOnOneLine_RestoresTheRest()
    {
        string target = RestoreTarget("../<b>x\u202Ey\n.md");
        IRenderedComponent<SettingsPanel> cut = await Show();

        await OpenRestore(cut);

        Assert.Equal("1 file can't be restored. Restore the rest?", cut.Find(".restore-problems-title").TextContent);
        IElement line = Assert.Single(cut.FindAll(".restore-problems li"));
        Assert.Equal(DesktopText.OneLine("../<b>x\u202Ey\n.md: the name is not allowed"), line.TextContent);
        Assert.DoesNotContain('\u202E', line.TextContent);
        Assert.DoesNotContain('\n', line.TextContent);
        Assert.Equal(line.TextContent, line.GetAttribute("title"));
        Assert.Equal("0", cut.Find(".restore-problems").GetAttribute("tabindex"));
        Assert.Equal("Restore the rest", cut.Find("[role=dialog] button.confirm").TextContent);

        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");

        cut.WaitForAssertion(
            () => Assert.StartsWith(
                "Restored 2 files as graph work-restored. 1 file was left out.",
                cut.Find(".backup-result.accent").TextContent, StringComparison.Ordinal),
            Wait);
        Assert.Equal(["Plan.md", "Sub"], Directory.GetFileSystemEntries(target).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.False(File.Exists(Path.Combine(target, "..", "<b>x\u202Ey\n.md")));
    }

    // 1088 AC-13, AC-14: a refused name keeps the dialog open with its text in red; then the result shows in the section
    // and the status bar, and the Graphs list has the new row.
    [Fact]
    public async Task Restore_RefusedName_StaysOpen_ThenRestores()
    {
        string target = RestoreTarget();
        IRenderedComponent<SettingsPanel> cut = await Show();
        await OpenRestore(cut);

        await StaleClick.InputAsync(cut, ".restore-name-field", new ChangeEventArgs { Value = "a b" });
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");

        cut.WaitForAssertion(() => Assert.Equal(GraphRegistry.InvalidNameText, cut.Find(".restore-error.red").TextContent), Wait);
        cut.WaitForAssertion(() => Assert.False(cut.Find("[role=dialog] button.confirm").HasAttribute("disabled")), Wait);
        Assert.Equal("a b", cut.Find(".restore-name-field").GetAttribute("value"));
        cut.WaitForAssertion(
            () => Assert.Equal(
                ElementRefs.Id<RestoreDialog, SettingsPanel>(cut, "nameField"),
                ((ElementReference)data.JsCalls().Last(i => i.Identifier == "Blazor._internal.domWrapper.focus").Arguments[0]!).Id),
            Wait);
        Assert.Empty(Directory.GetFileSystemEntries(target));

        await StaleClick.InputAsync(cut, ".restore-name-field", new ChangeEventArgs { Value = "again" });
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");

        cut.WaitForAssertion(
            () => Assert.Equal("Restored 2 files as graph again.", cut.Find(".backup-result.accent").TextContent), Wait);
        Assert.Equal("Restored 2 files as graph again.", data.StatusBar.Text);
        Assert.Empty(cut.FindAll("[role=dialog]"));
        cut.WaitForAssertion(
            () => Assert.Contains("again", cut.FindAll(".graph-row .graph-name").Select(n => n.TextContent)), Wait);
        cut.WaitForAssertion(() => Assert.False(cut.Find("button.backup-restore").HasAttribute("disabled")), Wait);
        Assert.Equal("page", File.ReadAllText(Path.Combine(target, "Sub", "Page.md")));
    }

    // 1093: another change that runs until the test lets it go, so RestoreGraph answers Busy at once, with no busy render.
    private Task<ActionResult> HoldAnotherAction(ManualResetEventSlim entered, ManualResetEventSlim release)
    {
        data.Actions!.BeforeWrite = () =>
        {
            entered.Set();
            release.Wait(Wait);
        };
        Task<ActionResult> other = data.Actions.CaptureText("another change");
        Assert.True(entered.Wait(Wait));
        return other;
    }

    // 1093: how often the graph name field got the focus so far.
    private int NameFocusCalls(IRenderedComponent<SettingsPanel> cut)
    {
        string field = ElementRefs.Id<RestoreDialog, SettingsPanel>(cut, "nameField");
        return FocusedIds().Count(id => id == field);
    }

    private IEnumerable<string> FocusedIds() =>
        data.JsCalls()
            .Where(i => i.Identifier == "Blazor._internal.domWrapper.focus")
            .Select(i => ((ElementReference)i.Arguments[0]!).Id);

    // 1093 AC-1: a refusal that comes at once (another change is still running) never renders busy, and still puts the
    // focus in the name field.
    [Fact]
    public async Task Restore_RefusedAtOnce_FocusesTheName()
    {
        string target = RestoreTarget();
        IRenderedComponent<SettingsPanel> cut = await Show();
        await OpenRestore(cut);
        using ManualResetEventSlim entered = new ManualResetEventSlim();
        using ManualResetEventSlim release = new ManualResetEventSlim();
        Task<ActionResult> other = HoldAnotherAction(entered, release);
        try
        {
            await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");

            cut.WaitForAssertion(
                () => Assert.Equal(DesktopActions.BusyText, cut.Find("[role=dialog] .restore-error.red").TextContent), Wait);
            Assert.False(other.IsCompleted);
            Assert.Equal(ElementRefs.Id<RestoreDialog, SettingsPanel>(cut, "nameField"), FocusedIds().Last());
            Assert.Empty(Directory.GetFileSystemEntries(target));
        }
        finally
        {
            release.Set();
            await other.WaitAsync(Wait);
        }
    }

    // 1093 AC-2: the same refusal twice in a row, both at once, focuses the field once for each.
    [Fact]
    public async Task Restore_RefusedAtOnceTwice_FocusesTheNameEachTime()
    {
        RestoreTarget();
        IRenderedComponent<SettingsPanel> cut = await Show();
        await OpenRestore(cut);
        using ManualResetEventSlim entered = new ManualResetEventSlim();
        using ManualResetEventSlim release = new ManualResetEventSlim();
        Task<ActionResult> other = HoldAnotherAction(entered, release);
        try
        {
            for (int refusals = 1; refusals <= 2; refusals++)
            {
                await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");

                cut.WaitForAssertion(
                    () => Assert.Equal(DesktopActions.BusyText, cut.Find("[role=dialog] .restore-error.red").TextContent), Wait);
                Assert.Equal(refusals, NameFocusCalls(cut));
            }

            Assert.False(other.IsCompleted);
        }
        finally
        {
            release.Set();
            await other.WaitAsync(Wait);
        }
    }

    // 1093 AC-3, AC-4: a refusal that renders busy first focuses the field once, after it is enabled again. Opening the
    // dialog focuses Cancel, and typing or another render after the refusal moves the focus no more.
    [Fact]
    public async Task Restore_RefusedAfterBusy_FocusesTheNameOnce()
    {
        RestoreTarget();
        IRenderedComponent<SettingsPanel> cut = await Show();
        await OpenRestore(cut);
        Assert.Equal(ElementRefs.Id<ConfirmDialog, SettingsPanel>(cut, "cancelButton"), FocusedIds().Last());
        await StaleClick.InputAsync(cut, ".restore-name-field", new ChangeEventArgs { Value = "a b" });
        Assert.Equal(0, NameFocusCalls(cut));
        using ManualResetEventSlim entered = new ManualResetEventSlim();
        using ManualResetEventSlim release = new ManualResetEventSlim();
        data.Actions!.BeforeWrite = () =>
        {
            entered.Set();
            release.Wait(Wait);
        };

        Task click = StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");
        try
        {
            Assert.True(entered.Wait(Wait));
            cut.WaitForAssertion(
                () => Assert.Equal(RestoreDialog.RunningText, cut.Find(".restore-running").TextContent), Wait);
            Assert.True(cut.Find(".restore-name-field").HasAttribute("disabled"));
            Assert.Equal(0, NameFocusCalls(cut));
        }
        finally
        {
            release.Set();
            await click.WaitAsync(Wait);
        }

        cut.WaitForAssertion(
            () => Assert.Equal(GraphRegistry.InvalidNameText, cut.Find(".restore-error.red").TextContent), Wait);
        Assert.False(cut.Find(".restore-name-field").HasAttribute("disabled"));
        Assert.Equal(1, NameFocusCalls(cut));
        int focusCalls = FocusedIds().Count();

        await StaleClick.InputAsync(cut, ".restore-name-field", new ChangeEventArgs { Value = "a c" });
        cut.Render();

        Assert.Equal("a c", cut.Find(".restore-name-field").GetAttribute("value"));
        Assert.Equal(GraphRegistry.InvalidNameText, cut.Find(".restore-error.red").TextContent);
        Assert.Equal(focusCalls, FocusedIds().Count());
    }

    // 1088 AC-2, AC-13: a refused check opens no dialog and says why in red.
    [Fact]
    public async Task Restore_FolderNotEmpty_RedLine_NoDialog()
    {
        string target = RestoreTarget();
        File.WriteAllText(Path.Combine(target, "old.txt"), "old");
        IRenderedComponent<SettingsPanel> cut = await Show();

        await StaleClick.ClickAsync(cut, "button.backup-restore");

        cut.WaitForAssertion(
            () => Assert.Equal(DesktopActions.RestoreNotEmptyText, cut.Find(".backup-result.red").TextContent), Wait);
        Assert.Equal(DesktopActions.RestoreNotEmptyText, data.StatusBar.Text);
        Assert.Empty(cut.FindAll("[role=dialog]"));
    }

    // 1088: a check that ends after the user left Settings says so in the status bar: the refusal, or what to do next.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Restore_SettingsLeftWhileItChecks_StatusBarSaysSo(bool refused)
    {
        RestoreTarget();
        IRenderedComponent<SettingsPanel> cut = await Show();
        using ManualResetEventSlim entered = new ManualResetEventSlim();
        using ManualResetEventSlim release = new ManualResetEventSlim();
        data.Actions!.RestoreOptions = new GraphRestoreOptions
        {
            MaxBytes = refused ? 1 : GraphRestore.DefaultMaxBytes,
            BeforeEntry = _ =>
            {
                entered.Set();
                release.Wait(Wait);
            },
        };

        Task click = StaleClick.ClickAsync(cut, "button.backup-restore");
        Assert.True(entered.Wait(Wait));
        await data.Bunit.DisposeComponentsAsync();
        release.Set();
        await click;

        Assert.Equal(refused ? DesktopActions.RestoreTooLargeText : SettingsPanel.RestoreLeftText, data.StatusBar.Text);
    }

    // 1088 AC-13, AC-15: while the check runs Checking the backup… shows and the buttons are disabled, but a note can
    // still be saved.
    [Fact]
    public async Task Restore_WhileItChecks_ANoteCanBeSaved()
    {
        data.WriteNote("Plan", "# Plan\n");
        RestoreTarget();
        IRenderedComponent<SettingsPanel> cut = await Show();
        EditableNote opened = (await data.State!.ReadForEdit("Plan"))!;
        using ManualResetEventSlim entered = new ManualResetEventSlim();
        using ManualResetEventSlim release = new ManualResetEventSlim();
        data.Actions!.RestoreOptions = new GraphRestoreOptions
        {
            BeforeEntry = _ =>
            {
                entered.Set();
                release.Wait(Wait);
            },
        };

        Task click = StaleClick.ClickAsync(cut, "button.backup-restore");
        Assert.True(entered.Wait(Wait));
        cut.WaitForAssertion(() => Assert.Equal("Checking the backup…", cut.Find(".backup-running").TextContent), Wait);
        Assert.True(cut.Find("button.backup-restore").HasAttribute("disabled"));
        Assert.True(cut.Find("button.backup-now").HasAttribute("disabled"));

        ActionResult saved = await data.Actions.SaveNote(opened, "# Plan\n\nsaved while checking\n", auto: true);

        Assert.Equal(ActionKind.Done, saved.Kind);
        Assert.Equal("# Plan\n\nsaved while checking\n", File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
        Assert.False(click.IsCompleted);
        release.Set();
        await click;
        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[role=dialog] .restore-name-field")), Wait);
        Assert.Empty(cut.FindAll(".backup-running"));
    }

    // 1079 AC-16: a broken backup value shows red; Change folder repairs it.
    [Fact]
    public async Task Backup_BrokenSetting_RedUntilAFolderIsChosen()
    {
        data.WriteFile(SettingsStore.FileName, "{\"backup\":5}");
        await data.RefreshAsync();
        string target = BackupTarget();
        data.Dialog.BackupFolder = target;
        IRenderedComponent<SettingsPanel> cut = await Show();

        Assert.Equal("Can't read settings.json.", cut.Find(".backup-state.red").TextContent);

        await StaleClick.ClickAsync(cut, "button.backup-change");

        cut.WaitForAssertion(() => Assert.Equal("Folder: " + target, cut.Find(".backup-folder").TextContent), Wait);
    }

    private async Task<IRenderedComponent<SettingsPanel>> Show(UpdateStatus status)
    {
        data.Bunit.Services.AddSingleton(status);
        return await Show();
    }

    private async Task<IRenderedComponent<SettingsPanel>> Show()
    {
        data.CreateState();
        IRenderedComponent<SettingsPanel> cut = data.Bunit.Render<SettingsPanel>();
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup, StringComparison.Ordinal), Wait);
        await Task.CompletedTask;
        return cut;
    }

    private static Task Type<T>(IRenderedComponent<T> cut, string value)
        where T : IComponent =>
        StaleClick.InputAsync(cut, "input.calendar-link-field", new ChangeEventArgs { Value = value });

    private static string LinkFieldId(IRenderedComponent<SettingsPanel> cut)
    {
        string id = cut.Instance.LinkFieldReference.Id;
        Assert.False(string.IsNullOrEmpty(id));
        return id;
    }

    private string? LastFocusId() =>
        data.JsCalls().LastOrDefault(i => i.Identifier == "Blazor._internal.domWrapper.focus") is
            { Arguments: [ElementReference target, ..] }
            ? target.Id
            : null;

    // The component's own copy of what was typed.
    private static string TypedCopy(IRenderedComponent<SettingsPanel> cut) =>
        (string)typeof(SettingsPanel)
            .GetField("typed", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(cut.Instance)!;
}
