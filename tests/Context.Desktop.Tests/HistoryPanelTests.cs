using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace Context.Tests;

// 174 AC-12: the kept versions of the open note and their diff to the saved text.
public sealed class HistoryPanelTests : IDisposable
{
    private const string Id = "20261029T090000000Z";

    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private readonly DesktopFixture data = new();

    public void Dispose() => data.Dispose();

    // AC-12: one row per version, newest first, in local yyyy-MM-dd HH:mm:ss (the fixture's zone is UTC+1).
    [Fact]
    public async Task Render_Rows_NewestFirst_LocalTime()
    {
        data.WriteNote("Plan", "now\n");
        WriteVersion("Plan", "20261028T081500250Z", "older\n");
        WriteVersion("Plan", Id, "old\n");
        await data.RefreshAsync();

        IRenderedComponent<HistoryPanel> cut = Render("Plan");

        cut.WaitForAssertion(() => Assert.Equal(
            ["2026-10-29 10:00:00", "2026-10-28 09:15:00"], cut.FindAll(".history-row button").Select(b => b.TextContent)), Wait);
        Assert.All(cut.FindAll("button"), b => Assert.Equal("button", b.GetAttribute("type")));
        Assert.Equal("History", cut.Find("h2").TextContent);
    }

    // AC-12: choosing a version shows its diff: removed red "-", added accent "+", unchanged grey.
    [Fact]
    public async Task Choose_ShowsTheDiffToTheSavedText()
    {
        data.WriteNote("Plan", "# Plan\nnew line\nend\n");
        WriteVersion("Plan", Id, "# Plan\nold line\nend\n");
        await data.RefreshAsync();
        IRenderedComponent<HistoryPanel> cut = Render("Plan");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".history-row button")), Wait);

        await StaleClick.ClickAsync(cut, ".history-row button");

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".diff-line")), Wait);
        Assert.Equal(
            [
                ("diff-line same grey", "  # Plan"),
                ("diff-line removed red", "- old line"),
                ("diff-line added accent", "+ new line"),
                ("diff-line same grey", "  end"),
                ("diff-line same grey", "  "),
            ],
            cut.FindAll(".diff-line").Select(l => (l.GetAttribute("class")!, l.TextContent)));
        Assert.All(cut.FindAll(".diff-line"), l => Assert.Equal(l.TextContent, l.GetAttribute("title")));
        Assert.Equal("Restore this version", cut.Find("button.restore-version").TextContent);
        Assert.Equal("true", cut.Find(".history-row button").GetAttribute("aria-pressed"));
        Assert.Equal("0", cut.Find(".diff-lines").GetAttribute("tabindex"));
        Assert.Equal("Changes from 2026-10-29 10:00:00 to the saved text", cut.Find(".diff-lines").GetAttribute("aria-label"));
    }

    // AC-12: no versions is grey "No earlier versions of <name>."
    [Fact]
    public async Task Render_NoVersions_Grey()
    {
        data.WriteNote("Plan", "now\n");
        await data.RefreshAsync();

        IRenderedComponent<HistoryPanel> cut = Render("Plan");

        cut.WaitForAssertion(() => Assert.Equal("No earlier versions of Plan.", cut.Find(".no-history").TextContent), Wait);
        Assert.Contains("grey", cut.Find(".no-history").GetAttribute("class"), StringComparison.Ordinal);
    }

    // AC-12: a history that can't be read is red "Can't read the history of <name>."
    [Fact]
    public async Task Render_BrokenHistory_Red()
    {
        data.WriteNote("Plan", "now\n");
        data.WriteFile(NoteHistory.FolderName, "in the way");
        await data.RefreshAsync();

        IRenderedComponent<HistoryPanel> cut = Render("Plan");

        cut.WaitForAssertion(() => Assert.Equal("Can't read the history of Plan.", cut.Find(".history-unreadable").TextContent), Wait);
        Assert.Contains("red", cut.Find(".history-unreadable").GetAttribute("class"), StringComparison.Ordinal);
    }

    // AC-12: a version that can't be read is red "Can't read this version." and offers no restore.
    [Fact]
    public async Task Choose_UnreadableVersion_Red()
    {
        data.WriteNote("Plan", "now\n");
        string version = WriteVersion("Plan", Id, "old\n");
        await data.RefreshAsync();
        IRenderedComponent<HistoryPanel> cut = Render("Plan");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".history-row button")), Wait);
        File.Delete(version);

        await StaleClick.ClickAsync(cut, ".history-row button");

        cut.WaitForAssertion(() => Assert.Equal("Can't read this version.", cut.Find(".version-unreadable").TextContent), Wait);
        Assert.Contains("red", cut.Find(".version-unreadable").GetAttribute("class"), StringComparison.Ordinal);
        Assert.Empty(cut.FindAll("button.restore-version"));
        Assert.Empty(cut.FindAll(".diff-heading"));
    }

    // AC-12: more than 1000 changed lines is grey "Too many changes to show."
    [Fact]
    public async Task Choose_TooManyChanges_Grey()
    {
        data.WriteNote("Plan", string.Join('\n', Enumerable.Range(0, 600).Select(i => "new " + i)));
        WriteVersion("Plan", Id, string.Join('\n', Enumerable.Range(0, 600).Select(i => "old " + i)));
        await data.RefreshAsync();
        IRenderedComponent<HistoryPanel> cut = Render("Plan");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".history-row button")), Wait);

        await StaleClick.ClickAsync(cut, ".history-row button");

        cut.WaitForAssertion(() => Assert.Equal("Too many changes to show.", cut.Find(".too-different").TextContent), Wait);
        Assert.Contains("grey", cut.Find(".too-different").GetAttribute("class"), StringComparison.Ordinal);
        Assert.Empty(cut.FindAll(".diff-line"));

        // 1172 AC-9: the heading still says what Restore would bring back; no words are marked.
        Assert.Equal("Changes from 2026-10-29 10:00:00 to the saved text", cut.Find(".diff-heading + .too-different").PreviousElementSibling!.TextContent);
        Assert.Empty(cut.FindAll(".diff-word"));
    }

    // 1172 AC-1, AC-5: one changed word in a long paragraph is the only mark in each line, and the heading above the
    // list names the version's time as the list of versions shows it.
    [Fact]
    public async Task Choose_OneChangedWord_MarksOnlyThatWord()
    {
        const string Before = "The workshop starts at nine in the small room, and everyone brings a ";
        const string After = " for the demo; lunch is at noon and we finish by four.";
        IRenderedComponent<HistoryPanel> cut = await RenderDiff(Before + "laptop" + After, Before + "tablet" + After);

        Assert.Equal("laptop", Assert.Single(cut.FindAll(".removed del.diff-word")).TextContent);
        Assert.Equal("tablet", Assert.Single(cut.FindAll(".added ins.diff-word")).TextContent);
        Assert.Equal(2, cut.FindAll("del, ins, .diff-word").Count);
        AssertTextsAsTitles(cut, "- " + Before + "laptop" + After, "+ " + Before + "tablet" + After);
        string time = cut.Find(".history-row button").TextContent;
        Assert.Equal($"Changes from {time} to the saved text", cut.Find("p.diff-heading").TextContent);
        Assert.Equal("diff-lines", cut.Find(".diff-heading").NextElementSibling!.ClassName);
    }

    // 1172 AC-2: lines with little in common, and lines over the length limit, have no marks.
    [Fact]
    public async Task Choose_UnlikeOrTooLongLines_HaveNoMarks()
    {
        string longLine = new string('x', WordDiff.MaxLineLength);
        IRenderedComponent<HistoryPanel> cut = await RenderDiff(
            "buy milk today\nsame\n" + longLine + " a", "call the plumber\nsame\n" + longLine + " b");

        Assert.Empty(cut.FindAll("del, ins, .diff-word"));
        AssertTextsAsTitles(
            cut, "- buy milk today", "+ call the plumber", "  same", "- " + longLine + " a", "+ " + longLine + " b");
    }

    // 1172 AC-5: HTML and Markdown from a note are shown as plain text, in marked and in unmarked pieces.
    [Fact]
    public async Task Choose_MarkupInTheNote_IsPlainText()
    {
        const string Both = "<b>kept</b> <script>alert(1)</script> **bold** and more words here ";
        IRenderedComponent<HistoryPanel> cut = await RenderDiff(
            Both + "<b>old</b><script>a()</script>**x**", Both + "<i>new</i>");

        Assert.NotEmpty(cut.FindAll("del.diff-word"));
        Assert.NotEmpty(cut.FindAll("ins.diff-word"));
        AssertTextsAsTitles(cut, "- " + Both + "<b>old</b><script>a()</script>**x**", "+ " + Both + "<i>new</i>");
        Assert.Empty(cut.FindAll(".diff-lines b, .diff-lines i, .diff-lines script, .diff-lines strong"));
    }

    // 1172 AC-6: a marked line shows the same cleaned text as its title: emoji, a combining mark, a tab, a control
    // character, an invisible one and runs of spaces.
    [Fact]
    public async Task Choose_SpecialCharacters_ShowAsInTheTitle()
    {
        IRenderedComponent<HistoryPanel> cut = await RenderDiff(
            "one  two\tthree \U0001F469\u200D\U0001F4BB e\u0301 four\u0007 five\u200B six",
            "one  two\tthree \U0001F469\u200D\U0001F52C e\u0301 four\u0007 five\u200B  six ");

        Assert.Equal("\U0001F469\u200D\U0001F4BB", cut.Find("del.diff-word").TextContent);
        Assert.Equal("\U0001F469\u200D\U0001F52C", cut.Find("ins.diff-word").TextContent);
        AssertTextsAsTitles(
            cut,
            "- one  two    three \U0001F469\u200D\U0001F4BB e\u0301 four\uFFFD five\uFFFD six",
            "+ one  two    three \U0001F469\u200D\U0001F52C e\u0301 four\uFFFD five\uFFFD  six ");
    }

    // 1172 AC-5: no heading while the version is read (here a sealed one, held in the key store).
    [Fact]
    public async Task Choose_WhileLoading_ShowsNoHeading()
    {
        using ManualResetEventSlim hold = new ManualResetEventSlim();
        data.Keys = FakeKeyStore.Ready();
        data.WriteSensitive("Plan", "old words here\n");
        await data.RefreshAsync();
        EditableNote opened = (await data.State!.ReadSensitive("Plan"))!;
        Assert.Equal(ActionKind.Done, (await data.Actions!.SaveNote(opened, "new words here\n")).Kind);
        IRenderedComponent<HistoryPanel> cut = data.Bunit.Render<HistoryPanel>(p => p
            .Add(h => h.Name, "Plan")
            .Add(h => h.Sensitive, true));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".history-row button")), Wait);
        data.Keys.AgreeHold = hold;
        Task click;
        try
        {
            click = StaleClick.ClickAsync(cut, ".history-row button");
            cut.WaitForAssertion(() => Assert.Equal("Loading…", cut.Find(".history-protect + p").TextContent), Wait);
            Assert.Empty(cut.FindAll(".diff-heading"));
        }
        finally
        {
            hold.Set();
        }

        await click.WaitAsync(Wait);
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".diff-line")), Wait);
        Assert.Single(cut.FindAll(".diff-heading"));
        Assert.Equal("old", cut.Find("del.diff-word").TextContent);
    }

    // AC-12: names and lines are shown on one line; restore hands the chosen version to the parent.
    [Fact]
    public async Task Restore_HandsTheVersionToTheParent()
    {
        data.WriteNote("Plan", "now\n");
        WriteVersion("Plan", Id, "old\u0007\n");
        await data.RefreshAsync();
        (string Id, DateTime SavedUtc)? asked = null;
        IRenderedComponent<HistoryPanel> cut = data.Bunit.Render<HistoryPanel>(p => p
            .Add(h => h.Name, "Plan")
            .Add(h => h.OnRestore, v => asked = v));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".history-row button")), Wait);
        await StaleClick.ClickAsync(cut, ".history-row button");
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("button.restore-version")), Wait);

        Assert.DoesNotContain(cut.FindAll(".diff-line"), l => l.TextContent.Contains('\u0007'));
        await StaleClick.ClickAsync(cut, "button.restore-version");

        Assert.Equal((Id, new DateTime(2026, 10, 29, 9, 0, 0, DateTimeKind.Utc)), asked);
    }

    // 1085 AC-5, AC-13: a protected row shows the word Protected and its name on one line; others show only the time.
    [Fact]
    public async Task Render_ProtectedRows_ShowTheWordAndTheName()
    {
        data.WriteNote("Plan", "now\n");
        WriteVersion("Plan", Id + "!Before review%3F", "a\n");
        WriteVersion("Plan", "20261028T090000000Z!", "b\n");
        WriteVersion("Plan", "20261027T090000000Z", "c\n");
        await data.RefreshAsync();

        IRenderedComponent<HistoryPanel> cut = Render("Plan");

        cut.WaitForAssertion(() => Assert.Equal(
            ["2026-10-29 10:00:00 Protected: Before review?", "2026-10-28 10:00:00 Protected", "2026-10-27 10:00:00"],
            cut.FindAll(".history-row button").Select(b => b.TextContent)), Wait);
        Assert.Equal(
            ["2026-10-29 10:00:00 Protected: Before review?", "2026-10-28 10:00:00 Protected", "2026-10-27 10:00:00"],
            cut.FindAll(".history-row button").Select(b => b.GetAttribute("title")));
        Assert.Equal(2, cut.FindAll(".protected-mark").Count);
    }

    // 1085 AC-13: an unprotected version offers the optional name and Protect this version, which hands both to the
    // parent; a protected one offers only Remove protection.
    [Fact]
    public async Task Choose_OffersProtectOrRemoveProtection()
    {
        data.WriteNote("Plan", "now\n");
        WriteVersion("Plan", Id, "a\n");
        WriteVersion("Plan", "20261028T090000000Z!One", "b\n");
        await data.RefreshAsync();
        List<(string Id, string? VersionName)> protect = [];
        List<string> unprotect = [];
        IRenderedComponent<HistoryPanel> cut = data.Bunit.Render<HistoryPanel>(p => p
            .Add(h => h.Name, "Plan")
            .Add(h => h.OnProtect, v => protect.Add(v))
            .Add(h => h.OnUnprotect, v => unprotect.Add(v)));
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".history-row button").Count), Wait);
        Assert.Empty(cut.FindAll(".history-protect"));

        await StaleClick.ClickAsync(cut, ".history-row:nth-child(1) button");
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("button.restore-version")), Wait);
        Assert.Equal("Protect this version", cut.Find("button.protect-version").TextContent);
        Assert.Equal("Name (optional)", cut.Find(".history-protect label").TextContent.Trim());
        Assert.Empty(cut.FindAll("button.unprotect-version"));
        await StaleClick.InputAsync(cut, "input.version-name", new ChangeEventArgs { Value = "Two" });
        await StaleClick.ClickAsync(cut, "button.protect-version");
        cut.WaitForAssertion(() => Assert.Equal([(Id, (string?)"Two")], protect), Wait);

        await StaleClick.ClickAsync(cut, ".history-row:nth-child(2) button");
        cut.WaitForAssertion(() => Assert.Equal("Remove protection", cut.Find("button.unprotect-version").TextContent), Wait);
        Assert.Empty(cut.FindAll("input.version-name"));
        Assert.Empty(cut.FindAll("button.protect-version"));
        await StaleClick.ClickAsync(cut, "button.unprotect-version");
        cut.WaitForAssertion(() => Assert.Equal(["20261028T090000000Z"], unprotect), Wait);
        Assert.All(cut.FindAll("button"), b => Assert.Equal("button", b.GetAttribute("type")));
    }

    // 1085: Enter in the name field does what Protect this version does; another key does nothing.
    [Fact]
    public async Task NameField_Enter_Protects_AndFocusesTheButton()
    {
        data.WriteNote("Plan", "now\n");
        string path = WriteVersion("Plan", Id, "a\n");
        await data.RefreshAsync();
        List<(string Id, string? VersionName)> protect = [];
        IRenderedComponent<HistoryPanel> cut = data.Bunit.Render<HistoryPanel>(p => p
            .Add(h => h.Name, "Plan")
            .Add(h => h.OnProtect, v =>
            {
                protect.Add(v);
                File.Move(path, Path.Combine(Path.GetDirectoryName(path)!, Id + "!Two.md"));
            }));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".history-row button")), Wait);
        await StaleClick.ClickAsync(cut, ".history-row button");
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("button.restore-version")), Wait);
        await StaleClick.InputAsync(cut, "input.version-name", new ChangeEventArgs { Value = "Two" });

        await StaleClick.KeyDownAsync(cut, "input.version-name", new KeyboardEventArgs { Key = "o" });
        Assert.Empty(protect);
        await StaleClick.KeyDownAsync(cut, "input.version-name", new KeyboardEventArgs { Key = "Enter" });

        cut.WaitForAssertion(() => Assert.Equal("Remove protection", cut.Find("button.unprotect-version").TextContent), Wait);
        Assert.Equal([(Id, (string?)"Two")], protect);
        Assert.Empty(cut.FindAll("input.version-name"));
        cut.WaitForAssertion(() => data.Bunit.JSInterop.VerifyFocusAsyncInvoke(), Wait);
    }

    // 1085 AC-9: a sensitive note's version offers Protect this version without a name field.
    [Fact]
    public async Task Choose_Sensitive_ShowsNoNameField()
    {
        data.Keys = FakeKeyStore.Ready();
        data.WriteSensitive("Plan", "old\n");
        await data.RefreshAsync();
        EditableNote opened = (await data.State!.ReadSensitive("Plan"))!;
        Assert.Equal(ActionKind.Done, (await data.Actions!.SaveNote(opened, "new\n")).Kind);
        List<(string Id, string? VersionName)> protect = [];
        IRenderedComponent<HistoryPanel> cut = data.Bunit.Render<HistoryPanel>(p => p
            .Add(h => h.Name, "Plan")
            .Add(h => h.Sensitive, true)
            .Add(h => h.OnProtect, v => protect.Add(v)));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".history-row button")), Wait);

        await StaleClick.ClickAsync(cut, ".history-row button");
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("button.restore-version")), Wait);

        Assert.Empty(cut.FindAll("input.version-name"));
        await StaleClick.ClickAsync(cut, "button.protect-version");
        cut.WaitForAssertion(() => Assert.Equal([(Id, (string?)null)], protect), Wait);
    }

    // 1092 AC-13: Thin out by age… is there only while the answer is Not now, also for a note without versions, and
    // asks the parent.
    [Theory]
    [InlineData(null)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ThinButton_OnlyWhileDeclined(bool? answer)
    {
        data.WriteNote("Plan", "now\n");
        if (answer is { } agreed)
        {
            new SettingsStore(data.Root).SaveThinByAge(agreed);
        }

        await data.RefreshAsync();
        int asked = 0;
        IRenderedComponent<HistoryPanel> cut = data.Bunit.Render<HistoryPanel>(p => p
            .Add(h => h.Name, "Plan")
            .Add(h => h.OnThin, () => { asked++; }));
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup, StringComparison.Ordinal), Wait);

        if (answer != false)
        {
            Assert.Empty(cut.FindAll("button.thin-history"));
            return;
        }

        Assert.Equal("Thin out by age…", cut.Find("button.thin-history").TextContent);
        await StaleClick.ClickAsync(cut, "button.thin-history");
        Assert.Equal(1, asked);
    }

    // AC-12: the time text is local yyyy-MM-dd HH:mm:ss.
    [Fact]
    public void TimeText_IsLocal()
    {
        TimeZoneInfo zone = TimeZoneInfo.CreateCustomTimeZone("Plus2", TimeSpan.FromHours(2), "Plus2", "Plus2");

        Assert.Equal("2026-10-29 11:30:05", HistoryPanel.TimeText(new DateTime(2026, 10, 29, 9, 30, 5, DateTimeKind.Utc), zone));
    }

    private IRenderedComponent<HistoryPanel> Render(string name) =>
        data.Bunit.Render<HistoryPanel>(p => p.Add(h => h.Name, name));

    // The panel with the diff of one version, holding old, to a note holding current.
    private async Task<IRenderedComponent<HistoryPanel>> RenderDiff(string old, string current)
    {
        data.WriteNote("Plan", current);
        WriteVersion("Plan", Id, old);
        await data.RefreshAsync();
        IRenderedComponent<HistoryPanel> cut = Render("Plan");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".history-row button")), Wait);
        await StaleClick.ClickAsync(cut, ".history-row button");
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".diff-line")), Wait);
        return cut;
    }

    private static void AssertTextsAsTitles(IRenderedComponent<HistoryPanel> cut, params string[] expected)
    {
        Assert.Equal(expected, cut.FindAll(".diff-line").Select(l => l.TextContent));
        Assert.Equal(expected, cut.FindAll(".diff-line").Select(l => l.GetAttribute("title")));
    }

    private string WriteVersion(string name, string id, string text)
    {
        string folder = Path.Combine(data.Root, NoteHistory.FolderName, name);
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, id + ".md");
        File.WriteAllText(path, text);
        return path;
    }
}
