using System.Globalization;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace Context.Tests;

public sealed class NotesPanelTests : IDisposable
{
    private readonly DesktopFixture data = new();

    private IRenderedComponent<StatusBarView>? bar;

    // 455: feedback goes to the status bar, which Main renders; tests render the bar next to the panel.
    private IRenderedComponent<StatusBarView> Bar => bar ??= data.Bunit.Render<StatusBarView>();

    public void Dispose() => data.Dispose();

    // 240 AC-1: the stored entries that name an existing note, newest first; an entry naming no note (deleted or
    // renamed outside the app) is left out. 192 AC-4: rows show no date.
    [Fact]
    public async Task Render_Recent_StoredOrder_MissingLeftOut_NoDate()
    {
        data.WriteNote("beta", "b");
        data.WriteNote("Alpha", "a");
        data.WriteNote("Gamma", "c");
        data.WriteRecent("beta", "Gone", "Alpha", "alpha");

        IRenderedComponent<NotesPanel> cut = await data.RenderAsync<NotesPanel>();

        IReadOnlyList<IElement> items = cut.FindAll("li.note");
        Assert.Equal(["beta", "Alpha"], items.Select(i => i.QuerySelector(".name")!.TextContent).ToArray());
        Assert.Equal("beta", items[0].QuerySelector(".name")!.GetAttribute("title"));
        Assert.Equal("Recent notes", Assert.Single(cut.FindAll("ul.note-list")).GetAttribute("aria-label"));
        Assert.True(cut.Find("ul.note-list").ClassList.Contains("recent-notes"));
        Assert.Empty(cut.FindAll("li.note .time"));
        Assert.DoesNotMatch(@"\d{4}-\d{2}-\d{2} \d{2}:\d{2}", cut.Find(".note-list").TextContent);
    }

    // 192 AC-4, 240 AC-1 / AC-3: a row is the name button, then locked for a sensitive note, without a time; there
    // is no toggle and no nested list, even for a note with subpages.
    [Fact]
    public async Task Row_NameThenLocked_NoToggle_NoTime()
    {
        data.WriteNote("Plan", "p");
        data.WriteFile(Path.Combine("Plan", "Sub.md"), "s");
        data.Keys = FakeKeyStore.Ready();
        data.WriteSensitive("Secret", "x");
        data.WriteRecent("Plan", "Secret", "Plan/Sub");

        IRenderedComponent<NotesPanel> cut = await data.RenderAsync<NotesPanel>();

        IReadOnlyList<IElement> rows = cut.FindAll("li.note");
        Assert.Equal(3, rows.Count);
        Assert.Equal(["name"], rows[0].Children.Select(c => c.ClassList.First()).ToArray());
        Assert.Equal(["name", "locked"], rows[1].Children.Select(c => c.ClassList.First()).ToArray());
        Assert.Equal("locked", rows[1].QuerySelector(".locked")!.TextContent);
        Assert.Equal(["name"], rows[2].Children.Select(c => c.ClassList.First()).ToArray());
        Assert.All(rows, r => Assert.True(r.QuerySelector("button.name")!.ClassList.Contains("cut")));
        Assert.All(rows, r => Assert.Equal("button", r.QuerySelector("button.name")!.GetAttribute("type")));
        Assert.Empty(cut.FindAll("button.toggle"));
        Assert.Empty(cut.FindAll("ul.note-children"));
        Assert.Empty(cut.FindAll("li.note .time"));
    }

    // 608 AC-2 (was 197 AC-1, AC-3): the panel has no bar and none of the page buttons (they are in the icon strip);
    // no logo, no visible "Notes" heading, and the list keeps its label.
    [Fact]
    public async Task Panel_NoBar_NoPageButtons_ListLabelled()
    {
        data.WriteNote("Plan", "p");
        data.WriteFile(Path.Combine("Plan", "Sub.md"), "s");
        data.WriteRecent("Plan/Sub", "Plan");

        IRenderedComponent<NotesPanel> cut = await data.RenderAsync<NotesPanel>();

        Assert.Empty(cut.FindAll(".notes-bar"));
        Assert.Empty(cut.FindAll(".notes-bar-buttons"));
        foreach (string cls in new[] { "triage-open", "people-open", "tags-open", "todos-open", "decisions-open", "settings-open" })
        {
            Assert.Empty(cut.FindAll("button." + cls));
        }

        Assert.Empty(cut.FindAll("svg.logo"));
        Assert.DoesNotContain(cut.FindAll("h2"), h => h.TextContent.Contains("Notes"));
        Assert.Equal("Recent notes", Assert.Single(cut.FindAll("ul.note-list")).GetAttribute("aria-label"));
        Assert.Empty(cut.FindAll("ul.note-children"));
    }

    // 218 AC-2: Search moved to the top bar; the sidebar has no Search button.
    [Fact]
    public async Task Bar_HasNoSearchButton()
    {
        IRenderedComponent<NotesPanel> cut = await data.RenderAsync<NotesPanel>();

        Assert.Empty(cut.FindAll("button.search-open"));
    }

    // 207 AC-8: the saved searches sit first, above the note list (608: the bar moved to the icon strip): a cut name
    // with the query as title, and an icon remove button; clicking an entry asks for its query.
    [Fact]
    public async Task SavedSearches_BetweenBarAndList_ClickAsksForQuery()
    {
        data.WriteNote("Plan", "p");
        data.WriteFile(
            SettingsStore.FileName,
            "{\"x\":1,\"savedSearches\":[{\"name\":\"Open  job1234\",\"query\":\"#job1234 and not #done\"},"
            + "{\"name\":\"<b>Budget</b>\",\"query\":\"budget\"}]}");
        data.WriteRecent("Plan");
        List<string> searched = [];
        await data.RefreshAsync();
        IRenderedComponent<NotesPanel> cut = data.Bunit.Render<NotesPanel>(p => p.Add(n => n.OnSearch, (string text) => searched.Add(text)));

        IElement nav = cut.Find("nav.saved-searches");
        Assert.Equal("Saved searches", nav.GetAttribute("aria-label"));
        IElement[] order = cut.Find("section.notes").Children.ToArray();
        int navAt = Array.FindIndex(order, e => e.ClassList.Contains("saved-searches"));
        Assert.Equal(0, navAt);
        // 696: the Recent heading and its body (holding the note list) follow the saved searches.
        Assert.True(order[1].ClassList.Contains("section-head"));
        Assert.True(order[2].ClassList.Contains("recent-body"));
        Assert.True(order[2].Children[0].ClassList.Contains("note-list"));
        IElement[] entries = nav.QuerySelectorAll("button.saved-search").ToArray();
        Assert.Equal(["Open job1234", "<b>Budget</b>"], entries.Select(b => b.TextContent).ToArray());
        Assert.Empty(nav.QuerySelectorAll("b"));
        Assert.Equal(["#job1234 and not #done", "budget"], entries.Select(b => b.GetAttribute("title")!).ToArray());
        Assert.All(entries, b => Assert.True(b.ClassList.Contains("cut")));
        IElement[] removes = nav.QuerySelectorAll("button.saved-search-remove").ToArray();
        Assert.Equal(["Remove Open job1234", "Remove <b>Budget</b>"], removes.Select(b => b.GetAttribute("aria-label")!).ToArray());
        Assert.Equal(["Remove Open job1234", "Remove <b>Budget</b>"], removes.Select(b => b.GetAttribute("title")!).ToArray());
        Assert.All(removes, b => Assert.Equal("×", b.TextContent));
        Assert.All(nav.QuerySelectorAll("button"), b => Assert.Equal("button", b.GetAttribute("type")));

        await StaleClick.FireAsync(cut, () => cut.Find("nav.saved-searches").QuerySelectorAll("button.saved-search")[0], e => e.ClickAsync(new MouseEventArgs()));

        Assert.Equal(["#job1234 and not #done"], searched);
    }

    // 207 AC-8: no entries (no file, no property, an empty list) shows no nav.
    [Theory]
    [InlineData(null)]
    [InlineData("{\"dayEnd\":{}}")]
    [InlineData("{\"savedSearches\":[]}")]
    public async Task SavedSearches_None_NoNav(string? json)
    {
        data.WriteNote("Plan", "p");
        if (json is not null)
        {
            data.WriteFile(SettingsStore.FileName, json);
        }

        IRenderedComponent<NotesPanel> cut = await data.RenderAsync<NotesPanel>();

        Assert.Empty(cut.FindAll("nav.saved-searches"));
        Assert.Empty(cut.FindAll(".saved-searches-unreadable"));
    }

    // 207 AC-8: an unreadable settings.json shows the red line instead of the list.
    [Theory]
    [InlineData("{")]
    [InlineData("{\"savedSearches\":{}}")]
    [InlineData("{\"savedSearches\":[{\"name\":\"a\"}]}")]
    public async Task SavedSearches_Unreadable_RedLine(string json)
    {
        data.WriteNote("Plan", "p");
        data.WriteFile(SettingsStore.FileName, json);
        data.WriteRecent("Plan");

        IRenderedComponent<NotesPanel> cut = await data.RenderAsync<NotesPanel>();

        Assert.Empty(cut.FindAll("nav.saved-searches"));
        IElement line = cut.Find(".notes > p.saved-searches-unreadable");
        Assert.Equal("Can't read saved searches.", line.TextContent);
        Assert.True(line.ClassList.Contains("red"));
        Assert.Single(cut.FindAll("ul.note-list"));
    }

    // 207 AC-9: remove takes the entry out (grey line); a name no longer stored is refused in red.
    [Fact]
    public async Task SavedSearches_Remove_GreyLine_GoneIsRed()
    {
        data.WriteNote("Plan", "p");
        data.WriteFile(
            SettingsStore.FileName,
            "{\"savedSearches\":[{\"name\":\"Work\",\"query\":\"#work\"},{\"name\":\"Home\",\"query\":\"#home\"}]}");
        IRenderedComponent<NotesPanel> cut = await data.RenderAsync<NotesPanel>();

        await StaleClick.ClickAsync(cut, "button.saved-search-remove[aria-label='Remove Work']");

        cut.WaitForAssertion(() => Assert.Equal(
            ["Home"], cut.FindAll("button.saved-search").Select(b => b.TextContent).ToArray()), Wait);
        Bar.WaitForAssertion(() => Assert.Equal(
            "Removed saved search Work.", data.StatusBar.Text), Wait);
        Assert.Equal("grey", data.StatusBar.Css);
        Assert.Equal("status", Bar.Find("p.main-status").GetAttribute("role"));
        Assert.Empty(cut.FindAll("p.saved-search-result"));

        // Removed outside the app, not yet refreshed: the button is still shown.
        data.WriteFile(SettingsStore.FileName, "{\"savedSearches\":[]}");
        await StaleClick.ClickAsync(cut, "button.saved-search-remove[aria-label='Remove Home']");

        Bar.WaitForAssertion(() => Assert.Equal(
            "That saved search is gone. Nothing was done.", data.StatusBar.Text), Wait);
        Assert.Equal("red", data.StatusBar.Css);
    }

