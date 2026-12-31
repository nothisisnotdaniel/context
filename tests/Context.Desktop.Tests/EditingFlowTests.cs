using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace Context.Tests;

// 094 AC-7, AC-9, AC-11: opening notes from the list, tag and link clicks, the discard question and the palette,
// through Main with the page's editor mocked.
public sealed class EditingFlowTests : IDisposable
{
    // 150: opening a note runs DesktopState.ReadForEdit on Task.Run, which can take over bUnit's 1 s default on a busy
    // runner. Every wait passes this bounded timeout; a real failure still fails within it.
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private readonly DesktopFixture data = new();

    public void Dispose() => data.Dispose();

    // AC-7: clicking a note's name opens it in the main region instead of the no-note placeholder.
    [Fact]
    public async Task NoteName_Click_OpensEditor()
    {
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        Assert.Single(cut.FindAll(".current-region p.no-note"));

        await Open(cut, js, "Plan");

        Assert.Equal("Plan", cut.Find(".current-region .note-title").TextContent);
        Assert.Empty(cut.FindAll(".current-region p.no-note"));
        Assert.Equal("# Plan\n", js.MountedText());
        Assert.Equal(
            ["activity-strip", "notes-region", "sidebar-resizer left-resizer", "top-bar", "current-region", "sidebar-resizer right-resizer", "todos-region"],
            cut.Find(".layout").Children.Select(c => c.ClassName ?? string.Empty).ToArray());
    }

    // AC-7: with unsaved changes, opening another note asks first; Cancel keeps the editor, Discard opens the other.
    [Fact]
    public async Task OpenOther_Dirty_AsksCancelKeepsDiscardOpens()
    {
        data.WriteNote("Plan", "# Plan\n");
        data.WriteNote("Other", "# Other\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        js.EditUnsavable("# Plan\n\nUnsaved\n");

        await NoteOpener.OpenAsync(cut, "Other");

        IElement dialog = cut.Find("[role=dialog]");
        Assert.Equal("Discard changes to Plan?", dialog.QuerySelector(".question")!.TextContent);
        await StaleClick.ClickAsync(cut, "[role=dialog] button.cancel");
        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Equal("Plan", cut.Find(".note-title").TextContent);
        Assert.Single(js.Calls("ContextEditor.mount"));

        await NoteOpener.OpenAsync(cut, "Other");
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");

        cut.WaitForAssertion(() => Assert.Equal(2, js.Calls("ContextEditor.mount").Count), Wait);
        Assert.Equal("Other", cut.Find(".note-title").TextContent);
        Assert.Equal("# Other\n", js.MountedText());
        Assert.Equal("# Plan\n", File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
    }

    // AC-7: a clean editor switches without asking.
    [Fact]
    public async Task OpenOther_Clean_NoQuestion()
    {
        data.WriteNote("Plan", "# Plan\n");
        data.WriteNote("Other", "# Other\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");

        await NoteOpener.OpenAsync(cut, "Other");

        Assert.Empty(cut.FindAll("[role=dialog]"));
        cut.WaitForAssertion(() => Assert.Equal("Other", cut.Find(".note-title").TextContent), Wait);
    }

    // 216 AC-6: /current is no palette command any more: it is never ranked (typing /c ranks the other commands),
    // and Enter on it runs nothing and writes nothing.
    // 246: before the snapshot it waits until the open's recent.json write has finished (#333).
    [Fact]
    public async Task PaletteCurrent_IsNoCommand() => await PaletteCurrent(hold: false);

    // 246 AC-4: the same with the open's recent.json write held up until after the test starts waiting for it.
    [Fact]
    public async Task PaletteCurrent_IsNoCommand_WriteHeld() => await PaletteCurrent(hold: true);

    private async Task PaletteCurrent(bool hold)
    {
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        Assert.DoesNotContain(CommandPalette.Commands, c => c.Name == "/current");
        await StaleClick.KeyDownAsync(cut, ".layout", new KeyboardEventArgs { Key = "k", CtrlKey = true });
        await StaleClick.InputAsync(cut, ".palette-input", new ChangeEventArgs { Value = "/current" });
        Assert.DoesNotContain("/current", cut.FindAll(".palette-row .usage").Select(u => u.TextContent));
        await StaleClick.InputAsync(cut, ".palette-input", new ChangeEventArgs { Value = "/c" });
        string[] ranked = cut.FindAll(".palette-row .usage").Select(u => u.TextContent).ToArray();
        Assert.Contains(ranked, u => u.StartsWith("/capture", StringComparison.Ordinal));
        Assert.DoesNotContain("/current", ranked);
        await StaleClick.KeyDownAsync(cut, ".palette-input", new KeyboardEventArgs { Key = "Escape" });

        using HeldRecentWrites? held = hold ? data.HoldRecentWrites() : null;
        await Open(cut, js, "Plan");
        Task released = Task.CompletedTask;
        if (held is not null)
        {
            Assert.True(data.Actions!.PendingRecentWrites >= 1);
            released = Task.Run(held.Release);
        }

        data.WaitForRecentWrites();
        await released.WaitAsync(Wait);
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName);
        await RunPalette(cut, "/current");

        Assert.Equal("No matching command.", cut.Find(".palette p.none").TextContent);
        Assert.Equal(string.Empty, cut.Find(".main-status").TextContent);
        Assert.Equal("Plan", cut.Find(".note-title").TextContent);
        Assert.Single(js.Calls("ContextEditor.mount"));
        SortedDictionary<string, string> after = FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName);
        Assert.Equal(before, after);
        Assert.DoesNotContain(Directory.EnumerateFiles(data.Root), f => Path.GetFileName(f).StartsWith(".recent.json.", StringComparison.Ordinal));
    }

    // AC-9: a tag click lists the notes with that tag, sorted ignoring case; clicking one opens it.
    [Fact]
    public async Task TagClick_ListsNotesAndOpensOne()
    {
        data.WriteNote("Plan", "#work\n");
        data.WriteNote("beta", "Also #Work\n");
        data.WriteNote("Alpha", "#work too\n");
        data.WriteNote("Gamma", "#play\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");

        await cut.InvokeAsync(() => js.Page().OnTag("#work", false));

        cut.WaitForAssertion(() => Assert.Equal(
            ["Alpha", "beta", "Plan"],
            cut.FindAll(".tag-panel .note-button").Select(b => b.TextContent).ToArray()), Wait);
        Assert.Equal("#work", cut.Find(".tag-panel h2 .accent").TextContent);

        await StaleClick.FireAsync(cut, () => cut.FindAll(".tag-panel .note-button")[1], e => e.ClickAsync(new MouseEventArgs()));

        cut.WaitForAssertion(() => Assert.Equal("beta", cut.Find(".note-title").TextContent), Wait);
        Assert.Empty(cut.FindAll(".tag-panel"));
    }

    // AC-9: a link click opens the linked note.
    [Fact]
    public async Task LinkClick_OpensNote()
    {
        data.WriteNote("Plan", "See [[other]]\n");
        data.WriteNote("Other", "# Other\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");

        await cut.InvokeAsync(() => js.Page().OnLink("[[other]]", false));

        cut.WaitForAssertion(() => Assert.Equal("Other", cut.Find(".note-title").TextContent), Wait);
    }