    // AC-4: an empty folder shows the empty state.
    [Fact]
    public async Task Render_NoNotes_EmptyLine()
    {
        Directory.CreateDirectory(data.Root);

        IRenderedComponent<NotesPanel> cut = await data.RenderAsync<NotesPanel>();

        IElement line = cut.Find("p");
        Assert.Equal("No notes yet", line.TextContent);
        Assert.True(line.ClassList.Contains("grey"));
    }

    // AC-4: a missing data folder shows the empty states (all panels) and is not created.
    [Fact]
    public async Task Render_MissingFolder_EmptyAndNotCreated()
    {
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        Assert.Equal("No notes yet", cut.Find(".notes p").TextContent);
        Assert.Equal("No todos yet", cut.Find(".todos p").TextContent);
        Assert.False(Directory.Exists(data.Root));
    }

    // AC-4, 240 AC-6: a listing that throws shows the fixed red line.
    [Fact]
    public async Task Render_ListingThrows_RedLine()
    {
        if (OperatingSystem.IsWindows())
        {
            return; // Unix permissions only; Windows ACLs would need their own setup.
        }

        Directory.CreateDirectory(data.Root);
        data.WriteNote("Alpha", "a");
        data.WriteRecent("Alpha");
        File.SetUnixFileMode(data.Root, UnixFileMode.UserWrite);
        try
        {
            IRenderedComponent<NotesPanel> cut = await data.RenderAsync<NotesPanel>();

            IElement line = cut.Find("p");
            Assert.Equal("Can't read the notes folder.", line.TextContent);
            Assert.True(line.ClassList.Contains("red"));
        }
        finally
        {
            File.SetUnixFileMode(
                data.Root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    // AC-5: a hostile note name is encoded text, in the title and in a subpage's parent. (240: recent.json only holds
    // names that pass the note name rules, so a name with a control character or a backslash is never listed.)
    [Fact]
    public async Task Render_HostileName_Encoded()
    {
        if (OperatingSystem.IsWindows())
        {
            return; // Windows file names can't hold < or >.
        }

        const string Hostile = "<script>alert(1)<script> <img src=x onerror=alert(1)>";
        data.WriteNote(Hostile, "x");
        data.WriteFile(Path.Combine(Hostile, "<img src=y>.md"), "y");
        data.WriteRecent(Hostile + "/<img src=y>", Hostile);

        IRenderedComponent<NotesPanel> cut = await data.RenderAsync<NotesPanel>();

        Assert.Empty(cut.FindAll("script"));
        Assert.Empty(cut.FindAll("img"));
        IReadOnlyList<IElement> names = cut.FindAll(".name");
        Assert.Equal("<img src=y>", Title(names[0]));
        Assert.Equal(Hostile, names[0].QuerySelector(".note-parent")!.TextContent);
        Assert.Equal(Hostile, names[1].TextContent);
        Assert.Equal(Hostile, names[1].GetAttribute("title"));
    }

    // 134 AC-7: the entry row is a plain text field (no @bind) and a New note button.
    [Fact]
    public async Task EntryRow_TextFieldWithoutButton()
    {
        IRenderedComponent<NotesPanel> cut = await data.RenderAsync<NotesPanel>();

        Assert.Equal("text", cut.Find(".note-entry input").GetAttribute("type"));
        Assert.Empty(cut.FindAll("button.note-new"));
        Assert.Equal("New note title", cut.Find(".note-new-title").GetAttribute("placeholder"));
    }

    // 134 AC-7: Enter or the button creates the note, clears the field, opens the note and shows the accent status.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EntryRow_Create_ClearsOpensAndShowsCreated(bool enter)
    {
        List<string> opened = [];
        await data.RefreshAsync();
        IRenderedComponent<NotesPanel> cut = data.Bunit.Render<NotesPanel>(p => p.Add(n => n.OnOpen, (string name) => opened.Add(name)));

        await StaleClick.InputAsync(cut, ".note-new-title", new ChangeEventArgs { Value = "Plan.md" });
        if (enter)
        {
            await StaleClick.KeyDownAsync(cut, ".note-new-title", new KeyboardEventArgs { Key = "Enter" });
        }
        else
        {
            await StaleClick.KeyDownAsync(cut, ".note-new-title", new KeyboardEventArgs { Key = "Enter" });
        }

        Assert.Equal("# Plan\n", File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
        Assert.Equal(["Plan"], opened);
        cut.WaitForAssertion(() => Assert.Equal(string.Empty, cut.Find(".note-new-title").GetAttribute("value")), Wait);
        IElement status = Bar.Find(".main-status");
        Assert.Equal("Created Plan", status.TextContent);
        Assert.True(status.ClassList.Contains("accent"));
        Assert.Equal("status", status.GetAttribute("role"));

        // 240: OnOpen is the test's handler here, so nothing records the open; RecentNotesActionsTests covers the
        // New note field through Main (AC-9).
        cut.WaitForAssertion(() => Assert.Equal("No recently opened notes.", cut.Find(".recent-empty").TextContent), Wait);
    }

    // 134 AC-7: a refusal shows the fixed red text, keeps the typed title and opens nothing.
    [Theory]
    [InlineData("a/b", "A note title can't contain / \\ : or control characters.")]
    [InlineData("alpha", "Note alpha already exists.")]
    public async Task EntryRow_Refused_RedLine(string title, string text)
    {
        data.WriteNote("Alpha", "a");
        List<string> opened = [];
        await data.RefreshAsync();
        IRenderedComponent<NotesPanel> cut = data.Bunit.Render<NotesPanel>(p => p.Add(n => n.OnOpen, (string name) => opened.Add(name)));

        await StaleClick.InputAsync(cut, ".note-new-title", new ChangeEventArgs { Value = title });
        await StaleClick.KeyDownAsync(cut, ".note-new-title", new KeyboardEventArgs { Key = "Enter" });

        IElement status = Bar.Find(".main-status");
        Assert.Equal(text, status.TextContent);
        Assert.True(status.ClassList.Contains("red"));
        Assert.Equal("status", status.GetAttribute("role"));
        Assert.Equal(title, cut.Find(".note-new-title").GetAttribute("value"));
        Assert.Equal(text, status.GetAttribute("title"));
        Assert.Empty(opened);
        await StaleClick.InputAsync(cut, ".note-new-title", new ChangeEventArgs { Value = "x" });
        Assert.Empty(cut.FindAll(".note-entry-result"));
        Assert.Equal(string.Empty, data.StatusBar.Text);
        Assert.Equal("a", File.ReadAllText(Path.Combine(data.Root, "Alpha.md")));
    }

    // 139 AC-6: the Import button is a typed button; a cancelled dialog calls no action and shows no text.
    [Fact]
    public async Task Import_Cancelled_NothingHappens()
    {
        data.WriteNote("Plan", "text\n");
        IRenderedComponent<NotesPanel> cut = await data.RenderAsync<NotesPanel>();
        SortedDictionary<string, string> before = Files();
        int builds = data.State!.Builds;

        IElement button = cut.Find(".notes button.import");
        Assert.Equal("Import", button.TextContent);
        Assert.Equal("button", button.GetAttribute("type"));
        await StaleClick.FireAsync(cut, () => cut.Find(".notes button.import"), e => e.ClickAsync(new MouseEventArgs()));

        Assert.Equal(1, data.Dialog.ImportOpens);
        Assert.Empty(cut.FindAll(".import-result p"));
        Assert.Equal("status", cut.Find(".import-result").GetAttribute("role"));
        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Equal(before, Files());
        Assert.Equal(builds, data.State.Builds);
    }

    // 385 AC-6: a cancelled picker after an import clears the previous result lines (Done, red or Not replaced),
    // keeps the status region in the page, calls no action and changes no file.
    [Theory]
    [InlineData("done")]
    [InlineData("red")]
    [InlineData("notreplaced")]
    public async Task Import_CancelledAfterAnImport_ClearsTheLines(string kind)
    {
        data.WriteNote("Plan", "old\n");
        string source = kind switch
        {
            "done" => Source("Fresh.md", "fresh\n"),
            "red" => data.Outside("Gone.md"),
            _ => Source("Plan.md", "new\n"),
        };
        data.Dialog.ImportPaths = [source];
        IRenderedComponent<NotesPanel> cut = await data.RenderAsync<NotesPanel>();

        await StaleClick.ClickAsync(cut, "button.import");
        if (kind == "notreplaced")
        {
            cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[role=dialog]")), Wait);
            await StaleClick.ClickAsync(cut, "[role=dialog] button.cancel");
        }

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".import-result p")), Wait);
        Assert.Empty(cut.FindAll("[role=dialog]"));
        await data.State!.ReloadsSettled().WaitAsync(Wait);
        SortedDictionary<string, string> before = Files();
        int builds = data.State.Builds;
        data.Dialog.ImportPaths = [];

        await StaleClick.ClickAsync(cut, "button.import");

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".import-result p")), Wait);
        Assert.Equal(2, data.Dialog.ImportOpens);
        Assert.Equal("status", cut.Find(".import-result").GetAttribute("role"));
        Assert.Equal(before, Files());
        Assert.Equal(builds, data.State.Builds);
    }

    // 139 AC-6: each chosen file gets one line in the chosen order (accent done, red refused); new notes are listed.
    [Fact]
    public async Task Import_SeveralFiles_OneLineEachInOrder()
    {
        string beta = Source("Beta.md", "b\n");
        string missing = data.Outside("Gone.md");
        string alpha = Source("Alpha.md", "a\n");
        data.Dialog.ImportPaths = [beta, missing, alpha];
        IRenderedComponent<NotesPanel> cut = await data.RenderAsync<NotesPanel>();

        await StaleClick.ClickAsync(cut, "button.import");

        Assert.Equal(1, data.Dialog.ImportOpens);
        IElement region = cut.Find(".import-result");
        Assert.Equal("status", region.GetAttribute("role"));
        IReadOnlyList<IElement> lines = cut.FindAll(".import-result p");
        Assert.Equal(
            [
                "Imported Beta. The source is unchanged; delete it if you don't need the plain copy: " + beta,
                "No such file: " + missing,
                "Imported Alpha. The source is unchanged; delete it if you don't need the plain copy: " + alpha,
            ],
            lines.Select(l => l.TextContent).ToArray());
        Assert.Equal([true, false, true], lines.Select(l => l.ClassList.Contains("accent")).ToArray());
        Assert.Equal([false, true, false], lines.Select(l => l.ClassList.Contains("red")).ToArray());
        Assert.All(lines, l => Assert.Equal(l.TextContent, l.GetAttribute("title")));
        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Equal(["Alpha.md", "Beta.md"], Files().Keys);
        Assert.Equal("b\n", File.ReadAllText(Path.Combine(data.Root, "Beta.md")));
        // 240: importing opens nothing, so the imported notes are not listed as recently opened.
        cut.WaitForAssertion(() => Assert.Equal("No recently opened notes.", cut.Find(".recent-empty").TextContent), Wait);
        Assert.Empty(cut.FindAll("li.note"));
    }

    // 139 AC-6: more than 100 files are refused as a whole.
    [Fact]
    public async Task Import_Over100Files_RefusedNothingImported()
    {
        data.Dialog.ImportPaths = Enumerable.Range(0, 101).Select(i => Source($"N{i}.md", "x\n")).ToList();
        IRenderedComponent<NotesPanel> cut = await data.RenderAsync<NotesPanel>();

        await StaleClick.ClickAsync(cut, "button.import");

        IElement line = Assert.Single(cut.FindAll(".import-result p"));
        Assert.Equal("Choose at most 100 files.", line.TextContent);
        Assert.True(line.ClassList.Contains("red"));
        Assert.False(Directory.Exists(data.Root));
    }

    // 139 AC-6: exactly 100 files are all imported.
    [Fact]
    public async Task Import_100Files_AllImported()
    {
        data.Dialog.ImportPaths = Enumerable.Range(0, 100).Select(i => Source($"N{i}.md", "x\n")).ToList();
        IRenderedComponent<NotesPanel> cut = await data.RenderAsync<NotesPanel>();

        await StaleClick.ClickAsync(cut, "button.import");

        Assert.Equal(100, cut.FindAll(".import-result p.accent").Count);
        Assert.Equal(100, Files().Count);
    }

    // 139 AC-7: a file that would replace a note is not written on the first pass; one dialog asks, and Confirm
    // replaces exactly that note.
    [Fact]
    public async Task Import_ReplacingFile_AsksThenReplaces()
    {
        data.WriteNote("Plan", "old\n");
        string plan = Source("plan.md", "new\n");
        string other = Source("Other.md", "other\n");
        data.Dialog.ImportPaths = [plan, other];
        IRenderedComponent<NotesPanel> cut = await data.RenderAsync<NotesPanel>();

        await StaleClick.ClickAsync(cut, "button.import");

        Assert.Equal("old\n", File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
        Assert.Equal("other\n", File.ReadAllText(Path.Combine(data.Root, "Other.md")));
        IElement dialog = Assert.Single(cut.FindAll("[role=dialog]"));
        Assert.Equal("Replace Plan?", dialog.QuerySelector(".question")!.TextContent);
        Assert.Equal("Replace", dialog.QuerySelector("button.confirm")!.TextContent);
        Assert.StartsWith("Imported Other.", Assert.Single(cut.FindAll(".import-result p")).TextContent, StringComparison.Ordinal);

        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");

        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Equal("new\n", File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
        Assert.Equal("other\n", File.ReadAllText(Path.Combine(data.Root, "Other.md")));
        Assert.Equal(["Other.md", "Plan.md"], Files().Keys);
        IReadOnlyList<IElement> lines = cut.FindAll(".import-result p");
        Assert.Equal(
            ["Replaced Plan. The source is unchanged; delete it if you don't need the plain copy: " + plan],
            lines.Take(1).Select(l => l.TextContent).ToArray());
        Assert.True(lines[0].ClassList.Contains("accent"));
        Assert.StartsWith("Imported Other.", lines[1].TextContent, StringComparison.Ordinal);
        Assert.Equal(1, data.Dialog.ImportOpens);
    }

    // 139 AC-7: several replacing files are asked about together; Cancel or Esc leaves every one of them unchanged.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Import_ReplacingFiles_CancelOrEsc_LeavesThemUnchanged(bool esc)
    {
        data.WriteNote("Plan", "old plan\n");
        data.WriteNote("Ideas", "old ideas\n");
        data.Dialog.ImportPaths = [Source("Plan.md", "new\n"), Source("Fresh.md", "fresh\n"), Source("Ideas.md", "new\n")];
        IRenderedComponent<NotesPanel> cut = await data.RenderAsync<NotesPanel>();

        await StaleClick.ClickAsync(cut, "button.import");

        Assert.Equal("Replace 2 notes? Plan, Ideas", cut.Find("[role=dialog] .question").TextContent);
        SortedDictionary<string, string> before = Files();
        if (esc)
        {
            await StaleClick.KeyDownAsync(cut, "[role=dialog]", new KeyboardEventArgs { Key = "Escape" });
        }
        else
        {
            await StaleClick.ClickAsync(cut, "[role=dialog] button.cancel");
        }

        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Equal(before, Files());
        Assert.Equal("old plan\n", File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
        Assert.Equal("old ideas\n", File.ReadAllText(Path.Combine(data.Root, "Ideas.md")));
        IReadOnlyList<IElement> lines = cut.FindAll(".import-result p");
        Assert.Equal("Not replaced: Plan", lines[0].TextContent);
        Assert.StartsWith("Imported Fresh.", lines[1].TextContent, StringComparison.Ordinal);
        Assert.Equal("Not replaced: Ideas", lines[2].TextContent);
        Assert.False(lines[0].ClassList.Contains("accent"));
    }

    // 139 AC-11: a path with a control character or a line break is shown on one line with it replaced.
    [Fact]
    public async Task Import_ControlCharacterInThePath_ShownOnOneLine()
    {
        if (OperatingSystem.IsWindows())
        {
            return; // Windows paths can't hold control characters.
        }

        string folder = data.Outside("odd\u0007\nfolder");
        Directory.CreateDirectory(folder);
        string source = Path.Combine(folder, "Plan.md");
        File.WriteAllText(source, "text\n");
        data.Dialog.ImportPaths = [source, Path.Combine(folder, "Gone.md")];
        IRenderedComponent<NotesPanel> cut = await data.RenderAsync<NotesPanel>();

        await StaleClick.ClickAsync(cut, "button.import");

        IReadOnlyList<IElement> lines = cut.FindAll(".import-result p");
        Assert.Equal(2, lines.Count);
        Assert.All(lines, l =>
        {
            Assert.Contains("odd\uFFFD folder", l.TextContent, StringComparison.Ordinal);
            Assert.DoesNotContain('\n', l.TextContent);
            Assert.DoesNotContain('\u0007', l.TextContent);
            Assert.DoesNotContain('\u0007', l.GetAttribute("title")!);
        });
    }

    // 662 AC-9 / AC-11: the Import LogSeq graph button is a typed button; a cancelled folder picker shows nothing and
    // clears earlier lines; a folder that is no graph is one red line and no dialog.
    [Fact]
    public async Task LogseqImport_CancelledOrNoGraph()
    {
        data.WriteNote("Plan", "text\n");
        IRenderedComponent<NotesPanel> cut = await data.RenderAsync<NotesPanel>();
        await data.State!.ReloadsSettled().WaitAsync(Wait);
        SortedDictionary<string, string> before = Files();
        int builds = data.State.Builds;
        IElement button = cut.Find(".notes button.import-logseq");
        Assert.Equal("Import LogSeq graph", button.TextContent);
        Assert.Equal("button", button.GetAttribute("type"));
        string empty = data.Outside("empty");
        Directory.CreateDirectory(empty);
        data.Dialog.Folder = empty;

        await StaleClick.ClickAsync(cut, "button.import-logseq");

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".import-result p")), Wait);
        IElement line = cut.Find(".import-result p");
        Assert.Equal(DesktopActions.LogseqNotGraphText, line.TextContent);
        Assert.True(line.ClassList.Contains("red"));
        Assert.Empty(cut.FindAll("[role=dialog]"));

        data.Dialog.Folder = null;
        await StaleClick.ClickAsync(cut, "button.import-logseq");

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".import-result p")), Wait);
        Assert.Equal(2, data.Dialog.FolderOpens);
        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Equal(before, Files());
        Assert.Equal(builds, data.State.Builds);
    }

    // 662 AC-6: the preview lists the counts, each note, the clashes and the skipped files; Cancel and Esc write
    // nothing.
    [Theory]
    [InlineData("cancel")]
    [InlineData("escape")]
    public async Task LogseqImport_Preview_CancelWritesNothing(string how)
    {
        data.WriteNote("Plan", "mine\n");
        string graph = Graph(("pages/plan.md", "graph\n"), ("pages/a___b.md", "b\n"), ("journals/2024_01_02.md", "- d\n"),
            ("journals/oops.md", "x\n"));
        data.Dialog.Folder = graph;
        IRenderedComponent<NotesPanel> cut = await data.RenderAsync<NotesPanel>();
        await data.State!.ReloadsSettled().WaitAsync(Wait);
        SortedDictionary<string, string> before = Files();
        int builds = data.State.Builds;

        await StaleClick.ClickAsync(cut, "button.import-logseq");

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[role=dialog]")), Wait);
        Assert.Equal("Import the notes, daily notes and assets of the LogSeq graph " + graph + "?", cut.Find("[role=dialog] .question").TextContent);
        Assert.Equal("2 notes, 1 daily notes, 0 assets", cut.Find(".logseq-counts").TextContent);
        Assert.Equal(["2024-01-02", "a", "a/b"], cut.FindAll(".logseq-notes li").Select(l => l.TextContent).ToArray());
        Assert.Equal(["Already in Context: plan"], cut.FindAll(".logseq-clashes li").Select(l => l.TextContent).ToArray());
        Assert.Equal(["Not a journal date: journals/oops.md"], cut.FindAll(".logseq-skipped li").Select(l => l.TextContent).ToArray());
        Assert.Equal("Import", cut.Find("[role=dialog] button.confirm").TextContent);
        IElement preview = cut.Find(".logseq-preview");
        Assert.Equal(("region", "Import preview", "0"),
            (preview.GetAttribute("role"), preview.GetAttribute("aria-label"), preview.GetAttribute("tabindex")));

        if (how == "cancel")
        {
            await StaleClick.ClickAsync(cut, "[role=dialog] button.cancel");
        }
        else
        {
            await StaleClick.KeyDownAsync(cut, "[role=dialog]", new KeyboardEventArgs { Key = "Escape" });
        }

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[role=dialog]")), Wait);
        Assert.Empty(cut.FindAll(".import-result p"));
        Assert.Equal(before, Files());
        Assert.Equal(builds, data.State.Builds);
    }

    // 662 AC-7 / AC-10: Import creates the planned notes, shows the accent line naming the unchanged folder and a red
    // line for a note that appeared after the preview, which keeps its text; the state refreshes once.
    [Fact]
    public async Task LogseqImport_Confirmed_AccentLineAndFailures()
    {
        string graph = Graph(("pages/Fresh.md", "graph fresh\n"), ("pages/Other.md", "other\n"),
            ("journals/2024_01_02.md", "- d\n"));
        data.Dialog.Folder = graph;
        IRenderedComponent<NotesPanel> cut = await data.RenderAsync<NotesPanel>();
        await data.State!.ReloadsSettled().WaitAsync(Wait);
        await StaleClick.ClickAsync(cut, "button.import-logseq");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[role=dialog]")), Wait);
        data.WriteNote("Fresh", "mine\n");
        int builds = data.State.Builds;

        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");

        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".import-result p").Count), Wait);
        IReadOnlyList<IElement> lines = cut.FindAll(".import-result p");
        Assert.Equal(
            [
                "Imported 1 notes and 1 daily notes, copied 0 of 0 assets. The graph folder is unchanged: " + graph,
                "Not imported, already exists: Fresh",
            ],
            lines.Select(l => l.TextContent).ToArray());
        Assert.Equal(["accent", "red"], lines.Select(l => l.ClassList.Contains("accent") ? "accent" : "red").ToArray());
        Assert.True(lines[1].ClassList.Contains("red"));
        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Equal("mine\n", File.ReadAllText(Path.Combine(data.Root, "Fresh.md")));
        Assert.Equal("# Other\nother\n", File.ReadAllText(Path.Combine(data.Root, "Other.md")));
        Assert.Equal("# 2024-01-02\n- d\n", File.ReadAllText(Path.Combine(data.Root, "2024-01-02.md")));
        await data.State.ReloadsSettled().WaitAsync(Wait);
        Assert.Equal(builds + 1, data.State.Builds);
    }

    // A LogSeq graph folder outside the data folder with the given files (relative paths, UTF-8 text).
    private string Graph(params (string Path, string Text)[] files)
    {
        string graph = data.Outside("graph-" + Guid.NewGuid().ToString("N"));
        foreach ((string relative, string text) in files)
        {
            string path = Path.Combine(graph, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
        }

        return graph;
    }

    private string Source(string name, string text)
    {
        string path = data.Outside(name);
        File.WriteAllText(path, text);
        return path;
    }

    private SortedDictionary<string, string> Files() => FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName);

    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);

    private void WriteTree()
    {
        data.WriteNote("Meetings", "m");
        data.WriteFile(Path.Combine("Meetings", "Meeting 1.md"), "1");
        data.WriteFile(Path.Combine("Meetings", "Meeting 1", "Notes.md"), "n");
        data.WriteNote("Plan", "p");
    }

    // A row's title: the button's own text, without the parent span.
    // 696: the title sits in the button's span.row-label, after the row icon.
    private static string Title(IElement button) =>
        string.Concat((button.QuerySelector("span.row-label") ?? button).ChildNodes.Where(n => n.NodeType == NodeType.Text).Select(n => n.TextContent));

    private static string[] Titles(IRenderedComponent<NotesPanel> cut) =>
        cut.FindAll("li.note .name").Select(Title).ToArray();

    // 240 AC-3: a subpage row shows its title and its parent's full name in a grey span; its title attribute is the
    // full name. A top-level row has no parent span.
    [Fact]
    public async Task Recent_SubpageRow_TitleParentAndFullName()
    {
        WriteTree();
        data.WriteRecent("Meetings/Meeting 1/Notes", "Plan", "Meetings/Meeting 1");

        IRenderedComponent<NotesPanel> cut = await data.RenderAsync<NotesPanel>();

        Assert.Equal(["Notes", "Plan", "Meeting 1"], Titles(cut));
        IReadOnlyList<IElement> names = cut.FindAll("li.note button.name");
        Assert.Equal(["Meetings/Meeting 1/Notes", "Plan", "Meetings/Meeting 1"], names.Select(b => b.GetAttribute("title")!).ToArray());
        Assert.Equal("Meetings/Meeting 1", names[0].QuerySelector("span.note-parent")!.TextContent);
        Assert.Null(names[1].QuerySelector(".note-parent"));
        Assert.Equal("Meetings", names[2].QuerySelector("span.note-parent")!.TextContent);
        Assert.Empty(cut.FindAll("button.toggle"));
        Assert.Empty(cut.FindAll("ul.note-children"));
    }

    // 240 AC-3: two subpages with the same title under different parents can be told apart.
    [Fact]
    public async Task Recent_SameTitleTwoParents_ToldApart()
    {
        data.WriteNote("A", "a");
        data.WriteFile(Path.Combine("A", "Notes.md"), "an");
        data.WriteNote("B", "b");
        data.WriteFile(Path.Combine("B", "Notes.md"), "bn");
        data.WriteRecent("A/Notes", "B/Notes");

        IRenderedComponent<NotesPanel> cut = await data.RenderAsync<NotesPanel>();

        IReadOnlyList<IElement> names = cut.FindAll("li.note button.name");
        Assert.Equal(["Notes", "Notes"], Titles(cut));
        Assert.Equal(["A", "B"], names.Select(b => b.QuerySelector(".note-parent")!.TextContent).ToArray());
        Assert.Equal(["A/Notes", "B/Notes"], names.Select(b => b.GetAttribute("title")!).ToArray());
    }

    // 240 AC-3: the open note's row, and only that one, has aria-current="page".
    [Fact]
    public async Task Recent_OpenRow_AriaCurrentPage()
    {
        WriteTree();
        data.WriteRecent("Plan", "Meetings/Meeting 1", "Meetings");
        await data.RefreshAsync();

        IRenderedComponent<NotesPanel> cut = data.Bunit.Render<NotesPanel>(p => p.Add(n => n.OpenName, "Meetings/Meeting 1"));

        Assert.Equal(
            ["-", "page", "-"],
            cut.FindAll("li.note button.name").Select(b => b.GetAttribute("aria-current") ?? "-").ToArray());
    }

    // 240: clicking a row opens it by its full name.
    [Fact]
    public async Task Recent_ClickSubpage_OpensFullName()
    {
        WriteTree();
        data.WriteRecent("Plan", "Meetings/Meeting 1");
        List<string> opened = [];
        await data.RefreshAsync();
        IRenderedComponent<NotesPanel> cut = data.Bunit.Render<NotesPanel>(p => p.Add(n => n.OnOpen, (string name) => opened.Add(name)));

        await StaleClick.ClickAsync(cut, "button.name[title='Meetings/Meeting 1']");

        Assert.Equal(["Meetings/Meeting 1"], opened);
    }

    // 240 AC-6: notes but no listed entry (no file, a broken file, or only names of missing notes) show the grey empty
    // line and no error.
    [Theory]
    [InlineData(null)]
    [InlineData("{")]
    [InlineData("{\"recent\":\"Plan\"}")]
    [InlineData("{\"recent\":[\"Gone\"]}")]
    public async Task Recent_NothingListed_GreyEmptyLine(string? json)
    {
        WriteTree();
        if (json is not null)
        {
            data.WriteFile(RecentNotesStore.FileName, json);
        }

        IRenderedComponent<NotesPanel> cut = await data.RenderAsync<NotesPanel>();

        IElement line = cut.Find("p.recent-empty");
        Assert.Equal("No recently opened notes.", line.TextContent);
        Assert.True(line.ClassList.Contains("grey"));
        Assert.Empty(cut.FindAll("ul.note-list"));
        Assert.Empty(cut.FindAll(".red"));
    }

    // 240 AC-6: with no notes at all the empty state stays "No notes yet", whatever recent.json holds.
    [Fact]
    public async Task Recent_NoNotes_NoNotesYet()
    {
        Directory.CreateDirectory(data.Root);
        data.WriteRecent("Plan");

        IRenderedComponent<NotesPanel> cut = await data.RenderAsync<NotesPanel>();

        Assert.Equal("No notes yet", cut.Find(".notes p").TextContent);
        Assert.Empty(cut.FindAll("p.recent-empty"));
    }

    // 338 AC-3: stored person pages are left out of the sidebar and of State.Recent; building the state writes nothing.
    [Fact]
    public async Task Recent_StoredPersonPages_LeftOut_FileUnchanged()
    {
        data.WriteNote("A", "a");
        data.WriteNote("B", "b");
        data.WriteNote("people", "# people\n");
        data.WriteFile(Path.Combine("people", "Anna.md"), "# Anna\n");
        data.WriteFile(Path.Combine("people", "Bob.md"), "# Bob\n");
        data.WriteRecent("people/Anna", "A", "people/Bob", "B");
        string path = Path.Combine(data.Root, RecentNotesStore.FileName);
        byte[] before = File.ReadAllBytes(path);

        data.CreateState();
        Assert.Equal(before, File.ReadAllBytes(path));
        IRenderedComponent<NotesPanel> cut = await data.RenderAsync<NotesPanel>();

        Assert.Equal(["A", "B"], cut.FindAll("ul.recent-notes button.name").Select(b => b.GetAttribute("title")!).ToArray());
        Assert.Equal(["A", "B"], data.State!.Recent);
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    // 338 AC-4: with 10 stored names, 2 of them person pages, all 8 plain notes are listed in stored order.
    [Fact]
    public async Task Recent_TenStored_TwoPersonPages_EightListed()
    {
        string[] plain = Enumerable.Range(1, 8).Select(i => $"N{i}").ToArray();
        foreach (string name in plain)
        {
            data.WriteNote(name, "x");
        }

        data.WriteNote("people", "# people\n");
        data.WriteFile(Path.Combine("people", "Anna.md"), "# Anna\n");
        data.WriteFile(Path.Combine("people", "Bob.md"), "# Bob\n");
        data.WriteRecent(["N1", "people/Anna", "N2", "N3", "N4", "N5", "people/Bob", "N6", "N7", "N8"]);

        IRenderedComponent<NotesPanel> cut = await data.RenderAsync<NotesPanel>();

        Assert.Equal(plain, cut.FindAll("ul.recent-notes button.name").Select(b => b.GetAttribute("title")!).ToArray());
    }

    // 338 AC-5: a pinned person page shows only the person's name, with no grey parent; a plain subpage keeps it.
    [Fact]
    public async Task Pinned_PersonPage_NoParent_SubpageKeepsIt()
    {
        data.WriteNote("people", "# people\n");
        data.WriteFile(Path.Combine("people", "Anna.md"), "# Anna\n");
        data.WriteNote("X", "# X\n");
        data.WriteFile(Path.Combine("X", "Y.md"), "# Y\n");
        data.WritePinned("people/Anna", "X/Y");

        IRenderedComponent<NotesPanel> cut = await data.RenderAsync<NotesPanel>();

        IReadOnlyList<IElement> rows = cut.FindAll("ul.pinned-notes button.name");
        Assert.Equal(2, rows.Count);
        Assert.Equal("Anna", rows[0].TextContent);
        Assert.Equal("people/Anna", rows[0].GetAttribute("title"));
        Assert.Null(rows[0].QuerySelector("span.note-parent"));
        Assert.Equal("X/Y", rows[1].GetAttribute("title"));
        Assert.Equal("X", rows[1].QuerySelector("span.note-parent")!.TextContent);
    }

    // 278 AC-5: the pinned list sits above the recent list, in pinned order; an entry naming no note is left out.
    [Fact]
    public async Task Pinned_AboveRecent_PinnedOrder_MissingLeftOut()
    {
        WriteTree();
        data.WriteRecent("Meetings");
        data.WritePinned("Plan", "Gone", "Meetings/Meeting 1/Notes", "plan");

        IRenderedComponent<NotesPanel> cut = await data.RenderAsync<NotesPanel>();

        IReadOnlyList<IElement> lists = cut.FindAll("ul.note-list");
        Assert.Equal(2, lists.Count);
        Assert.True(lists[0].ClassList.Contains("pinned-notes"));
        Assert.Equal("Pinned notes", lists[0].GetAttribute("aria-label"));
        Assert.True(lists[1].ClassList.Contains("recent-notes"));
        Assert.Equal(
            ["Plan", "Meetings/Meeting 1/Notes"],
            lists[0].QuerySelectorAll("button.name").Select(b => b.GetAttribute("title")!).ToArray());
        Assert.Equal(["Meetings"], lists[1].QuerySelectorAll("button.name").Select(b => b.GetAttribute("title")!).ToArray());
    }

    // 278 AC-5: without a pinned entry that names an existing note there is no pinned list.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Pinned_NoneListed_NoPinnedList(bool gone)
    {
        WriteTree();
        data.WriteRecent("Plan");
        if (gone)
        {
            data.WritePinned("Gone");
        }

        IRenderedComponent<NotesPanel> cut = await data.RenderAsync<NotesPanel>();

        Assert.Empty(cut.FindAll("ul.pinned-notes"));
        Assert.Empty(cut.FindAll(".pin-icon"));
        Assert.Single(cut.FindAll("ul.recent-notes li.note"));
    }

    // 278 AC-5, AC-6: a pinned row has the recent row's markup (cut name button, title, grey parent, aria-current on
    // the open note, locked for a sensitive note) with the pin icon right after the name button.
    [Fact]
    public async Task Pinned_RowMarkup_PinIconAfterTheName()
    {
        WriteTree();
        data.Keys = FakeKeyStore.Ready();
        data.WriteSensitive("Secret", "x");
        data.WritePinned("Meetings/Meeting 1", "Secret");
        await data.RefreshAsync();

        IRenderedComponent<NotesPanel> cut = data.Bunit.Render<NotesPanel>(p => p.Add(n => n.OpenName, "Meetings/Meeting 1"));

        IReadOnlyList<IElement> rows = cut.FindAll("ul.pinned-notes li.note");
        Assert.Equal(2, rows.Count);
        Assert.Equal(["name", "pin-icon"], rows[0].Children.Select(c => c.ClassList.First()).ToArray());
        Assert.Equal(["name", "pin-icon", "locked"], rows[1].Children.Select(c => c.ClassList.First()).ToArray());
        IElement button = rows[0].QuerySelector("button.name")!;
        Assert.True(button.ClassList.Contains("cut"));
        Assert.Equal("button", button.GetAttribute("type"));
        Assert.Equal("Meetings/Meeting 1", button.GetAttribute("title"));
        Assert.Equal("Meeting 1", Title(button));
        Assert.Equal("Meetings", button.QuerySelector("span.note-parent")!.TextContent);
        Assert.Equal("page", button.GetAttribute("aria-current"));
        Assert.Null(rows[1].QuerySelector("button.name")!.GetAttribute("aria-current"));
        Assert.Equal("locked", rows[1].QuerySelector(".locked")!.TextContent);
    }

    // 278 AC-6: the pin icon is an inline svg with an accessible name, drawn in currentColor only; recent rows have none.
    [Fact]
    public async Task Pinned_PinIcon_InlineSvg_CurrentColor_RecentRowsWithout()
    {
        WriteTree();
        data.WriteRecent("Meetings");
        data.WritePinned("Plan");

        IRenderedComponent<NotesPanel> cut = await data.RenderAsync<NotesPanel>();

        IElement icon = cut.Find("ul.pinned-notes li.note span.pin-icon");
        IElement svg = Assert.Single(icon.Children);
        Assert.Equal("svg", svg.LocalName);
        Assert.Equal("img", svg.GetAttribute("role"));
        Assert.Equal("Pinned", svg.GetAttribute("aria-label"));
        Assert.Equal("Pinned", svg.QuerySelector("title")!.TextContent);
        Assert.Equal("currentColor", svg.GetAttribute("stroke"));
        Assert.Equal("none", svg.GetAttribute("fill"));
        Assert.DoesNotMatch("#[0-9a-fA-F]{3,8}|rgb|hsl", icon.InnerHtml);
        Assert.Empty(icon.QuerySelectorAll("img, use, image"));
        Assert.DoesNotContain("href", icon.InnerHtml);
        Assert.Empty(cut.FindAll("ul.recent-notes .pin-icon"));
    }

    // 278 AC-5: clicking a pinned row opens it through OnOpen by its full name.
    [Fact]
    public async Task Pinned_Click_OpensFullName()
    {
        WriteTree();
        data.WritePinned("Meetings/Meeting 1");
        List<string> opened = [];
        await data.RefreshAsync();
        IRenderedComponent<NotesPanel> cut = data.Bunit.Render<NotesPanel>(p => p.Add(n => n.OnOpen, (string name) => opened.Add(name)));

        await StaleClick.ClickAsync(cut, "ul.pinned-notes button.name[title='Meetings/Meeting 1']");

        Assert.Equal(["Meetings/Meeting 1"], opened);
    }

    // 278 AC-7: the recent list leaves out pinned notes; when every recent entry is pinned it shows the grey empty line.
    [Fact]
    public async Task Pinned_LeftOutOfRecent_AllPinned_GreyEmptyLine()
    {
        WriteTree();
        data.WriteRecent("Plan", "Meetings");
        data.WritePinned("Meetings", "Plan");

        IRenderedComponent<NotesPanel> cut = await data.RenderAsync<NotesPanel>();

        Assert.Equal(["Meetings", "Plan"], cut.FindAll("ul.pinned-notes button.name").Select(b => b.GetAttribute("title")!).ToArray());
        Assert.Empty(cut.FindAll("ul.recent-notes"));
        IElement line = cut.Find("p.recent-empty");
        Assert.Equal("No recently opened notes.", line.TextContent);
        Assert.True(line.ClassList.Contains("grey"));
    }

    // 278 AC-7: only the pinned ones are left out of the recent list; the rest keeps its order.
    [Fact]
    public async Task Pinned_SomePinned_RestOfRecentInOrder()
    {
        WriteTree();
        data.WriteRecent("Plan", "Meetings", "Meetings/Meeting 1");
        data.WritePinned("Meetings");

        IRenderedComponent<NotesPanel> cut = await data.RenderAsync<NotesPanel>();

        Assert.Equal(
            ["Plan", "Meetings/Meeting 1"],
            cut.FindAll("ul.recent-notes button.name").Select(b => b.GetAttribute("title")!).ToArray());
    }

    // 451 AC-5: pinned rows are draggable, recent rows are not; dragging C onto A re-renders C, A, B and writes it.
    [Fact]
    public async Task Pinned_DragOntoRow_MovesAndWrites()
    {
        data.WriteNote("A", "a");
        data.WriteNote("B", "b");
        data.WriteNote("C", "c");
        data.WriteNote("R", "r");
        data.WriteRecent("R");
        data.WritePinned("A", "B", "C");
        IRenderedComponent<NotesPanel> cut = await data.RenderAsync<NotesPanel>();
        WaitPinnedOrder(cut, "A", "B", "C");

        Assert.All(cut.FindAll("ul.pinned-notes > li"), li => Assert.Equal("true", li.GetAttribute("draggable")));
        IElement recent = Assert.Single(cut.FindAll("ul.recent-notes > li"));
        Assert.Null(recent.GetAttribute("draggable"));

        await FirePinnedAsync(cut, PinnedRow, "C", "ondragstart", new DragEventArgs());
        await FirePinnedAsync(cut, PinnedRow, "A", "ondrop", new DragEventArgs());

        WaitPinnedOrder(cut, "C", "A", "B");
        Assert.Equal(["C", "A", "B"], new PinnedNotesStore(data.Root).Read());
    }

    // 451 AC-5: a drop with nothing dragged (or after the drag ended) does nothing.
    [Fact]
    public async Task Pinned_DropWithoutDrag_NothingChanges()
    {
        data.WriteNote("A", "a");
        data.WriteNote("B", "b");
        data.WritePinned("A", "B");
        IRenderedComponent<NotesPanel> cut = await data.RenderAsync<NotesPanel>();
        WaitPinnedOrder(cut, "A", "B");
        SortedDictionary<string, string> before = Files();

        await FirePinnedAsync(cut, PinnedRow, "A", "ondrop", new DragEventArgs());
        await FirePinnedAsync(cut, PinnedRow, "B", "ondragstart", new DragEventArgs());
        await FirePinnedAsync(cut, PinnedRow, "B", "ondragend", new DragEventArgs());
        await FirePinnedAsync(cut, PinnedRow, "A", "ondrop", new DragEventArgs());

        Assert.Equal(["A", "B"], PinnedOrder(cut));
        Assert.Equal(before, Files());
    }

    // 451 AC-6: Alt+ArrowDown on A moves it below B; Alt+ArrowUp on C moves it above B; each name carries the shortcuts.
    [Fact]
    public async Task Pinned_AltArrows_MoveOneRow()
    {
        data.WriteNote("A", "a");
        data.WriteNote("B", "b");
        data.WriteNote("C", "c");
        data.WritePinned("A", "B", "C");
        IRenderedComponent<NotesPanel> cut = await data.RenderAsync<NotesPanel>();
        WaitPinnedOrder(cut, "A", "B", "C");
        Assert.All(
            cut.FindAll("ul.pinned-notes button.name"),
            b => Assert.Equal("Alt+ArrowUp Alt+ArrowDown", b.GetAttribute("aria-keyshortcuts")));

        await FirePinnedAsync(cut, PinnedName, "A", "onkeydown", new KeyboardEventArgs { Key = "ArrowDown", AltKey = true });
        WaitPinnedOrder(cut, "B", "A", "C");
        Assert.Equal(["B", "A", "C"], new PinnedNotesStore(data.Root).Read());

        await FirePinnedAsync(cut, PinnedName, "C", "onkeydown", new KeyboardEventArgs { Key = "ArrowUp", AltKey = true });
        WaitPinnedOrder(cut, "B", "C", "A");
        Assert.Equal(["B", "C", "A"], new PinnedNotesStore(data.Root).Read());
    }

    // 451 AC-6: Alt+ArrowUp on the first row, Alt+ArrowDown on the last and ArrowDown without Alt change nothing.
    [Fact]
    public async Task Pinned_ArrowsAtTheEnds_OrWithoutAlt_NothingChanges()
    {
        data.WriteNote("A", "a");
        data.WriteNote("B", "b");
        data.WriteNote("C", "c");
        data.WritePinned("A", "B", "C");
        IRenderedComponent<NotesPanel> cut = await data.RenderAsync<NotesPanel>();
        WaitPinnedOrder(cut, "A", "B", "C");
        SortedDictionary<string, string> before = Files();

        await FirePinnedAsync(cut, PinnedName, "A", "onkeydown", new KeyboardEventArgs { Key = "ArrowUp", AltKey = true });
        await FirePinnedAsync(cut, PinnedName, "C", "onkeydown", new KeyboardEventArgs { Key = "ArrowDown", AltKey = true });
        await FirePinnedAsync(cut, PinnedName, "A", "onkeydown", new KeyboardEventArgs { Key = "ArrowDown" });

        Assert.Equal(["A", "B", "C"], PinnedOrder(cut));
        Assert.Equal(before, Files());
    }

    // 451 AC-7: with an entry that names no note, the key move of B up and the drop of B on A both give B, A, Gone.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Pinned_EntryNamingNoNote_KeepsItsPlace(bool drop)
    {
        data.WriteNote("A", "a");
        data.WriteNote("B", "b");
        data.WritePinned("A", "Gone", "B");
        IRenderedComponent<NotesPanel> cut = await data.RenderAsync<NotesPanel>();
        WaitPinnedOrder(cut, "A", "B");

        if (drop)
        {
            await FirePinnedAsync(cut, PinnedRow, "B", "ondragstart", new DragEventArgs());
            await FirePinnedAsync(cut, PinnedRow, "A", "ondrop", new DragEventArgs());
        }
        else
        {
            await FirePinnedAsync(cut, PinnedName, "B", "onkeydown", new KeyboardEventArgs { Key = "ArrowUp", AltKey = true });
        }

        WaitPinnedOrder(cut, "B", "A");
        Assert.Equal(["B", "A", "Gone"], new PinnedNotesStore(data.Root).Read());
    }

    // 451 AC-8: a drop or key move that fails to write shows the red result line; the rows keep their order. The next
    // move that succeeds clears it.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Pinned_MoveFails_RedLine_OrderKept(bool drop)
    {
        data.WriteNote("A", "a");
        data.WriteNote("B", "b");
        data.WritePinned("A", "B");
        IRenderedComponent<NotesPanel> cut = await data.RenderAsync<NotesPanel>();
        WaitPinnedOrder(cut, "A", "B");
        string file = Path.Combine(data.Root, PinnedNotesStore.FileName);
        File.Delete(file);
        Directory.CreateDirectory(file);

        if (drop)
        {
            await FirePinnedAsync(cut, PinnedRow, "B", "ondragstart", new DragEventArgs());
            await FirePinnedAsync(cut, PinnedRow, "A", "ondrop", new DragEventArgs());
        }
        else
        {
            await FirePinnedAsync(cut, PinnedName, "B", "onkeydown", new KeyboardEventArgs { Key = "ArrowUp", AltKey = true });
        }

        Bar.WaitForAssertion(() => Assert.Equal("Can't write pinned.json.", data.StatusBar.Text), Wait);
        IElement line = Bar.Find(".main-status");
        Assert.True(line.ClassList.Contains("red"));
        Assert.Equal("status", line.GetAttribute("role"));
        Assert.Equal(["A", "B"], PinnedOrder(cut));
        Assert.Equal(["A", "B"], data.State!.Pinned);

        Directory.Delete(file);
        await FirePinnedAsync(cut, PinnedName, "B", "onkeydown", new KeyboardEventArgs { Key = "ArrowUp", AltKey = true });

        WaitPinnedOrder(cut, "B", "A");
        Bar.WaitForAssertion(() => Assert.Equal(string.Empty, data.StatusBar.Text), Wait);
        Assert.Empty(cut.FindAll("p.pinned-result"));
    }

    // 664 AC-2: dragging C over A marks A drop-before (C moves up); dragging A over C marks C drop-after.
    [Fact]
    public async Task PinnedCue_DragOver_MarksBeforeOrAfter()
    {
        IRenderedComponent<NotesPanel> cut = await RenderPinnedAbc();

        await FirePinnedAsync(cut, PinnedRow, "C", "ondragstart", new DragEventArgs());
        await FirePinnedAsync(cut, PinnedRow, "A", "ondragenter", new DragEventArgs());
        Assert.Equal(["A drop-before"], DropMarks(cut));

        await FirePinnedAsync(cut, PinnedRow, "C", "ondragend", new DragEventArgs());
        await FirePinnedAsync(cut, PinnedRow, "A", "ondragstart", new DragEventArgs());
        await FirePinnedAsync(cut, PinnedRow, "C", "ondragenter", new DragEventArgs());
        Assert.Equal(["C drop-after"], DropMarks(cut));
    }

    // 664 AC-3: entering B then C while A is dragged leaves only C marked.
    [Fact]
    public async Task PinnedCue_EnterNextRow_MovesTheMark()
    {
        IRenderedComponent<NotesPanel> cut = await RenderPinnedAbc();

        await FirePinnedAsync(cut, PinnedRow, "A", "ondragstart", new DragEventArgs());
        await FirePinnedAsync(cut, PinnedRow, "B", "ondragenter", new DragEventArgs());
        Assert.Equal(["B drop-after"], DropMarks(cut));
        await FirePinnedAsync(cut, PinnedRow, "C", "ondragenter", new DragEventArgs());

        Assert.Equal(["C drop-after"], DropMarks(cut));
    }

    // 664 AC-4: entering the dragged row itself, or any row with no pinned drag started, marks nothing.
    [Fact]
    public async Task PinnedCue_SelfOrOutsideDrag_NoMark()
    {
        IRenderedComponent<NotesPanel> cut = await RenderPinnedAbc();

        await FirePinnedAsync(cut, PinnedRow, "A", "ondragenter", new DragEventArgs());
        Assert.Empty(DropMarks(cut));
        Assert.False(PinnedList(cut).ClassList.Contains("dragging"));

        await FirePinnedAsync(cut, PinnedRow, "B", "ondragstart", new DragEventArgs());
        await FirePinnedAsync(cut, PinnedRow, "B", "ondragenter", new DragEventArgs());
        Assert.Empty(DropMarks(cut));
    }

    // 664 AC-5, AC-6: a dragleave on the marked row or a dragend clears the mark (and dragend clears dragging); a
    // dragleave on another row keeps it.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PinnedCue_LeaveOrEnd_ClearsMark(bool end)
    {
        IRenderedComponent<NotesPanel> cut = await RenderPinnedAbc();

        await FirePinnedAsync(cut, PinnedRow, "C", "ondragstart", new DragEventArgs());
        Assert.True(PinnedList(cut).ClassList.Contains("dragging"));
        await FirePinnedAsync(cut, PinnedRow, "A", "ondragenter", new DragEventArgs());
        await FirePinnedAsync(cut, PinnedRow, "B", "ondragleave", new DragEventArgs());
        Assert.Equal(["A drop-before"], DropMarks(cut));

        if (end)
        {
            await FirePinnedAsync(cut, PinnedRow, "C", "ondragend", new DragEventArgs());
            Assert.False(PinnedList(cut).ClassList.Contains("dragging"));
        }
        else
        {
            await FirePinnedAsync(cut, PinnedRow, "A", "ondragleave", new DragEventArgs());
            Assert.True(PinnedList(cut).ClassList.Contains("dragging"));
        }

        Assert.Empty(DropMarks(cut));
    }

    // 664 AC-5, AC-6: a drop clears the mark and dragging; the move to C, A, B still happens and is written.
    [Fact]
    public async Task PinnedCue_Drop_ClearsMarkAndMoves()
    {
        IRenderedComponent<NotesPanel> cut = await RenderPinnedAbc();

        await FirePinnedAsync(cut, PinnedRow, "C", "ondragstart", new DragEventArgs());
        await FirePinnedAsync(cut, PinnedRow, "A", "ondragenter", new DragEventArgs());
        await FirePinnedAsync(cut, PinnedRow, "A", "ondrop", new DragEventArgs());

        WaitPinnedOrder(cut, "C", "A", "B");
        Assert.Equal(["C", "A", "B"], new PinnedNotesStore(data.Root).Read());
        Assert.Empty(DropMarks(cut));
        Assert.False(PinnedList(cut).ClassList.Contains("dragging"));
    }

    // 664 AC-7: a drop whose write fails clears the mark and dragging too; the rows keep their order.
    [Fact]
    public async Task PinnedCue_DropFails_ClearsMark_OrderKept()
    {
        IRenderedComponent<NotesPanel> cut = await RenderPinnedAbc();
        string file = Path.Combine(data.Root, PinnedNotesStore.FileName);
        File.Delete(file);
        Directory.CreateDirectory(file);

        await FirePinnedAsync(cut, PinnedRow, "C", "ondragstart", new DragEventArgs());
        await FirePinnedAsync(cut, PinnedRow, "A", "ondragenter", new DragEventArgs());
        await FirePinnedAsync(cut, PinnedRow, "A", "ondrop", new DragEventArgs());

        Bar.WaitForAssertion(() => Assert.Equal("Can't write pinned.json.", data.StatusBar.Text), Wait);
        Assert.True(Bar.Find(".main-status").ClassList.Contains("red"));
        Assert.Equal(["A", "B", "C"], PinnedOrder(cut));
        Assert.Empty(DropMarks(cut));
        Assert.False(PinnedList(cut).ClassList.Contains("dragging"));
    }

    // 664 AC-8: recent rows never get a drop mark or draggable, even while a pinned note is dragged over them.
    [Fact]
    public async Task PinnedCue_RecentRows_NeverMarked()
    {
        data.WriteNote("R", "r");
        data.WriteRecent("R");
        IRenderedComponent<NotesPanel> cut = await RenderPinnedAbc();

        await FirePinnedAsync(cut, PinnedRow, "C", "ondragstart", new DragEventArgs());
        await FirePinnedAsync(cut, PinnedRow, "A", "ondragenter", new DragEventArgs());

        IElement recent = Assert.Single(cut.FindAll("ul.recent-notes > li"));
        Assert.Equal(["note"], recent.ClassList.ToArray());
        Assert.Null(recent.GetAttribute("draggable"));
        Assert.Empty(cut.FindAll("ul.recent-notes .drop-before, ul.recent-notes .drop-after"));
    }

    // 673 AC-1, AC-2, AC-3, AC-4: no open-hand cursor anywhere; pinned rows grab while pressed or dragged; recent rows never.
    [Fact]
    public void PinnedCue_Css_GrabbingCursorWhilePressedOrDragged()
    {
        IReadOnlyList<(string Selector, string Body)> rules = CssRules();

        Assert.DoesNotContain(rules, r => r.Body.Contains("cursor: grab;", StringComparison.Ordinal));
        string[] pressed = ["ul.pinned-notes li.note:active", "ul.pinned-notes li.note:active .name"];
        string[] dragged = ["ul.pinned-notes.dragging li.note", "ul.pinned-notes.dragging li.note .name"];
        foreach (string selector in pressed.Concat(dragged))
        {
            Assert.Contains(
                rules,
                r => r.Body.Contains("cursor: grabbing;", StringComparison.Ordinal)
                    && r.Selector.Split(',').Select(x => x.Trim()).Contains(selector));
        }

        Assert.DoesNotContain(
            rules,
            r => r.Body.Contains("cursor: grab", StringComparison.Ordinal)
                && (r.Selector.Contains("recent-notes", StringComparison.Ordinal)
                    || (r.Selector.Contains("note-list", StringComparison.Ordinal)
                        && !r.Selector.Contains("pinned-notes", StringComparison.Ordinal))));
    }

    // 673 AC-3: the dragging class (which the grabbing rule hangs on) lasts from dragstart to dragend.
    [Fact]
    public async Task PinnedCue_DraggingClass_FromDragStartToDragEnd()
    {
        IRenderedComponent<NotesPanel> cut = await RenderPinnedAbc();
        await FirePinnedAsync(cut, PinnedRow, "B", "ondragstart", new DragEventArgs());
        cut.WaitForAssertion(() => Assert.Contains("dragging", cut.Find("ul.pinned-notes").ClassList), Wait);
        await FirePinnedAsync(cut, PinnedRow, "B", "ondragend", new DragEventArgs());
        cut.WaitForAssertion(() => Assert.DoesNotContain("dragging", cut.Find("ul.pinned-notes").ClassList), Wait);
    }

    // 664 AC-6, AC-8: children take no pointer events only while dragging; the marks use the theme's accent only.
    [Fact]
    public void PinnedCue_Css_DraggingAndMarks()
    {
        IReadOnlyList<(string Selector, string Body)> rules = CssRules();

        Assert.Contains("pointer-events: none;", Rule(rules, "ul.pinned-notes.dragging li.note > *"), StringComparison.Ordinal);
        string before = Rule(rules, "ul.pinned-notes li.note.drop-before");
        string after = Rule(rules, "ul.pinned-notes li.note.drop-after");
        Assert.Contains("box-shadow: inset 0 2px 0 var(--accent-strong);", before, StringComparison.Ordinal);
        Assert.Contains("box-shadow: inset 0 -2px 0 var(--accent-strong);", after, StringComparison.Ordinal);
        foreach (string body in new[] { before, after })
        {
            Assert.DoesNotContain("#", body, StringComparison.Ordinal);
            Assert.DoesNotContain("rgb", body, StringComparison.Ordinal);
            Assert.DoesNotContain("hsl", body, StringComparison.Ordinal);
        }
    }

    private async Task<IRenderedComponent<NotesPanel>> RenderPinnedAbc()
    {
        data.WriteNote("A", "a");
        data.WriteNote("B", "b");
        data.WriteNote("C", "c");
        data.WritePinned("A", "B", "C");
        IRenderedComponent<NotesPanel> cut = await data.RenderAsync<NotesPanel>();
        WaitPinnedOrder(cut, "A", "B", "C");
        return cut;
    }

    // Each pinned row that has a drop mark, as "<name> <class>", in row order.
    private static string[] DropMarks(IRenderedComponent<NotesPanel> cut) =>
        cut.FindAll("ul.pinned-notes > li")
            .SelectMany(li => li.ClassList
                .Where(c => c is "drop-before" or "drop-after")
                .Select(c => li.QuerySelector("button.name")!.GetAttribute("title") + " " + c))
            .ToArray();

    private static IElement PinnedList(IRenderedComponent<NotesPanel> cut) => cut.Find("ul.pinned-notes");

    // app.css as (selector, body) pairs, comments removed; a rule inside @media keeps only its own selector.
    private static IReadOnlyList<(string Selector, string Body)> CssRules()
    {
        string css = File.ReadAllText(Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "wwwroot", "app.css"))
            .Replace("\r\n", "\n", StringComparison.Ordinal);
        css = Regex.Replace(css, @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);
        List<(string, string)> rules = [];
        foreach (string chunk in css.Split('}'))
        {
            int open = chunk.LastIndexOf('{');
            if (open < 0)
            {
                continue;
            }

            string head = chunk[..open];
            int outer = head.LastIndexOf('{');
            rules.Add((head[(outer + 1)..].Trim(), chunk[(open + 1)..]));
        }

        return rules;
    }

    private static string Rule(IReadOnlyList<(string Selector, string Body)> rules, string selector) =>
        Assert.Single(rules, r => r.Selector == selector).Body;

    private static string[] PinnedOrder(IRenderedComponent<NotesPanel> cut) =>
        cut.FindAll("ul.pinned-notes button.name").Select(b => b.GetAttribute("title")!).ToArray();

    private static void WaitPinnedOrder(IRenderedComponent<NotesPanel> cut, params string[] names) =>
        cut.WaitForAssertion(() => Assert.Equal(names, PinnedOrder(cut)), Wait);

    private static IElement PinnedRow(IRenderedComponent<NotesPanel> cut, string name) =>
        cut.Find($"ul.pinned-notes button.name[title='{name}']").ParentElement!;

    private static IElement PinnedName(IRenderedComponent<NotesPanel> cut, string name) =>
        cut.Find($"ul.pinned-notes button.name[title='{name}']");

    // Fires a drag or key event on a pinned row (or its name), finding it again when a later render (the sidebar folds
    // load, a reload) replaced the handler the first lookup saw.
    private static Task FirePinnedAsync(
        IRenderedComponent<NotesPanel> cut,
        Func<IRenderedComponent<NotesPanel>, string, IElement> find,
        string name,
        string eventName,
        EventArgs args) =>
        StaleClick.FireAsync(cut, () => find(cut, name), e => e.TriggerEventAsync(eventName, args));

    // ---- 696: row icons and foldable sections ----

    private static readonly string[] SectionIds = ["sidebar-saved-searches", "sidebar-pinned", "sidebar-recent"];

    private string SettingsPath => Path.Combine(data.Root, SettingsStore.FileName);

    private static string FoldSelector(string id) => $"button.section-fold[aria-controls='{id}']";

    // The ids stored in settings.json's sidebarFolds, in file order.
    private string[] StoredFolds() =>
        System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(SettingsPath))!["sidebarFolds"]!.AsArray()
            .Select(n => n!.GetValue<string>()).ToArray();

    // Saved searches, a pinned plain note, a pinned sensitive note, and a plain and a sensitive recent note.
    private async Task<IRenderedComponent<NotesPanel>> RenderAllSectionsAsync(string extraSettings = "")
    {
        data.WriteNote("Plan", "p");
        data.WriteNote("Ideas", "i");
        data.Keys = FakeKeyStore.Ready();
        data.WriteSensitive("Secret", "x");
        data.WriteSensitive("Diary", "v");
        data.WritePinned("Plan", "Secret");
        data.WriteRecent("Ideas", "Diary");
        data.WriteFile(
            SettingsStore.FileName,
            "{\"savedSearches\":[{\"name\":\"Work\",\"query\":\"#work\"}]" + extraSettings + "}");
        IRenderedComponent<NotesPanel> cut = await data.RenderAsync<NotesPanel>();
        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("ul.recent-notes")), Wait);
        return cut;
    }

    // Checks one row icon: an inline, hidden, uncolored-by-itself svg with no text, title or id, of the given shape.
    private static void AssertRowIcon(IElement button, string shape)
    {
        IElement icon = button.FirstElementChild!;
        Assert.Equal("svg", icon.LocalName);
        Assert.True(icon.ClassList.Contains("row-icon"));
        Assert.Single(button.QuerySelectorAll("svg.row-icon"));
        Assert.Equal("true", icon.GetAttribute("aria-hidden"));
        Assert.Equal("false", icon.GetAttribute("focusable"));
        Assert.Equal("currentColor", icon.GetAttribute("stroke"));
        Assert.Null(icon.GetAttribute("id"));
        Assert.Empty(icon.QuerySelectorAll("title"));
        Assert.Equal(string.Empty, icon.TextContent);
        Assert.Empty(icon.QuerySelectorAll("[id]"));
        string kind = icon.QuerySelector("circle") is not null ? "magnifier" : icon.QuerySelector("rect") is not null ? "lock" : "page";
        Assert.Equal(shape, kind);
    }

    // 696 AC-1: every saved search and note row starts with one decorative icon: a magnifier, a page, a lock; the
    // buttons' text, title, aria-current and the rows' children are unchanged.
    [Fact]
    public async Task Rows_StartWithIcon_TextUnchanged()
    {
        IRenderedComponent<NotesPanel> cut = await RenderAllSectionsAsync();

        IElement search = cut.Find("button.saved-search");
        AssertRowIcon(search, "magnifier");
        Assert.Equal("Work", search.TextContent);
        Assert.Equal("#work", search.GetAttribute("title"));

        IElement[] pinned = cut.FindAll("ul.pinned-notes button.name").ToArray();
        AssertRowIcon(pinned[0], "page");
        AssertRowIcon(pinned[1], "lock");
        Assert.Equal(["Plan", "Secret"], pinned.Select(b => b.TextContent).ToArray());
        Assert.Equal(["Plan", "Secret"], pinned.Select(b => b.GetAttribute("title")!).ToArray());
        Assert.Equal(
            ["name", "pin-icon", "locked"],
            cut.FindAll("ul.pinned-notes li.note")[1].Children.Select(c => c.ClassList.First()).ToArray());

        IElement[] recent = cut.FindAll("ul.recent-notes button.name").ToArray();
        AssertRowIcon(recent[0], "page");
        AssertRowIcon(recent[1], "lock");
        Assert.Equal(["Ideas", "Diary"], recent.Select(b => b.TextContent).ToArray());
        Assert.Equal(["name"], cut.FindAll("ul.recent-notes li.note")[0].Children.Select(c => c.ClassList.First()).ToArray());
        Assert.Equal(["name", "locked"], cut.FindAll("ul.recent-notes li.note")[1].Children.Select(c => c.ClassList.First()).ToArray());
        Assert.All(pinned.Concat(recent), b => Assert.Null(b.GetAttribute("aria-current")));
    }

    // 696 AC-1: the open note's row keeps aria-current with its icon in front.
    [Fact]
    public async Task OpenRow_KeepsAriaCurrent_WithIcon()
    {
        data.WriteNote("Plan", "p");
        data.WriteRecent("Plan");
        await data.RefreshAsync();

        IRenderedComponent<NotesPanel> cut = data.Bunit.Render<NotesPanel>(p => p.Add(n => n.OpenName, "Plan"));

        IElement button = cut.Find("ul.recent-notes button.name");
        Assert.Equal("page", button.GetAttribute("aria-current"));
        AssertRowIcon(button, "page");
        Assert.Equal("Plan", button.TextContent);
    }

    // 696 AC-2: each section with entries has a grey h2 whose only child is its fold button, open and pointing at its
    // mounted body; the Recent body holds the list.
    [Fact]
    public async Task Sections_HaveFoldHeadings()
    {
        IRenderedComponent<NotesPanel> cut = await RenderAllSectionsAsync();

        IElement[] heads = cut.FindAll("h2.section-head").ToArray();
        Assert.Equal(3, heads.Length);
        string[] labels = ["Saved searches", "Pinned", "Recent"];
        for (int i = 0; i < heads.Length; i++)
        {
            IElement button = Assert.Single(heads[i].Children);
            Assert.Equal("button", button.LocalName);
            Assert.True(button.ClassList.Contains("section-fold"));
            Assert.Equal("button", button.GetAttribute("type"));
            Assert.Equal(labels[i], button.TextContent);
            Assert.Equal("true", button.GetAttribute("aria-expanded"));
            Assert.Equal(SectionIds[i], button.GetAttribute("aria-controls"));
            IElement chevron = Assert.Single(button.QuerySelectorAll("svg"));
            Assert.Equal("true", chevron.GetAttribute("aria-hidden"));
            IElement body = cut.Find("#" + SectionIds[i]);
            Assert.False(body.HasAttribute("hidden"));
        }

        Assert.Equal("ul", cut.Find("#sidebar-saved-searches").LocalName);
        Assert.True(cut.Find("#sidebar-pinned").ClassList.Contains("pinned-notes"));
        Assert.NotNull(cut.Find("#sidebar-recent").QuerySelector("ul.recent-notes"));
    }

    // 696 AC-2: no saved searches and no pinned rows: only Recent has a heading, and its body holds the empty line;
    // with no notes at all there is no heading.
    [Fact]
    public async Task Sections_NothingToShow_NoHeading()
    {
        data.WriteNote("Plan", "p");

        IRenderedComponent<NotesPanel> cut = await data.RenderAsync<NotesPanel>();

        Assert.Equal(["Recent"], cut.FindAll("button.section-fold").Select(b => b.TextContent).ToArray());
        Assert.NotNull(cut.Find("#sidebar-recent").QuerySelector("p.recent-empty"));

        using DesktopFixture empty = new();
        IRenderedComponent<NotesPanel> none = await empty.RenderAsync<NotesPanel>();
        Assert.Equal("No notes yet", none.Find("p.grey").TextContent);
        Assert.Empty(none.FindAll("h2"));
    }

    // 696 AC-3, AC-4: a click folds only its section (hidden, still mounted) and saves the folded set with the other
    // properties kept; a second click opens it again.
    [Fact]
    public async Task Fold_Click_HidesOnlyThatBody_SavesIt()
    {
        IRenderedComponent<NotesPanel> cut = await RenderAllSectionsAsync();

        await StaleClick.ClickAsync(cut, FoldSelector("sidebar-pinned"));

        cut.WaitForAssertion(() => Assert.Equal("false", cut.Find(FoldSelector("sidebar-pinned")).GetAttribute("aria-expanded")), Wait);
        Assert.True(cut.Find("#sidebar-pinned").HasAttribute("hidden"));
        Assert.Equal(2, cut.FindAll("#sidebar-pinned li.note").Count);
        Assert.False(cut.Find("#sidebar-saved-searches").HasAttribute("hidden"));
        Assert.False(cut.Find("#sidebar-recent").HasAttribute("hidden"));
        Assert.Equal("true", cut.Find(FoldSelector("sidebar-recent")).GetAttribute("aria-expanded"));
        Assert.Equal(["pinned"], StoredFolds());
        Assert.Equal("Work", Assert.Single(new SettingsStore(data.Root).ReadSavedSearches()).Name);

        await StaleClick.ClickAsync(cut, FoldSelector("sidebar-saved-searches"));
        await StaleClick.ClickAsync(cut, FoldSelector("sidebar-recent"));

        cut.WaitForAssertion(() => Assert.True(cut.Find("#sidebar-recent").HasAttribute("hidden")), Wait);
        Assert.True(cut.Find("#sidebar-saved-searches").HasAttribute("hidden"));
        Assert.NotNull(cut.Find("#sidebar-recent").QuerySelector("ul.recent-notes"));
        Assert.Equal(["saved-searches", "pinned", "recent"], StoredFolds());

        await StaleClick.ClickAsync(cut, FoldSelector("sidebar-pinned"));

        cut.WaitForAssertion(() => Assert.False(cut.Find("#sidebar-pinned").HasAttribute("hidden")), Wait);
        Assert.Equal("true", cut.Find(FoldSelector("sidebar-pinned")).GetAttribute("aria-expanded"));
        Assert.Equal(["saved-searches", "recent"], StoredFolds());
    }

    // 696 AC-4: toggles made one right after another (the second while the first save may still run) end with the
    // file holding the last state.
    [Fact]
    public async Task Fold_QuickToggles_FileEndsWithLastState()
    {
        IRenderedComponent<NotesPanel> cut = await RenderAllSectionsAsync();

        Task first = StaleClick.ClickAsync(cut, FoldSelector("sidebar-pinned"));
        Task second = StaleClick.ClickAsync(cut, FoldSelector("sidebar-recent"));
        Task third = StaleClick.ClickAsync(cut, FoldSelector("sidebar-saved-searches"));
        await Task.WhenAll(first, second, third).WaitAsync(Wait);

        cut.WaitForAssertion(() => Assert.All(SectionIds, id => Assert.True(cut.Find("#" + id).HasAttribute("hidden"))), Wait);
        Assert.Equal(["saved-searches", "pinned", "recent"], StoredFolds());
    }

    // 696 AC-5: a new panel shows the stored folds.
    [Fact]
    public async Task Fold_StoredFolds_RenderFolded()
    {
        IRenderedComponent<NotesPanel> cut = await RenderAllSectionsAsync(",\"sidebarFolds\":[\"pinned\"]");

        cut.WaitForAssertion(() => Assert.Equal("false", cut.Find(FoldSelector("sidebar-pinned")).GetAttribute("aria-expanded")), Wait);
        Assert.True(cut.Find("#sidebar-pinned").HasAttribute("hidden"));
        Assert.Equal("true", cut.Find(FoldSelector("sidebar-saved-searches")).GetAttribute("aria-expanded"));
        Assert.Equal("true", cut.Find(FoldSelector("sidebar-recent")).GetAttribute("aria-expanded"));

        // Read once: a later change of the file and a refresh leave the panel's folds as they are.
        data.WriteFile(SettingsStore.FileName, "{\"sidebarFolds\":[\"recent\"]}");
        await data.State!.Refresh();
        await data.State.ReloadsSettled().WaitAsync(Wait);
        await cut.InvokeAsync(() => { });
        Assert.Equal("false", cut.Find(FoldSelector("sidebar-pinned")).GetAttribute("aria-expanded"));
        Assert.Equal("true", cut.Find(FoldSelector("sidebar-recent")).GetAttribute("aria-expanded"));
    }

    // 696 AC-5: a missing, broken or key-less settings.json leaves every section open.
    [Theory]
    [InlineData(null)]
    [InlineData("not json")]
    [InlineData("{\"sidebarFolds\":5}")]
    [InlineData("{}")]
    public async Task Fold_NoStoredFolds_AllOpen(string? settings)
    {
        data.WriteNote("Plan", "p");
        data.WritePinned("Plan");
        data.WriteNote("Ideas", "i");
        data.WriteRecent("Ideas");
        if (settings is not null)
        {
            data.WriteFile(SettingsStore.FileName, settings);
        }

        IRenderedComponent<NotesPanel> cut = await data.RenderAsync<NotesPanel>();

        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("ul.recent-notes")), Wait);
        Assert.Equal(2, cut.FindAll("button.section-fold").Count);
        Assert.All(cut.FindAll("button.section-fold"), b => Assert.Equal("true", b.GetAttribute("aria-expanded")));
        Assert.All(cut.FindAll(".notes [hidden]"), e => Assert.Fail("hidden: " + e.Id));
    }

    // 696 AC-6: a failed save shows the red line and keeps the fold on screen; the next successful save clears it.
    [Fact]
    public async Task Fold_SaveFails_RedLine_KeepsFold_NextSaveClears()
    {
        data.WriteNote("Plan", "p");
        data.WritePinned("Plan");
        data.WriteNote("Ideas", "i");
        data.WriteRecent("Ideas");
        data.WriteFile(SettingsStore.FileName, "{\"savedSearches\":5}");
        byte[] before = File.ReadAllBytes(SettingsPath);
        IRenderedComponent<NotesPanel> cut = await data.RenderAsync<NotesPanel>();
        _ = Bar;

        await StaleClick.ClickAsync(cut, FoldSelector("sidebar-pinned"));

        Bar.WaitForAssertion(() => Assert.Equal("Can't save the sidebar sections.", data.StatusBar.Text), Wait);
        Assert.Equal("red", data.StatusBar.Css);
        Assert.True(Bar.Find(".main-status").ClassList.Contains("red"));
        Assert.Equal("false", cut.Find(FoldSelector("sidebar-pinned")).GetAttribute("aria-expanded"));
        Assert.True(cut.Find("#sidebar-pinned").HasAttribute("hidden"));
        Assert.Equal(before, File.ReadAllBytes(SettingsPath));

        data.WriteFile(SettingsStore.FileName, "{}");
        await StaleClick.ClickAsync(cut, FoldSelector("sidebar-recent"));

        Bar.WaitForAssertion(() => Assert.Equal(string.Empty, data.StatusBar.Text), Wait);
        Assert.Equal(["pinned", "recent"], StoredFolds());
    }

    // Job 1065 AC-2, AC-11, AC-12: pinned and recent rows show title and date for old and new meeting notes, cleaned and
    // encoded, with the full name as tooltip and the grey parent as before.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PinnedOrRecent_MeetingNotes_ShowTitleAndDate(bool pinned)
    {
        data.WriteMeeting("Old", "2026-10-28", "# 2026-10-28\n");
        data.WriteMeeting("New", "2026-10-29", "# New 2026-10-29\n");
        data.WriteMeeting(DesktopFixture.OddMeeting, "2026-10-29", "# 2026-10-29\n");
        string[] names = ["Meetings/Old/2026-10-28", "Meetings/New/2026-10-29", $"Meetings/{DesktopFixture.OddMeeting}/2026-10-29"];
        string[] parents = ["Meetings/Old", "Meetings/New", "Meetings/" + DesktopFixture.OddMeetingShown];
        string[] shown = ["Old 2026-10-28", "New 2026-10-29", DesktopFixture.OddMeetingShown + " 2026-10-29"];
        if (pinned)
        {
            data.WritePinned(names);
        }
        else
        {
            data.WriteRecent(names);
        }

        IRenderedComponent<NotesPanel> cut = await data.RenderAsync<NotesPanel>();

        IReadOnlyList<IElement> rows = cut.FindAll(pinned ? "ul.pinned-notes button.name" : "ul.recent-notes button.name");
        Assert.Equal(parents, rows.Select(r => r.QuerySelector(".note-parent")!.TextContent).ToArray());
        Assert.Equal(shown.Zip(parents, (s, p) => s + p).ToArray(), rows.Select(r => r.TextContent.Trim()).ToArray());
        Assert.Equal(
            parents.Zip(shown, (p, s) => p + "/" + s[^10..]).ToArray(), rows.Select(r => r.GetAttribute("title")!).ToArray());
    }
}