    // AC-11: Ctrl+K and Cmd+K open the palette as a dialog with focus in its text field; Esc closes it.
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task CtrlOrCmdK_OpensPalette(bool ctrl, bool meta)
    {
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await StaleClick.KeyDownAsync(cut, ".layout", new KeyboardEventArgs { Key = "k", CtrlKey = ctrl, MetaKey = meta });

        IElement dialog = cut.Find(".palette");
        Assert.Equal("dialog", dialog.GetAttribute("role"));
        JSRuntimeInvocation focus = data.Bunit.JSInterop.VerifyFocusAsyncInvoke();
        Assert.Equal(
            ElementRefs.Id<CommandPalette, Main>(cut, "input"),
            ((Microsoft.AspNetCore.Components.ElementReference)focus.Arguments[0]!).Id);
        Assert.Equal(
            ["/board <tag>", "/briefing", "/capture <text>", "/decisions [tag]", "/digest", "/done <text>", "/donelog", "/export", "/find <attribute> <value>", "/focus", "/glossary [filter]", "/import", "/journal", "/meeting [<number>|<H:mm>|<title>]", "/new <title> [--template <name>]", "/open <note>", "/review", "/save", "/search <text>", "/settings", "/share", "/similar", "/standup", "/tags [tag]", "/today", "/todo <<yyyy-MM-dd|today|tomorrow> [HH:mm]|every <weekday|day|month>> <text>", "/triage", "/undo"],
            cut.FindAll(".palette-row .usage").Select(u => u.TextContent).ToArray());

        await StaleClick.KeyDownAsync(cut, ".palette-input", new KeyboardEventArgs { Key = "Escape" });
        Assert.Empty(cut.FindAll(".palette"));
    }

    // AC-11: typing ranks like the console (a typo still lists /open); Up/Down move the selection.
    [Fact]
    public async Task Palette_TypoAndArrows()
    {
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await StaleClick.KeyDownAsync(cut, ".layout", new KeyboardEventArgs { Key = "k", CtrlKey = true });

        await StaleClick.InputAsync(cut, ".palette-input", new ChangeEventArgs { Value = "/opne" });
        Assert.Equal(["/open <note>", "/done <text>", "/donelog"], cut.FindAll(".palette-row .usage").Select(u => u.TextContent).ToArray());

        await StaleClick.InputAsync(cut, ".palette-input", new ChangeEventArgs { Value = "/t" });
        Assert.Equal(["/tags [tag]", "/today", "/todo <<yyyy-MM-dd|today|tomorrow> [HH:mm]|every <weekday|day|month>> <text>", "/triage"], cut.FindAll(".palette-row .usage").Select(u => u.TextContent).ToArray());
        Assert.Equal("true", cut.FindAll(".palette-row")[0].GetAttribute("aria-selected"));
        await StaleClick.KeyDownAsync(cut, ".palette-input", new KeyboardEventArgs { Key = "ArrowDown" });
        Assert.Equal("true", cut.FindAll(".palette-row")[1].GetAttribute("aria-selected"));
        await StaleClick.KeyDownAsync(cut, ".palette-input", new KeyboardEventArgs { Key = "ArrowUp" });
        Assert.Equal("true", cut.FindAll(".palette-row")[0].GetAttribute("aria-selected"));

        await StaleClick.InputAsync(cut, ".palette-input", new ChangeEventArgs { Value = "/me" });
        Assert.Equal("/meeting [<number>|<H:mm>|<title>]", cut.FindAll(".palette-row .usage")[0].TextContent);
        Assert.Equal(
            "Open the note for today's current or next appointment, or the one with that number, time or title",
            cut.FindAll(".palette-row .description")[0].TextContent);

        await StaleClick.InputAsync(cut, ".palette-input", new ChangeEventArgs { Value = "/xyzzy" });
        Assert.Equal("No matching command.", cut.Find(".palette .none").TextContent);
    }

    // AC-11: /opne <note> + Enter runs /open with the rest of the line.
    [Fact]
    public async Task Palette_OpenWithTypo_OpensNote()
    {
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await RunPalette(cut, "/opne plan");

        cut.WaitForAssertion(() => Assert.Equal("Plan", cut.Find(".note-title").TextContent), Wait);
        Assert.Empty(cut.FindAll(".palette"));
    }

    // AC-11: /open with an unknown name says so.
    [Fact]
    public async Task Palette_OpenMissing_GreyLine()
    {
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await RunPalette(cut, "/open Ghost");

        Assert.Equal("No note named Ghost.", cut.Find(".main-status").TextContent);
    }

    // AC-11: /save saves the open note.
    [Fact]
    public async Task Palette_Save_SavesOpenNote()
    {
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        js.Edit("# Plan\n\nFrom the palette\n");

        await RunPalette(cut, "/save");

        Assert.Equal("# Plan\n\nFrom the palette\n", File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
        Assert.Equal("Saved Plan.", cut.Find(".main-status").TextContent);
        Assert.Contains("accent", cut.Find(".main-status").ClassList);
        Assert.Empty(cut.FindAll("button.save"));
    }

    // 209 AC-4: /save stays in the palette with its description, and with no note open it says so in grey.
    [Fact]
    public async Task Palette_Save_ListedAndNoNoteOpen()
    {
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await StaleClick.KeyDownAsync(cut, ".layout", new KeyboardEventArgs { Key = "k", CtrlKey = true });

        IElement row = Assert.Single(cut.FindAll(".palette-row"), r => r.QuerySelector(".usage")!.TextContent == "/save");
        Assert.Equal("Save the open note", row.QuerySelector(".description")!.TextContent);
        await StaleClick.KeyDownAsync(cut, ".palette-input", new KeyboardEventArgs { Key = "Escape" });

        await RunPalette(cut, "/save");

        IElement status = cut.Find(".main-status");
        Assert.Equal("No note is open.", status.TextContent);
        Assert.Contains("grey", status.ClassList);
    }

    // AC-11: /tags <tag> shows the tag panel.
    [Fact]
    public async Task Palette_Tags_ShowsTagPanel()
    {
        data.WriteNote("Plan", "#[big project]\n");
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await RunPalette(cut, "/tags #[Big  Project]");

        cut.WaitForAssertion(() => Assert.Equal(["Plan"], cut.FindAll(".tag-panel .note-button").Select(b => b.TextContent).ToArray()), Wait);
        Assert.Equal("#[big project]", cut.Find(".tag-panel h2 .accent").TextContent);
        await StaleClick.ClickAsync(cut, ".tag-panel button.close");
        Assert.Empty(cut.FindAll(".tag-panel"));
    }

    // 137 AC-1, AC-2: the Tags button and /tags show the tags view; a tag click shows its notes below the list;
    // the tag panel's Close hides only itself, the tags view's Close hides both.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TagsView_ButtonOrPalette_ListsTags_ClickShowsNotes_CloseRules(bool button)
    {
        data.WriteNote("Plan", "#work #[big project]\n");
        data.WriteNote("Alpha", "#Work\n");
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        IReadOnlyList<TagCount> expected = (await data.State!.Tags()).Tags;
        Assert.Empty(cut.FindAll(".tags-panel"));

        if (button)
        {
            await StaleClick.ClickAsync(cut, ".activity-strip button.tags-open");
        }
        else
        {
            await RunPalette(cut, "/tags");
        }

        cut.WaitForAssertion(() => Assert.Equal(
            expected.Select(t => TagParser.Format(t.Tag) + " " + t.Count).ToArray(),
            cut.FindAll(".current-region .tags-panel .tag-row").Select(r => r.QuerySelector("button")!.TextContent + " " + r.QuerySelector(".count")!.TextContent).ToArray()), Wait);
        Assert.Equal(["#[big project] 1", "#work 2"], expected.Select(t => TagParser.Format(t.Tag) + " " + t.Count).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal("Tags", cut.Find(".tags-panel h2").TextContent);
        Assert.Empty(cut.FindAll(".tag-panel"));
        Assert.Equal(string.Empty, cut.Find(".main-status").TextContent);

        await StaleClick.FireAsync(cut, () => TagButton(cut, "#work"), e => e.ClickAsync(new MouseEventArgs()));

        cut.WaitForAssertion(() => Assert.Equal(
            ["Alpha", "Plan"], cut.FindAll(".tag-panel .note-button").Select(b => b.TextContent).ToArray()), Wait);
        Assert.Equal("true", TagButton(cut, "#work").GetAttribute("aria-pressed"));
        Assert.Equal("false", TagButton(cut, "#[big project]").GetAttribute("aria-pressed"));
        IElement region = cut.Find(".current-region > .panes > .pane");
        Assert.True(region.Children.Index().Single(c => c.Item.ClassList.Contains("tags-panel")).Index
            < region.Children.Index().Single(c => c.Item.ClassList.Contains("tag-panel")).Index);

        await StaleClick.FireAsync(cut, () => TagButton(cut, "#[big project]"), e => e.ClickAsync(new MouseEventArgs()));
        cut.WaitForAssertion(() => Assert.Equal(["Plan"], cut.FindAll(".tag-panel .note-button").Select(b => b.TextContent).ToArray()), Wait);
        Assert.Equal("true", TagButton(cut, "#[big project]").GetAttribute("aria-pressed"));
        Assert.Equal("false", TagButton(cut, "#work").GetAttribute("aria-pressed"));

        await StaleClick.ClickAsync(cut, ".tag-panel button.close");
        Assert.Empty(cut.FindAll(".tag-panel"));
        Assert.Single(cut.FindAll(".tags-panel"));
        Assert.Empty(cut.FindAll(".tag-list button[aria-pressed=true]"));

        await StaleClick.FireAsync(cut, () => TagButton(cut, "#work"), e => e.ClickAsync(new MouseEventArgs()));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".tag-panel")), Wait);
        await StaleClick.ClickAsync(cut, ".tags-panel button.close");
        Assert.Empty(cut.FindAll(".tags-panel"));
        Assert.Empty(cut.FindAll(".tag-panel"));
    }

    // 193 AC-6: the tag panel inside the Tags page keeps its text Close; the page-level x is the only other close button.
    [Fact]
    public async Task TagsPage_TagPanelKeepsItsTextClose_PageHasOneX()
    {
        data.WriteNote("Plan", "# Plan\n\n#work\n");
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await StaleClick.ClickAsync(cut, ".activity-strip button.tags-open");
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Find(".tags-panel").TextContent, StringComparison.Ordinal), Wait);
        await StaleClick.FireAsync(cut, () => TagButton(cut, "#work"), e => e.ClickAsync(new MouseEventArgs()));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".tag-panel")), Wait);

        Assert.Equal("Close", cut.Find(".tag-panel button.close").TextContent);
        Assert.Single(cut.FindAll(".page > .panel-bar button.close"));
        Assert.Equal(2, cut.FindAll("button.close").Count);

        await StaleClick.ClickAsync(cut, ".tag-panel button.close");
        Assert.Single(cut.FindAll(".tags-panel"));
        await StaleClick.ClickAsync(cut, ".page > .panel-bar button.close");
        Assert.Empty(cut.FindAll(".tags-panel"));
    }

    // 137 AC-1: /tags <tag> still opens the tag panel directly, without the tags view.
    [Fact]
    public async Task Palette_TagsWithATag_OpensOnlyTheTagPanel()
    {
        data.WriteNote("Plan", "#work\n");
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await RunPalette(cut, "/tags work");

        cut.WaitForAssertion(() => Assert.Equal(["Plan"], cut.FindAll(".tag-panel .note-button").Select(b => b.TextContent).ToArray()), Wait);
        Assert.Empty(cut.FindAll(".tags-panel"));
    }

    // 137 AC-2: opening a note, or Today, hides the tags view and the tag panel.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TagsView_OpeningANoteOrToday_HidesBoth(bool note)
    {
        data.WriteNote("Plan", "#work\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        if (!note)
        {
            await Open(cut, js, "Plan");
        }

        await StaleClick.ClickAsync(cut, ".activity-strip button.tags-open");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".tag-list button")), Wait);
        await StaleClick.FireAsync(cut, () => TagButton(cut, "#work"), e => e.ClickAsync(new MouseEventArgs()));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".tag-panel .note-button")), Wait);

        if (note)
        {
            await StaleClick.ClickAsync(cut, ".tag-panel .note-button");
            cut.WaitForAssertion(() => Assert.Equal("Plan", cut.Find(".note-title").TextContent), Wait);
        }
        else
        {
            await StaleClick.ClickAsync(cut, "button.today-open");
            cut.WaitForAssertion(() => Assert.Equal("2026-10-29", cut.Find(".note-title").TextContent), Wait);
        }

        Assert.Empty(cut.FindAll(".tags-panel"));
        Assert.Empty(cut.FindAll(".tag-panel"));
    }

    // 137 AC-8: a shown tags view follows the data: new tags and counts appear after a refresh.
    [Fact]
    public async Task TagsView_FollowsTheData()
    {
        data.WriteNote("Plan", "#work\n");
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await RunPalette(cut, "/tags");
        cut.WaitForAssertion(() => Assert.Equal("1", cut.Find(".tag-row .count").TextContent), Wait);

        data.WriteNote("Other", "#work #play\n");
        await data.State!.Refresh();

        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".tag-row").Count), Wait);
        Assert.Equal("2", cut.FindAll(".tag-row").Single(r => r.QuerySelector("button")!.TextContent == "#work").QuerySelector(".count")!.TextContent);
    }

    // AC-11: /todo adds a todo with today, tomorrow or a date; a bad date writes nothing.
    [Theory]
    [InlineData("/todo tomorrow Buy milk", "2026-10-30")]
    [InlineData("/todo today Buy milk", "2026-10-29")]
    [InlineData("/todo 2026-12-01 Buy milk", "2026-12-01")]
    public async Task Palette_Todo_Adds(string line, string due)
    {
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await RunPalette(cut, line);

        TodoItem added = Assert.Single(data.Todos!.List());
        Assert.Equal("Buy milk", added.Text);
        Assert.Equal(DateOnly.Parse(due, System.Globalization.CultureInfo.InvariantCulture), added.Due);
        Assert.Equal("Added: Buy milk", cut.Find(".main-status").TextContent);
    }

    [Fact]
    public async Task Palette_TodoBadDate_WritesNothing()
    {
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await RunPalette(cut, "/todo someday Buy milk");

        Assert.False(File.Exists(Path.Combine(data.Root, TodoStore.FileName)));
        Assert.Equal("Type /todo <yyyy-MM-dd|today|tomorrow> <text>.", cut.Find(".main-status").TextContent);
    }

    // AC-7: the note list shows names as buttons that open the note.
    [Fact]
    public async Task NotesPanel_NameButtonCallsOnOpen()
    {
        data.WriteNote("Plan", "x");
        data.WriteRecent("Plan");
        List<string> opened = [];
        await data.RefreshAsync();
        IRenderedComponent<NotesPanel> cut = data.Bunit.Render<NotesPanel>(p => p.Add(n => n.OnOpen, (string name) => opened.Add(name)));

        IElement button = cut.Find("li.note button.name");
        Assert.Equal("button", button.GetAttribute("type"));
        await StaleClick.FireAsync(cut, () => cut.Find("li.note button.name"), e => e.ClickAsync(new MouseEventArgs()));

        Assert.Equal(["Plan"], opened);
    }


    private static IElement TagButton(IRenderedComponent<Main> cut, string label) =>
        cut.FindAll(".tags-panel .tag-list button").Single(b => b.TextContent == label);

    private static async Task Open(IRenderedComponent<Main> cut, EditorJs js, string name)
    {
        int mounts = js.Calls("ContextEditor.mount").Count;
        await NoteOpener.OpenAsync(cut, name);
        cut.WaitForAssertion(() => Assert.Equal(mounts + 1, js.Calls("ContextEditor.mount").Count), Wait);
        cut.WaitForAssertion(() => Assert.True(cut.FindComponent<NoteEditor>().Instance.IsReady), Wait);
    }

    private static async Task RunPalette(IRenderedComponent<Main> cut, string line)
    {
        await StaleClick.KeyDownAsync(cut, ".layout", new KeyboardEventArgs { Key = "K", CtrlKey = true });
        await StaleClick.InputAsync(cut, ".palette-input", new ChangeEventArgs { Value = line });
        await StaleClick.KeyDownAsync(cut, ".palette-input", new KeyboardEventArgs { Key = "Enter" });
    }
}
