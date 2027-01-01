using System.Globalization;
using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;

namespace Context.Tests;

public sealed class MainTests : IDisposable
{
    // 150: opening a note runs DesktopState.ReadForEdit on Task.Run, which can take over bUnit's 1 s default on a busy
    // runner. Every wait passes this bounded timeout; a real failure still fails within it.
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    // The note area's other panels that load behind Task.Run (Main.razor); Open waits until each one on the page is in.
    private static readonly string[] BackgroundPanels = [".person-panel", ".item-panel", ".history-panel"];

    private readonly DesktopFixture data = new();

    private IRenderedComponent<StatusBarView>? bar;

    // 455: feedback goes to the status bar, which Main renders; tests render the bar next to the panel.
    private IRenderedComponent<StatusBarView> Bar => bar ??= data.Bunit.Render<StatusBarView>();

    public void Dispose() => data.Dispose();

    // 281 (as 279): "the reload count is 0", then the element is found and clicked in one dispatcher call, so no
    // render can replace its handler ID between the find and the click.
    private async Task Click(IRenderedComponent<Main> cut, Func<IElement> find)
    {
        await data.State!.ReloadsSettled().WaitAsync(Wait);
        await cut.InvokeAsync(() => find().ClickAsync(new MouseEventArgs()));
    }

    // AC-4 layout: notes on the left, the main region in the middle, todos on the right (job 490: a separator between each;
    // 695: the top bar right before the main region, on the frame above the cards).
    [Fact]
    public async Task Render_ThreeRegions()
    {
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        Assert.Equal(
            ["activity-strip", "notes-region", "sidebar-resizer left-resizer", "top-bar", "current-region", "sidebar-resizer right-resizer", "todos-region"],
            cut.Find(".layout").Children.Select(c => c.ClassName ?? string.Empty).ToArray());
    }

    // 329 AC-10, 602 AC-7: the start-up conversions' reports are shown in the status line: accent when lines changed,
    // and the converted note's todo is listed.
    [Fact]
    public async Task Render_ConversionReport_AccentStatus()
    {
        data.WriteNote("Meeting", "- [ ] call Anna\n");
        data.CreateState();
        await data.Actions!.ConvertTodoMarkers();

        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        cut.WaitForAssertion(
            () => Assert.Equal(
                "Changed 1 todo line(s) in 1 note(s) to - { }. Changed 1 todo line(s) in 1 note(s) to Logseq notation. "
                + "Originals in .migrations/todo-logseq-backup/; delete that folder once you're happy with the result.",
                cut.Find(".main-status").TextContent),
            Wait);
        Assert.True(cut.Find(".main-status").ClassList.Contains("accent"));
        Assert.Null(data.State!.TakeConversion());
    }

    // AC-10: a refresh that throws shows the fixed red line, never the exception message.
    [Fact]
    public async Task Render_RefreshThrows_FixedRedLine()
    {
        data.SaveLink(FakeHttpHandler.Link);
        data.FeedClockThrows = new InvalidOperationException("secret detail " + FakeHttpHandler.PathToken);

        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        Assert.Equal("Can't read the data folder.", cut.Find("p.red").TextContent);
        Assert.DoesNotContain("secret detail", cut.Markup);
        Assert.DoesNotContain(FakeHttpHandler.PathToken, cut.Markup);
        Assert.Empty(cut.FindAll(".layout"));
    }

    // Main re-renders when the state changes (the failure clears on the next good refresh).
    [Fact]
    public async Task Render_StateChanges_ReRenders()
    {
        data.SaveLink(FakeHttpHandler.Link);
        data.FeedClockThrows = new InvalidOperationException("boom");
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        Assert.Single(cut.FindAll("p.red"));

        data.FeedClockThrows = null;
        data.AddTodo("Fresh todo", DesktopFixture.Today);
        await data.State!.Refresh();

        cut.WaitForAssertion(() => Assert.Contains("Fresh todo", cut.Find(".todos").TextContent), Wait);
    }

    // 132 AC-5: a leftover key file of the removed feature still gives the normal three panels with the data.
    [Fact]
    public async Task Render_WithALeftoverKeyFile_NormalPanelsWithData()
    {
        data.WriteFile(RemovedFeature.KeyFileName, "{}");
        data.WriteNote("Alpha", "a");
        data.AddTodo("Buy milk", DesktopFixture.Today);

        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await data.State!.Refresh();

        cut.WaitForAssertion(() => Assert.Contains("Buy milk", cut.Find(".todos-region").TextContent), Wait);
        Assert.Equal(
            ["activity-strip", "notes-region", "sidebar-resizer left-resizer", "top-bar", "current-region", "sidebar-resizer right-resizer", "todos-region"],
            cut.Find(".layout").Children.Select(c => c.ClassName ?? string.Empty).ToArray());
        // 240: the sidebar lists recently opened notes; Alpha was never opened.
        Assert.Contains("No recently opened notes.", cut.Find(".notes-region").TextContent);
        Assert.Empty(cut.FindAll(".locked"));
    }

    // 134 AC-7: /new <title> in the palette creates the note, opens it and shows the accent status.
    [Fact]
    public async Task PaletteNew_CreatesOpensAndShowsCreated()
    {
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await RunPalette(cut, "/new Plan");

        Assert.Equal("# Plan\n", File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
        cut.WaitForAssertion(() => Assert.Equal("Plan", cut.Find(".note-title").TextContent), Wait);
        Assert.Equal("Created Plan", cut.Find(".main-status").TextContent);
        Assert.True(cut.Find(".main-status").ClassList.Contains("accent"));
        cut.WaitForAssertion(() => Assert.Single(js.Calls("ContextEditor.mount")), Wait);
    }

    // 134 AC-7: /new without a title is a red usage line and writes nothing; a refusal shows its red text.
    [Theory]
    [InlineData("/new", "Type /new <title>.")]
    [InlineData("/new   ", "Type /new <title>.")]
    [InlineData("/new a/b", "A note title can't contain / \\ : or control characters.")]
    public async Task PaletteNew_NoOrBadTitle_RedLine(string line, string text)
    {
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await RunPalette(cut, line);

        Assert.Equal(text, cut.Find(".main-status").TextContent);
        Assert.True(cut.Find(".main-status").ClassList.Contains("red"));
        Assert.False(Directory.Exists(data.Root));
    }

    // 165 AC-8: /new <title> --template <name> creates the note from the template, opens it and shows the accent status.
    [Theory]
    [InlineData("/new Weekly sync --template meeting")]
    [InlineData("/new   Weekly sync   --TEMPLATE   Meeting.md  ")]
    public async Task PaletteNewTemplate_CreatesOpensAndShowsCreated(string line)
    {
        data.WriteFile(Path.Combine(NoteTemplates.FolderName, "meeting.md"), "# {{title}}\n{{date}}\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await RunPalette(cut, line);

        cut.WaitForAssertion(() => Assert.Equal("Weekly sync", cut.Find(".note-title").TextContent), Wait);
        Assert.Equal("# Weekly sync\n2026-10-29\n", File.ReadAllText(Path.Combine(data.Root, "Weekly sync.md")));
        Assert.Equal("Created Weekly sync", cut.Find(".main-status").TextContent);
        Assert.True(cut.Find(".main-status").ClassList.Contains("accent"));
        cut.WaitForAssertion(() => Assert.Single(js.Calls("ContextEditor.mount")), Wait);
    }

    // 165 AC-8: a blank title or template is the red usage line; a refusal shows its red text; nothing is written.
    [Theory]
    [InlineData("/new --template meeting", "Type /new <title> --template <template>.")]
    [InlineData("/new Plan --template", "Type /new <title> --template <template>.")]
    [InlineData("/new Plan --template   ", "Type /new <title> --template <template>.")]
    [InlineData("/new Plan --template standup", "No template called standup. Templates: meeting.")]
    [InlineData("/new a/b --template meeting", "A note title can't contain / \\ : or control characters.")]
    [InlineData("/new meeting --template meeting", "Note meeting already exists.")]
    public async Task PaletteNewTemplate_BlankOrRefused_RedLine(string line, string text)
    {
        data.WriteNote("Meeting", "# Meeting\n");
        data.WriteFile(Path.Combine(NoteTemplates.FolderName, "meeting.md"), "# {{title}}\n");
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName);

        await RunPalette(cut, line);

        cut.WaitForAssertion(() => Assert.Equal(text, cut.Find(".main-status").TextContent), Wait);
        Assert.True(cut.Find(".main-status").ClassList.Contains("red"));
        Assert.Equal(before, FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName));
    }

    // 165 AC-8: --template inside a word is part of the title, so /new without the token behaves as before.
    [Fact]
    public async Task PaletteNew_WithoutTemplateToken_PlainNote()
    {
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await RunPalette(cut, "/new Plan--template");

        cut.WaitForAssertion(() => Assert.Equal("Created Plan--template", cut.Find(".main-status").TextContent), Wait);
        Assert.Equal("# Plan--template\n", File.ReadAllText(Path.Combine(data.Root, "Plan--template.md")));
        cut.WaitForAssertion(() => Assert.Single(js.Calls("ContextEditor.mount")), Wait);
    }

    // 165 AC-8: with unsaved changes in the open note, the new note from a template asks to discard first.
    [Fact]
    public async Task PaletteNewTemplate_DirtyEditor_AsksBeforeOpening()
    {
        data.WriteNote("Plan", "# Plan\n");
        data.WriteFile(Path.Combine(NoteTemplates.FolderName, "meeting.md"), "# {{title}}\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        js.EditUnsavable("# Plan\n\nUnsaved\n");

        await RunPalette(cut, "/new Fresh --template meeting");

        cut.WaitForAssertion(() => Assert.Equal("Discard changes to Plan?", cut.Find("[role=dialog] .question").TextContent), Wait);
        Assert.True(File.Exists(Path.Combine(data.Root, "Fresh.md")));
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");
        cut.WaitForAssertion(() => Assert.Equal("Fresh", cut.Find(".note-title").TextContent), Wait);
    }

    // 220 AC-11: a dirty editor on the meeting's legacy note (yyyy-MM-dd <title>) is that meeting's note: /meeting
    // asks nothing and creates no Meetings/<title>/<date> note.
    [Fact]
    public async Task PaletteMeeting_DirtyLegacyNote_NoQuestion()
    {
        data.WriteCalendar("work.ics", DesktopFixture.Calendar(
            DesktopFixture.Event("Weekly sync", "20261029T110000", "20261029T120000")));
        data.WriteNote("2026-10-29 Weekly sync", "# mine\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "2026-10-29 Weekly sync");
        js.EditUnsavable("# mine\n\nUnsaved\n");

        await RunPalette(cut, "/meeting 1");

        cut.WaitForAssertion(() => Assert.Equal("2026-10-29 Weekly sync", cut.Find(".note-title").TextContent), Wait);
        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Single(js.Calls("ContextEditor.mount"));
        Assert.Equal("# mine\n", File.ReadAllText(Path.Combine(data.Root, "2026-10-29 Weekly sync.md")));
        Assert.False(File.Exists(Path.Combine(data.Root, "Meetings.md")));
    }

    // 201 AC-5: a note todo's note button opens the note, after the "Discard changes" check for unsaved edits.
    [Fact]
    public async Task TodoNoteButton_DirtyEditor_AsksThenOpensTheNote()
    {
        data.WriteNote("Plan", "# Plan\n");
        data.WriteNote("Meeting", "# Meeting\n- GLATER call Anna\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        js.EditUnsavable("# Plan\n\nUnsaved\n");

        await StaleClick.ClickAsync(cut, ".todos-region button.todo-note");

        Assert.Equal("Discard changes to Plan?", cut.Find("[role=dialog] .question").TextContent);
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");
        cut.WaitForAssertion(() => Assert.Equal("Meeting", cut.Find(".note-title").TextContent), Wait);
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Find(".links-panel").TextContent, StringComparison.Ordinal), Wait);
        Assert.Equal("# Meeting\n- GLATER call Anna\n", File.ReadAllText(Path.Combine(data.Root, "Meeting.md")));
    }

    // 134 AC-7: creating from the entry row while the open note has unsaved changes asks to discard first.
    [Fact]
    public async Task EntryRow_DirtyEditor_AsksBeforeOpeningTheNewNote()
    {
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        js.EditUnsavable("# Plan\n\nUnsaved\n");

        await StaleClick.InputAsync(cut, ".note-new-title", new ChangeEventArgs { Value = "Fresh" });
        await StaleClick.KeyDownAsync(cut, ".note-new-title", new KeyboardEventArgs { Key = "Enter" });

        Assert.True(File.Exists(Path.Combine(data.Root, "Fresh.md")));
        Assert.Equal("Discard changes to Plan?", cut.Find("[role=dialog] .question").TextContent);
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");
        cut.WaitForAssertion(() => Assert.Equal("Fresh", cut.Find(".note-title").TextContent), Wait);
    }

    // 134 AC-8, 200 AC-2: a plain note's actions are the More actions items, in order (136: plus Mark sensitive);
    // the toolbar holds no action button and is absent while no form is open.
    [Fact]
    public async Task Toolbar_OnlyWithAnOpenNote()
    {
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        Assert.Empty(cut.FindAll(".note-toolbar"));

        await Open(cut, js, "Plan");

        Assert.Empty(cut.FindAll(".note-toolbar"));
        await OpenMenuAsync(cut);
        IReadOnlyList<IElement> items = cut.FindAll(".page-menu button");
        Assert.Equal(
            [
                "rename", "delete", "history", "clean-escapes", "pin", "focus", "summarize", "suggest-todos", "new-subpage", "move", "outline-note", "open-external", "export", "share",
                "mark-sensitive",
            ],
            items.Select(b => b.ClassName ?? string.Empty).ToArray());
        Assert.Equal(
            [
                "Rename", "Delete", "History", "Clean up old escapes", "Pinned", "Focus mode", "Summarize", "Suggest todos", "New subpage", "Move", "Outline note", "Open in default editor", "Export",
                "Share", "Mark sensitive",
            ],
            items.Select(b => b.TextContent).ToArray());
        Assert.All(items, b => Assert.Equal("button", b.GetAttribute("type")));
        Assert.Equal("menuitemcheckbox", cut.Find(".page-menu button.history").GetAttribute("role"));
        Assert.Equal("menuitemcheckbox", cut.Find(".page-menu button.pin").GetAttribute("role"));
        Assert.Equal("menuitemcheckbox", cut.Find(".page-menu button.focus").GetAttribute("role"));
        // Job 584: on an empty prose note Outline note is offered, unchecked.
        Assert.Equal("menuitemcheckbox", cut.Find(".page-menu button.outline-note").GetAttribute("role"));
        Assert.Equal("false", cut.Find(".page-menu button.outline-note").GetAttribute("aria-checked"));
        Assert.All(
            items.Where(b => b.ClassName is not ("history" or "pin" or "focus" or "outline-note")),
            b => Assert.Equal("menuitem", b.GetAttribute("role")));
    }

    // 134 AC-8: the toolbar also shows when the note can't be read, and Delete still works there.
    [Fact]
    public async Task Toolbar_UnreadableNote_StillShown()
    {
        Directory.CreateDirectory(data.Root);
        File.WriteAllBytes(Path.Combine(data.Root, "Big.md"), new byte[NoteStore.MaxEditBytes + 1]);
        _ = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await NoteOpener.OpenAsync(cut, "Big");

        cut.WaitForAssertion(() => Assert.Equal("Can't read Big.", cut.Find(".unreadable").TextContent), Wait);
        await OpenMenuAsync(cut);
        Assert.Equal(14, cut.FindAll(".page-menu button").Count);
    }

    // 134 AC-8: Rename swaps in a prefilled field; Enter or Save name renames and the editor shows the new name.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Rename_EnterOrSaveName_RenamesAndReopens(bool enter)
    {
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");

        await ChooseAsync(cut, "rename");
        cut.WaitForAssertion(() => Assert.Equal("Plan", cut.Find(".note-toolbar .rename-title").GetAttribute("value")), Wait);
        Assert.Equal("text", cut.Find(".rename-title").GetAttribute("type"));
        Assert.Empty(cut.FindAll(".page-menu"));
        Assert.True(cut.Find("button.page-menu-open").HasAttribute("disabled"));
        AssertFocused<Main>(cut, "renameField");
        await StaleClick.InputAsync(cut, ".rename-title", new ChangeEventArgs { Value = "Project" });
        if (enter)
        {
            await StaleClick.KeyDownAsync(cut, ".rename-title", new KeyboardEventArgs { Key = "Enter" });
        }
        else
        {
            await StaleClick.KeyDownAsync(cut, ".note-toolbar .rename-title", new KeyboardEventArgs { Key = "Enter" });
        }

        // 353: the matching title line is rewritten in the same action.
        cut.WaitForAssertion(() => Assert.Equal("# Project\n", File.ReadAllText(Path.Combine(data.Root, "Project.md"))), Wait);
        Assert.False(File.Exists(Path.Combine(data.Root, "Plan.md")));
        cut.WaitForAssertion(() => Assert.Equal("Project", cut.Find(".note-title").TextContent), Wait);
        cut.WaitForAssertion(() => Assert.Equal(2, js.Calls("ContextEditor.mount").Count), Wait);
        Assert.Empty(cut.FindAll(".rename-title"));
        cut.WaitForAssertion(() => Assert.DoesNotContain(
            cut.FindAll(".notes-region button.name"), b => b.TextContent == "Plan"), Wait);
    }

    // 228 AC-3: renaming a note with a link never shows "<name> has no linked notes." in the links panel; it ends
    // with the renamed note's rows.
    [Fact]
    public async Task Rename_NoteWithALink_LinksPanelNeverShowsTheEmptyLine()
    {
        data.WriteNote("Plan", "# Plan\n\nsee [[Other]]\n");
        data.WriteNote("Other", "x\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        cut.WaitForAssertion(() => Assert.Equal(["Other"], cut.FindAll(".links-panel .link-row .name").Select(n => n.TextContent).ToArray()), Wait);
        List<string> panels = [];
        cut.OnMarkupUpdated += (_, _) =>
        {
            string[] shown = cut.FindAll(".links-panel").Select(p => p.TextContent).ToArray();
            lock (panels)
            {
                panels.AddRange(shown);
            }
        };

        await ChooseAsync(cut, "rename");
        await StaleClick.InputAsync(cut, ".rename-title", new ChangeEventArgs { Value = "Project" });
        await StaleClick.KeyDownAsync(cut, ".rename-title", new KeyboardEventArgs { Key = "Enter" });

        cut.WaitForAssertion(() => Assert.Equal("Project", cut.Find(".note-title").TextContent), Wait);
        cut.WaitForAssertion(
            () =>
            {
                IElement links = cut.Find(".links-panel");
                Assert.DoesNotContain("Loading…", links.TextContent, StringComparison.Ordinal);
                Assert.Equal(["Other"], links.QuerySelectorAll(".link-row .name").Select(n => n.TextContent).ToArray());
            },
            Wait);
        lock (panels)
        {
            Assert.NotEmpty(panels);
            Assert.All(panels, t =>
            {
                Assert.DoesNotContain("Plan has no linked notes.", t, StringComparison.Ordinal);
                Assert.DoesNotContain("Project has no linked notes.", t, StringComparison.Ordinal);
            });
        }
    }

    // 134 AC-8: Esc or Cancel restores the toolbar and renames nothing.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Rename_EscOrCancel_RestoresToolbar(bool esc)
    {
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        await ChooseAsync(cut, "rename");
        await StaleClick.InputAsync(cut, ".rename-title", new ChangeEventArgs { Value = "Project" });

        if (esc)
        {
            await StaleClick.KeyDownAsync(cut, ".rename-title", new KeyboardEventArgs { Key = "Escape" });
        }
        else
        {
            await StaleClick.ClickAsync(cut, ".note-toolbar button.cancel-rename");
        }

        Assert.Empty(cut.FindAll(".rename-title"));
        Assert.Empty(cut.FindAll(".note-toolbar"));
        Assert.False(cut.Find("button.page-menu-open").HasAttribute("disabled"));
        Assert.True(File.Exists(Path.Combine(data.Root, "Plan.md")));
        Assert.False(File.Exists(Path.Combine(data.Root, "Project.md")));
    }

    // 134 AC-8: with unsaved changes the rename is refused in red and nothing is written.
    [Fact]
    public async Task Rename_DirtyEditor_RefusedNothingWritten()
    {
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName);
        js.EditUnsavable("# Plan\n\nUnsaved\n");

        await ChooseAsync(cut, "rename");

        Assert.Equal("Save Plan first.", cut.Find(".main-status").TextContent);
        Assert.True(cut.Find(".main-status").ClassList.Contains("red"));
        Assert.Empty(cut.FindAll(".rename-title"));
        Assert.Equal(before, FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName));
    }

    // 134 AC-8: an edit made while the name field is open is caught when saving the name.
    [Fact]
    public async Task Rename_EditedWhileRenaming_RefusedNothingWritten()
    {
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        await ChooseAsync(cut, "rename");
        await StaleClick.InputAsync(cut, ".rename-title", new ChangeEventArgs { Value = "Project" });
        js.EditUnsavable("# Plan\n\nUnsaved\n");

        await StaleClick.KeyDownAsync(cut, ".note-toolbar .rename-title", new KeyboardEventArgs { Key = "Enter" });

        Assert.Equal("Save Plan first.", cut.Find(".main-status").TextContent);
        Assert.Equal("Project", cut.Find(".rename-title").GetAttribute("value"));
        Assert.True(File.Exists(Path.Combine(data.Root, "Plan.md")));
        Assert.False(File.Exists(Path.Combine(data.Root, "Project.md")));
    }

    // 134 AC-8: a rename onto another note's name shows the red refusal and keeps both notes.
    [Fact]
    public async Task Rename_Exists_RedLine()
    {
        data.WriteNote("Plan", "# Plan\n");
        data.WriteNote("Other", "# Other\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        await ChooseAsync(cut, "rename");
        await StaleClick.InputAsync(cut, ".rename-title", new ChangeEventArgs { Value = "other" });

        await StaleClick.KeyDownAsync(cut, ".note-toolbar .rename-title", new KeyboardEventArgs { Key = "Enter" });

        Assert.Equal("Note other already exists.", cut.Find(".main-status").TextContent);
        Assert.True(cut.Find(".main-status").ClassList.Contains("red"));
        Assert.Equal("# Plan\n", File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
        Assert.Equal("# Other\n", File.ReadAllText(Path.Combine(data.Root, "Other.md")));
    }

    // 206 AC-9: with links to update Enter asks first, focus on Cancel; Rename renames, updates the links and reopens.
    [Fact]
    public async Task Rename_WithLinks_AsksThenRenamesAndUpdatesLinks()
    {
        data.WriteNote("Plan", "# Plan\n");
        data.WriteNote("Other", "see [[Plan]]\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        await ChooseAsync(cut, "rename");
        await StaleClick.InputAsync(cut, ".rename-title", new ChangeEventArgs { Value = "Project" });
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName);

        await StaleClick.KeyDownAsync(cut, ".note-toolbar .rename-title", new KeyboardEventArgs { Key = "Enter" });

        cut.WaitForElement("[role=dialog]", Wait);
        Assert.Equal("Rename Plan to Project? Links in 1 note will be updated.", cut.Find("[role=dialog] .question").TextContent);
        Assert.Equal("Rename", cut.Find("[role=dialog] button.confirm").TextContent);
        AssertFocused<ConfirmDialog>(cut, "cancelButton");
        Assert.Equal(before, FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName));

        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");

        cut.WaitForAssertion(() => Assert.Contains("Renamed to", cut.Find(".main-status").TextContent, StringComparison.Ordinal), Wait);
        Assert.Equal("Renamed to Project. Updated links in 1 note.", cut.Find(".main-status").TextContent);
        Assert.True(cut.Find(".main-status").ClassList.Contains("accent"));
        cut.WaitForAssertion(() => Assert.Equal("Project", cut.Find(".note-title").TextContent), Wait);
        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Empty(cut.FindAll(".rename-title"));
        Assert.Equal("see [[Project]]\n", File.ReadAllText(Path.Combine(data.Root, "Other.md")));
    }

    // Job 947 AC-2, AC-8: a note gains a link between the question and Confirm: nothing is renamed, the red status
    // line says why and a new question with the new count has the focus on Cancel; confirming it renames and updates
    // both links. With again, a second change before that Confirm asks once more.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rename_LinksChangedBeforeConfirm_AsksAgainThenRenames(bool again)
    {
        data.WriteNote("Plan", "# Plan\n");
        data.WriteNote("Other", "see [[Plan]]\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        await ChooseAsync(cut, "rename");
        await StaleClick.InputAsync(cut, ".rename-title", new ChangeEventArgs { Value = "Project" });
        await StaleClick.KeyDownAsync(cut, ".note-toolbar .rename-title", new KeyboardEventArgs { Key = "Enter" });
        cut.WaitForElement("[role=dialog]", Wait);
        AssertFocused<ConfirmDialog>(cut, "cancelButton");
        string firstCancel = ElementRefs.Id<ConfirmDialog, Main>(cut, "cancelButton");

        data.WriteNote("Third", "and [[Plan]]\n");
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName);
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");

        cut.WaitForAssertion(
            () => Assert.Equal(DesktopActions.LinksChangedText, cut.Find(".main-status").TextContent), Wait);
        cut.WaitForAssertion(
            () => Assert.Equal("Rename Plan to Project? Links in 2 notes will be updated.", cut.Find("[role=dialog] .question").TextContent),
            Wait);
        Assert.Equal("The links changed since the question. Nothing was renamed.", cut.Find(".main-status").TextContent);
        Assert.True(cut.Find(".main-status").ClassList.Contains("red"));
        string secondCancel = ElementRefs.Id<ConfirmDialog, Main>(cut, "cancelButton");
        Assert.NotEqual(firstCancel, secondCancel);
        AssertFocused<ConfirmDialog>(cut, "cancelButton");
        Assert.Equal(before, FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName));
        Assert.Equal("Project", cut.Find(".rename-title").GetAttribute("value"));
        Assert.Equal("Plan", cut.Find(".note-title").TextContent);

        int links = 2;
        if (again)
        {
            data.WriteNote("Fourth", "also [[Plan]]\n");
            await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");
            cut.WaitForAssertion(
                () => Assert.Equal("Rename Plan to Project? Links in 3 notes will be updated.", cut.Find("[role=dialog] .question").TextContent),
                Wait);
            Assert.Equal(DesktopActions.LinksChangedText, cut.Find(".main-status").TextContent);
            Assert.NotEqual(secondCancel, ElementRefs.Id<ConfirmDialog, Main>(cut, "cancelButton"));
            AssertFocused<ConfirmDialog>(cut, "cancelButton");
            Assert.True(File.Exists(Path.Combine(data.Root, "Plan.md")));
            links = 3;
        }

        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");

        cut.WaitForAssertion(() => Assert.Contains("Renamed to", cut.Find(".main-status").TextContent, StringComparison.Ordinal), Wait);
        Assert.Equal($"Renamed to Project. Updated links in {links} notes.", cut.Find(".main-status").TextContent);
        cut.WaitForAssertion(() => Assert.Equal("Project", cut.Find(".note-title").TextContent), Wait);
        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Equal("see [[Project]]\n", File.ReadAllText(Path.Combine(data.Root, "Other.md")));
        Assert.Equal("and [[Project]]\n", File.ReadAllText(Path.Combine(data.Root, "Third.md")));
        if (again)
        {
            Assert.Equal("also [[Project]]\n", File.ReadAllText(Path.Combine(data.Root, "Fourth.md")));
        }
    }

    // Job 947 AC-8: Cancel on a question asked again writes nothing and keeps the name field with its text.
    [Fact]
    public async Task Rename_LinksChanged_CancelReAsk_WritesNothing()
    {
        data.WriteNote("Plan", "# Plan\n");
        data.WriteNote("Other", "see [[Plan]]\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        await ChooseAsync(cut, "rename");
        await StaleClick.InputAsync(cut, ".rename-title", new ChangeEventArgs { Value = "Project" });
        await StaleClick.KeyDownAsync(cut, ".note-toolbar .rename-title", new KeyboardEventArgs { Key = "Enter" });
        cut.WaitForElement("[role=dialog]", Wait);
        data.WriteNote("Other", "no link\n");
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName);
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");
        cut.WaitForAssertion(
            () => Assert.Equal("Rename Plan to Project? Links in 0 notes will be updated.", cut.Find("[role=dialog] .question").TextContent),
            Wait);

        await StaleClick.ClickAsync(cut, "[role=dialog] button.cancel");

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[role=dialog]")), Wait);
        Assert.Equal("Project", cut.Find(".rename-title").GetAttribute("value"));
        Assert.Equal("Plan", cut.Find(".note-title").TextContent);
        Assert.Equal(before, FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName));
    }

    // 206 AC-9: Cancel or Esc in the question writes nothing and keeps the name field with its text.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Rename_WithLinks_CancelOrEsc_KeepsField(bool esc)
    {
        data.WriteNote("Plan", "# Plan\n");
        data.WriteNote("Other", "see [[Plan]]\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        await ChooseAsync(cut, "rename");
        await StaleClick.InputAsync(cut, ".rename-title", new ChangeEventArgs { Value = "Project" });
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName);
        await StaleClick.KeyDownAsync(cut, ".note-toolbar .rename-title", new KeyboardEventArgs { Key = "Enter" });
        cut.WaitForElement("[role=dialog]", Wait);

        if (esc)
        {
            await StaleClick.KeyDownAsync(cut, "[role=dialog]", new KeyboardEventArgs { Key = "Escape" });
        }
        else
        {
            await StaleClick.ClickAsync(cut, "[role=dialog] button.cancel");
        }

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[role=dialog]")), Wait);
        Assert.Equal("Project", cut.Find(".rename-title").GetAttribute("value"));
        Assert.Equal("Plan", cut.Find(".note-title").TextContent);
        Assert.Equal(before, FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName));
    }

    // 206 AC-9: links left after the rename show the Done text in red; the editor still opens the new name.
    [Fact]
    public async Task Rename_LinksLeft_RedLine_OpensNewName()
    {
        data.WriteNote("Plan", "# Plan\n");
        data.WriteNote("Work", "w\n");
        data.WriteFile(Path.Combine("Work", "A.md"), "[[Plan]]\n");
        data.WriteFile(Path.Combine("Work", ".history"), "in the way");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        await ChooseAsync(cut, "rename");
        await StaleClick.InputAsync(cut, ".rename-title", new ChangeEventArgs { Value = "Project" });
        await StaleClick.KeyDownAsync(cut, ".note-toolbar .rename-title", new KeyboardEventArgs { Key = "Enter" });
        cut.WaitForElement("[role=dialog]", Wait);

        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");

        cut.WaitForAssertion(() => Assert.Contains("Renamed to", cut.Find(".main-status").TextContent, StringComparison.Ordinal), Wait);
        Assert.Equal(
            "Renamed to Project, but links in 1 note couldn't be updated: Work/A.", cut.Find(".main-status").TextContent);
        Assert.True(cut.Find(".main-status").ClassList.Contains("red"));
        cut.WaitForAssertion(() => Assert.Equal("Project", cut.Find(".note-title").TextContent), Wait);
    }

    // 206 AC-9: a refused rename after the question shows red and keeps the name field.
    [Fact]
    public async Task Rename_LinksCantBeWritten_RedLine_KeepsField()
    {
        data.WriteNote("Plan", "# Plan\n");
        data.WriteNote("Other", "see [[Plan]]\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        await ChooseAsync(cut, "rename");
        await StaleClick.InputAsync(cut, ".rename-title", new ChangeEventArgs { Value = "Pro#ject" });
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName);
        await StaleClick.KeyDownAsync(cut, ".note-toolbar .rename-title", new KeyboardEventArgs { Key = "Enter" });
        cut.WaitForElement("[role=dialog]", Wait);

        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");

        cut.WaitForAssertion(() => Assert.Equal(
            "Links to Plan can't be written with the name Pro#ject. Nothing was renamed.",
            cut.Find(".main-status").TextContent), Wait);
        Assert.True(cut.Find(".main-status").ClassList.Contains("red"));
        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Equal("Pro#ject", cut.Find(".rename-title").GetAttribute("value"));
        Assert.Equal(before, FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName));
    }

    // 134 AC-8: Delete asks in ConfirmDialog; Cancel deletes nothing.
    [Fact]
    public async Task Delete_Cancel_DeletesNothing()
    {
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");

        await ChooseAsync(cut, "delete");

        Assert.Equal("Delete Plan? This can't be undone.", cut.Find("[role=dialog] .question").TextContent);
        Assert.Equal("Delete", cut.Find("[role=dialog] button.confirm").TextContent);
        await StaleClick.ClickAsync(cut, "[role=dialog] button.cancel");

        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.True(File.Exists(Path.Combine(data.Root, "Plan.md")));
        Assert.Equal("Plan", cut.Find(".note-title").TextContent);
    }

    // 134 AC-8, 216 AC-5: confirmed, the note is deleted and the main region shows the no-note placeholder.
    [Fact]
    public async Task Delete_Confirm_DeletesAndShowsThePlaceholder()
    {
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");

        await ChooseAsync(cut, "delete");
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");

        cut.WaitForAssertion(() => Assert.False(File.Exists(Path.Combine(data.Root, "Plan.md"))), Wait);
        cut.WaitForAssertion(() => Assert.DoesNotContain(
            cut.FindAll(".notes-region button.name"), b => b.TextContent == "Plan"), Wait);
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".current-region p.no-note")), Wait);
        Assert.Empty(cut.FindAll(".note-editor"));
        Assert.Empty(cut.FindAll(".note-toolbar"));
        Assert.Empty(cut.FindAll("[role=dialog]"));
    }

    // PR #7 review: when Delete can't capture what it would remove (here a kept version is larger than
    // NoteHistory.MaxVersionBytes), nothing is asked or deleted and the red line shows at once (1148
    // AC-5, AC-15).
    [Fact]
    public async Task Delete_CaptureFails_ShowsItAtOnceAndDeletesNothing()
    {
        data.WriteNote("Plan", "# Plan\n");
        string path = Path.Combine(data.Root, "Plan.md");
        string text = File.ReadAllText(path);
        NoteHistory history = new(new NoteStore(data.Root), () => data.UtcNow);
        string id = Assert.IsType<string>(history.Keep(path, "Old plan"u8.ToArray()));
        string version = Path.Combine(NoteHistory.FolderFor(path), NoteHistory.FileName(new NoteVersion(id, default, 0, null)));
        File.WriteAllBytes(version, new byte[NoteHistory.MaxVersionBytes + 1]);
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");

        await ChooseAsync(cut, "delete");

        cut.WaitForAssertion(() => Assert.Equal(DesktopActions.DeleteCaptureFailedText("Plan"), cut.Find(".main-status.red").TextContent), Wait);
        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Equal(text, File.ReadAllText(path));
        Assert.True(Directory.Exists(NoteHistory.FolderFor(path)));
        Assert.Equal(NoteHistory.MaxVersionBytes + 1, new FileInfo(version).Length);
        Assert.Contains(data.State!.Snapshot!.Notes, n => n.Name == "Plan");
        Assert.Equal("Plan", cut.Find(".note-title").TextContent);
    }

    // PR #7 review: a capture that fails with an exception other than an I/O one (here InvalidOperationException from
    // the capture seam) also captures nothing, so nothing is asked or deleted and the red line shows at once.
    [Fact]
    public async Task Delete_CaptureFailsWithNonIoException_ShowsItAtOnceAndDeletesNothing()
    {
        data.WriteNote("Plan", "# Plan\n");
        string path = Path.Combine(data.Root, "Plan.md");
        string text = File.ReadAllText(path);
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        bool thrown = false;
        data.State!.BeforeCaptureDelete = () =>
        {
            thrown = true;
            throw new InvalidOperationException("Not an I/O failure.");
        };

        await ChooseAsync(cut, "delete");

        cut.WaitForAssertion(() => Assert.Equal(DesktopActions.DeleteCaptureFailedText("Plan"), cut.Find(".main-status.red").TextContent), Wait);
        Assert.True(thrown);
        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Equal(text, File.ReadAllText(path));
        Assert.Contains(data.State.Snapshot!.Notes, n => n.Name == "Plan");
        Assert.Equal("Plan", cut.Find(".note-title").TextContent);
    }

    // PR #7 review: the confirmed Delete of a plain note also removes the sealed versions it kept as a former
    // sensitive note, when no sensitive note with that stem owns them.
    [Fact]
    public async Task Delete_PlainNote_RemovesFormerSealedVersions()
    {
        data.WriteNote("Plan", "# Plan\n");
        string folder = Path.Combine(data.Root, NoteHistory.FolderName, "Plan");
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, NoteHistory.FileName(new NoteVersion("20261029T080000000Z", default, 0, "Plan"))), [8]);
        File.WriteAllText(Path.Combine(folder, NoteHistory.FileName(new NoteVersion("20261029T070000000Z", default, 0, null))), "old\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");

        await ChooseAsync(cut, "delete");
        cut.WaitForAssertion(() => Assert.Equal("Delete Plan? This can't be undone.", cut.Find("[role=dialog] .question").TextContent), Wait);
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");

        cut.WaitForAssertion(() => Assert.Equal("Deleted Plan", cut.Find(".main-status").TextContent), Wait);
        Assert.False(File.Exists(Path.Combine(data.Root, "Plan.md")));
        Assert.False(Directory.Exists(Path.Combine(data.Root, NoteHistory.FolderName)));
    }

    // #366 AC-1, AC-2, AC-5: with pinned.json as a folder, renaming, moving or deleting the open pinned note is still
    // done, the pin follows the note in memory, and the status line is red and ends with the pinned-list sentence.
    [Theory]
    [InlineData("rename", "Renamed to Project. Pinned list not saved.", new[] { "Project" })]
    [InlineData("move", "Moved to C/Plan Pinned list not saved.", new[] { "C/Plan" })]
    [InlineData("delete", "Deleted Plan Pinned list not saved.", new string[0])]
    public async Task PinnedWriteFails_DoneWithRedPinnedLine(string action, string status, string[] pinned)
    {
        data.WriteNote("Plan", "# Plan\n");
        data.WriteNote("C", "# C\n");
        data.WritePinned("Plan");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        string file = Path.Combine(data.Root, PinnedNotesStore.FileName);
        File.Delete(file);
        Directory.CreateDirectory(file);

        await ChooseAsync(cut, action);
        if (action == "rename")
        {
            cut.WaitForAssertion(() => Assert.Equal("Plan", cut.Find(".note-toolbar .rename-title").GetAttribute("value")), Wait);
            await StaleClick.InputAsync(cut, ".rename-title", new ChangeEventArgs { Value = "Project" });
            await StaleClick.KeyDownAsync(cut, ".rename-title", new KeyboardEventArgs { Key = "Enter" });
        }
        else if (action == "move")
        {
            await StaleClick.InputAsync(cut, ".move-parent", new ChangeEventArgs { Value = "C" });
            await StaleClick.KeyDownAsync(cut, ".move-parent", new KeyboardEventArgs { Key = "Enter" });
        }
        else
        {
            cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[role=dialog] button.confirm")), Wait);
            await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");
        }

        cut.WaitForAssertion(() => Assert.Equal(status, cut.Find(".main-status").TextContent), Wait);
        Assert.True(cut.Find(".main-status").ClassList.Contains("red"));
        Assert.Equal(pinned, data.State!.Pinned);
        Assert.False(File.Exists(Path.Combine(data.Root, "Plan.md")));
    }

    // #602 AC-1, AC-6: when the note's Logseq-notation backup copy can't be removed (a folder holding a file in its
    // place), the delete is still done and the red status line adds the backup sentence.
    [Fact]
    public async Task Delete_BackupCopyLeft_ShowsRedBackupLine()
    {
        data.WriteNote("Plan", "# Plan\n");
        string stuck = Path.Combine(TodoNotationMigration.BackupPath(data.Root), "Plan.md");
        Directory.CreateDirectory(stuck);
        File.WriteAllText(Path.Combine(stuck, "inside.md"), "x\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");

        await ChooseAsync(cut, "delete");
        cut.WaitForAssertion(() => Assert.Equal("Delete Plan? This can't be undone.", cut.Find("[role=dialog] .question").TextContent), Wait);
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");

        cut.WaitForAssertion(() => Assert.Equal(
            "Deleted Plan. The old plain copy in .migrations/todo-logseq-backup/ couldn't be removed.",
            cut.Find(".main-status").TextContent), Wait);
        Assert.True(cut.Find(".main-status").ClassList.Contains("red"));
        Assert.False(File.Exists(Path.Combine(data.Root, "Plan.md")));
    }

    // #602 AC-1, AC-6: when the copy can't be removed, the seal is still done and the red line adds the sentence.
    [Fact]
    public async Task MarkSensitive_BackupCopyLeft_ShowsRedBackupLine()
    {
        data.Keys = FakeKeyStore.Ready();
        data.WriteNote("Plan", "# Plan\n");
        string stuck = Path.Combine(TodoNotationMigration.BackupPath(data.Root), "Plan.md");
        Directory.CreateDirectory(stuck);
        File.WriteAllText(Path.Combine(stuck, "inside.md"), "x\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");

        await ChooseAsync(cut, "mark-sensitive");
        cut.WaitForAssertion(() => Assert.StartsWith("Mark Plan sensitive?", cut.Find("[role=dialog] .question").TextContent), Wait);
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");

        cut.WaitForAssertion(() => Assert.Equal(
            "Marked Plan sensitive. The old plain copy in .migrations/todo-logseq-backup/ couldn't be removed.",
            cut.Find(".main-status").TextContent), Wait);
        Assert.True(cut.Find(".main-status").ClassList.Contains("red"));
        Assert.True(File.Exists(Path.Combine(data.Root, "Plan.ctxs")));
    }

    // 134 AC-8: Open in default editor launches the note's path; a failure shows the red text.
    [Fact]
    public async Task OpenInDefaultEditor_LaunchesOrShowsRedText()
    {
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");

        await ChooseAsync(cut, "open-external");
        Assert.Equal([Path.Combine(data.Root, "Plan.md")], data.Launcher.Launched);
        Assert.Equal(string.Empty, cut.Find(".main-status").TextContent);

        data.Launcher.Throws = new InvalidOperationException("boom");
        await ChooseAsync(cut, "open-external");

        Assert.Equal("Can't open Plan in another app.", cut.Find(".main-status").TextContent);
        Assert.True(cut.Find(".main-status").ClassList.Contains("red"));
    }

    // 137 AC-4, AC-5: the links panel sits under the open note; a name opens that note, a shared tag shows the
    // tag panel while the note stays open.
    [Fact]
    public async Task LinksPanel_UnderTheOpenNote_NameOpens_TagShowsTagPanel()
    {
        data.WriteNote("Plan", "#work [[Other]] [[Ghost]]\n");
        data.WriteNote("Other", "#work\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        Assert.Empty(cut.FindAll(".links-panel"));
        await Open(cut, js, "Plan");

        cut.WaitForAssertion(() => Assert.Equal(
            ["Ghost", "Other"],
            cut.FindAll(".links-panel .link-row .name").Select(n => n.TextContent).Order(StringComparer.Ordinal).ToArray()), Wait);
        IElement region = cut.Find(".note-area");
        Assert.True(region.Children.Index().Single(c => c.Item.ClassList.Contains("note-editor")).Index
            < region.Children.Index().Single(c => c.Item.ClassList.Contains("links-panel")).Index);
        Assert.Equal("Linked notes", cut.Find(".links-panel h2").TextContent);

        await StaleClick.ClickAsync(cut, ".links-panel .link-tags button");
        cut.WaitForAssertion(() => Assert.Equal(
            ["Other", "Plan"], cut.FindAll(".tag-panel .note-button").Select(b => b.TextContent).ToArray()), Wait);
        Assert.Equal("#work", cut.Find(".tag-panel h2 .accent").TextContent);
        Assert.Equal("Plan", cut.Find(".note-title").TextContent);
        Assert.Single(js.Calls("ContextEditor.mount"));

        await StaleClick.ClickAsync(cut, ".links-panel button.name");
        cut.WaitForAssertion(() => Assert.Equal("Other", cut.Find(".note-title").TextContent), Wait);
        Assert.Empty(cut.FindAll("[role=dialog]"));
        cut.WaitForAssertion(() => Assert.Equal(
            ["Plan"], cut.FindAll(".links-panel .link-row .name").Select(n => n.TextContent).ToArray()), Wait);
        Assert.Equal("linked from", cut.Find(".links-panel .link-kind").TextContent);
    }

    // 137 AC-5: with unsaved changes, a linked note's name asks to discard first.
    [Fact]
    public async Task LinksPanel_DirtyEditor_AsksBeforeOpening()
    {
        data.WriteNote("Plan", "[[Other]]\n");
        data.WriteNote("Other", "x\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".links-panel button.name")), Wait);
        js.EditUnsavable("[[Other]]\n\nUnsaved\n");

        await StaleClick.ClickAsync(cut, ".links-panel button.name");

        Assert.Equal("Discard changes to Plan?", cut.Find("[role=dialog] .question").TextContent);
        Assert.Equal("Plan", cut.Find(".note-title").TextContent);
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");
        cut.WaitForAssertion(() => Assert.Equal("Other", cut.Find(".note-title").TextContent), Wait);
    }

    // 137 AC-8: the panel follows the data, and after a rename it shows the links of the new name.
    [Fact]
    public async Task LinksPanel_FollowsRefreshAndRename()
    {
        data.WriteNote("Plan", "# Plan\n");
        data.WriteNote("Other", "#work\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        cut.WaitForAssertion(() => Assert.Equal("Plan has no linked notes.", cut.Find(".links-panel p[role=status]").TextContent), Wait);

        data.WriteNote("Third", "see [[Plan]] and [[Project]]\n");
        await data.State!.Refresh();
        cut.WaitForAssertion(() => Assert.Equal(
            ["Third"], cut.FindAll(".links-panel .link-row .name").Select(n => n.TextContent).ToArray()), Wait);

        await ChooseAsync(cut, "rename");
        await StaleClick.InputAsync(cut, ".rename-title", new ChangeEventArgs { Value = "Project" });
        await StaleClick.KeyDownAsync(cut, ".rename-title", new KeyboardEventArgs { Key = "Enter" });
        cut.WaitForElement("[role=dialog]", Wait);
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");

        cut.WaitForAssertion(() => Assert.Equal("Project", cut.Find(".note-title").TextContent), Wait);
        cut.WaitForAssertion(() => Assert.Equal(
            ["Third"], cut.FindAll(".links-panel .link-row .name").Select(n => n.TextContent).ToArray()), Wait);
        cut.WaitForAssertion(() => Assert.Equal(1, js.Calls("ContextEditor.mount").Count - 1), Wait);
        Assert.DoesNotContain("Plan has no linked notes.", cut.Find(".links-panel").TextContent);
    }

    // 137 AC-7: a sensitive note, open or after it locked, shows only the grey line and costs no extra Agree.
    [Fact]
    public async Task LinksPanel_SensitiveNote_GreyLine_NoExtraAgree()
    {
        data.Keys = FakeKeyStore.Ready();
        data.WriteSensitive("Secret", "#work [[Other]]\n");
        data.WriteNote("Other", "#work [[Secret]]\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await Open(cut, js, "Secret");
        await data.State!.Refresh();

        cut.WaitForAssertion(() => Assert.Equal("Sensitive notes have no links.", cut.Find(".links-panel p[role=status]").TextContent), Wait);
        Assert.True(cut.Find(".links-panel p[role=status]").ClassList.Contains("grey"));
        Assert.Empty(cut.FindAll(".links-panel .link-rows"));
        Assert.Equal(1, data.Keys.Agrees);
    }

    // 137 AC-7: a sensitive note that can't be unlocked shows the same line; nothing but the open asked for the key.
    [Fact]
    public async Task LinksPanel_LockedSensitiveNote_GreyLine()
    {
        data.Keys = FakeKeyStore.Ready();
        data.WriteSensitive("Secret", "#work\n");
        data.Keys.AgreeThrows = true;
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await NoteOpener.OpenAsync(cut, "Secret");

        cut.WaitForAssertion(() => Assert.Equal("Can't unlock Secret.", cut.Find(".unreadable").TextContent), Wait);
        Assert.Equal("Sensitive notes have no links.", cut.Find(".links-panel p[role=status]").TextContent);
        Assert.Equal(1, data.Keys.Agrees);
        Assert.Empty(js.Calls("ContextEditor.mount"));
    }

    // 137 AC-9: showing the tags view, a tag's notes and the links panel changes no user data.
    [Fact]
    public async Task TagsAndLinksPanels_ChangeNoUserData()
    {
        data.WriteNote("Plan", "#work [[Other]]\n");
        data.WriteNote("Other", "#work\n");
        data.AddTodo("Due #work", DesktopFixture.Today);
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        SortedDictionary<string, string> before = LayoutSnapshot.Take(cut, data.Root, TagIndex.FileName, RecentNotesStore.FileName);

        await Open(cut, js, "Plan");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".links-panel .link-row")), Wait);
        await RunPalette(cut, "/tags");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".tags-panel .tag-list button")), Wait);
        await StaleClick.ClickAsync(cut, ".tags-panel .tag-list button");
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".tag-panel .note-button").Count), Wait);
        await data.State!.Refresh();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".links-panel .link-row")), Wait);

        Assert.Equal("Plan", cut.Find(".note-title").TextContent);
        Assert.Equal(before, LayoutSnapshot.Take(cut, data.Root, TagIndex.FileName, RecentNotesStore.FileName));
    }

    // 138 AC-1: the Settings button and /settings show the settings at the top of the main region (140: right under
    // the capture box); Close hides them. 986: Teams calls sits between Outlook and Pasting.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Settings_ButtonOrPalette_ShowsAtTheTop_CloseHides(bool palette)
    {
        data.WriteNote("Plan", "# Plan\n");
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        Assert.Empty(cut.FindAll(".settings-panel"));
        Assert.Equal("Settings", cut.Find(".activity-strip button.settings-open").GetAttribute("aria-label"));

        if (palette)
        {
            await RunPalette(cut, "/settings");
        }
        else
        {
            await StaleClick.ClickAsync(cut, "button.settings-open");
        }

        // 695: the top bar left the main region, so the panel is its pane's first child (1144).
        IElement panel = cut.Find("main.current-region > .panes > .pane").Children[0];
        Assert.True(panel.ClassList.Contains("settings-panel"));
        Assert.Equal("Settings", panel.QuerySelector("h2")!.TextContent);
        Assert.Equal(["Appearance", "Exchange calendar", "Outlook", "Teams calls", "On this day", "Meeting notes", "Pasting", "Screenshots", "Command bar", "Key bindings", "Repository folders", "Azure DevOps", "AI", "Graphs", "Backup", "Habits", "Sensitive notes", "Context Pro", "Version"], panel.QuerySelectorAll("h3").Select(h => h.TextContent).ToArray());
        Assert.Empty(cut.FindAll(".palette"));

        await StaleClick.ClickAsync(cut, ".settings-panel button.close");

        Assert.Empty(cut.FindAll(".settings-panel"));
    }

    // 193 AC-1, AC-2, AC-3, AC-8: each page replaces the note area and the others; the x closes it.
    [Theory]
    [InlineData("triage-open", ".triage-panel")]
    [InlineData("people-open", ".people-panel")]
    [InlineData("tags-open", ".tags-panel")]
    [InlineData("todos-open", ".all-todos-panel")]
    [InlineData("settings-open", ".settings-panel")]
    public async Task Page_OpensInPlaceOfTheNoteArea_CloseShowsItAgain(string button, string page)
    {
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        Assert.False(cut.Find(".note-area").HasAttribute("hidden"));
        await Open(cut, js, "Plan");

        Assert.Single(cut.FindAll("button.page-menu-open"));
        await StaleClick.ClickAsync(cut, ".activity-strip button." + button);
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Find(page).TextContent, StringComparison.Ordinal), Wait);

        Assert.Empty(cut.FindAll("button.page-menu-open"));
        Assert.True(cut.Find(".note-area").HasAttribute("hidden"));
        Assert.Single(cut.FindAll(".page"));
        IElement close = cut.Find(".page > .panel-bar button.close");
        Assert.Equal("Close", close.GetAttribute("aria-label"));
        Assert.Equal("Close", close.GetAttribute("title"));
        Assert.Equal(string.Empty, close.TextContent);
        Assert.NotNull(close.QuerySelector("svg"));
        Assert.Equal("close", cut.Find(".page > .panel-bar").LastElementChild!.ClassName);
        Assert.Single(cut.FindAll(".page > .panel-bar button.close"));
        Assert.Single(cut.FindAll(".todos-region .todos"));

        await StaleClick.FireAsync(cut, () => cut.Find(".page > .panel-bar button.close"), e => e.ClickAsync(new MouseEventArgs()));

        Assert.Empty(cut.FindAll(".page"));
        Assert.False(cut.Find(".note-area").HasAttribute("hidden"));
        Assert.Equal("Plan", cut.Find(".note-title").TextContent);
        Assert.Single(cut.FindAll("button.page-menu-open"));
    }

    // 331 AC-5: a note todo's note button on the Todos page opens the note and closes the page.
    [Fact]
    public async Task TodosPage_NoteButton_OpensNoteClosesPage()
    {
        data.WriteNote("Plan", "# Plan\n- GLATER call Anna\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await StaleClick.ClickAsync(cut, "button.todos-open");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".all-todos-panel button.todo-note")), Wait);
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Find(".todos-region").TextContent, StringComparison.Ordinal), Wait);

        await StaleClick.ClickAsync(cut, ".all-todos-panel button.todo-note");

        cut.WaitForAssertion(() => Assert.Equal("Plan", cut.Find(".note-title").TextContent), Wait);
        Assert.Empty(cut.FindAll(".all-todos-panel"));
        Assert.False(cut.Find(".note-area").HasAttribute("hidden"));
    }

    // 331 AC-5: a tied todo's meeting button on the Todos page opens the appointment page in its place.
    [Fact]
    public async Task TodosPage_MeetingButton_OpensAppointmentPage()
    {
        data.WriteCalendar("meetings.ics", DesktopFixture.Calendar(MeetingCalendar.Sync()));
        MeetingCalendar.Store(data).Add("Bring budget", DesktopFixture.Today, null, null, MeetingCalendar.SyncLink());
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await StaleClick.ClickAsync(cut, "button.todos-open");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".all-todos-panel button.todo-meeting")), Wait);
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Find(".todos-region").TextContent, StringComparison.Ordinal), Wait);

        await StaleClick.ClickAsync(cut, ".all-todos-panel button.todo-meeting");

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".appointment-page")), Wait);
        Assert.Empty(cut.FindAll(".all-todos-panel"));
        Assert.Single(cut.FindAll(".page"));
    }

    // 200 AC-7: Triage has no … button; its choices and × stay on the page.
    [Fact]
    public async Task Page_Triage_NoMenuButton_ChoicesStay()
    {
        data.WriteNote("inbox", "# inbox\n- call Anna\n");
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        Assert.Single(cut.FindAll("button.page-menu-open"));

        await StaleClick.ClickAsync(cut, "button.triage-open");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".triage-panel .triage-item")), Wait);

        Assert.Empty(cut.FindAll("button.page-menu-open"));
        Assert.Equal(
            ["triage-note", "triage-todo", "triage-delegate", "triage-append", "triage-drop", "triage-later"],
            cut.FindAll(".triage-panel .triage-buttons > button").Select(b => b.ClassName ?? string.Empty).ToArray());
        Assert.Single(cut.FindAll(".triage-panel > .panel-bar button.close"));
    }

    // 193 AC-1, 216 AC-5: with no note open (the placeholder shown), the note area hides and returns.
    [Fact]
    public async Task Page_OverThePlaceholder_HidesAndRestoresIt()
    {
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await StaleClick.ClickAsync(cut, "button.tags-open");
        Assert.True(cut.Find(".note-area").HasAttribute("hidden"));
        await StaleClick.ClickAsync(cut, ".page > .panel-bar button.close");

        Assert.False(cut.Find(".note-area").HasAttribute("hidden"));
    }

    // 193 AC-2: opening a second page (button or palette) replaces the first.
    [Fact]
    public async Task Page_OpeningAnother_ReplacesTheFirst()
    {
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await StaleClick.ClickAsync(cut, "button.tags-open");
        await StaleClick.ClickAsync(cut, "button.triage-open");
        Assert.Single(cut.FindAll(".page"));
        Assert.Single(cut.FindAll(".triage-panel"));

        await RunPalette(cut, "/settings");
        Assert.Single(cut.FindAll(".page"));
        Assert.Single(cut.FindAll(".settings-panel"));

        await RunPalette(cut, "/tags");
        Assert.Single(cut.FindAll(".page"));
        Assert.Single(cut.FindAll(".tags-panel"));

        await RunPalette(cut, "/triage");
        Assert.Single(cut.FindAll(".page"));
        Assert.Single(cut.FindAll(".triage-panel"));
    }

    // 239 AC-7: People replaces Tags and Settings, and Tags replaces People; the note area stays hidden meanwhile.
    [Fact]
    public async Task Page_People_ReplacesTagsAndSettings_TagsReplacesPeople()
    {
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await StaleClick.ClickAsync(cut, "button.people-open");
        Assert.Single(cut.FindAll(".page"));
        Assert.Single(cut.FindAll("section.people-panel"));
        Assert.True(cut.Find("div.note-area").HasAttribute("hidden"));

        await StaleClick.ClickAsync(cut, "button.tags-open");
        Assert.Single(cut.FindAll(".page"));
        Assert.Single(cut.FindAll(".tags-panel"));
        Assert.Empty(cut.FindAll(".people-panel"));

        await StaleClick.ClickAsync(cut, "button.people-open");
        Assert.Single(cut.FindAll(".page"));
        Assert.Single(cut.FindAll(".people-panel"));
        Assert.Empty(cut.FindAll(".tags-panel"));

        await StaleClick.ClickAsync(cut, "button.settings-open");
        Assert.Single(cut.FindAll(".page"));
        Assert.Single(cut.FindAll(".settings-panel"));
        Assert.Empty(cut.FindAll(".people-panel"));

        await StaleClick.ClickAsync(cut, "button.people-open");
        Assert.Single(cut.FindAll(".page"));
        Assert.Single(cut.FindAll(".people-panel"));
        Assert.Empty(cut.FindAll(".settings-panel"));
        Assert.True(cut.Find("div.note-area").HasAttribute("hidden"));
    }

    // 239 AC-8: a row opens the person's page (breadcrumb and PersonPanel) and the People page goes away.
    [Fact]
    public async Task Page_People_RowOpensPersonPage()
    {
        data.WriteNote("people", "# people\n");
        data.WriteFile(Path.Combine("people", "Anna.md"), "# Anna\n");
        data.WriteNote("Plan", "# Plan\nmeet @[Anna]\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        int mounts = js.Calls("ContextEditor.mount").Count;

        await StaleClick.ClickAsync(cut, "button.people-open");
        // The panel re-renders once its attributes load, which gives each row a new handler, so find the row after.
        cut.WaitForState(() => cut.FindComponent<PeoplePanel>().Instance.Loaded, Wait);
        await StaleClick.FireAsync(cut, () => cut.FindAll(".people-panel button.person-open").Single(b => b.TextContent == "Anna"), e => e.ClickAsync(new MouseEventArgs()));

        cut.WaitForAssertion(() => Assert.Equal(mounts + 1, js.Calls("ContextEditor.mount").Count), Wait);
        cut.WaitForAssertion(() => Assert.True(cut.FindComponent<NoteEditor>().Instance.IsReady), Wait);
        cut.WaitForAssertion(() =>
        {
            Assert.DoesNotContain("Loading…", cut.Find(".links-panel").TextContent, StringComparison.Ordinal);
            Assert.NotNull(cut.Find(".person-panel"));
        }, Wait);
        Assert.Empty(cut.FindAll(".people-panel"));
        Assert.Empty(cut.FindAll(".page"));
        Assert.False(cut.Find("div.note-area").HasAttribute("hidden"));
        IElement nav = cut.Find("nav.breadcrumb");
        Assert.Equal("people", nav.QuerySelector("button.crumb")!.TextContent);
        Assert.Equal("Anna", nav.QuerySelector("[aria-current=page]")!.TextContent);
        Assert.Equal("Anna", cut.Find(".note-title").TextContent);
    }

    // 193 AC-4: opening and closing a page keeps unsaved text, writes nothing and asks nothing; another note still asks.
    [Fact]
    public async Task Page_DirtyEditor_SurvivesOpenAndClose_OtherNoteStillAsks()
    {
        data.WriteNote("Plan", "# Plan\n");
        data.WriteNote("Other", "# Other\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        js.EditUnsavable("# Plan\n\nUnsaved\n");
        data.WaitForRecentWrites();
        SortedDictionary<string, string> before = LayoutSnapshot.Take(cut, data.Root, "context.db");

        await StaleClick.ClickAsync(cut, "button.settings-open");
        await StaleClick.ClickAsync(cut, ".page > .panel-bar button.close");

        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Equal(before, LayoutSnapshot.Take(cut, data.Root, "context.db"));
        Assert.Single(cut.FindAll(".note-editor"));

        await StaleClick.ClickAsync(cut, "button.tags-open");
        await NoteOpener.OpenAsync(cut, "Other");
        Assert.Equal("Discard changes to Plan?", cut.Find("[role=dialog] .question").TextContent);
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");
        cut.WaitForAssertion(() =>
        {
            Assert.Equal("Other", cut.Find(".note-title").TextContent);
            Assert.Empty(cut.FindAll(".page"));
        }, Wait);
    }

    // 193 AC-5: Esc closes Triage.
    [Fact]
    public async Task Page_TriageEscape_ClosesIt()
    {
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await StaleClick.ClickAsync(cut, "button.triage-open");
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Find(".triage-panel").TextContent, StringComparison.Ordinal), Wait);

        await StaleClick.KeyDownAsync(cut, ".triage-panel", new KeyboardEventArgs { Key = "Escape" });

        Assert.Empty(cut.FindAll(".page"));
    }

    // 138 AC-1, 216 AC-2: opening a note or Today hides the settings.
    [Fact]
    public async Task Settings_OpeningANoteOrToday_HidesThem()
    {
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await StaleClick.ClickAsync(cut, "button.settings-open");
        Assert.Single(cut.FindAll(".settings-panel"));
        await Open(cut, js, "Plan");
        Assert.Empty(cut.FindAll(".settings-panel"));

        // The note that is already open hides them too.
        await StaleClick.ClickAsync(cut, "button.settings-open");
        Assert.Single(cut.FindAll(".settings-panel"));
        await NoteOpener.OpenAsync(cut, "Plan");
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".settings-panel")), Wait);

        await RunPalette(cut, "/settings");
        Assert.Single(cut.FindAll(".settings-panel"));
        await StaleClick.ClickAsync(cut, "button.today-open");
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".settings-panel")), Wait);
    }

    // 138 AC-1: opening the settings changes no file and sends no request, with or without a link stored.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Settings_Opening_ChangesNoFileAndSendsNoRequest(bool stored)
    {
        data.WriteNote("Plan", "# Plan\n");
        if (stored)
        {
            data.SaveLink(FakeHttpHandler.Link);
            data.WriteCache(DesktopFixture.Calendar(), new DateTime(2026, 10, 29, 7, 30, 0, DateTimeKind.Utc));
        }

        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        SortedDictionary<string, string> before = LayoutSnapshot.TakeUnderIndexGate(cut, data, syncFirst: true);
        int requests = data.Http.Requests;

        await StaleClick.ClickAsync(cut, "button.settings-open");
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Find(".settings-panel").TextContent, StringComparison.Ordinal), Wait);
        await StaleClick.ClickAsync(cut, ".settings-panel button.close");

        Assert.Equal(before, LayoutSnapshot.TakeUnderIndexGate(cut, data, syncFirst: false));
        Assert.Equal(requests, data.Http.Requests);
        Assert.Equal(0, data.Keys.Agrees);
    }


    // 139 AC-8 / AC-9: Export (button or palette) asks the OS where to save, suggesting <name>.md, and writes the
    // saved text there; a typed argument is never a path.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Export_ButtonOrPalette_WritesTheChosenFile(bool palette)
    {
        data.WriteNote("Plan", "# Plan\n\nText\n");
        string target = data.Outside("Copy.md");
        string typed = data.Outside("typed.md");
        data.Dialog.ExportPath = target;
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName);

        if (palette)
        {
            await RunPalette(cut, "/export " + typed);
        }
        else
        {
            await OpenMenuAsync(cut);
            IElement button = cut.Find(".page-menu button.export");
            Assert.Equal("Export", button.TextContent);
            Assert.Equal("button", button.GetAttribute("type"));
            await StaleClick.FireAsync(cut, () => cut.Find(".page-menu button.export"), e => e.ClickAsync(new MouseEventArgs()));
        }

        Assert.Equal(1, data.Dialog.ExportSaves);
        Assert.Equal("Plan.md", data.Dialog.SuggestedName);
        Assert.Equal("# Plan\n\nText\n", File.ReadAllText(target));
        Assert.False(File.Exists(typed));
        IElement status = cut.Find(".main-status");
        Assert.Equal($"Exported Plan to {target}", status.TextContent);
        Assert.Equal(status.TextContent, status.GetAttribute("title"));
        Assert.True(status.ClassList.Contains("accent"));
        Assert.Equal(before, FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName));
    }

    // 139 AC-8: a cancelled save dialog does nothing; a refusal shows the action's red text.
    [Fact]
    public async Task Export_CancelledThenExistingTarget_NothingThenRedText()
    {
        data.WriteNote("Plan", "text\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");

        await ChooseAsync(cut, "export");

        Assert.Equal(1, data.Dialog.ExportSaves);
        Assert.Equal(string.Empty, cut.Find(".main-status").TextContent);

        string target = data.Outside("Taken.md");
        File.WriteAllText(target, "theirs\n");
        data.Dialog.ExportPath = target;
        await ChooseAsync(cut, "export");

        Assert.Equal(2, data.Dialog.ExportSaves);
        Assert.Equal("That file already exists; choose a new name: " + target, cut.Find(".main-status").TextContent);
        Assert.True(cut.Find(".main-status").ClassList.Contains("red"));
        Assert.Equal("theirs\n", File.ReadAllText(target));
    }

    // 139 AC-8 / AC-9: with unsaved changes Export asks to save first and opens no dialog.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Export_DirtyEditor_SaveFirst_NoDialog(bool palette)
    {
        data.WriteNote("Plan", "text\n");
        data.Dialog.ExportPath = data.Outside("Copy.md");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        js.EditUnsavable("unsaved\n");

        if (palette)
        {
            await RunPalette(cut, "/export");
        }
        else
        {
            await ChooseAsync(cut, "export");
        }

        Assert.Equal("Save Plan first.", cut.Find(".main-status").TextContent);
        Assert.True(cut.Find(".main-status").ClassList.Contains("red"));
        Assert.Equal(0, data.Dialog.ExportSaves);
        Assert.False(File.Exists(data.Outside("Copy.md")));
    }

    // 139 AC-9: /export with no note open is a red line and opens no dialog.
    [Fact]
    public async Task PaletteExport_NoNoteOpen_RedLine()
    {
        data.WriteNote("Plan", "text\n");
        data.Dialog.ExportPath = data.Outside("Copy.md");
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await RunPalette(cut, "/export Plan " + data.Outside("Copy.md"));

        Assert.Equal("Open a note first.", cut.Find(".main-status").TextContent);
        Assert.True(cut.Find(".main-status").ClassList.Contains("red"));
        Assert.Equal(0, data.Dialog.ExportSaves);
        Assert.False(File.Exists(data.Outside("Copy.md")));
    }

    // 139 AC-9: /import does what the Import button does; the typed argument is ignored and never used as a path.
    [Fact]
    public async Task PaletteImport_ChoosesFilesInTheDialog_IgnoresTheArgument()
    {
        string typed = data.Outside("Typed.md");
        File.WriteAllText(typed, "typed\n");
        string chosen = data.Outside("Chosen.md");
        File.WriteAllText(chosen, "chosen\n");
        data.Dialog.ImportPaths = [chosen];
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await RunPalette(cut, "/import " + typed);

        Assert.Equal(1, data.Dialog.ImportOpens);
        Assert.Equal(["Chosen.md"], FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName).Keys);
        cut.WaitForAssertion(() => Assert.StartsWith(
            "Imported Chosen.", Assert.Single(cut.FindAll(".import-result p")).TextContent, StringComparison.Ordinal), Wait);
        // 240: importing opens nothing, so the sidebar of recently opened notes stays empty.
        Assert.Empty(cut.FindAll(".recent-notes"));
    }

    // 139 AC-9: /import with a cancelled dialog changes nothing; a replacing file asks in the same dialog as the button.
    [Fact]
    public async Task PaletteImport_CancelledThenReplacing_NothingThenAsks()
    {
        data.WriteNote("Plan", "old\n");
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await RunPalette(cut, "/import");

        Assert.Equal(1, data.Dialog.ImportOpens);
        Assert.Empty(cut.FindAll(".import-result p"));
        Assert.Equal("status", cut.Find(".import-result").GetAttribute("role"));

        string source = data.Outside("Plan.md");
        File.WriteAllText(source, "new\n");
        data.Dialog.ImportPaths = [source];
        await RunPalette(cut, "/import");

        cut.WaitForAssertion(() => Assert.Equal("Replace Plan?", cut.Find("[role=dialog] .question").TextContent), Wait);
        Assert.Equal("old\n", File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");

        Assert.Equal("new\n", File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
        cut.WaitForAssertion(() => Assert.StartsWith(
            "Replaced Plan.", Assert.Single(cut.FindAll(".import-result p")).TextContent, StringComparison.Ordinal), Wait);
    }

    // 385 AC-6: /import with a cancelled picker after an import clears the previous result line.
    [Fact]
    public async Task PaletteImport_CancelledAfterAnImport_ClearsTheLines()
    {
        string source = data.Outside("Chosen.md");
        File.WriteAllText(source, "chosen\n");
        data.Dialog.ImportPaths = [source];
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await RunPalette(cut, "/import");
        cut.WaitForAssertion(() => Assert.StartsWith(
            "Imported Chosen.", Assert.Single(cut.FindAll(".import-result p")).TextContent, StringComparison.Ordinal), Wait);
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName);
        data.Dialog.ImportPaths = [];

        await RunPalette(cut, "/import");

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".import-result p")), Wait);
        Assert.Equal(2, data.Dialog.ImportOpens);
        Assert.Equal("status", cut.Find(".import-result").GetAttribute("role"));
        Assert.Equal(before, FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName));
    }

    // 177 AC-6: one OnDrop stores the file, inserts its link once and shows the accent line.
    [Fact]
    public async Task Drop_AttachesInsertsAndShowsLine()
    {
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");

        await cut.InvokeAsync(() => js.Page().OnDrop(1, [new DroppedFile("shot.png", png.Length, png)]));

        cut.WaitForAssertion(() => Assert.Equal("Attached shot.png.", cut.Find(".main-status .line").TextContent), Wait);
        Assert.True(cut.Find(".main-status .line").ClassList.Contains("accent"));
        JSRuntimeInvocation insert = Assert.Single(js.Calls("ContextEditor.insertAttachment"));
        Assert.Equal(
            [".attachments/shot.png", "shot.png", true, "image/png", Convert.ToBase64String(png)],
            insert.Arguments.Skip(1));
        Assert.Equal(png, File.ReadAllBytes(Path.Combine(data.Root, ".attachments", "shot.png")));
        Assert.Equal("# Plan\n", File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
    }

    // 177 AC-6: a drop of more than 10 files shows one red line and inserts nothing.
    [Fact]
    public async Task Drop_OverTheLimit_RedLine()
    {
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");

        await cut.InvokeAsync(() => js.Page().OnDrop(11, []));

        cut.WaitForAssertion(() => Assert.Equal("Drop at most 10 files.", cut.Find(".main-status").TextContent.Trim()), Wait);
        Assert.True(cut.Find(".main-status").ClassList.Contains("red"));
        Assert.Empty(js.Calls("ContextEditor.insertAttachment"));
        Assert.False(Directory.Exists(Path.Combine(data.Root, ".attachments")));
    }

    // 1002 AC-3: dropping one .eml creates mail/<date> <subject>, opens it and shows the accent line.
    [Fact]
    public async Task DropEml_CreatesAndOpensMailNote()
    {
        byte[] mail = MailImportActionsTests.SampleMail();
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");

        await cut.InvokeAsync(() => js.Page().OnDrop(1, [new DroppedFile("a.eml", mail.Length, mail)]));

        cut.WaitForAssertion(() => Assert.Equal("2026-12-25 Hello", cut.Find(".note-title").TextContent), Wait);
        WaitForPanels(cut);
        cut.WaitForAssertion(() => Assert.Equal(DesktopActions.MailCreatedText, cut.Find(".main-status").TextContent.Trim()), Wait);
        Assert.True(cut.Find(".main-status").ClassList.Contains("accent"));
        Assert.Empty(js.Calls("ContextEditor.insertAttachment"));
        Assert.Equal("# Plan\n", File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
        Assert.True(File.Exists(Path.Combine(data.Root, "mail", "2026-12-25 Hello.md")));
    }

    // 1002 AC-9: with a sensitive note open, the drop opens its own plain note; the sensitive note is unchanged.
    [Fact]
    public async Task DropEml_SensitiveNoteOpen_OpensOwnNote()
    {
        byte[] mail = MailImportActionsTests.SampleMail();
        data.Keys = FakeKeyStore.Ready();
        data.WriteSensitive("Secret", "# Secret\n");
        string sealedPath = Path.Combine(data.Root, "Secret" + NoteStore.SensitiveExtension);
        byte[] sealedBytes = File.ReadAllBytes(sealedPath);
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Secret");
        int agrees = data.Keys.Agrees;

        await cut.InvokeAsync(() => js.Page().OnDrop(1, [new DroppedFile("a.eml", mail.Length, mail)]));

        cut.WaitForAssertion(() => Assert.Equal("2026-12-25 Hello", cut.Find(".note-title").TextContent), Wait);
        WaitForPanels(cut);
        Assert.Equal(sealedBytes, File.ReadAllBytes(sealedPath));
        Assert.Equal(agrees, data.Keys.Agrees);
        Assert.True(File.Exists(Path.Combine(data.Root, "mail", "2026-12-25 Hello.md")));
    }

    // 1002 AC-3: a mail over 10 MiB shows a grey line and opens nothing new.
    [Fact]
    public async Task DropEml_TooLarge_GreyLine()
    {
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");

        await cut.InvokeAsync(() => js.Page().OnDrop(1, [new DroppedFile("big.eml", NoteAttachments.MaxBytes + 1, null)]));

        cut.WaitForAssertion(() => Assert.Equal(DesktopActions.MailTooLargeText, cut.Find(".main-status").TextContent.Trim()), Wait);
        Assert.True(cut.Find(".main-status").ClassList.Contains("grey"));
        Assert.Equal("Plan", cut.Find(".note-title").TextContent);
        Assert.False(Directory.Exists(Path.Combine(data.Root, "mail")));
    }

    // 1002 AC-10: an .eml dropped with another file shows a grey line and changes nothing.
    [Fact]
    public async Task DropEml_WithOtherFile_GreyLineNothingChanged()
    {
        byte[] mail = MailImportActionsTests.SampleMail();
        byte[] pdf = System.Text.Encoding.ASCII.GetBytes("%PDF-1.7\n");
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName);
        string list = cut.Find(".notes-region").TextContent;

        await cut.InvokeAsync(() => js.Page().OnDrop(2,
            [new DroppedFile("a.eml", mail.Length, mail), new DroppedFile("b.pdf", pdf.Length, pdf)]));

        cut.WaitForAssertion(() => Assert.Equal(DesktopActions.MailOneFileText, cut.Find(".main-status").TextContent.Trim()), Wait);
        Assert.True(cut.Find(".main-status").ClassList.Contains("grey"));
        Assert.Equal("Plan", cut.Find(".note-title").TextContent);
        Assert.Empty(js.Calls("ContextEditor.insertAttachment"));
        Assert.Equal(list, cut.Find(".notes-region").TextContent);
        Assert.Equal(before, FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName));
    }

    // 1002 AC-10: a drop of several files with no .eml is still attached, one link each.
    [Fact]
    public async Task Drop_SeveralFilesNoEml_AttachesAll()
    {
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];
        byte[] pdf = System.Text.Encoding.ASCII.GetBytes("%PDF-1.7\n");
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");

        await cut.InvokeAsync(() => js.Page().OnDrop(2,
            [new DroppedFile("b.pdf", pdf.Length, pdf), new DroppedFile("c.png", png.Length, png)]));

        cut.WaitForAssertion(() => Assert.Equal(2, js.Calls("ContextEditor.insertAttachment").Count), Wait);
        Assert.Equal(["b.pdf", "c.png"],
            Directory.GetFiles(Path.Combine(data.Root, ".attachments")).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.False(Directory.Exists(Path.Combine(data.Root, "mail")));
    }

    // 177 AC-8: opening a note mounts it with its resolved images only.
    [Fact]
    public async Task Open_MountsResolvedImages()
    {
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];
        data.WriteNote("Plan", "# Plan\n\n![shot.png](.attachments/shot.png) ![x](.attachments/fake.png) ![y](other.png)\n");
        Directory.CreateDirectory(Path.Combine(data.Root, ".attachments"));
        File.WriteAllBytes(Path.Combine(data.Root, ".attachments", "shot.png"), png);
        File.WriteAllText(Path.Combine(data.Root, ".attachments", "fake.png"), "<html></html>");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await Open(cut, js, "Plan");

        InlineImage image = Assert.Single(js.MountedImages());
        Assert.Equal((".attachments/shot.png", "image/png", Convert.ToBase64String(png)), (image.Src, image.Mime, image.Base64));
    }

    // 177 AC-9: a click on a PDF link launches it; anything else shows the red text in the main status.
    [Fact]
    public async Task AttachmentClick_LaunchesPdf_OrRedLine()
    {
        data.WriteNote("Plan", "# Plan\n\n[plan.pdf](.attachments/plan.pdf)\n");
        Directory.CreateDirectory(Path.Combine(data.Root, ".attachments"));
        File.WriteAllText(Path.Combine(data.Root, ".attachments", "plan.pdf"), "%PDF-1.7\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");

        await cut.InvokeAsync(() => js.Page().OnAttachment(".attachments/plan.pdf"));
        cut.WaitForAssertion(() => Assert.Single(data.Launcher.Launched), Wait);
        Assert.Equal(Path.Combine(data.Root, ".attachments", "plan.pdf"), data.Launcher.Launched[0]);

        await cut.InvokeAsync(() => js.Page().OnAttachment(".attachments/missing.pdf"));
        cut.WaitForAssertion(() => Assert.Equal("Can't open missing.pdf.", cut.Find(".main-status").TextContent), Wait);
        Assert.True(cut.Find(".main-status").ClassList.Contains("red"));
        Assert.Single(data.Launcher.Launched);
    }

    // Job 384 AC-7 (page side): a dropped drawing is stored and inserted once as an image of its SVG.
    [Fact]
    public async Task Drop_Drawing_InsertsSvgImage()
    {
        byte[] drawing = System.Text.Encoding.UTF8.GetBytes(
            "{\"type\":\"excalidraw\",\"elements\":[{\"type\":\"ellipse\",\"x\":0,\"y\":0,\"width\":30,\"height\":20}]}");
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");

        await cut.InvokeAsync(() => js.Page().OnDrop(1, [new DroppedFile("sketch.excalidraw", drawing.Length, drawing)]));

        cut.WaitForAssertion(() => Assert.Equal("Attached sketch.excalidraw.", cut.Find(".main-status .line").TextContent), Wait);
        JSRuntimeInvocation insert = Assert.Single(js.Calls("ContextEditor.insertAttachment"));
        string svg = ExcalidrawSvg.Render(drawing)!;
        Assert.Equal(
            [".attachments/sketch.excalidraw", "sketch.excalidraw", true, "image/svg+xml",
                Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(svg))],
            insert.Arguments.Skip(1));
        Assert.Equal(drawing, File.ReadAllBytes(Path.Combine(data.Root, ".attachments", "sketch.excalidraw")));
    }

    // Job 384 AC-6/AC-8/AC-9 (page side): a note with a drawing mounts its SVG, and its Open in Excalidraw click
    // (OnAttachment) launches the drawing file.
    [Fact]
    public async Task Open_Drawing_MountsSvg_AndClickLaunches()
    {
        string json = "{\"type\":\"excalidraw\",\"elements\":[{\"type\":\"rectangle\",\"x\":0,\"y\":0,\"width\":10,\"height\":10}]}";
        data.WriteNote("Plan", "# Plan\n\n![d](.attachments/d.excalidraw)\n");
        data.WriteFile(Path.Combine(".attachments", "d.excalidraw"), json);
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");

        InlineImage image = Assert.Single(js.MountedImages());
        Assert.Equal((".attachments/d.excalidraw", "image/svg+xml"), (image.Src, image.Mime));
        Assert.Equal(ExcalidrawSvg.Render(System.Text.Encoding.UTF8.GetBytes(json)),
            System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(image.Base64)));

        await cut.InvokeAsync(() => js.Page().OnAttachment(".attachments/d.excalidraw"));
        cut.WaitForAssertion(() => Assert.Single(data.Launcher.Launched), Wait);
        Assert.Equal(Path.Combine(data.Root, ".attachments", "d.excalidraw"), data.Launcher.Launched[0]);
    }

    // 354 AC-8: a Cmd/Ctrl+clicked web link (OnWebLink) goes to OpenWebLink and opens through the URL launcher; a
    // refused one shows the red line in the main status and launches nothing.
    [Fact]
    public async Task WebLinkClick_OpensUrl_OrRedLine()
    {
        data.WriteNote("Plan", "# Plan\n\n[Site](https://example.com/a)\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");

        await cut.InvokeAsync(() => js.Page().OnWebLink("https://example.com/a"));
        cut.WaitForAssertion(() => Assert.Single(data.UrlLauncher.Opened), Wait);
        Assert.Equal(new Uri("https://example.com/a"), data.UrlLauncher.Opened[0]);

        await cut.InvokeAsync(() => js.Page().OnWebLink("javascript:alert(1)"));
        cut.WaitForAssertion(() => Assert.Equal("Can't open this link.", cut.Find(".main-status").TextContent), Wait);
        Assert.True(cut.Find(".main-status").ClassList.Contains("red"));
        Assert.Single(data.UrlLauncher.Opened);
        Assert.Empty(data.Launcher.Launched);
    }

    // 152: writes Meetings with the subpage Meetings/Meeting 1 (and Plan, Archive at the top level).
    private void WriteMeetings()
    {
        data.WriteNote("Meetings", "# Meetings\n");
        data.WriteFile(Path.Combine("Meetings", "Meeting 1.md"), "# Meeting 1\n");
        data.WriteNote("Archive", "# Archive\n");
    }

    // Waits until the element held in the ElementReference field of TComponent was given the focus (the id comes from
    // the field, not the markup, which a later render leaves without it; job 491).
    private void AssertFocused<TComponent>(IRenderedComponent<Main> cut, string field)
        where TComponent : IComponent
    {
        string id = ElementRefs.Id<TComponent, Main>(cut, field);
        cut.WaitForAssertion(
            () => Assert.Contains(
                data.JsCalls().Where(i => i.Identifier == "Blazor._internal.domWrapper.focus"),
                i => i.Arguments[0] is ElementReference r && r.Id == id),
            Wait);
    }

    // How often the element held in TComponent's ElementReference field was given the focus so far.
    private int FocusCount<TComponent>(IRenderedComponent<Main> cut, string field)
        where TComponent : IComponent
    {
        string id = ElementRefs.Id<TComponent, Main>(cut, field);
        return data.JsCalls().Count(i => i.Identifier == "Blazor._internal.domWrapper.focus"
            && i.Arguments[0] is ElementReference r && r.Id == id);
    }

    // 617 AC-9: Move to the parent the note already has is Done (Unchanged): the field closes and the focus goes back to
    // the More actions button.
    [Fact]
    public async Task Move_Unchanged_FocusesMenuButton()
    {
        WriteMeetings();
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Meetings/Meeting 1");
        await ChooseAsync(cut, "move");
        AssertFocused<Main>(cut, "moveField");

        await StaleClick.KeyDownAsync(cut, ".note-toolbar .move-parent", new KeyboardEventArgs { Key = "Enter" });

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".move-parent")), Wait);
        Assert.True(File.Exists(Path.Combine(data.Root, "Meetings", "Meeting 1.md")));
        AssertFocused<PageMenu>(cut, "menuButton");
    }

    // 617 AC-8: a NoteChangedException from the store's re-check shows NoteChangedText as a red line; the field stays.
    [Fact]
    public async Task NewSubpage_NoteChanged_RedLineKeepsField()
    {
        WriteMeetings();
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Meetings");
        data.Notes!.BeforeChildWrite = () => throw new NoteChangedException("Meetings");
        await ChooseAsync(cut, "new-subpage");
        await StaleClick.InputAsync(cut, ".subpage-title", new ChangeEventArgs { Value = "Meeting 2" });

        await StaleClick.KeyDownAsync(cut, ".note-toolbar .subpage-title", new KeyboardEventArgs { Key = "Enter" });

        cut.WaitForAssertion(() => Assert.Equal(DesktopActions.NoteChangedText("Meetings"), cut.Find(".main-status").TextContent), Wait);
        Assert.True(cut.Find(".main-status").ClassList.Contains("red"));
        Assert.Equal("Meeting 2", cut.Find(".subpage-title").GetAttribute("value"));
        Assert.False(File.Exists(Path.Combine(data.Root, "Meetings", "Meeting 2.md")));
    }

    // 152 AC-14: a subpage shows the breadcrumb above the toolbar; a top-level note shows none.
    [Fact]
    public async Task Breadcrumb_ChildOnly_AncestorsAsButtons_CurrentAsText()
    {
        WriteMeetings();
        data.WriteFile(Path.Combine("Meetings", "Meeting 1", "Notes.md"), "# Notes\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Meetings");
        Assert.Empty(cut.FindAll("nav.breadcrumb"));

        await Open(cut, js, "Meetings/Meeting 1/Notes");

        cut.WaitForAssertion(() => Assert.Equal("Notes", cut.Find(".note-title").TextContent), Wait);
        IElement nav = cut.Find("nav[aria-label=Breadcrumb]");
        IReadOnlyList<IElement> crumbs = nav.QuerySelectorAll("button.crumb").ToList();
        Assert.Equal(["Meetings", "Meeting 1"], crumbs.Select(c => c.TextContent).ToArray());
        Assert.Equal(["Meetings", "Meetings/Meeting 1"], crumbs.Select(c => c.GetAttribute("title") ?? string.Empty).ToArray());
        Assert.All(crumbs, c => Assert.Equal("button", c.GetAttribute("type")));
        IElement current = nav.QuerySelector("[aria-current=page]")!;
        Assert.Equal("Notes", current.TextContent);
        Assert.Equal("SPAN", current.TagName);
        // Both found in one dispatcher call: a render in between would give the same markup new DOM nodes.
        await cut.InvokeAsync(() => Assert.Same(
            cut.FindAll("nav[aria-label=Breadcrumb]")[0], cut.FindAll(".note-area")[0].FirstElementChild));
        Assert.Empty(cut.FindAll(".note-toolbar"));

        await StaleClick.ClickAsync(cut, "nav.breadcrumb button.crumb[title='Meetings/Meeting 1']");

        cut.WaitForAssertion(() => Assert.Equal("Meeting 1", cut.Find(".note-title").TextContent), Wait);
    }

    // 235 AC-6: an open subpage's title shows only its own name, with the full name as its tooltip, under the
    // breadcrumb of its ancestors; a crumb opens the ancestor, whose title shows its own name.
    [Fact]
    public async Task Breadcrumb_Subpage_TitleShowsPageName_TooltipFullName()
    {
        WriteMeetings();
        data.WriteFile(Path.Combine("Meetings", "Meeting 1", "Notes.md"), "# Notes\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await Open(cut, js, "Meetings/Meeting 1/Notes");

        cut.WaitForAssertion(() => Assert.Equal("Notes", cut.Find(".note-title").TextContent), Wait);
        Assert.Equal("Meetings/Meeting 1/Notes", cut.Find(".note-title").GetAttribute("title"));
        IElement nav = cut.Find("nav.breadcrumb");
        Assert.Equal(["Meetings", "Meeting 1"], nav.QuerySelectorAll("button.crumb").Select(c => c.TextContent).ToArray());
        Assert.Equal("Notes", nav.QuerySelector("[aria-current=page]")!.TextContent);

        await StaleClick.ClickAsync(cut, "nav.breadcrumb button.crumb[title='Meetings/Meeting 1']");

        cut.WaitForAssertion(() => Assert.Equal("Meeting 1", cut.Find(".note-title").TextContent), Wait);
        Assert.Equal("Meetings/Meeting 1", cut.Find(".note-title").GetAttribute("title"));
    }

    // 152 AC-14: an ancestor crumb opens through RequestOpen, so a dirty editor asks first.
    [Fact]
    public async Task Breadcrumb_DirtyEditor_AsksFirst()
    {
        WriteMeetings();
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Meetings/Meeting 1");
        js.EditUnsavable("# Meeting 1\n\nUnsaved\n");

        await StaleClick.ClickAsync(cut, "nav.breadcrumb button.crumb");

        Assert.Equal("Discard changes to Meetings/Meeting 1?", cut.Find("[role=dialog] .question").TextContent);
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");
        cut.WaitForAssertion(() => Assert.Equal("Meetings", cut.Find(".note-title").TextContent), Wait);
    }

    // 238: Projects with two children (written out of order and case) and a grandchild below Beta.
    private void WriteProjects()
    {
        data.WriteNote("Projects", "# Projects\n");
        data.WriteFile(Path.Combine("Projects", "Beta.md"), "# Beta\n");
        data.WriteFile(Path.Combine("Projects", "alpha.md"), "# alpha\n");
        data.WriteFile(Path.Combine("Projects", "Beta", "Gamma.md"), "# Gamma\n");
    }

    // 238 AC-1, AC-2, AC-6: the direct children in order, with the full name as tooltip, a count for a child with
    // subpages, and plain buttons that Tab reaches.
    [Fact]
    public async Task Subpages_ListsDirectChildren_InOrder_WithCounts()
    {
        WriteProjects();
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await Open(cut, js, "Projects");

        IElement nav = cut.Find("nav.subpages[aria-label=Subpages]");
        Assert.Equal("Subpages", nav.QuerySelector("h2")!.TextContent);
        IReadOnlyList<IElement> links = nav.QuerySelectorAll("button.subpage-link").ToList();
        Assert.Equal(["alpha", "Beta"], links.Select(l => l.TextContent).ToArray());
        Assert.Equal(["Projects/alpha", "Projects/Beta"], links.Select(l => l.GetAttribute("title") ?? string.Empty).ToArray());
        Assert.DoesNotContain("Gamma", nav.TextContent, StringComparison.Ordinal);
        Assert.All(links, l =>
        {
            Assert.Equal("button", l.GetAttribute("type"));
            Assert.False(l.HasAttribute("tabindex"));
            Assert.False(l.HasAttribute("disabled"));
            Assert.True(l.ClassList.Contains("cut"));
        });
        IReadOnlyList<IElement> rows = nav.QuerySelectorAll("li").ToList();
        Assert.Empty(rows[0].QuerySelectorAll("span.subpage-count"));
        Assert.Equal("1 subpage", rows[1].QuerySelector("span.subpage-count")!.TextContent);

        // The list sits right after the editor, before the links panel.
        IElement area = cut.Find(".note-area");
        IElement[] children = area.Children.ToArray();
        int at = Array.FindIndex(children, c => c.ClassList.Contains("subpages"));
        Assert.True(at > 0);
        Assert.True(Array.FindIndex(children, c => c.ClassList.Contains("links-panel")) > at);
    }

    // 238 AC-2: a child with two children reads "2 subpages".
    [Fact]
    public async Task Subpages_ChildWithTwoChildren_ReadsPlural()
    {
        WriteProjects();
        data.WriteFile(Path.Combine("Projects", "Beta", "Delta.md"), "# Delta\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await Open(cut, js, "Projects");

        IElement row = cut.FindAll("nav.subpages li").Single(li => li.QuerySelector("button.subpage-link")!.TextContent == "Beta");
        Assert.Equal("2 subpages", row.QuerySelector("span.subpage-count")!.TextContent);
    }

    // 238 AC-3: a leaf note and the No note open placeholder show no subpages list.
    [Fact]
    public async Task Subpages_LeafNoteAndPlaceholder_ShowNone()
    {
        WriteProjects();
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        Assert.Single(cut.FindAll("p.no-note"));
        Assert.Empty(cut.FindAll("nav.subpages"));

        await Open(cut, js, "Plan");
        Assert.Empty(cut.FindAll("nav.subpages"));

        await Open(cut, js, "Projects/alpha");
        Assert.Empty(cut.FindAll("nav.subpages"));
    }

    // 238 AC-3: a sensitive note shows no subpages list.
    [Fact]
    public async Task Subpages_SensitiveNote_ShowsNone()
    {
        data.Keys = FakeKeyStore.Ready();
        data.WriteSensitive("Secret", "# Secret\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await Open(cut, js, "Secret");

        Assert.Equal("Secret", cut.Find(".note-title").TextContent);
        Assert.Empty(cut.FindAll("nav.subpages"));
    }

    // 238 AC-3: today's daily note without children shows no subpages list.
    [Fact]
    public async Task Subpages_DailyNoteWithoutChildren_ShowsNone()
    {
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await TodayAndOpen(cut, js);

        Assert.Empty(cut.FindAll("nav.subpages"));
    }

    // 697 AC-4: today's daily note, opened through Main, shows the fixture's today as the subtitle after the bar.
    [Fact]
    public async Task DailyNote_ShowsTheDayAsSubtitle()
    {
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await TodayAndOpen(cut, js);

        IElement subtitle = Assert.Single(cut.FindAll("p.page-subtitle"));
        Assert.Equal(MonthGrid.DayLabel(DesktopFixture.Today), subtitle.TextContent);
        Assert.Equal("editor-bar", subtitle.PreviousElementSibling!.ClassName);
        Assert.Equal("note-editor", subtitle.ParentElement!.ClassName);
    }

    // 238 AC-4: a subpage link opens the child; its title and the breadcrumb's last item show its own name.
    [Fact]
    public async Task Subpages_Click_OpensChild()
    {
        WriteProjects();
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Projects");

        await StaleClick.ClickAsync(cut, "nav.subpages button.subpage-link[title='Projects/Beta']");

        cut.WaitForAssertion(() => Assert.Equal("Beta", cut.Find(".note-title").TextContent), Wait);
        Assert.Equal("Projects/Beta", cut.Find(".note-title").GetAttribute("title"));
        Assert.Equal("Beta", cut.Find("nav.breadcrumb [aria-current=page]").TextContent);
        cut.WaitForAssertion(() => Assert.Equal(["Gamma"], cut.FindAll("nav.subpages button.subpage-link").Select(b => b.TextContent).ToArray()), Wait);
    }

    // 238 AC-5: with unsavable changes a subpage link asks first, naming the parent, and opens the child on confirm.
    [Fact]
    public async Task Subpages_DirtyEditor_AsksFirst()
    {
        WriteProjects();
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Projects");
        js.EditUnsavable("# Projects\n\nUnsaved\n");

        await StaleClick.ClickAsync(cut, "nav.subpages button.subpage-link[title='Projects/alpha']");

        Assert.Equal("Discard changes to Projects?", cut.Find("[role=dialog] .question").TextContent);
        Assert.Equal("Projects", cut.Find(".note-title").TextContent);
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");
        cut.WaitForAssertion(() => Assert.Equal("alpha", cut.Find(".note-title").TextContent), Wait);
        Assert.Equal("alpha", cut.Find("nav.breadcrumb [aria-current=page]").TextContent);
    }

    // 238 AC-7: the list follows a new file on disk, a rename and the deletion of the last child.
    [Fact]
    public async Task Subpages_FollowRefresh_NewRenameDelete()
    {
        data.WriteNote("Projects", "# Projects\n");
        data.WriteFile(Path.Combine("Projects", "Beta.md"), "# Beta\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Projects");
        Assert.Equal(["Beta"], cut.FindAll("nav.subpages button.subpage-link").Select(b => b.TextContent).ToArray());

        data.WriteFile(Path.Combine("Projects", "Alpha.md"), "# Alpha\n");
        await data.State!.Refresh();
        cut.WaitForAssertion(() => Assert.Equal(["Alpha", "Beta"], cut.FindAll("nav.subpages button.subpage-link").Select(b => b.TextContent).ToArray()), Wait);

        ActionResult renamed = await data.Actions!.RenameNote("Projects/Beta", "Delta", new Confirmation());
        Assert.Equal(ActionKind.Done, renamed.Kind);
        await data.State.Refresh();
        cut.WaitForAssertion(() => Assert.Equal(["Alpha", "Delta"], cut.FindAll("nav.subpages button.subpage-link").Select(b => b.TextContent).ToArray()), Wait);
        Assert.Equal("Projects/Delta", cut.FindAll("nav.subpages button.subpage-link")[1].GetAttribute("title"));

        Assert.Equal(ActionKind.Done, (await data.Actions.DeleteNote("Projects/Alpha", new Confirmation())).Kind);
        Assert.Equal(ActionKind.Done, (await data.Actions.DeleteNote("Projects/Delta", new Confirmation())).Kind);
        await data.State.Refresh();
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("nav.subpages")), Wait);
        Assert.Equal("Projects", cut.Find(".note-title").TextContent);
    }

    // 338: people, a person page with a child of its own, and that child with a child.
    private void WritePeopleTree()
    {
        data.WriteNote("people", "# people\n");
        data.WriteFile(Path.Combine("people", "Anna.md"), "# Anna\n");
        data.WriteFile(Path.Combine("people", "Anna", "Notes.md"), "# Notes\n");
        data.WriteFile(Path.Combine("people", "Anna", "Notes", "Deep.md"), "# Deep\n");
        data.WriteNote("Plan", "# Plan\n");
    }

    // 338: opens a note through /open and waits until its title, links and (on a person page) person panel are in.
    private static async Task OpenAndSettle(IRenderedComponent<Main> cut, EditorJs js, string name)
    {
        await Open(cut, js, name);
        cut.WaitForAssertion(() =>
        {
            Assert.Equal(name, cut.Find("h2.note-title").GetAttribute("title"));
            Assert.All(cut.FindAll(".person-panel"), p => Assert.DoesNotContain("Loading…", p.TextContent, StringComparison.Ordinal));
        }, Wait);
    }

    // 338 AC-7: a person page with a child shows no Subpages section; people and people/Anna/Notes still do.
    [Fact]
    public async Task Subpages_PersonPage_None_PeopleAndDeeperKeepThem()
    {
        WritePeopleTree();
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await OpenAndSettle(cut, js, "people/Anna");
        Assert.Empty(cut.FindAll("nav.subpages"));

        await OpenAndSettle(cut, js, "people");
        Assert.Equal(["Anna"], cut.FindAll("nav.subpages button.subpage-link").Select(b => b.TextContent).ToArray());

        await OpenAndSettle(cut, js, "people/Anna/Notes");
        Assert.Equal(["Deep"], cut.FindAll("nav.subpages button.subpage-link").Select(b => b.TextContent).ToArray());
    }

    // 338 AC-8: a person page's More actions have no New subpage and no Move; people and plain notes keep both.
    [Fact]
    public async Task Menu_PersonPage_NoNewSubpageNoMove_OthersKeepThem()
    {
        WritePeopleTree();
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        // Job 584: every page here has only its title, so each offers Outline note.
        await OpenAndSettle(cut, js, "people/Anna");
        Assert.Equal(
            ["rename", "delete", "history", "clean-escapes", "pin", "focus", "summarize", "suggest-todos", "outline-note", "open-external", "export", "share", "mark-sensitive"],
            await MenuIdsAsync(cut));

        string[] full =
        [
            "rename", "delete", "history", "clean-escapes", "pin", "focus", "summarize", "suggest-todos", "new-subpage", "move", "outline-note", "open-external", "export", "share",
            "mark-sensitive",
        ];
        await OpenAndSettle(cut, js, "people");
        Assert.Equal(full, await MenuIdsAsync(cut));

        await OpenAndSettle(cut, js, "people/Anna/Notes");
        Assert.Equal(full, await MenuIdsAsync(cut));

        await OpenAndSettle(cut, js, "Plan");
        Assert.Equal(full, await MenuIdsAsync(cut));
    }

    // 238 AC-8: a bidi control in a child's title shows as U+FFFD in the link text; the tooltip is OneLine of the name.
    [Fact]
    public async Task Subpages_BidiControlInTitle_Replaced()
    {
        data.WriteNote("Projects", "# Projects\n");
        data.WriteFile(Path.Combine("Projects", "ab‮cd.md"), "# x\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await Open(cut, js, "Projects");

        IElement link = cut.Find("nav.subpages button.subpage-link");
        Assert.Equal("ab�cd", link.TextContent);
        Assert.Equal(DesktopText.OneLine("Projects/ab‮cd"), link.GetAttribute("title"));
    }

    // 238 AC-9: the subpages rules use only theme variables, no literal colour.
    [Fact]
    public void AppCss_SubpagesRules_UseOnlyVariables()
    {
        string css = File.ReadAllText(Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "wwwroot", "app.css"));

        List<string> blocks = [];
        for (int at = css.IndexOf("\n.subpages", StringComparison.Ordinal); at >= 0; at = css.IndexOf("\n.subpages", at + 1, StringComparison.Ordinal))
        {
            blocks.Add(css[at..css.IndexOf('}', at)]);
        }

        Assert.True(blocks.Count >= 3);
        Assert.Contains(blocks, b => b.Contains(".subpage-link {", StringComparison.Ordinal) && b.Contains("color: var(--accent-strong);", StringComparison.Ordinal));
        Assert.Contains(blocks, b => b.Contains(".subpage-count {", StringComparison.Ordinal) && b.Contains("color: var(--grey);", StringComparison.Ordinal));
        Assert.Contains(blocks, b => b.Contains(":hover", StringComparison.Ordinal) && b.Contains("text-decoration: underline;", StringComparison.Ordinal));
        Assert.All(blocks, b => Assert.DoesNotMatch(@"#[0-9a-fA-F]{3,8}\b|\b(rgb|rgba|hsl|hsla)\(", b));
    }

    // 152 AC-15: New subpage swaps in the title field; Enter or Create subpage creates and opens it.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NewSubpage_EnterOrButton_CreatesAndOpens(bool enter)
    {
        WriteMeetings();
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Meetings");

        await ChooseAsync(cut, "new-subpage");
        IElement field = cut.Find(".note-toolbar input.subpage-title");
        AssertFocused<Main>(cut, "subpageField");
        Assert.True(cut.Find("button.page-menu-open").HasAttribute("disabled"));
        Assert.Equal("Subpage title", field.GetAttribute("aria-label"));
        Assert.Equal("Subpage title", field.GetAttribute("placeholder"));
        Assert.Equal(string.Empty, field.GetAttribute("value"));
        Assert.Equal(["Cancel"], cut.FindAll(".note-toolbar button").Select(b => b.TextContent).ToArray());
        await StaleClick.FireAsync(cut, () => cut.Find(".note-toolbar input.subpage-title"), e => e.InputAsync(new ChangeEventArgs { Value = "Meeting 2" }));
        if (enter)
        {
            await StaleClick.KeyDownAsync(cut, ".subpage-title", new KeyboardEventArgs { Key = "Enter" });
        }
        else
        {
            await StaleClick.KeyDownAsync(cut, ".note-toolbar .subpage-title", new KeyboardEventArgs { Key = "Enter" });
        }

        Assert.Equal("# Meeting 2\n", File.ReadAllText(Path.Combine(data.Root, "Meetings", "Meeting 2.md")));
        cut.WaitForAssertion(() => Assert.Equal("Meeting 2", cut.Find(".note-title").TextContent), Wait);
        Assert.Equal("Created Meetings/Meeting 2", cut.Find(".main-status").TextContent);
        Assert.True(cut.Find(".main-status").ClassList.Contains("accent"));
        Assert.Empty(cut.FindAll(".subpage-title"));
        // 617 AC-9: the focus goes back to the More actions button.
        AssertFocused<PageMenu>(cut, "menuButton");
        cut.WaitForAssertion(() => Assert.Contains(cut.FindAll(".notes-region button.name"), b => b.GetAttribute("title") == "Meetings/Meeting 2"), Wait);
    }

    // 152 AC-15: Esc or Cancel restores the toolbar; a refusal shows red and keeps the field.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NewSubpage_EscCancelOrRefused(bool esc)
    {
        WriteMeetings();
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Meetings");
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName);
        await ChooseAsync(cut, "new-subpage");
        AssertFocused<Main>(cut, "subpageField");
        await StaleClick.InputAsync(cut, ".subpage-title", new ChangeEventArgs { Value = "meeting 1" });
        int menuFocus = FocusCount<PageMenu>(cut, "menuButton");

        await StaleClick.KeyDownAsync(cut, ".note-toolbar .subpage-title", new KeyboardEventArgs { Key = "Enter" });

        Assert.Equal("Note Meetings/meeting 1 already exists.", cut.Find(".main-status").TextContent);
        Assert.True(cut.Find(".main-status").ClassList.Contains("red"));
        Assert.Equal("meeting 1", cut.Find(".subpage-title").GetAttribute("value"));
        // 617 AC-9: a refusal keeps the field and does not move the focus to the menu button.
        await cut.InvokeAsync(() => { });
        Assert.Equal(menuFocus, FocusCount<PageMenu>(cut, "menuButton"));

        if (esc)
        {
            await StaleClick.KeyDownAsync(cut, ".subpage-title", new KeyboardEventArgs { Key = "Escape" });
        }
        else
        {
            await StaleClick.ClickAsync(cut, ".note-toolbar button.cancel-subpage");
        }

        Assert.Empty(cut.FindAll(".subpage-title"));
        Assert.Empty(cut.FindAll(".note-toolbar"));
        Assert.False(cut.Find("button.page-menu-open").HasAttribute("disabled"));
        // 617 AC-9: Esc or Cancel gives the focus back to the More actions button.
        AssertFocused<PageMenu>(cut, "menuButton");
        Assert.Equal(before, FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName));
    }

    // 152 AC-15 / AC-16: with unsaved changes New subpage and Move are refused before any field opens.
    [Theory]
    [InlineData("new-subpage")]
    [InlineData("move")]
    public async Task NewSubpageAndMove_DirtyEditor_SaveFirst(string button)
    {
        WriteMeetings();
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Meetings/Meeting 1");
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName);
        js.EditUnsavable("# Meeting 1\n\nUnsaved\n");

        await ChooseAsync(cut, button);

        Assert.Equal("Save Meetings/Meeting 1 first.", cut.Find(".main-status").TextContent);
        Assert.Empty(cut.FindAll(".note-toolbar input"));
        Assert.Equal(before, FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName));
    }

    // 152 AC-16: Move is prefilled with the parent; Move here reopens the note under its new name.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Move_PrefilledWithParent_MovesAndReopens(bool enter)
    {
        WriteMeetings();
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Meetings/Meeting 1");

        await ChooseAsync(cut, "move");
        IElement field = cut.Find(".note-toolbar input.move-parent");
        AssertFocused<Main>(cut, "moveField");
        Assert.True(cut.Find("button.page-menu-open").HasAttribute("disabled"));
        Assert.Equal("New parent", field.GetAttribute("aria-label"));
        Assert.Equal("Meetings", field.GetAttribute("value"));
        Assert.Equal(["Cancel"], cut.FindAll(".note-toolbar button").Select(b => b.TextContent).ToArray());
        await StaleClick.FireAsync(cut, () => cut.Find(".note-toolbar input.move-parent"), e => e.InputAsync(new ChangeEventArgs { Value = "archive" }));
        if (enter)
        {
            await StaleClick.KeyDownAsync(cut, ".move-parent", new KeyboardEventArgs { Key = "Enter" });
        }
        else
        {
            await StaleClick.KeyDownAsync(cut, ".note-toolbar .move-parent", new KeyboardEventArgs { Key = "Enter" });
        }

        Assert.Equal("# Meeting 1\n", File.ReadAllText(Path.Combine(data.Root, "Archive", "Meeting 1.md")));
        cut.WaitForAssertion(() => Assert.Equal("Meeting 1", cut.Find(".note-title").TextContent), Wait);
        Assert.Equal("Moved to Archive/Meeting 1", cut.Find(".main-status").TextContent);
        Assert.Empty(cut.FindAll(".move-parent"));
        // 617 AC-9: the focus goes back to the More actions button.
        AssertFocused<PageMenu>(cut, "menuButton");
    }

    // 152 AC-16: an empty field moves to the top level; a top-level note's field starts empty.
    [Fact]
    public async Task Move_Empty_ToTopLevel()
    {
        WriteMeetings();
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Meetings/Meeting 1");
        await ChooseAsync(cut, "move");
        await StaleClick.InputAsync(cut, ".move-parent", new ChangeEventArgs { Value = "" });

        await StaleClick.KeyDownAsync(cut, ".note-toolbar .move-parent", new KeyboardEventArgs { Key = "Enter" });

        cut.WaitForAssertion(() => Assert.Equal("Meeting 1", cut.Find(".note-title").TextContent), Wait);
        Assert.True(File.Exists(Path.Combine(data.Root, "Meeting 1.md")));
        Assert.Empty(cut.FindAll("nav.breadcrumb"));
        await ChooseAsync(cut, "move");
        Assert.Equal(string.Empty, cut.Find(".move-parent").GetAttribute("value"));
    }

    // 152 AC-16: an unknown parent is refused in red, nothing moves; Esc or Cancel restores the toolbar.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Move_UnknownParent_RedLine_ThenCancel(bool esc)
    {
        WriteMeetings();
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Archive");
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName);
        await ChooseAsync(cut, "move");
        await StaleClick.InputAsync(cut, ".move-parent", new ChangeEventArgs { Value = "Nowhere" });

        await StaleClick.KeyDownAsync(cut, ".note-toolbar .move-parent", new KeyboardEventArgs { Key = "Enter" });

        Assert.Equal("No note called Nowhere. Nothing was moved.", cut.Find(".main-status").TextContent);
        Assert.True(cut.Find(".main-status").ClassList.Contains("red"));
        if (esc)
        {
            await StaleClick.KeyDownAsync(cut, ".move-parent", new KeyboardEventArgs { Key = "Escape" });
        }
        else
        {
            await StaleClick.ClickAsync(cut, ".note-toolbar button.cancel-move");
        }

        Assert.Empty(cut.FindAll(".move-parent"));
        Assert.Equal("Archive", cut.Find(".note-title").TextContent);
        Assert.Equal(before, FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName));
        // 617 AC-9: Esc or Cancel gives the focus back to the More actions button.
        AssertFocused<PageMenu>(cut, "menuButton");
    }

    // 152 AC-16: Rename of a subpage prefills its title and reopens it under the new full name.
    [Fact]
    public async Task Rename_Subpage_PrefillsTitle_ReopensFullName()
    {
        WriteMeetings();
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Meetings/Meeting 1");

        await ChooseAsync(cut, "rename");
        cut.WaitForAssertion(() => Assert.Equal("Meeting 1", cut.Find(".rename-title").GetAttribute("value")), Wait);
        await StaleClick.InputAsync(cut, ".rename-title", new ChangeEventArgs { Value = "Kickoff" });
        await StaleClick.KeyDownAsync(cut, ".note-toolbar .rename-title", new KeyboardEventArgs { Key = "Enter" });

        Assert.True(File.Exists(Path.Combine(data.Root, "Meetings", "Kickoff.md")));
        cut.WaitForAssertion(() => Assert.Equal("Kickoff", cut.Find(".note-title").TextContent), Wait);
    }

    // 152 AC-17: a note with subpages asks with their count; on confirm the whole subtree is gone.
    [Theory]
    [InlineData(1, "Delete Meetings and its 1 subpage? This can't be undone.")]
    [InlineData(2, "Delete Meetings and its 2 subpages? This can't be undone.")]
    public async Task Delete_WithSubpages_AsksWithCount_DeletesSubtree(int count, string question)
    {
        WriteMeetings();
        if (count == 2)
        {
            data.WriteFile(Path.Combine("Meetings", "Meeting 1", "Notes.md"), "# Notes\n");
        }

        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Meetings");

        await ChooseAsync(cut, "delete");

        Assert.Equal(question, cut.Find("[role=dialog] .question").TextContent);
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");

        Assert.False(File.Exists(Path.Combine(data.Root, "Meetings.md")));
        Assert.False(Directory.Exists(Path.Combine(data.Root, "Meetings")));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".current-region p.no-note")), Wait);
        Assert.Equal(["Archive"], data.State!.Snapshot!.Notes.Select(n => n.Name).ToArray());
    }

    // 152 AC-12, 200 AC-2: a sensitive note's menu has exactly its items: no New subpage and no Move.
    [Fact]
    public async Task SensitiveNote_NoNewSubpageOrMove()
    {
        data.Keys = FakeKeyStore.Ready();
        data.WriteSensitive("Secret", "# Secret\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await NoteOpener.OpenAsync(cut, "Secret");

        cut.WaitForAssertion(() => Assert.Contains(cut.FindAll(".links-panel p"), p => p.TextContent == "Sensitive notes have no links."), Wait);
        Assert.Empty(cut.FindAll(".note-toolbar"));
        Assert.Equal(["rename", "delete", "history", "clean-escapes", "pin", "focus", "summarize", "suggest-todos", "make-plain", "lock"], await MenuIdsAsync(cut));
    }

    // 152 AC-14 / AC-16: Export of a subpage suggests its title as the file name.
    [Fact]
    public async Task Export_Subpage_SuggestsTitle()
    {
        WriteMeetings();
        data.Dialog.ExportPath = data.Outside("m1.md");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Meetings/Meeting 1");

        await ChooseAsync(cut, "export");

        Assert.Equal("Meeting 1.md", data.Dialog.SuggestedName);
        Assert.Equal("# Meeting 1\n", File.ReadAllText(data.Outside("m1.md")));
    }

    // 250 AC-11: Share of a subpage suggests its title with .html.
    [Fact]
    public async Task Share_Subpage_SuggestsTitle()
    {
        WriteMeetings();
        data.Dialog.SharePath = data.Outside("m1.html");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Meetings/Meeting 1");

        await ChooseAsync(cut, "share");
        await StaleClick.FireAsync(cut, () => cut.WaitForElement(".dialog button.confirm", Wait), e => e.ClickAsync(new MouseEventArgs()));

        cut.WaitForAssertion(() => Assert.Equal("Shared Meetings/Meeting 1 as HTML: " + data.Outside("m1.html"), cut.Find(".main-status").TextContent), Wait);
        Assert.Equal("Meeting 1.html", data.Dialog.ShareSuggestedName);
        Assert.Contains("<h1>Meeting 1</h1>", File.ReadAllText(data.Outside("m1.html")), StringComparison.Ordinal);
    }

    // 1092 AC-13: after Not now, History's Thin out by age… opens the preview of the whole graph; with nothing to remove
    // it says so, agreeing still works, and the button goes.
    [Fact]
    public async Task History_ThinOutByAge_OpensThePreview_AgreeingRemovesTheButton()
    {
        data.WriteNote("Plan", "now\n");
        WriteHistoryVersion("Plan", "20261029T090000000Z", "old\n");
        new SettingsStore(data.Root).SaveThinByAge(false);
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        await ChooseAsync(cut, "history");
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("button.thin-history")), Wait);

        await StaleClick.ClickAsync(cut, "button.thin-history");

        cut.WaitForAssertion(() => Assert.Equal("Nothing would go now.", cut.Find(".history-thin-nothing").TextContent), Wait);
        Assert.Equal("Thin out old note versions by age?", cut.Find(".dialog .question").TextContent.Trim());
        await StaleClick.ClickAsync(cut, ".dialog button.confirm");

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("button.thin-history")), Wait);
        Assert.NotEmpty(cut.FindAll(".history-panel"));
        Assert.True(new SettingsStore(data.Root).AgreedToThinByAge());
        Assert.True(File.Exists(Path.Combine(data.Root, ".history", "Plan", "20261029T090000000Z.md")));
    }

    // 174 AC-12: History shows the panel under the editor and hides it again; another note starts without it.
    [Fact]
    public async Task History_Button_TogglesThePanel()
    {
        data.WriteNote("Plan", "now\n");
        data.WriteNote("Other", "o\n");
        WriteHistoryVersion("Plan", "20261029T090000000Z", "old\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        Assert.Empty(cut.FindAll(".history-panel"));

        await ChooseAsync(cut, "history");

        cut.WaitForAssertion(() => Assert.Equal(["2026-10-29 10:00:00"], cut.FindAll(".history-row button").Select(b => b.TextContent)), Wait);
        await OpenMenuAsync(cut);
        Assert.Equal("true", cut.Find(".page-menu button.history").GetAttribute("aria-checked"));
        await StaleClick.ClickAsync(cut, ".page-menu button.history");
        Assert.Empty(cut.FindAll(".history-panel"));
        Assert.Empty(cut.FindAll(".page-menu"));
        await OpenMenuAsync(cut);
        Assert.Equal("false", cut.Find(".page-menu button.history").GetAttribute("aria-checked"));
        await StaleClick.ClickAsync(cut, ".page-menu-backdrop");

        await ChooseAsync(cut, "history");
        await Open(cut, js, "Other");
        Assert.Empty(cut.FindAll(".history-panel"));
    }

    // 174 AC-13: Restore asks first; on confirm the version is saved, the editor reloads and the status says so.
    [Fact]
    public async Task Restore_AsksThenRestores_AndTheEditorReloads()
    {
        data.WriteNote("Plan", "now\n");
        WriteHistoryVersion("Plan", "20261029T090000000Z", "old\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        await ChooseFirstVersion(cut);

        await StaleClick.ClickAsync(cut, "button.restore-version");

        Assert.Equal(
            "Restore Plan to the version from 2026-10-29 10:00:00? The current text is kept as a version.",
            cut.Find("[role=dialog] .question").TextContent);
        Assert.Equal("Restore", cut.Find("[role=dialog] button.confirm").TextContent);
        Assert.Equal("now\n", File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
        int mounts = js.Calls("ContextEditor.mount").Count;

        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");

        cut.WaitForAssertion(() => Assert.Equal("Restored Plan to 2026-10-29 10:00:00.", cut.Find(".main-status").TextContent), Wait);
        Assert.Contains("accent", cut.Find(".main-status").GetAttribute("class"), StringComparison.Ordinal);
        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Equal("old\n", File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
        Assert.Equal("now\n", File.ReadAllText(Path.Combine(data.Root, ".history", "Plan", "20261029T090000000Z-1.md")));
        Assert.Equal(mounts + 1, js.Calls("ContextEditor.mount").Count);
        Assert.Equal("old\n", js.MountedText());
    }

    // 174 AC-13: Cancel writes nothing; a dirty editor is refused before anything is asked.
    [Fact]
    public async Task Restore_CancelOrDirty_WritesNothing()
    {
        data.WriteNote("Plan", "now\n");
        WriteHistoryVersion("Plan", "20261029T090000000Z", "old\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        await ChooseFirstVersion(cut);
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName);

        await StaleClick.ClickAsync(cut, "button.restore-version");
        await StaleClick.ClickAsync(cut, "[role=dialog] button.cancel");
        Assert.Empty(cut.FindAll("[role=dialog]"));

        js.EditUnsavable("typed\n");
        await StaleClick.ClickAsync(cut, "button.restore-version");

        Assert.Equal("Save Plan first.", cut.Find(".main-status").TextContent);
        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Equal(before, FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName));
    }

    // 1085 AC-5, AC-6, AC-13: Protect this version marks the row and says so while the version stays chosen; Remove
    // protection takes it back. Unsaved text in the editor is neither saved nor lost.
    [Fact]
    public async Task Protect_ThenRemove_UpdatesTheRow_AndLeavesTheEditorAlone()
    {
        data.WriteNote("Plan", "now\n");
        WriteHistoryVersion("Plan", "20261029T090000000Z", "old\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        await ChooseFirstVersion(cut);
        js.EditUnsavable("typed\n");
        int mounts = js.Calls("ContextEditor.mount").Count;

        await StaleClick.InputAsync(cut, "input.version-name", new ChangeEventArgs { Value = "Before <review>" });
        await StaleClick.ClickAsync(cut, "button.protect-version");

        cut.WaitForAssertion(() => Assert.Equal(
            "2026-10-29 10:00:00 Protected: Before <review>", cut.Find(".history-row button").TextContent), Wait);
        Assert.Equal("Protected the version from 2026-10-29 10:00:00.", cut.Find(".main-status").TextContent);
        Assert.Contains("accent", cut.Find(".main-status").GetAttribute("class"), StringComparison.Ordinal);
        Assert.Equal("true", cut.Find(".history-row button").GetAttribute("aria-pressed"));
        cut.WaitForAssertion(() => Assert.Equal("false", cut.Find("button.unprotect-version").GetAttribute("aria-disabled")), Wait);
        Assert.NotEmpty(cut.FindAll("button.restore-version"));

        await StaleClick.ClickAsync(cut, "button.unprotect-version");

        cut.WaitForAssertion(() => Assert.Equal("2026-10-29 10:00:00", cut.Find(".history-row button").TextContent), Wait);
        Assert.Equal("Removed the protection from the version from 2026-10-29 10:00:00.", cut.Find(".main-status").TextContent);
        Assert.NotEmpty(cut.FindAll("button.protect-version"));
        Assert.Equal(string.Empty, cut.Find("input.version-name").GetAttribute("value"));

        Assert.True(js.Dirty);
        Assert.Equal(mounts, js.Calls("ContextEditor.mount").Count);
        Assert.Equal("now\n", File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
        Assert.Equal(["20261029T090000000Z.md"],
            Directory.GetFiles(Path.Combine(data.Root, NoteHistory.FolderName, "Plan")).Select(p => Path.GetFileName(p)));
    }

    // 1085 AC-6, AC-8: a refused name is a red line; the version stays unprotected and the typed name stays.
    [Fact]
    public async Task Protect_BadName_ShowsTheRedLine()
    {
        data.WriteNote("Plan", "now\n");
        WriteHistoryVersion("Plan", "20261029T090000000Z", "old\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        await ChooseFirstVersion(cut);
        string name = new string('x', NoteHistory.MaxNameLength + 1);

        await StaleClick.InputAsync(cut, "input.version-name", new ChangeEventArgs { Value = name });
        await StaleClick.ClickAsync(cut, "button.protect-version");

        cut.WaitForAssertion(() => Assert.Equal(DesktopActions.VersionNameText, cut.Find(".main-status").TextContent), Wait);
        Assert.Contains("red", cut.Find(".main-status").GetAttribute("class"), StringComparison.Ordinal);
        Assert.Equal(name, cut.Find("input.version-name").GetAttribute("value"));
        Assert.Equal("2026-10-29 10:00:00", cut.Find(".history-row button").TextContent);
    }

    // 970 AC-1, AC-10: Clean up old escapes previews the changed lines in a dialog and writes nothing; Cancel closes it.
    [Fact]
    public async Task CleanEscapes_PreviewsThenCancel_WritesNothing()
    {
        const string Text = "# Plan\n\na \\* b\n";
        data.WriteNote("Plan", Text);
        EditorJs js = new EditorJs(data.Bunit, markdown: Text) { EscapeCleanup = BundleCleanup(Text) };
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName);

        await ChooseAsync(cut, "clean-escapes");

        cut.WaitForAssertion(() => Assert.Equal(["3", "- a \\* b", "+ a * b"], cut.FindAll(".dialog .diff-line").Select(l => l.TextContent)), Wait);
        Assert.Equal(
            "Clean up old escapes in Plan? 1 lines change. The current text is kept as a version.",
            cut.Find("[role=dialog] .question").TextContent);
        Assert.Equal("Clean up", cut.Find("[role=dialog] button.confirm").TextContent);
        Assert.Equal(["diff-line same grey", "diff-line removed red", "diff-line added accent"], cut.FindAll(".dialog .diff-line").Select(l => l.ClassName));
        Assert.Equal([Text], js.Calls("ContextEditor.oldEscapeCleanupJson").Select(c => (string)c.Arguments[0]!));
        Assert.Empty(cut.FindAll(".dialog .escape-capped"));
        Assert.Equal(before, FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName));

        await StaleClick.ClickAsync(cut, "[role=dialog] button.cancel");

        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Equal(before, FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName));
    }

    // 970 AC-2, AC-11: Clean up saves the cleaned text, keeps the old one as a version, reloads the editor and says so.
    [Fact]
    public async Task CleanEscapes_Confirm_SavesAndReloads()
    {
        const string Text = "# Plan\n\na \\* b \\_ c\n";
        data.WriteNote("Plan", Text);
        EditorJs js = new EditorJs(data.Bunit, markdown: Text) { EscapeCleanup = BundleCleanup(Text) };
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        await ChooseAsync(cut, "clean-escapes");
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".dialog .diff-line")), Wait);
        int mounts = js.Calls("ContextEditor.mount").Count;

        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");

        cut.WaitForAssertion(() => Assert.Equal("Cleaned up 2 escapes in Plan.", cut.Find(".main-status").TextContent), Wait);
        Assert.Contains("accent", cut.Find(".main-status").GetAttribute("class"), StringComparison.Ordinal);
        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Equal("# Plan\n\na * b _ c\n", File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
        Assert.Equal(Text, File.ReadAllText(Path.Combine(data.Root, ".history", "Plan", "20261029T090000000Z.md")));
        Assert.Equal(mounts + 1, js.Calls("ContextEditor.mount").Count);
        Assert.Equal("# Plan\n\na * b _ c\n", js.MountedText());
    }

    // 970 AC-3, AC-9: a note with nothing to clean says so in grey; no dialog opens and nothing is written.
    [Fact]
    public async Task CleanEscapes_NothingToClean_SaysSo()
    {
        const string Text = "# Plan\n\n\\# kept and `a\\*b` and &amp;\n";
        data.WriteNote("Plan", Text);
        EditorJs js = new EditorJs(data.Bunit, markdown: Text) { EscapeCleanup = BundleCleanup(Text) };
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName);

        await ChooseAsync(cut, "clean-escapes");

        cut.WaitForAssertion(() => Assert.Equal("Nothing to clean up in Plan.", cut.Find(".main-status").TextContent), Wait);
        Assert.Contains("grey", cut.Find(".main-status").GetAttribute("class"), StringComparison.Ordinal);
        Assert.Empty(cut.FindAll(".dialog"));
        Assert.Equal(before, FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName));
    }

    // 970 AC-8, AC-10: at most 50 lines are listed, then the count of the rest; a capped answer says so in grey.
    [Fact]
    public async Task CleanEscapes_ManyLinesAndCapped_ShowsTheRest()
    {
        data.WriteNote("Plan", "# Plan\n");
        string lines = string.Join(",", Enumerable.Range(1, 52).Select(n => $"{{\"line\":{n},\"before\":\"a \\\\* {n}\",\"after\":\"a * {n}\"}}"));
        EditorJs js = new EditorJs(data.Bunit, markdown: "# Plan\n")
        {
            EscapeCleanup = "{\"text\":\"x\",\"removed\":52,\"lines\":[" + lines + "],\"capped\":true}",
        };
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");

        await ChooseAsync(cut, "clean-escapes");

        cut.WaitForAssertion(() => Assert.Equal(150, cut.FindAll(".dialog .diff-line").Count), Wait);
        Assert.Equal("and 2 more lines", cut.Find(".dialog .escape-more").TextContent);
        Assert.Equal(
            "Some escapes were not checked. Run Clean up old escapes again for the rest.",
            cut.Find(".dialog .escape-capped").TextContent);
        Assert.Contains("grey", cut.Find(".dialog .escape-capped").GetAttribute("class"), StringComparison.Ordinal);
    }

    // 970 AC-12: a failing or malformed bundle answer shows the fixed red line, never the exception, and writes nothing.
    [Theory]
    [InlineData(null)]
    [InlineData("not json")]
    [InlineData("{\"text\":\"x\",\"removed\":1,\"lines\":[],\"capped\":false}")]
    [InlineData("{\"text\":\"x\",\"removed\":\"1\",\"lines\":[{\"line\":1,\"before\":\"a\",\"after\":\"b\"}],\"capped\":false}")]
    public async Task CleanEscapes_BadAnswer_RedFixedText(string? answer)
    {
        const string Text = "# Plan\n\na \\* b\n";
        data.WriteNote("Plan", Text);
        EditorJs js = new EditorJs(data.Bunit, markdown: Text);
        if (answer is null)
        {
            js.Fail("ContextEditor.oldEscapeCleanupJson", new JSException("secret-detail"));
        }
        else
        {
            js.EscapeCleanup = answer;
        }

        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName);

        await ChooseAsync(cut, "clean-escapes");

        cut.WaitForAssertion(() => Assert.Equal("Can't check this note for old escapes.", cut.Find(".main-status").TextContent), Wait);
        Assert.Contains("red", cut.Find(".main-status").GetAttribute("class"), StringComparison.Ordinal);
        Assert.Empty(cut.FindAll(".dialog"));
        Assert.Equal(before, FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName));
    }

    // 970 AC-5: with unsaved changes the action is refused before the note is checked.
    [Fact]
    public async Task CleanEscapes_Dirty_SaveFirst()
    {
        const string Text = "# Plan\n\na \\* b\n";
        data.WriteNote("Plan", Text);
        EditorJs js = new EditorJs(data.Bunit, markdown: Text) { EscapeCleanup = BundleCleanup(Text) };
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName);
        js.EditUnsavable("typed\n");

        await ChooseAsync(cut, "clean-escapes");

        cut.WaitForAssertion(() => Assert.Equal("Save Plan first.", cut.Find(".main-status").TextContent), Wait);
        Assert.Contains("red", cut.Find(".main-status").GetAttribute("class"), StringComparison.Ordinal);
        Assert.Empty(cut.FindAll(".dialog"));
        Assert.Empty(js.Calls("ContextEditor.oldEscapeCleanupJson"));
        Assert.Equal(before, FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName));
    }

    // 970: the bundle's real oldEscapeCleanupJson answer for text, from the committed editor.js.
    private static string BundleCleanup(string text) => new EditorBundle().Call("oldEscapeCleanupJson", text);

    // 203 AC-7: with unsaved changes, opening another note, a mention, /today and /briefing save first; the target
    // opens with no Discard question and the file holds the edited text.
    [Theory]
    [InlineData("open")]
    [InlineData("mention")]
    [InlineData("today")]
    [InlineData("briefing")]
    public async Task Leave_DirtyEditor_SavesFirstThenOpens(string how)
    {
        data.WriteNote("Plan", "@[Anna]\n");
        data.WriteNote("Other", "# Other\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        js.Edit("@[Anna]\n\nSaved first\n");

        switch (how)
        {
            case "open":
                await NoteOpener.OpenAsync(cut, "Other");
                break;
            case "mention":
                await cut.InvokeAsync(() => js.Page().OnPerson("@[Anna]", false));
                break;
            default:
                await RunPalette(cut, "/" + how);
                break;
        }

        cut.WaitForAssertion(() => Assert.Equal(2, js.Calls("ContextEditor.mount").Count), Wait);
        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Equal("@[Anna]\n\nSaved first\n", File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
        Assert.Equal("@[Anna]\n\nSaved first\n", Assert.Single(js.Calls("ContextEditor.markCleanIf")).Arguments[1]);
    }

    // 203 AC-7: when that save fails, the Discard question appears as before, next to the editor's red text.
    [Fact]
    public async Task Leave_DirtyEditor_SaveFails_AsksNextToTheRedText()
    {
        data.WriteNote("Plan", "# Plan\n");
        data.WriteNote("Other", "# Other\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        js.Edit("# Plan\n\nMine\n");
        data.WriteNote("Plan", "# Plan\n\nElsewhere\n");

        await NoteOpener.OpenAsync(cut, "Other");

        cut.WaitForAssertion(() => Assert.Equal("Discard changes to Plan?", cut.Find("[role=dialog] .question").TextContent), Wait);
        Assert.Equal(DesktopActions.ChangedOnDiskText("Plan"), cut.Find(".main-status").TextContent);
        Assert.Contains("red", cut.Find(".main-status").ClassList);
        Assert.Equal("# Plan\n\nElsewhere\n", File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
        Assert.Single(js.Calls("ContextEditor.mount"));
    }

    // 203 AC-8: Rename, New subpage, Move, Export, History's Restore and Mark sensitive save first and go on; they
    // refuse only when that save fails (the EditUnsavable tests above).
    [Theory]
    [InlineData("rename", ".rename-title")]
    [InlineData("new-subpage", ".note-toolbar input")]
    [InlineData("move", "input.move-parent")]
    [InlineData("mark-sensitive", "[role=dialog]")]
    [InlineData("export", null)]
    [InlineData("restore", "[role=dialog]")]
    public async Task SaveFirstActions_DirtyEditor_SaveThenGoOn(string button, string? shown)
    {
        data.WriteNote("Plan", "# Plan\n");
        data.Keys = FakeKeyStore.Ready();
        data.Dialog.ExportPath = data.Outside("Copy.md");
        WriteHistoryVersion("Plan", "20261029T080000000Z", "old\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        if (button == "restore")
        {
            await ChooseFirstVersion(cut);
        }

        js.Edit("# Plan\n\nSaved first\n");

        if (button == "restore")
        {
            await StaleClick.ClickAsync(cut, "button.restore-version");
        }
        else
        {
            await ChooseAsync(cut, button);
        }

        Assert.Equal("# Plan\n\nSaved first\n", File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
        Assert.DoesNotContain("first.", cut.Find(".main-status").TextContent, StringComparison.Ordinal);
        if (shown is null)
        {
            cut.WaitForAssertion(() => Assert.Equal(1, data.Dialog.ExportSaves), Wait);
            Assert.Equal("# Plan\n\nSaved first\n", File.ReadAllText(data.Outside("Copy.md")));
        }
        else
        {
            cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(shown)), Wait);
        }
    }

    // 203 AC-8: a capture into the open inbox with unsaved changes saves them first, then adds the line.
    [Fact]
    public async Task Capture_DirtyOpenInbox_SavesFirstThenCaptures()
    {
        data.WriteNote("inbox", "# inbox\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "inbox");
        js.Edit("# inbox\n\nTyped\n");

        await RunPalette(cut, "/capture call Anna");

        cut.WaitForAssertion(() => Assert.Equal("Captured.", cut.Find(".main-status").TextContent), Wait);
        Assert.Equal("# inbox\n\nTyped\n- 2026-10-29 10:05 call Anna\n", File.ReadAllText(Path.Combine(data.Root, "inbox.md")));
    }

    // 203 AC-6: /save saves at once with the accent text and cancels the pending pause.
    [Fact]
    public async Task PaletteSave_SavesAtOnceAndCancelsThePause()
    {
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        await js.Change(cut, "# Plan\n\nBy palette\n");
        cut.WaitForAssertion(() => Assert.Equal(1, data.AutoSave.Pending), Wait);

        await RunPalette(cut, "/save");

        cut.WaitForAssertion(() => Assert.Equal("Saved Plan.", cut.Find(".main-status").TextContent), Wait);
        Assert.Contains("accent", cut.Find(".main-status").ClassList);
        Assert.Equal("# Plan\n\nBy palette\n", File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
        Assert.Equal(0, data.AutoSave.Pending);
        data.AutoSave.Elapse();
        await cut.InvokeAsync(() => { });
        Assert.Single(js.Calls("ContextEditor.getMarkdown"));
    }

    // 203 AC-9: closing the window with unsaved changes saves them and then closes once; with nothing unsaved the
    // close goes on at once.
    [Fact]
    public async Task WindowClose_Dirty_SavesThenClosesOnce()
    {
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        Assert.False(data.Guard.Closing());
        await js.Change(cut, "# Plan\n\nClosing\n");

        Assert.True(data.Guard.Closing());

        // 204: the close is counted off the renderer after the last render, so await it rather than a render.
        await data.Closed.WaitAsync(Wait);
        Assert.Equal(1, data.CloseCalls);
        Assert.Equal("# Plan\n\nClosing\n", File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.False(data.Guard.Closing());
        Assert.Equal(1, data.CloseCalls);
    }

    // 204 AC-1/AC-3: the close counted only after the save's last render (status Saved.), with no render after it,
    // is still seen; a render-driven wait on the count timed out here (CI run 44204937842).
    [Fact]
    public async Task WindowClose_ClosedAfterLastRender_IsStillSeen()
    {
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        await js.Change(cut, "# Plan\n\nClosing\n");
        TaskCompletionSource asked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        data.CloseAfter = () =>
        {
            asked.TrySetResult();
            return gate.Task;
        };

        Assert.True(data.Guard.Closing());

        await asked.Task.WaitAsync(Wait);
        await data.State!.ReloadsSettled().WaitAsync(Wait);
        await cut.InvokeAsync(() => { });
        Assert.Equal("Saved.", cut.Find(".main-status").TextContent);
        Assert.Equal(0, data.CloseCalls);
        int renders = cut.RenderCount;
        gate.SetResult();

        await data.Closed.WaitAsync(Wait);
        Assert.Equal(1, data.CloseCalls);
        Assert.Equal(renders, cut.RenderCount);
        Assert.Equal("# Plan\n\nClosing\n", File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.False(data.Guard.Closing());
    }

    // 203 AC-9: when the save before closing fails, the Discard question is shown; Cancel keeps the window open and
    // Discard closes it.
    [Fact]
    public async Task WindowClose_SaveFails_AsksCancelKeepsDiscardCloses()
    {
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        await js.Change(cut, "# Plan\n\nMine\n");
        data.WriteNote("Plan", "# Plan\n\nElsewhere\n");

        Assert.True(data.Guard.Closing());

        cut.WaitForAssertion(() => Assert.Equal("Discard changes to Plan?", cut.Find("[role=dialog] .question").TextContent), Wait);
        Assert.Equal(DesktopActions.ChangedOnDiskText("Plan"), cut.Find(".main-status").TextContent);
        await StaleClick.ClickAsync(cut, "[role=dialog] button.cancel");
        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Equal(0, data.CloseCalls);
        Assert.Equal("Plan", cut.Find(".note-title").TextContent);

        Assert.True(data.Guard.Closing());
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[role=dialog] button.confirm")), Wait);
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");

        Assert.Equal(1, data.CloseCalls);
        Assert.Equal("# Plan\n\nElsewhere\n", File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
        Assert.False(data.Guard.Closing());
    }

    // 616 AC-5: when the save before closing throws (the page's getMarkdown fails), the status line shows the fixed
    // red text, nothing asks, the window stays open, nothing is written and the exception's message is never shown.
    [Fact]
    public async Task WindowClose_SaveThrows_ShowsRedLine_StaysOpen()
    {
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        await js.Change(cut, "# Plan\n\nMine\n");
        js.Fail("ContextEditor.getMarkdown", new JSException("secret-detail"));

        Assert.True(data.Guard.Closing());

        string text = DesktopActions.CloseSaveFailedText("Plan");
        Assert.Equal("Can't save Plan. The window stays open.", text);
        cut.WaitForAssertion(() => Assert.Equal(text, cut.Find(".main-status").TextContent), Wait);
        Assert.Contains("red", cut.Find(".main-status").ClassList);
        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Equal(0, data.CloseCalls);
        Assert.Equal("# Plan\n", File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
        Assert.DoesNotContain("secret-detail", cut.Markup, StringComparison.Ordinal);
    }

    // 616 AC-6: once the editor's Markdown can be read again, the next close saves the new text and closes once.
    [Fact]
    public async Task WindowClose_SaveThrows_NextCloseSavesAndCloses()
    {
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        await js.Change(cut, "# Plan\n\nMine\n");
        js.Fail("ContextEditor.getMarkdown", new JSException("secret-detail"));
        Assert.True(data.Guard.Closing());
        string text = DesktopActions.CloseSaveFailedText("Plan");
        cut.WaitForAssertion(() => Assert.Equal(text, cut.Find(".main-status").TextContent), Wait);

        await js.Change(cut, "# Plan\n\nNew text\n");
        Assert.True(data.Guard.Closing());

        await data.Closed.WaitAsync(Wait);
        Assert.Equal(1, data.CloseCalls);
        Assert.Equal("# Plan\n\nNew text\n", File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.False(data.Guard.Closing());
        Assert.Equal(1, data.CloseCalls);
    }

    private static async Task ChooseFirstVersion(IRenderedComponent<Main> cut)
    {
        await ChooseAsync(cut, "history");
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".history-row button")), Wait);
        await StaleClick.ClickAsync(cut, ".history-row button");
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("button.restore-version")), Wait);
    }

    private void WriteHistoryVersion(string name, string id, string text)
    {
        string folder = Path.Combine(data.Root, NoteHistory.FolderName, name);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, id + ".md"), text);
    }

    // Opens a note by its full name through /open (since job 240 the sidebar lists only recently opened notes).
    private static async Task Open(IRenderedComponent<Main> cut, EditorJs js, string name)
    {
        int mounts = js.Calls("ContextEditor.mount").Count;
        await NoteOpener.OpenAsync(cut, name);
        cut.WaitForAssertion(() => Assert.Equal(mounts + 1, js.Calls("ContextEditor.mount").Count), Wait);
        cut.WaitForAssertion(() => Assert.True(cut.FindComponent<NoteEditor>().Instance.IsReady), Wait);
        WaitForPanels(cut);
    }

    // Waits until the open note's panels have loaded (used by Open, and after a note opens by itself, job 1002).
    private static void WaitForPanels(IRenderedComponent<Main> cut)
    {
        // 175/200/238: the note area's panels (links, person, work item, history) load behind Task.Run on their own
        // schedule; each render re-parses the whole markup, so a test that reads the page before they land can
        // compare elements from two renders. Wait until every one that is on the page is in.
        cut.WaitForAssertion(
            () =>
            {
                IReadOnlyList<IElement> links = cut.FindAll(".links-panel");
                Assert.NotEmpty(links);
                Assert.All(links, p => Assert.DoesNotContain("Loading…", p.TextContent, StringComparison.Ordinal));
            },
            Wait);
        foreach (string panel in BackgroundPanels)
        {
            cut.WaitForAssertion(
                () => Assert.All(cut.FindAll(panel), p => Assert.DoesNotContain("Loading…", p.TextContent, StringComparison.Ordinal)),
                Wait);
        }

        // 660: the Sources box loads behind Task.Run too; it is busy until its sources are in.
        cut.WaitForAssertion(() => Assert.All(cut.FindAll(".sources-panel"), p => Assert.False(p.HasAttribute("aria-busy"))), Wait);
    }

    // 278 AC-3: the Pinned item is a menuitemcheckbox after History; choosing it pins the open note (pinned.json), the
    // item then shows checked, and choosing it again unpins.
    [Fact]
    public async Task Pin_MenuItem_PinsThenUnpins()
    {
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");

        await OpenMenuAsync(cut);
        IElement item = cut.Find(".page-menu button.pin");
        Assert.Equal("menuitemcheckbox", item.GetAttribute("role"));
        Assert.Equal("Pinned", item.TextContent);
        Assert.Equal("false", item.GetAttribute("aria-checked"));
        string[] ids = cut.FindAll(".page-menu button").Select(b => b.ClassName ?? string.Empty).ToArray();
        Assert.Equal(Array.IndexOf(ids, "history") + 1, Array.IndexOf(ids, "clean-escapes"));
        Assert.Equal(Array.IndexOf(ids, "clean-escapes") + 1, Array.IndexOf(ids, "pin"));
        await StaleClick.FireAsync(cut, () => cut.Find(".page-menu button.pin"), e => e.ClickAsync(new MouseEventArgs()));

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("ul.pinned-notes button.name[title='Plan']")), Wait);
        Assert.Equal(["Plan"], new PinnedNotesStore(data.Root).Read());
        Assert.Equal(["Plan"], data.State!.Pinned);
        await OpenMenuAsync(cut);
        Assert.Equal("true", cut.Find(".page-menu button.pin").GetAttribute("aria-checked"));
        await StaleClick.ClickAsync(cut, ".page-menu button.pin");

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("ul.pinned-notes")), Wait);
        Assert.Empty(new PinnedNotesStore(data.Root).Read());
        Assert.Equal("{\"pinned\":[]}\n", File.ReadAllText(Path.Combine(data.Root, PinnedNotesStore.FileName)));
        await OpenMenuAsync(cut);
        Assert.Equal("false", cut.Find(".page-menu button.pin").GetAttribute("aria-checked"));
        Assert.Empty(cut.FindAll(".main-status.red"));
    }

    // 278 AC-3: a sensitive note has the item too and is pinned the same way.
    [Fact]
    public async Task Pin_SensitiveNote_Pinned()
    {
        data.Keys = FakeKeyStore.Ready();
        data.WriteSensitive("Secret", "text\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Secret");

        await OpenMenuAsync(cut);
        Assert.Equal("false", cut.Find(".page-menu button.pin").GetAttribute("aria-checked"));
        await StaleClick.ClickAsync(cut, ".page-menu button.pin");

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("ul.pinned-notes button.name[title='Secret']")), Wait);
        Assert.Equal("locked", cut.Find("ul.pinned-notes li.note .locked").TextContent);
        Assert.Equal(["Secret"], new PinnedNotesStore(data.Root).Read());
        await OpenMenuAsync(cut);
        Assert.Equal("true", cut.Find(".page-menu button.pin").GetAttribute("aria-checked"));
    }

    // 278 AC-3: with no note open, or while a page is shown, there is no Pinned item.
    [Fact]
    public async Task Pin_NoNoteOrPage_NoItem()
    {
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        Assert.Empty(cut.FindAll("button.page-menu-open"));
        Assert.Empty(cut.FindAll("button.pin"));

        await Open(cut, js, "Plan");
        await StaleClick.ClickAsync(cut, "button.tags-open");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".tags-panel")), Wait);

        Assert.Empty(cut.FindAll("button.page-menu-open"));
        Assert.Empty(cut.FindAll("button.pin"));
    }

    // 278 AC-4: a 21st pin leaves pinned.json as it was and shows the red limit line.
    [Fact]
    public async Task Pin_TwentyFirst_Refused_FileUnchanged()
    {
        data.WriteNote("Plan", "# Plan\n");
        data.WritePinned(Enumerable.Range(1, 20).Select(i => $"N{i}").ToArray());
        string file = Path.Combine(data.Root, PinnedNotesStore.FileName);
        byte[] before = File.ReadAllBytes(file);
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");

        await ChooseAsync(cut, "pin");

        cut.WaitForAssertion(() => Assert.Equal("You can pin at most 20 notes.", cut.Find(".main-status").TextContent), Wait);
        Assert.True(cut.Find(".main-status").ClassList.Contains("red"));
        Assert.Equal(before, File.ReadAllBytes(file));
        Assert.Equal(20, data.State!.Pinned.Count);
        Assert.DoesNotContain("Plan", data.State.Pinned);
        await OpenMenuAsync(cut);
        Assert.Equal("false", cut.Find(".page-menu button.pin").GetAttribute("aria-checked"));
    }

    // 278 AC-4: a failed write (pinned.json is a folder) shows the red write line; the in-memory list stays as it was.
    [Fact]
    public async Task Pin_WriteFails_RedLine_ListUnchanged()
    {
        data.WriteNote("Plan", "# Plan\n");
        Directory.CreateDirectory(Path.Combine(data.Root, PinnedNotesStore.FileName));
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");

        await ChooseAsync(cut, "pin");

        cut.WaitForAssertion(() => Assert.Equal("Can't write pinned.json.", cut.Find(".main-status").TextContent), Wait);
        Assert.True(cut.Find(".main-status").ClassList.Contains("red"));
        Assert.Empty(data.State!.Pinned);
        Assert.Empty(cut.FindAll("ul.pinned-notes"));
        Assert.True(Directory.Exists(Path.Combine(data.Root, PinnedNotesStore.FileName)));
        Assert.Empty(Directory.GetFiles(data.Root, ".pinned.json.*"));
        await OpenMenuAsync(cut);
        Assert.Equal("false", cut.Find(".page-menu button.pin").GetAttribute("aria-checked"));
    }

    // 200: opens the shown note's More actions menu (1130: from the pill in the note's title bar).
    internal static async Task OpenMenuAsync(IRenderedComponent<Main> cut)
    {
        await StaleClick.ClickAsync(cut, "button.page-menu-open");
        Assert.Single(cut.FindAll(".page-menu[role=menu]"));
    }

    // 200: chooses a page action through the More actions menu (the item's class is the action's id).
    // Job 584 AC-13: on an outline note Outline note shows checked; choosing it makes the note prose: the entry is
    // removed, the file is not written and the editor mounts again with outline false.
    [Fact]
    public async Task OutlineNote_Checked_ChoosingItMakesTheNoteProse()
    {
        data.WriteNote("Plan", "# Plan\n- a\n  - b\n");
        new OutlineNotesStore(data.Root).Write(["Plan"]);
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        Assert.Equal(true, js.Calls("ContextEditor.mount")[^1].Arguments[5]);
        await OpenMenuAsync(cut);
        Assert.Equal("true", cut.Find(".page-menu button.outline-note").GetAttribute("aria-checked"));
        Assert.Equal("Outline note", cut.Find(".page-menu button.outline-note").TextContent);
        await StaleClick.ClickAsync(cut, ".page-menu-backdrop");
        int mounts = js.Calls("ContextEditor.mount").Count;

        await ChooseAsync(cut, "outline-note");

        cut.WaitForAssertion(() => Assert.Equal(mounts + 1, js.Calls("ContextEditor.mount").Count), Wait);
        Assert.Equal(false, js.Calls("ContextEditor.mount")[^1].Arguments[5]);
        Assert.Empty(new OutlineNotesStore(data.Root).Read());
        Assert.Equal("# Plan\n- a\n  - b\n", File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
        cut.WaitForAssertion(() => Assert.True(cut.FindComponent<NoteEditor>().Instance.IsReady), Wait);
        Assert.DoesNotContain("outline-note", await MenuIdsAsync(cut));
    }

    // Job 587 AC-8, AC-9: a plain note mounts with its stored collapsed paths; a change the editor reports is stored
    // (the note's file is untouched); a sensitive note always mounts with none, and its reports never reach the store.
    [Fact]
    public async Task CollapsedBullets_MountedAndStored_SensitiveNever()
    {
        data.Keys = FakeKeyStore.Ready();
        data.WriteNote("Plan", "# Plan\n- a\n  - b\n- c\n  - d\n");
        data.WriteSensitive("Secret", "- a\n  - b\n");
        new CollapsedBulletsStore(data.Root).Set("Plan", ["0.0"], new HashSet<string>(["Plan"], StringComparer.Ordinal));
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await Open(cut, js, "Secret");
        Assert.Empty(Assert.IsAssignableFrom<IEnumerable<string>>(js.Calls("ContextEditor.mount")[^1].Arguments[6]));
        await cut.InvokeAsync(() => js.Page().OnCollapsed("[\"0.0\"]"));

        await Open(cut, js, "Plan");
        Assert.Equal(["0.0"], Assert.IsAssignableFrom<IEnumerable<string>>(js.Calls("ContextEditor.mount")[^1].Arguments[6]));
        await cut.InvokeAsync(() => js.Page().OnCollapsed("[\"0.1\",\"0.0\"]"));

        // The store write runs behind Task.Run: wait for the file to show it.
        cut.WaitForAssertion(
            () => Assert.Equal(["0.0", "0.1"], new CollapsedBulletsStore(data.Root).Read().GetValueOrDefault("Plan") ?? []),
            Wait);
        Assert.Equal(["Plan"], new CollapsedBulletsStore(data.Root).Read().Keys);
        Assert.Equal("# Plan\n- a\n  - b\n- c\n  - d\n", File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
        Assert.Empty(cut.FindAll(".main-status.red"));
    }

    // Job 584 AC-13: on a prose note with only its title Outline note shows unchecked; choosing it makes it an outline
    // note and the editor mounts again with outline true.
    [Fact]
    public async Task OutlineNote_EmptyProseNote_ChoosingItMakesAnOutlineNote()
    {
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        Assert.Equal(false, js.Calls("ContextEditor.mount")[^1].Arguments[5]);
        int mounts = js.Calls("ContextEditor.mount").Count;

        await ChooseAsync(cut, "outline-note");

        cut.WaitForAssertion(() => Assert.Equal(mounts + 1, js.Calls("ContextEditor.mount").Count), Wait);
        Assert.Equal(true, js.Calls("ContextEditor.mount")[^1].Arguments[5]);
        Assert.Equal(["Plan"], new OutlineNotesStore(data.Root).Read());
        Assert.Equal("# Plan\n", File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
        cut.WaitForAssertion(() => Assert.True(cut.FindComponent<NoteEditor>().Instance.IsReady), Wait);
        await OpenMenuAsync(cut);
        Assert.Equal("true", cut.Find(".page-menu button.outline-note").GetAttribute("aria-checked"));
    }

    // Job 584 AC-13: a prose note with text has no Outline note item; a new note mounts as an outline note.
    [Fact]
    public async Task OutlineNote_ProseNoteWithText_NoItem_NewNoteIsOutline()
    {
        data.WriteNote("Plan", "# Plan\n\nText\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");

        Assert.DoesNotContain("outline-note", await MenuIdsAsync(cut));
        Assert.Equal(false, js.Calls("ContextEditor.mount")[^1].Arguments[5]);
        Assert.Equal(ActionKind.Done, (await data.Actions!.CreateNote("Ideas").WaitAsync(Wait)).Kind);
        await Open(cut, js, "Ideas");
        Assert.Equal(true, js.Calls("ContextEditor.mount")[^1].Arguments[5]);
    }

    internal static async Task ChooseAsync(IRenderedComponent<Main> cut, string id)
    {
        await OpenMenuAsync(cut);
        await StaleClick.ClickAsync(cut, ".page-menu button." + id);
    }

    // 200: the ids of the menu's items; the menu is closed again afterwards.
    private static async Task<string[]> MenuIdsAsync(IRenderedComponent<Main> cut)
    {
        await OpenMenuAsync(cut);
        string[] ids = cut.FindAll(".page-menu button").Select(b => b.ClassName ?? string.Empty).ToArray();
        await StaleClick.ClickAsync(cut, ".page-menu-backdrop");
        return ids;
    }

    // 1130 AC-4: the page has one More actions pill, last in the note's title bar (right after the formatting toolbar when
    // that shows), and the top bar holds nothing of the menu.
    internal static void AssertPill(IRenderedComponent<Main> cut)
    {
        IElement pill = Assert.Single(cut.FindAll("button.page-menu-open"));
        IElement? bar = pill.Closest(".editor-bar");
        Assert.NotNull(bar);
        Assert.Same(bar.LastElementChild, pill.ParentElement);
        Assert.Equal("page-actions", pill.ParentElement!.ClassName);
        if (bar.QuerySelector(".format-bar") is { } format)
        {
            Assert.Same(format, pill.ParentElement.PreviousElementSibling);
        }

        Assert.Equal("button", pill.GetAttribute("type"));
        Assert.False(pill.HasAttribute("tabindex"));
        Assert.Equal("More actions", pill.GetAttribute("aria-label"));
        Assert.Equal("More actions", pill.GetAttribute("title"));
        Assert.Equal("menu", pill.GetAttribute("aria-haspopup"));
        Assert.Equal("false", pill.GetAttribute("aria-expanded"));
        Assert.Empty(cut.FindAll(".top-bar [class*=page-menu]"));
    }

    // 1130 AC-1, AC-2, AC-4, AC-6: the pill is there on a plain note, today's daily note, a person page and a sensitive
    // note, each with the items it had in the top bar; with no note open or on a page there is none.
    [Fact]
    public async Task MoreActions_PillInTheNoteHeader_OnEveryKindOfNote()
    {
        data.Keys = FakeKeyStore.Ready();
        data.WriteNote("Plan", "# Plan\n");
        data.WriteNote("people", "# people\n");
        data.WriteFile(Path.Combine("people", "Anna.md"), "# Anna\n");
        data.WriteSensitive("Secret", "text\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        Assert.Empty(cut.FindAll("[class*=page-menu]"));

        string[] plain =
        [
            "rename", "delete", "history", "clean-escapes", "pin", "focus", "summarize", "suggest-todos", "new-subpage", "move",
            "outline-note", "open-external", "export", "share", "mark-sensitive",
        ];
        await Open(cut, js, "Plan");
        Assert.NotEmpty(cut.FindAll(".editor-bar .format-bar"));
        AssertPill(cut);
        Assert.Equal(plain, await MenuIdsAsync(cut));

        await Open(cut, js, "people/Anna");
        AssertPill(cut);
        string[] person = await MenuIdsAsync(cut);
        Assert.Equal(plain.Where(id => id is not ("new-subpage" or "move")).ToArray(), person);

        await Open(cut, js, "Secret");
        AssertPill(cut);
        string[] sensitive = await MenuIdsAsync(cut);
        Assert.Equal([.. plain[..8], "make-plain", "lock"], sensitive);

        await TodayAndOpen(cut, js);
        AssertPill(cut);
        string[] today = await MenuIdsAsync(cut);
        Assert.Equal(["end-day", "standup", .. plain], today);

        await StaleClick.ClickAsync(cut, "button.settings-open");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".settings-panel")), Wait);
        Assert.Empty(cut.FindAll("[class*=page-menu]"));
    }

    // 1130 AC-9: at most one of More actions, Search, Capture and Pick a day is open, whichever opens after which; the
    // search key closes the menu too.
    [Fact]
    public async Task MoreActions_AndTheTopBarsPopovers_CloseEachOther()
    {
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        foreach ((string button, string popover) in new[]
        {
            ("button.search-open", ".search-pop"), ("button.capture-open", ".capture-pop"), ("button.day-pick-open", ".day-pick"),
        })
        {
            await OpenMenuAsync(cut);
            await StaleClick.ClickAsync(cut, button);
            Assert.Single(cut.FindAll(popover));
            Assert.Empty(cut.FindAll(".page-menu, .page-menu-backdrop"));
            Assert.Equal("false", cut.Find("button.page-menu-open").GetAttribute("aria-expanded"));

            await OpenMenuAsync(cut);
            Assert.Empty(cut.FindAll(".search-pop, .capture-pop, .day-pick"));
            Assert.Equal("false", cut.Find(button).GetAttribute("aria-expanded"));
            await StaleClick.ClickAsync(cut, ".page-menu-backdrop");
        }

        await OpenMenuAsync(cut);
        await StaleClick.KeyDownAsync(cut, ".page-menu", new KeyboardEventArgs { Key = "u", CtrlKey = true, ShiftKey = true });
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".search-pop")), Wait);
        Assert.Empty(cut.FindAll(".page-menu"));
    }

    // 198 AC-1, 695 AC-1: the layout has exactly one top bar, as its own child right before the main region (on the
    // frame above the cards) and never inside it, whatever the main region shows, in focus mode too.
    [Fact]
    public async Task TopBar_AlwaysAtTheTopOfTheMainRegion()
    {
        data.WriteNote("Plan", "# Plan\n\n#work\n");
        data.WriteNote("inbox", "# inbox\n- 2026-10-28 09:15 call Anna\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        void AssertBox()
        {
            IElement bar = Assert.Single(cut.FindAll(".top-bar"));
            Assert.Equal("layout", bar.ParentElement!.ClassList[0]);
            IElement next = bar.NextElementSibling!;
            Assert.Equal("main", next.TagName.ToLowerInvariant());
            Assert.True(next.ClassList.Contains("current-region"));
            Assert.Empty(cut.Find("main.current-region").QuerySelectorAll(".top-bar"));
            Assert.Empty(cut.FindAll(".capture-box"));
            Assert.Empty(cut.FindAll("input[aria-label=Capture]"));
        }

        AssertBox();
        await RunPalette(cut, "/settings");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".settings-panel")), Wait);
        AssertBox();
        await RunPalette(cut, "/tags");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".tags-panel")), Wait);
        AssertBox();
        await RunPalette(cut, "/tags work");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".tag-panel")), Wait);
        AssertBox();
        await RunPalette(cut, "/triage");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".triage-panel .triage-item")), Wait);
        AssertBox();
        await Open(cut, js, "Plan");
        Assert.Single(cut.FindAll(".note-editor"));
        AssertBox();
        await RunPalette(cut, "/focus");
        cut.WaitForAssertion(() => Assert.True(cut.Find(".layout").ClassList.Contains("focus")), Wait);
        AssertBox();
    }

    // 695 AC-4: the pill shows the bound search key, Cmd on a Mac and Ctrl elsewhere.
    [Theory]
    [InlineData(true, "Cmd+Shift+U")]
    [InlineData(false, "Ctrl+Shift+U")]
    public async Task TopBar_Pill_ShowsTheSearchKey(bool mac, string shown)
    {
        data.IsMac = mac;
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        IElement pill = cut.Find(".top-bar-search > button.search-open");
        Assert.Equal("Search notes", pill.QuerySelector("span.search-open-text")!.TextContent);
        Assert.Equal(shown, pill.QuerySelector("kbd.search-open-key")!.TextContent);
    }

    // 695 AC-4: with the search key saved as Mod+Shift+G in Settings, the pill shows the new key once the settings
    // reload has rendered.
    [Fact]
    public async Task TopBar_Pill_ShowsTheReboundSearchKey()
    {
        const string SearchKey = ".key-binding[data-action=search] button.key";
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        Assert.Equal("Cmd+Shift+U", cut.Find("kbd.search-open-key").TextContent);
        await StaleClick.ClickAsync(cut, "button.settings-open");
        cut.WaitForAssertion(
            () =>
            {
                Assert.Equal(KeyBindings.Actions.Count, cut.FindAll(".key-binding").Count);
                Assert.DoesNotContain("Loading…", cut.Find(".settings-panel").TextContent, StringComparison.Ordinal);
            },
            Wait);

        await StaleClick.ClickAsync(cut, SearchKey);
        cut.WaitForAssertion(() => Assert.Equal(SettingsPanel.PressKeysText, cut.Find(SearchKey).TextContent), Wait);
        await StaleClick.KeyDownAsync(cut, SearchKey, new KeyboardEventArgs { Key = "G", CtrlKey = true, ShiftKey = true });
        cut.WaitForAssertion(() => Assert.Equal("Cmd+Shift+G", cut.Find(SearchKey).TextContent), Wait);
        await data.State!.ReloadsSettled().WaitAsync(Wait);

        cut.WaitForAssertion(() => Assert.Equal("Cmd+Shift+G", cut.Find("kbd.search-open-key").TextContent), Wait);
    }

    // 198 AC-1: no top bar when the data folder can't be read.
    [Fact]
    public async Task TopBar_NotShownWhenTheFolderCantBeRead()
    {
        data.SaveLink(FakeHttpHandler.Link);
        data.FeedClockThrows = new InvalidOperationException("boom");

        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        Assert.Equal("Can't read the data folder.", cut.Find(".failed").TextContent);
        Assert.Empty(cut.FindAll(".top-bar"));
        Assert.Empty(cut.FindAll(".capture-box"));
    }

    // 140 AC-8: with unsaved changes in the open inbox a capture (box or palette) writes nothing and says to save.
    [Theory]
    [InlineData("inbox")]
    [InlineData("Inbox")]
    public async Task Capture_DirtyOpenInbox_RefusedNothingWritten(string name)
    {
        data.WriteNote(name, "# inbox\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, name);
        js.EditUnsavable("# inbox\n\nUnsaved\n");
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName);
        int mounts = js.Calls("ContextEditor.mount").Count;

        await RunPalette(cut, "/capture call Anna");
        IElement status = cut.Find(".main-status");

        Assert.Equal($"Save {name} first.", status.TextContent);
        Assert.True(status.ClassList.Contains("red"));
        Assert.Equal(before, FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName));
        Assert.Equal(mounts, js.Calls("ContextEditor.mount").Count);
    }

    // 140 AC-8: with the inbox open and no unsaved changes the capture is written and the editor is mounted again
    // with the saved text (without taking the focus), so a later save is not refused as changed on disk.
    [Fact]
    public async Task Capture_CleanOpenInbox_RemountsWithTheNewLine_ThenSaves()
    {
        data.WriteNote("inbox", "# inbox\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "inbox");
        int mounts = js.Calls("ContextEditor.mount").Count;
        int focuses = js.Calls("ContextEditor.focus").Count;

        await RunPalette(cut, "/capture call Anna");
        Assert.Equal("Captured.", cut.Find(".main-status").TextContent);

        string captured = "# inbox\n- 2026-10-29 10:05 call Anna\n";
        Assert.Equal(captured, File.ReadAllText(Path.Combine(data.Root, "inbox.md")));
        cut.WaitForAssertion(() => Assert.Equal(mounts + 1, js.Calls("ContextEditor.mount").Count), Wait);
        Assert.Equal(captured, js.MountedText());
        Assert.Equal(focuses, js.Calls("ContextEditor.focus").Count);

        js.Edit(captured + "\nMore\n");
        await StaleClick.KeyDownAsync(cut, ".note-editor", new KeyboardEventArgs { Key = "s", CtrlKey = true });

        cut.WaitForAssertion(() => Assert.Equal("Saved inbox.", cut.Find(".main-status").TextContent), Wait);
        Assert.Equal(captured + "\nMore\n", File.ReadAllText(Path.Combine(data.Root, "inbox.md")));
    }

    // 140 AC-8: with another note open and dirty, the capture is written and that editor is left alone: not
    // mounted again, and its unsaved text still saves.
    [Fact]
    public async Task Capture_OtherDirtyNoteOpen_EditorUntouched()
    {
        data.WriteNote("Plan", "# Plan\n");
        data.WriteNote("inbox", "# inbox\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        js.Edit("# Plan\n\nUnsaved\n");
        int mounts = js.Calls("ContextEditor.mount").Count;

        await RunPalette(cut, "/capture call Anna");

        Assert.Equal("Captured.", cut.Find(".main-status").TextContent);
        Assert.Equal("# inbox\n- 2026-10-29 10:05 call Anna\n", File.ReadAllText(Path.Combine(data.Root, "inbox.md")));
        Assert.Equal("# Plan\n", File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
        Assert.Equal("Plan", cut.Find(".note-title").TextContent);
        Assert.Equal(mounts, js.Calls("ContextEditor.mount").Count);
        Assert.Empty(js.Calls("ContextEditor.destroy"));

        await StaleClick.KeyDownAsync(cut, ".note-editor", new KeyboardEventArgs { Key = "s", CtrlKey = true });

        cut.WaitForAssertion(() => Assert.Equal("Saved Plan.", cut.Find(".main-status").TextContent), Wait);
        Assert.Equal("# Plan\n\nUnsaved\n", File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
    }

    // 140 AC-9: /capture <text> in the palette captures and shows the result in the main status line.
    [Fact]
    public async Task PaletteCapture_WritesAndShowsCaptured()
    {
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await RunPalette(cut, "/capture idea  #work");

        Assert.Equal("# inbox\n- 2026-10-29 10:05 idea  #work\n", File.ReadAllText(Path.Combine(data.Root, "inbox.md")));
        Assert.Equal("Captured.", cut.Find(".main-status").TextContent);
        Assert.True(cut.Find(".main-status").ClassList.Contains("accent"));
        Assert.Empty(cut.FindAll(".capture-status"));
    }

    // 140 AC-9: /capture without text is a red usage line; a refusal shows its red text; both write nothing.
    [Theory]
    [InlineData("/capture", "Type /capture <text>.")]
    [InlineData("/capture   ", "Type /capture <text>.")]
    [InlineData("/capture long", "A capture can be at most 1000 characters.")]
    public async Task PaletteCapture_NoTextOrRefused_RedLineNothingWritten(string line, string text)
    {
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await RunPalette(cut, line.EndsWith("long", StringComparison.Ordinal) ? "/capture " + new string('x', 1001) : line);

        Assert.Equal(text, cut.Find(".main-status").TextContent);
        Assert.True(cut.Find(".main-status").ClassList.Contains("red"));
        Assert.False(Directory.Exists(data.Root));
    }

    // 140 AC-9: the palette lists /capture with its usage and description.
    [Fact]
    public async Task Palette_OffersCapture()
    {
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await StaleClick.KeyDownAsync(cut, ".layout", new KeyboardEventArgs { Key = "k", CtrlKey = true });

        await StaleClick.InputAsync(cut, ".palette-input", new ChangeEventArgs { Value = "/capture" });

        IElement row = cut.FindAll(".palette-row")[0];
        Assert.Equal("/capture <text>", row.QuerySelector(".usage")!.TextContent);
        Assert.Equal("Append a dated line to the inbox", row.QuerySelector(".description")!.TextContent);
    }

    // 164 AC-8: /today creates today's note, opens it in the editor and shows the accent status; an argument is ignored.
    [Theory]
    [InlineData("/today")]
    [InlineData("/today extra words")]
    public async Task PaletteToday_CreatesOpensAndShowsCreated(string line)
    {
        data.AddTodo("call Anna", DesktopFixture.Today);
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await RunPalette(cut, line);

        cut.WaitForAssertion(() => Assert.Equal("2026-10-29", cut.Find(".note-title").TextContent), Wait);
        Assert.Equal(
            "# 2026-10-29\n- ## Appointments\n  - No appointments.\n- ## Todos\n  - call Anna\n",
            File.ReadAllText(Path.Combine(data.Root, "2026-10-29.md")));
        Assert.Equal("Created 2026-10-29", cut.Find(".main-status").TextContent);
        Assert.True(cut.Find(".main-status").ClassList.Contains("accent"));
        cut.WaitForAssertion(() => Assert.Single(js.Calls("ContextEditor.mount")), Wait);
        Assert.False(File.Exists(Path.Combine(data.Root, "2026-10-29 extra words.md")));
    }

    private const string DailyTemplateLine = "template-for:: daily notes\n";

    // A template below the templates note, which has only its heading.
    private void WriteDailyTemplate(string title, string text)
    {
        data.WriteNote(NoteTemplates.FolderName, "# " + NoteTemplates.FolderName + "\n");
        Directory.CreateDirectory(Path.Combine(data.Root, NoteTemplates.FolderName));
        File.WriteAllText(Path.Combine(data.Root, NoteTemplates.FolderName, title + ".md"), text);
    }

    // 1181 AC-4, AC-7: /today with two templates opens the standard note and shows the problem in red.
    [Fact]
    public async Task PaletteToday_TwoTemplates_OpensAndShowsProblemRed()
    {
        WriteDailyTemplate("A", DailyTemplateLine);
        WriteDailyTemplate("B", DailyTemplateLine);
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await RunPalette(cut, "/today");

        cut.WaitForAssertion(() => Assert.Equal("2026-10-29", cut.Find(".note-title").TextContent), Wait);
        cut.WaitForAssertion(
            () => Assert.Equal(
                "Templates A and B are both for daily notes, so 2026-10-29 got the standard sections.",
                cut.Find(".main-status").TextContent),
            Wait);
        Assert.Contains("red", cut.Find(".main-status").ClassList);
        Assert.Single(js.Calls("ContextEditor.mount"));
    }

    // 1181 AC-7: the start note opens and its problem shows in red.
    [Fact]
    public async Task StartNote_TemplateProblem_OpensAndShowsRed()
    {
        WriteDailyTemplate("W", "template-for:: weekly notes\n");
        EditorJs js = new EditorJs(data.Bunit);
        await data.RefreshAsync();
        await data.Actions!.AutoOpenToday();

        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        cut.WaitForAssertion(() => Assert.Equal("2026-10-29", cut.Find(".note-title").TextContent), Wait);
        cut.WaitForAssertion(
            () => Assert.Equal(
                "Template W is for something Context doesn't know, so 2026-10-29 got the standard sections.",
                cut.Find(".main-status").TextContent),
            Wait);
        Assert.Contains("red", cut.Find(".main-status").ClassList);
        Assert.Null(data.State!.TakeStartProblem());
    }

    // 1181 AC-5, AC-9: a refused auto save shows the refusal and keeps the text; edits that keep the line start no save
    // (the first template is gone by then, so a save would go through); an edit that drops the line saves again.
    [Fact]
    public async Task AutoSave_SecondTemplate_RefusedThenHeldUntilTheLineChanges()
    {
        WriteDailyTemplate("A", DailyTemplateLine);
        WriteDailyTemplate("B", "# B\n");
        string path = Path.Combine(data.Root, NoteTemplates.FolderName, "B.md");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "templates/B");
        const string Refused =
            "Template A is already for daily notes, and a graph has only one. Change or remove the template-for:: daily notes line.";

        await js.Change(cut, DailyTemplateLine + "# B\n");
        cut.WaitForAssertion(() => Assert.Equal(1, data.AutoSave.Pending), Wait);
        data.AutoSave.Elapse();

        cut.WaitForAssertion(() => Assert.Equal(Refused, cut.Find(".main-status").TextContent), Wait);
        Assert.Contains("red", cut.Find(".main-status").ClassList);
        Assert.Equal("# B\n", File.ReadAllText(path));
        Assert.Equal(DailyTemplateLine + "# B\n", js.Markdown);

        // A save before leaving the note shows the reason again after another message replaced it.
        NoteEditor editor = cut.FindComponent<NoteEditor>().Instance;
        await cut.InvokeAsync(editor.ShowCloseSaveFailed);
        cut.WaitForAssertion(() => Assert.NotEqual(Refused, cut.Find(".main-status").TextContent), Wait);
        await cut.InvokeAsync(async () => Assert.False(await editor.SaveFirstAsync()));
        cut.WaitForAssertion(() => Assert.Equal(Refused, cut.Find(".main-status").TextContent), Wait);

        File.Delete(Path.Combine(data.Root, NoteTemplates.FolderName, "A.md"));
        await js.Change(cut, DailyTemplateLine + "# B\nmore\n");
        cut.WaitForAssertion(() => Assert.Equal(1, data.AutoSave.Pending), Wait);
        data.AutoSave.Elapse();
        await cut.InvokeAsync(() => { });
        cut.WaitForAssertion(() => Assert.Equal(Refused, cut.Find(".main-status").TextContent), Wait);
        Assert.Equal("# B\n", File.ReadAllText(path));

        await js.Change(cut, "# B\nmore\n");
        cut.WaitForAssertion(() => Assert.Equal(1, data.AutoSave.Pending), Wait);
        data.AutoSave.Elapse();

        cut.WaitForAssertion(() => Assert.Equal("# B\nmore\n", File.ReadAllText(path)), Wait);
        cut.WaitForAssertion(() => Assert.DoesNotContain("Saving", cut.Find(".main-status").TextContent, StringComparison.Ordinal), Wait);

        // A save in the held step would have kept "# B" as a version and the declaring text as a second one.
        Assert.True(data.Notes!.TryFind("templates/B", out NoteInfo? note));
        string id = Assert.Single(data.State!.HistoryStore.Versions(note!)).Id;
        Assert.True(data.State.HistoryStore.TryRead(note!, id, out byte[]? kept));
        Assert.Equal("# B\n", System.Text.Encoding.UTF8.GetString(kept!));
    }

    // 164 AC-8: an existing daily note opens as it is, with no "Created" line.
    [Fact]
    public async Task PaletteToday_Existing_OpensUnchanged()
    {
        data.WriteNote("2026-10-29", "# mine\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await RunPalette(cut, "/today");

        cut.WaitForAssertion(() => Assert.Equal("2026-10-29", cut.Find(".note-title").TextContent), Wait);
        cut.WaitForAssertion(() => Assert.Single(js.Calls("ContextEditor.mount")), Wait);
        Assert.Equal("# mine\n", File.ReadAllText(Path.Combine(data.Root, "2026-10-29.md")));
        Assert.DoesNotContain("Created", cut.Find(".main-status").TextContent, StringComparison.Ordinal);
    }

    // 164 AC-8: with unsaved changes it asks first and writes nothing until the user discards them.
    [Fact]
    public async Task PaletteToday_DirtyEditor_AsksFirst()
    {
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        js.EditUnsavable("# Plan\n\nUnsaved\n");

        await RunPalette(cut, "/today");

        cut.WaitForAssertion(
            () => Assert.Equal("Discard changes to Plan?", cut.Find("[role=dialog] .question").TextContent), Wait);
        Assert.False(File.Exists(Path.Combine(data.Root, "2026-10-29.md")));
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");
        cut.WaitForAssertion(() => Assert.Equal("2026-10-29", cut.Find(".note-title").TextContent), Wait);
        Assert.True(File.Exists(Path.Combine(data.Root, "2026-10-29.md")));
        Assert.Equal("Created 2026-10-29", cut.Find(".main-status").TextContent);
    }

    // 164 AC-8: a write failure shows the fixed red line and opens nothing.
    [Fact]
    public async Task PaletteToday_WriteFails_RedLine()
    {
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        string path = Path.Combine(data.Root, "2026-10-29.md");
        data.Actions!.BeforeWrite = () => Directory.CreateDirectory(path);

        await RunPalette(cut, "/today");

        cut.WaitForAssertion(
            () => Assert.Equal("Can't write 2026-10-29. Nothing was done.", cut.Find(".main-status").TextContent), Wait);
        Assert.True(cut.Find(".main-status").ClassList.Contains("red"));
        Assert.Empty(js.Calls("ContextEditor.mount"));
        Assert.False(File.Exists(path));
    }

    // 164 AC-8: a sensitive daily note opens through the unlock flow, never rewritten.
    [Fact]
    public async Task PaletteToday_SensitiveNote_OpensThroughUnlock()
    {
        data.Keys = FakeKeyStore.Ready();
        data.WriteSensitive("2026-10-29", "# secret day\n");
        data.Keys.AgreeThrows = true;
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        byte[] before = File.ReadAllBytes(Path.Combine(data.Root, "2026-10-29.ctxs"));

        await RunPalette(cut, "/today");

        cut.WaitForAssertion(() => Assert.Equal("Can't unlock 2026-10-29.", cut.Find(".unreadable").TextContent), Wait);
        Assert.Equal(1, data.Keys.Agrees);
        Assert.Equal(before, File.ReadAllBytes(Path.Combine(data.Root, "2026-10-29.ctxs")));
        Assert.False(File.Exists(Path.Combine(data.Root, "2026-10-29.md")));
    }

    // 172 AC-8: /briefing creates today's briefing, opens it and shows the accent status; an argument is ignored.
    [Theory]
    [InlineData("/briefing")]
    [InlineData("/briefing extra words")]
    public async Task PaletteBriefing_CreatesOpensAndShowsCreated(string line)
    {
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await RunPalette(cut, line);

        cut.WaitForAssertion(() => Assert.Equal("Created briefings/2026-10-29", cut.Find(".main-status").TextContent), Wait);
        Assert.True(cut.Find(".main-status").ClassList.Contains("accent"));
        cut.WaitForAssertion(() => Assert.Single(js.Calls("ContextEditor.mount")), Wait);
        Assert.StartsWith(
            "# 2026-10-29\n\n## Appointments\n",
            File.ReadAllText(Path.Combine(data.Root, "briefings", "2026-10-29.md")),
            StringComparison.Ordinal);
        Assert.Null(data.State!.TakeBriefing());
        Assert.False(File.Exists(Path.Combine(data.Root, "briefings", "2026-10-29 extra words.md")));
    }

    // 172 AC-8: with unsaved changes it asks first and writes nothing until the user discards them.
    [Fact]
    public async Task PaletteBriefing_DirtyEditor_AsksFirst()
    {
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        js.EditUnsavable("# Plan\n\nUnsaved\n");

        await RunPalette(cut, "/briefing");

        cut.WaitForAssertion(
            () => Assert.Equal("Discard changes to Plan?", cut.Find("[role=dialog] .question").TextContent), Wait);
        Assert.False(File.Exists(Path.Combine(data.Root, "briefings.md")));
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");
        cut.WaitForAssertion(() => Assert.Equal("Created briefings/2026-10-29", cut.Find(".main-status").TextContent), Wait);
        Assert.True(File.Exists(Path.Combine(data.Root, "briefings", "2026-10-29.md")));
        cut.WaitForAssertion(() => Assert.Equal(2, js.Calls("ContextEditor.mount").Count), Wait);
    }

    // 172 AC-8: keeping the unsaved changes writes nothing.
    [Fact]
    public async Task PaletteBriefing_DirtyEditor_KeepWritesNothing()
    {
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        js.EditUnsavable("# Plan\n\nUnsaved\n");

        await RunPalette(cut, "/briefing");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[role=dialog] button.cancel")), Wait);
        await StaleClick.ClickAsync(cut, "[role=dialog] button.cancel");

        Assert.False(File.Exists(Path.Combine(data.Root, "briefings.md")));
        Assert.Equal("Plan", cut.Find(".note-title").TextContent);
    }

    // 172 AC-8: a sensitive briefings note and a failed write show the fixed red lines and open nothing.
    [Fact]
    public async Task PaletteBriefing_SensitiveAndFailure_RedLines()
    {
        data.WriteFile("briefings.ctxs", "{\"v\":1,\"text\":\"c2VhbGVk\"}");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await RunPalette(cut, "/briefing");

        cut.WaitForAssertion(
            () => Assert.Equal("briefings is sensitive, so no briefing can be written.", cut.Find(".main-status").TextContent), Wait);
        Assert.True(cut.Find(".main-status").ClassList.Contains("red"));

        File.Delete(Path.Combine(data.Root, "briefings.ctxs"));
        data.WriteNote("briefings", "# briefings\n");
        data.WriteFile("briefings", "a file where the folder goes");
        await RunPalette(cut, "/briefing");

        cut.WaitForAssertion(
            () => Assert.Equal("Can't write briefings/2026-10-29.", cut.Find(".main-status").TextContent), Wait);
        Assert.True(cut.Find(".main-status").ClassList.Contains("red"));
        Assert.Empty(js.Calls("ContextEditor.mount"));
    }

    // 172 AC-8: the palette lists /briefing with its hint.
    [Fact]
    public async Task Palette_OffersBriefing()
    {
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await StaleClick.KeyDownAsync(cut, ".layout", new KeyboardEventArgs { Key = "k", CtrlKey = true });

        await StaleClick.InputAsync(cut, ".palette-input", new ChangeEventArgs { Value = "/briefing" });

        IElement row = cut.FindAll(".palette-row")[0];
        Assert.Equal("/briefing", row.QuerySelector(".usage")!.TextContent);
        Assert.Equal("Open today's briefing", row.QuerySelector(".description")!.TextContent);
    }

    // 172 AC-7: a briefing the automatic write offers opens when no note has unsaved changes.
    [Fact]
    public async Task OfferedBriefing_CleanEditor_Opens()
    {
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");

        ActionResult result = await data.Actions!.AutoBriefing();

        Assert.Equal(ActionReason.None, result.Reason);
        cut.WaitForAssertion(() => Assert.Equal(2, js.Calls("ContextEditor.mount").Count), Wait);
        cut.WaitForAssertion(() => Assert.NotEqual("Plan", cut.Find(".note-title").TextContent), Wait);
        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Null(data.State!.TakeBriefing());
    }

    // 172 AC-7: a briefing offered before Main renders (the start-up call) opens on the first render.
    [Fact]
    public async Task OfferedBriefing_BeforeRender_OpensFirst()
    {
        EditorJs js = new EditorJs(data.Bunit);
        await data.RefreshAsync();
        await data.Actions!.AutoBriefing();

        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        cut.WaitForAssertion(() => Assert.Single(js.Calls("ContextEditor.mount")), Wait);
        Assert.Null(data.State!.TakeBriefing());
    }

    // 172 AC-7: with unsaved changes the editor is left alone and the accent status points to /briefing.
    [Fact]
    public async Task OfferedBriefing_DirtyEditor_ShowsReadyStatus()
    {
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        js.Edit("# Plan\n\nUnsaved\n");

        await data.Actions!.AutoBriefing();

        cut.WaitForAssertion(
            () => Assert.Equal(
                "Today's briefing is ready: briefings/2026-10-29. Type /briefing to open it.",
                cut.Find(".main-status").TextContent),
            Wait);
        Assert.True(cut.Find(".main-status").ClassList.Contains("accent"));
        Assert.Equal("Plan", cut.Find(".note-title").TextContent);
        Assert.Single(js.Calls("ContextEditor.mount"));
        Assert.Empty(cut.FindAll("[role=dialog]"));
    }

    // 216 AC-4: today's note offered at start (before Main renders) opens in the editor on the first snapshot.
    [Fact]
    public async Task StartNote_OfferedBeforeRender_OpensTodaysNote()
    {
        EditorJs js = new EditorJs(data.Bunit);
        await data.RefreshAsync();
        await data.Actions!.AutoOpenToday();

        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        cut.WaitForAssertion(() => Assert.Equal("2026-10-29", cut.Find(".note-title").TextContent), Wait);
        cut.WaitForAssertion(() => Assert.Single(js.Calls("ContextEditor.mount")), Wait);
        Assert.Equal(File.ReadAllText(Path.Combine(data.Root, "2026-10-29.md")), js.MountedText());
        Assert.Empty(cut.FindAll("p.no-note"));
        Assert.Null(data.State!.TakeStartNote());
    }

    // 216 AC-4: an offer raised after Main rendered (the existing note: the refresh tells Main) opens it too.
    [Fact]
    public async Task StartNote_OfferedAfterRender_Opens()
    {
        data.WriteNote("2026-10-29", "# mine\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        Assert.Single(cut.FindAll("p.no-note"));

        await data.Actions!.AutoOpenToday();

        cut.WaitForAssertion(() => Assert.Equal("2026-10-29", cut.Find(".note-title").TextContent), Wait);
        cut.WaitForAssertion(() => Assert.Equal("# mine\n", js.MountedText()), Wait);
        Assert.Null(data.State!.TakeStartNote());
    }

    // 216 AC-4: with another note open, the offer is dropped and that note stays open.
    [Fact]
    public async Task StartNote_AnotherNoteOpen_OfferDropped()
    {
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");

        await data.Actions!.AutoOpenToday();

        cut.WaitForAssertion(() => Assert.Null(data.State!.TakeStartNote()), Wait);
        Assert.Equal("Plan", cut.Find(".note-title").TextContent);
        Assert.Single(js.Calls("ContextEditor.mount"));
        Assert.True(File.Exists(Path.Combine(data.Root, "2026-10-29.md")));
    }

    // 216 AC-4: with a page shown and no note open, the offer is dropped and the page stays.
    [Fact]
    public async Task StartNote_PageShown_OfferDropped()
    {
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await StaleClick.ClickAsync(cut, "button.settings-open");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".settings-panel")), Wait);

        await data.Actions!.AutoOpenToday();

        cut.WaitForAssertion(() => Assert.Null(data.State!.TakeStartNote()), Wait);
        Assert.Single(cut.FindAll(".settings-panel"));
        Assert.Empty(js.Calls("ContextEditor.mount"));
    }

    // 216 AC-4: a failed start write offers nothing; the placeholder stays.
    [Fact]
    public async Task StartNote_WriteFails_NothingOpens()
    {
        EditorJs js = new EditorJs(data.Bunit);
        await data.RefreshAsync();
        data.Actions!.BeforeWrite = () => Directory.CreateDirectory(Path.Combine(data.Root, "2026-10-29.md"));
        ActionResult result = await data.Actions.AutoOpenToday();
        Assert.Equal(ActionKind.Failed, result.Kind);

        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("p.no-note")), Wait);
        Assert.Empty(js.Calls("ContextEditor.mount"));
    }

    // 216 AC-4: a briefing offered after today's note opened at start still opens as before.
    [Fact]
    public async Task StartNote_ThenBriefing_BriefingOpens()
    {
        EditorJs js = new EditorJs(data.Bunit);
        await data.RefreshAsync();
        await data.Actions!.AutoOpenToday();
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        cut.WaitForAssertion(() => Assert.Equal("2026-10-29", cut.Find(".note-title").TextContent), Wait);
        cut.WaitForAssertion(() => Assert.True(cut.FindComponent<NoteEditor>().Instance.IsReady), Wait);

        ActionResult briefing = await data.Actions.AutoBriefing();

        Assert.Equal(ActionReason.None, briefing.Reason);
        cut.WaitForAssertion(() => Assert.Equal(2, js.Calls("ContextEditor.mount").Count), Wait);
        Assert.Equal("briefings/2026-10-29", js.MountedName());
    }

    private const string ChangelogNoteName = "Changelog/Changelog 0.6.0";

    private static ShippedChangelog Release() => new("0.6.0", "# Changelog\n\n## 0.6.0\n\n- New things.\n");

    // 1062 AC-1: at a new release's first start the changelog note opens instead of today's note.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ChangelogNote_NewRelease_Opens(bool offeredBeforeRender)
    {
        data.Changelog = Release();
        EditorJs js = new EditorJs(data.Bunit);
        await data.RefreshAsync();
        if (offeredBeforeRender)
        {
            await data.Actions!.AutoOpenToday();
        }

        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        if (!offeredBeforeRender)
        {
            await data.Actions!.AutoOpenToday();
        }

        ChangelogShown(cut);
        Assert.Equal(ChangelogNoteName, js.MountedName());
        Assert.Equal("# Changelog 0.6.0\n\n- New things.\n", js.MountedText());
        Assert.Single(js.Calls("ContextEditor.mount"));
        Assert.True(File.Exists(Path.Combine(data.Root, "2026-10-29.md")));
    }

    // 1062 AC-9: the briefing is written but doesn't replace the changelog note, whether both offers arrive before
    // Main's first render, after it, or one on each side.
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task ChangelogNote_ThenBriefing_StaysOpenWithReadyStatus(bool noteBeforeRender, bool briefingBeforeRender)
    {
        data.Changelog = Release();
        EditorJs js = new EditorJs(data.Bunit);
        await data.RefreshAsync();
        if (noteBeforeRender)
        {
            await data.Actions!.AutoOpenToday();
        }

        if (briefingBeforeRender)
        {
            await data.Actions!.AutoBriefing();
        }

        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        if (!noteBeforeRender)
        {
            await data.Actions!.AutoOpenToday();
        }

        ChangelogShown(cut);
        if (!briefingBeforeRender)
        {
            await data.Actions!.AutoBriefing();
        }

        cut.WaitForAssertion(
            () => Assert.Equal(Main.BriefingReadyText("briefings/2026-10-29"), cut.Find(".main-status").TextContent), Wait);
        Assert.True(File.Exists(Path.Combine(data.Root, "briefings", "2026-10-29.md")));
        Assert.Equal(ChangelogNoteName, js.MountedName());
        Assert.Single(js.Calls("ContextEditor.mount"));
        Assert.Null(data.State!.TakeBriefing());
    }

    // 1062 AC-9: both offers wait before the first snapshot; the briefing doesn't open ahead of the changelog note.
    [Fact]
    public async Task ChangelogNote_AndBriefing_BeforeFirstSnapshot_StaysOpenWithReadyStatus()
    {
        data.WriteNote("Changelog", "# Changelog\n");
        data.WriteFile(ChangelogNoteName + ".md", "# Changelog 0.6.0\n\n- New things.\n");
        data.WriteFile("briefings/2026-10-29.md", "# 2026-10-29\n");
        EditorJs js = new EditorJs(data.Bunit);
        DesktopState state = data.CreateState();
        state.OfferChangelogNote(ChangelogNoteName);
        state.OfferBriefing("briefings/2026-10-29");

        IRenderedComponent<Main> cut = data.Bunit.Render<Main>();
        await data.RefreshAsync();

        ChangelogShown(cut);
        cut.WaitForAssertion(
            () => Assert.Equal(Main.BriefingReadyText("briefings/2026-10-29"), cut.Find(".main-status").TextContent), Wait);
        Assert.Equal(ChangelogNoteName, js.MountedName());
        Assert.Single(js.Calls("ContextEditor.mount"));
    }

    private static void ChangelogShown(IRenderedComponent<Main> cut)
    {
        cut.WaitForAssertion(() => Assert.Equal("Changelog 0.6.0", cut.Find(".note-title").TextContent), Wait);
        cut.WaitForAssertion(() => Assert.True(cut.FindComponent<NoteEditor>().Instance.IsReady), Wait);
    }

    private static async Task RunPalette(IRenderedComponent<Main> cut, string line)
    {
        await StaleClick.KeyDownAsync(cut, ".layout", new KeyboardEventArgs { Key = "K", CtrlKey = true });
        await StaleClick.InputAsync(cut, ".palette-input", new ChangeEventArgs { Value = line });
        await StaleClick.KeyDownAsync(cut, ".palette-input", new KeyboardEventArgs { Key = "Enter" });
    }

    // 156 AC-10, AC-11: a mention opens the person page (creating people and the page), whose PersonPanel sits
    // above the links panel and lists the mentioning note; that note's button opens it again.
    [Fact]
    public async Task Mention_OpensPersonPage_PanelAboveLinks()
    {
        data.WriteNote("Plan", "Call @[Anna] about [[Other]]\n");
        data.WriteNote("Other", "x\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        Assert.Empty(cut.FindAll(".person-panel"));
        int mounts = js.Calls("ContextEditor.mount").Count;

        await cut.InvokeAsync(() => js.Page().OnPerson("@[Anna]", false));

        cut.WaitForAssertion(() => Assert.Equal("Anna", cut.Find(".note-title").TextContent), Wait);
        cut.WaitForAssertion(() => Assert.Equal(mounts + 1, js.Calls("ContextEditor.mount").Count), Wait);
        Assert.Equal("# people\n", File.ReadAllText(Path.Combine(data.Root, "people.md")));
        Assert.Equal("# Anna\n\naliases::\naffiliation::\nrole::\n", File.ReadAllText(Path.Combine(data.Root, "people", "Anna.md")));
        cut.WaitForAssertion(() => Assert.Equal(
            ["Plan"], cut.FindAll(".person-panel .note-button").Select(b => b.TextContent).ToArray()), Wait);
        Assert.Equal("Mentioned in", cut.Find(".person-panel h2").TextContent);
        IElement region = cut.Find(".note-area");
        int person = region.Children.Index().Single(c => c.Item.ClassList.Contains("person-panel")).Index;
        Assert.True(region.Children.Index().Single(c => c.Item.ClassList.Contains("note-editor")).Index < person);
        Assert.True(person < region.Children.Index().Single(c => c.Item.ClassList.Contains("links-panel")).Index);

        await Click(cut, () => cut.Find(".person-panel .note-button"));

        cut.WaitForAssertion(() => Assert.Equal("Plan", cut.Find(".note-title").TextContent), Wait);
        Assert.Empty(cut.FindAll(".person-panel"));
    }

    // 156 AC-10: with unsaved changes a mention asks to discard first; nothing is created until the user agrees,
    // and keeping the edits creates nothing.
    [Fact]
    public async Task Mention_DirtyEditor_AsksFirst()
    {
        data.WriteNote("Plan", "@[Anna]\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        js.EditUnsavable("@[Anna]\n\nUnsaved\n");

        await cut.InvokeAsync(() => js.Page().OnPerson("@[Anna]", false));

        Assert.Equal("Discard changes to Plan?", cut.Find("[role=dialog] .question").TextContent);
        Assert.False(File.Exists(Path.Combine(data.Root, "people.md")));
        await StaleClick.ClickAsync(cut, "[role=dialog] button.cancel");
        Assert.Equal("Plan", cut.Find(".note-title").TextContent);
        Assert.False(File.Exists(Path.Combine(data.Root, "people.md")));

        await cut.InvokeAsync(() => js.Page().OnPerson("@[Anna]", false));
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");

        cut.WaitForAssertion(() => Assert.Equal("Anna", cut.Find(".note-title").TextContent), Wait);
        Assert.Equal("# Anna\n\naliases::\naffiliation::\nrole::\n", File.ReadAllText(Path.Combine(data.Root, "people", "Anna.md")));
    }

    // 233 AC-8: a click on a link to a missing note saves the open note first, then creates the note and opens it
    // with the accent "Created <name>".
    [Fact]
    public async Task MissingLink_SavesFirst_CreatesAndOpens()
    {
        data.WriteNote("Plan", "# Plan\n\nSee [[New topic]]\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        await js.Change(cut, "# Plan\n\nSee [[New topic]] soon\n");

        await cut.InvokeAsync(() => js.Page().OnLink("[[New topic]]", false));

        cut.WaitForAssertion(() => Assert.Equal("New topic", cut.Find(".note-title").TextContent), Wait);
        cut.WaitForAssertion(() => Assert.Equal("New topic", cut.FindComponent<NoteEditor>().Instance.Name), Wait);
        cut.WaitForAssertion(() => Assert.Equal("Created New topic", cut.Find(".main-status").TextContent), Wait);
        Assert.True(cut.Find(".main-status").ClassList.Contains("accent"));
        Assert.Equal("# Plan\n\nSee [[New topic]] soon\n", File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
        Assert.Equal("# New topic\n", File.ReadAllText(Path.Combine(data.Root, "New topic.md")));
        Assert.Empty(cut.FindAll("[role=dialog]"));
    }

    // 233 AC-9: a refused creation shows the red one-line refusal, keeps Plan open and writes no file.
    [Fact]
    public async Task MissingLink_Invalid_RedLineKeepsPlan()
    {
        data.WriteNote("Plan", "# Plan\n\nSee [[a:b]]\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName);
        int mounts = js.Calls("ContextEditor.mount").Count;

        await cut.InvokeAsync(() => js.Page().OnLink("[[a:b]]", false));

        cut.WaitForAssertion(() => Assert.Equal(
            "A note title can't contain / \\ : or control characters.", cut.Find(".main-status").TextContent), Wait);
        Assert.True(cut.Find(".main-status").ClassList.Contains("red"));
        Assert.Equal("Plan", cut.Find(".note-title").TextContent);
        Assert.Equal(mounts, js.Calls("ContextEditor.mount").Count);
        Assert.Equal(before, FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName));
    }

    // 233 AC-10: when the open note's save fails the click asks to discard first; Keep editing creates nothing and
    // Discard creates and opens the note.
    [Fact]
    public async Task MissingLink_SaveFails_AsksFirst()
    {
        data.WriteNote("Plan", "# Plan\n\nSee [[New topic]]\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        js.EditUnsavable("# Plan\n\nUnsaved\n");

        await cut.InvokeAsync(() => js.Page().OnLink("[[New topic]]", false));

        cut.WaitForAssertion(() => Assert.Equal("Discard changes to Plan?", cut.Find("[role=dialog] .question").TextContent), Wait);
        Assert.False(File.Exists(Path.Combine(data.Root, "New topic.md")));
        await StaleClick.ClickAsync(cut, "[role=dialog] button.cancel");
        Assert.Equal("Plan", cut.Find(".note-title").TextContent);
        Assert.False(File.Exists(Path.Combine(data.Root, "New topic.md")));

        await cut.InvokeAsync(() => js.Page().OnLink("[[New topic]]", false));
        cut.WaitForAssertion(() => Assert.Equal("Discard changes to Plan?", cut.Find("[role=dialog] .question").TextContent), Wait);
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");

        cut.WaitForAssertion(() => Assert.Equal("New topic", cut.Find(".note-title").TextContent), Wait);
        cut.WaitForAssertion(() => Assert.Equal("Created New topic", cut.Find(".main-status").TextContent), Wait);
        Assert.Equal("# New topic\n", File.ReadAllText(Path.Combine(data.Root, "New topic.md")));
        Assert.Equal("# Plan\n\nSee [[New topic]]\n", File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
    }

    // 1170 AC-1, AC-3, AC-6: a link with a # to no note asks which one to create and writes nothing until a button is
    // chosen; each button creates and opens exactly its note.
    [Theory]
    [InlineData("[[C# notes]]", "C# notes", "C", true)]
    [InlineData("[[C# notes]]", "C# notes", "C", false)]
    [InlineData("[[Ghost#Next steps]]", "Ghost#Next steps", "Ghost", true)]
    [InlineData("[[Ghost#Next steps]]", "Ghost#Next steps", "Ghost", false)]
    public async Task HashLink_Asks_CreatesTheChosenNote(string link, string whole, string part, bool first)
    {
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenLinkPlan(link);
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName);

        await AskHashLink(cut, js, link, "No note for this link yet. Which one do you want to create?",
            $"Create \"{whole}\"", $"Create \"{part}\"", "Cancel");

        AssertFocused<ConfirmDialog>(cut, "cancelButton");
        Assert.Equal(before, FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName));
        string chosen = first ? whole : part;
        await StaleClick.ClickAsync(cut, first ? "[role=dialog] button.confirm" : "[role=dialog] button.second");
        WaitForCreated(cut, chosen);
        Assert.Equal(new[] { "Plan.md", chosen + ".md" }.Order(StringComparer.Ordinal), RootNotes());
        Assert.Equal($"# {chosen}\n", File.ReadAllText(Path.Combine(data.Root, chosen + ".md")));
    }

    // 1170 AC-3: once C# notes exists, the same link opens it without a question.
    [Fact]
    public async Task HashLink_AfterCreate_OpensWithoutAsking()
    {
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenLinkPlan("[[C# notes]]");
        await AskHashLink(cut, js, "[[C# notes]]");
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");
        WaitForCreated(cut, "C# notes");
        await Open(cut, js, "Plan");

        await cut.InvokeAsync(() => js.Page().OnLink("[[C# notes]]", false));

        cut.WaitForAssertion(() => Assert.Equal("C# notes", cut.Find(".note-title").TextContent), Wait);
        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Equal(["C# notes.md", "Plan.md"], RootNotes());
    }

    // 1170 AC-4: Cancel and Esc close the question and change no note.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task HashLink_CancelOrEsc_ChangesNothing(bool esc)
    {
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenLinkPlan("[[C# notes]]");
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName);
        await AskHashLink(cut, js, "[[C# notes]]");

        if (esc)
        {
            await StaleClick.KeyDownAsync(cut, "[role=dialog]", new KeyboardEventArgs { Key = "Escape" });
        }
        else
        {
            await StaleClick.ClickAsync(cut, "[role=dialog] button.cancel");
        }

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[role=dialog]")), Wait);
        Assert.Equal("Plan", cut.Find(".note-title").TextContent);
        Assert.Equal(before, FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName));
    }

    // 1170 AC-7: one allowed name gives the shorter question with that name's button and Cancel, and it is created.
    [Theory]
    [InlineData("[[Ghost#Step 1: go]]", "Ghost")]
    [InlineData("[[CON#x]]", "CON#x")]
    public async Task HashLink_OneAllowedName_OffersOnlyThat(string link, string name)
    {
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenLinkPlan(link);

        await AskHashLink(cut, js, link, "No note for this link yet. Do you want to create it?", $"Create \"{name}\"", "Cancel");
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");

        WaitForCreated(cut, name);
        Assert.Equal(new[] { "Plan.md", name + ".md" }.Order(StringComparer.Ordinal), RootNotes());
    }

    // 1170 AC-8: no allowed name: no dialog, a red line with the reason, no file changed.
    [Fact]
    public async Task HashLink_NothingAllowed_RedLine()
    {
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenLinkPlan("[[.a#b]]");
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName);

        await cut.InvokeAsync(() => js.Page().OnLink("[[.a#b]]", false));

        cut.WaitForAssertion(() => Assert.Equal(
            "No note was created. A note title can't start with a dot.", cut.Find(".main-status").TextContent), Wait);
        Assert.Contains("red", cut.Find(".main-status").ClassList);
        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Equal(before, FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName));
    }

    // 1170 AC-9: a note the snapshot has (C for [[C# notes]]) and one only on disk so far both open without a question.
    [Theory]
    [InlineData("C", true)]
    [InlineData("C", false)]
    [InlineData("C# notes", false)]
    public async Task HashLink_NoteExists_OpensWithoutAsking(string name, bool known)
    {
        if (known)
        {
            data.WriteNote(name, "# Mine\n");
        }

        (IRenderedComponent<Main> cut, EditorJs js) = await OpenLinkPlan("[[C# notes]]");
        if (!known)
        {
            data.WriteNote(name, "# Mine\n");
        }

        await cut.InvokeAsync(() => js.Page().OnLink("[[C# notes]]", false));

        cut.WaitForAssertion(() => Assert.Equal(name, cut.Find(".note-title").TextContent), Wait);
        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Equal(new[] { "Plan.md", name + ".md" }.Order(StringComparer.Ordinal), RootNotes());
        Assert.Equal("# Mine\n", File.ReadAllText(Path.Combine(data.Root, name + ".md")));
    }

    // 1170 AC-10: the question and Cancel start no save; auto save goes on under the question and creates no note.
    [Fact]
    public async Task HashLink_Question_StartsNoSave_AutoSaveGoesOn()
    {
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenLinkPlan("[[C# notes]]");
        string path = Path.Combine(data.Root, "Plan.md");
        string before = File.ReadAllText(path);
        await js.Change(cut, "# Plan\n\nTyped [[C# notes]]\n");
        cut.WaitForAssertion(() => Assert.Equal(1, data.AutoSave.Pending), Wait);

        await AskHashLink(cut, js, "[[C# notes]]");
        await StaleClick.ClickAsync(cut, "[role=dialog] button.cancel");
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[role=dialog]")), Wait);
        Assert.Equal(before, File.ReadAllText(path));
        Assert.True(await cut.InvokeAsync(() => cut.FindComponent<NoteEditor>().Instance.IsDirtyAsync()));
        Assert.Equal(1, data.AutoSave.Pending);

        await AskHashLink(cut, js, "[[C# notes]]");
        data.AutoSave.Elapse();

        cut.WaitForAssertion(() => Assert.Equal("Saved.", cut.Find(".main-status").TextContent), Wait);
        Assert.Equal("# Plan\n\nTyped [[C# notes]]\n", File.ReadAllText(path));
        Assert.Single(cut.FindAll("[role=dialog] .question"));
        Assert.Equal(["Plan.md"], RootNotes());
    }

    // 1170 AC-10: after a choice a failed save asks to discard first: Cancel creates nothing, Discard creates the chosen
    // note.
    [Theory]
    [InlineData("C# notes", "confirm")]
    [InlineData("C", "second")]
    public async Task HashLink_SaveFails_DiscardCreatesTheChosenNote(string name, string button)
    {
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenLinkPlan("[[C# notes]]");
        js.EditUnsavable("# Plan\n\nUnsaved\n");

        foreach (string answer in new[] { "cancel", "confirm" })
        {
            await AskHashLink(cut, js, "[[C# notes]]");
            await StaleClick.ClickAsync(cut, "[role=dialog] button." + button);
            cut.WaitForAssertion(() => Assert.Equal("Discard changes to Plan?", cut.Find("[role=dialog] .question").TextContent), Wait);
            Assert.Equal(["Plan.md"], RootNotes());
            await StaleClick.ClickAsync(cut, "[role=dialog] button." + answer);
            cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[role=dialog]")), Wait);
        }

        WaitForCreated(cut, name);
        Assert.Equal(new[] { "Plan.md", name + ".md" }.Order(StringComparer.Ordinal), RootNotes());
    }

    // 1170: closing the window while the question shows, with a save that fails: the discard question takes its place, so
    // Cancel keeps the window open and Discard closes it, and no note is created.
    [Fact]
    public async Task HashLink_WindowCloseSaveFails_DiscardQuestionReplacesIt()
    {
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenLinkPlan("[[C# notes]]");
        await js.Change(cut, "# Plan\n\nMine [[C# notes]]\n");
        data.WriteNote("Plan", "# Plan\n\nElsewhere\n");

        foreach (string answer in new[] { "cancel", "confirm" })
        {
            await AskHashLink(cut, js, "[[C# notes]]");
            Assert.True(data.Guard.Closing());
            cut.WaitForAssertion(() => Assert.Equal(
                ["Discard changes to Plan?"], cut.FindAll("[role=dialog] .question").Select(q => q.TextContent).ToArray()), Wait);
            Assert.Equal(0, data.CloseCalls);
            await StaleClick.ClickAsync(cut, "[role=dialog] button." + answer);
            cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[role=dialog]")), Wait);
        }

        Assert.Equal(1, data.CloseCalls);
        Assert.Equal(["Plan.md"], RootNotes());
    }

    // 1170 AC-13: the labels are the exact names, without .md, encoded. The names hold markup that every OS allows in a
    // file name (no < or >).
    [Fact]
    public async Task HashLink_Labels_AreTheExactEncodedNames()
    {
        const string Link = "[[ A &amp; B#x &lt;b&gt; y.md ]]";
        (IRenderedComponent<Main> cut, EditorJs js) = await OpenLinkPlan(Link);

        await AskHashLink(cut, js, Link, null, "Create \"A &amp; B#x &lt;b&gt; y\"", "Create \"A &amp; B\"", "Cancel");

        Assert.Empty(cut.FindAll("[role=dialog] button *"));
        Assert.Single(cut.FindAll("[role=dialog] .dialog-buttons.wrap-labels"));
    }

    // 1170 AC-13: a long name wraps inside the dialog and is never cut, also not by the corners: the radius is fixed, as
    // the pill's would grow with the lines.
    [Fact]
    public void AppCss_WrapLabels_WrapsAndNeverCuts()
    {
        string css = File.ReadAllText(Path.Combine(RepoFiles.Root(), RepoFiles.DesktopFolder, "wwwroot", "app.css"));
        int at = css.IndexOf("\n.dialog-buttons.wrap-labels button {", StringComparison.Ordinal);
        Assert.True(at >= 0);
        string rule = css[at..css.IndexOf('}', at)];

        Assert.Contains("max-width: 100%;", rule, StringComparison.Ordinal);
        Assert.Contains("overflow-wrap: anywhere;", rule, StringComparison.Ordinal);
        Assert.Contains("white-space: pre-wrap;", rule, StringComparison.Ordinal);
        Assert.Contains("border-radius: 14px;", rule, StringComparison.Ordinal);
        Assert.DoesNotContain("ellipsis", rule, StringComparison.Ordinal);
        Assert.DoesNotContain("hidden", rule, StringComparison.Ordinal);
    }

    // 1170: Main with Plan open, which holds link.
    private async Task<(IRenderedComponent<Main> Cut, EditorJs Js)> OpenLinkPlan(string link)
    {
        data.WriteNote("Plan", $"# Plan\n\nSee {link}\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        return (cut, js);
    }

    // 1170: opens link in the editor and waits for the question, then checks its text and buttons when given.
    private static async Task AskHashLink(
        IRenderedComponent<Main> cut, EditorJs js, string link, string? question = null, params string[] buttons)
    {
        await cut.InvokeAsync(() => js.Page().OnLink(link, false));
        cut.WaitForAssertion(() => Assert.StartsWith(
            question ?? "No note for this link yet.", cut.Find("[role=dialog] .question").TextContent, StringComparison.Ordinal), Wait);
        if (buttons.Length > 0)
        {
            Assert.Equal(buttons, cut.FindAll("[role=dialog] button").Select(b => b.TextContent).ToArray());
        }
    }

    private static void WaitForCreated(IRenderedComponent<Main> cut, string name)
    {
        cut.WaitForAssertion(() => Assert.Equal(name, cut.Find(".note-title").TextContent), Wait);
        cut.WaitForAssertion(() => Assert.Equal("Created " + name, cut.Find(".main-status").TextContent), Wait);
        Assert.Empty(cut.FindAll("[role=dialog]"));
    }

    private string[] RootNotes() =>
        [.. Directory.EnumerateFiles(data.Root, "*.md").Select(p => Path.GetFileName(p)!).Order(StringComparer.Ordinal)];

    // 159 AC-8: a mention in the todo list opens the person page through OpenMention (creating it on this click).
    [Fact]
    public async Task TodoMention_OpensPersonPage()
    {
        data.AddTodo("Call @[Anna] now", DesktopFixture.Today);
        _ = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await StaleClick.ClickAsync(cut, ".todos-region button.mention");

        cut.WaitForAssertion(() => Assert.Equal("Anna", cut.Find(".note-title").TextContent), Wait);
        Assert.Equal("# Anna\n\naliases::\naffiliation::\nrole::\n", File.ReadAllText(Path.Combine(data.Root, "people", "Anna.md")));
        Assert.Empty(cut.FindAll(".todos-region input[type=checkbox][checked]"));
        cut.WaitForAssertion(() => Assert.Equal(
            ["Open todos"], cut.FindAll(".person-panel h2").Select(h => h.TextContent).ToArray()), Wait);
    }

    // 487 AC-9: a mention in a person page's Todos in notes row opens that person's page through OpenMention.
    [Fact]
    public async Task NoteTodoMention_OnPersonPage_OpensOtherPerson()
    {
        data.WriteNote("people", "# people\n");
        data.WriteFile(Path.Combine("people", "Anna.md"), "# Anna\n- GLATER ask @[Bob] about @[Anna]\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "people/Anna");
        cut.WaitForAssertion(
            () =>
            {
                Assert.DoesNotContain("Loading…", cut.Find(".person-panel").TextContent, StringComparison.Ordinal);
                Assert.Single(cut.FindAll(".person-panel ul.note-todos li"));
            },
            Wait);

        await Click(cut, () => cut.FindAll(".person-panel ul.note-todos button.mention").Single(b => b.GetAttribute("title") == "@[Bob]"));

        cut.WaitForAssertion(() => Assert.Equal("Bob", cut.Find(".note-title").TextContent), Wait);
        Assert.Equal("# Bob\n\naliases::\naffiliation::\nrole::\n", File.ReadAllText(Path.Combine(data.Root, "people", "Bob.md")));
        // Bob's own panel: unlike Anna's, it lists Anna's page under Mentioned in.
        cut.WaitForAssertion(
            () =>
            {
                Assert.Equal(["people/Anna"], cut.FindAll(".person-panel .person-notes button").Select(b => b.TextContent).ToArray());
                Assert.Equal(["people/Anna"], cut.FindAll(".person-panel ul.note-todos .todo-note").Select(b => b.TextContent).ToArray());
            },
            Wait);
    }

    // 159 AC-8: with unsaved changes a todo mention asks to discard first, like an editor mention.
    [Fact]
    public async Task TodoMention_DirtyEditor_AsksFirst()
    {
        data.WriteNote("Plan", "x\n");
        data.AddTodo("Call @[Anna]", DesktopFixture.Today);
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        js.EditUnsavable("x\n\nUnsaved\n");

        await StaleClick.ClickAsync(cut, ".todos-region button.mention");

        Assert.Equal("Discard changes to Plan?", cut.Find("[role=dialog] .question").TextContent);
        Assert.False(File.Exists(Path.Combine(data.Root, "people.md")));
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");

        cut.WaitForAssertion(() => Assert.Equal("Anna", cut.Find(".note-title").TextContent), Wait);
    }

    // 156 AC-10: a sensitive people note gives the red refusal; the open note stays and nothing is written.
    [Fact]
    public async Task Mention_SensitivePeople_RefusedRedLine()
    {
        data.Keys = FakeKeyStore.Ready();
        data.WriteSensitive("people", "# people\n");
        data.WriteNote("Plan", "@[Anna]\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");

        await cut.InvokeAsync(() => js.Page().OnPerson("@[Anna]", false));

        cut.WaitForAssertion(() => Assert.Contains(
            cut.FindAll(".red"), e => e.TextContent == "Can't make a page for Anna. Nothing was done."), Wait);
        Assert.Equal("Plan", cut.Find(".note-title").TextContent);
        Assert.False(Directory.Exists(Path.Combine(data.Root, "people")));
        Assert.Equal(0, data.Keys.Agrees);
    }

    // 158 AC-8: an alias chip opens the person's page; an ambiguous one shows the red hint and writes nothing.
    [Fact]
    public async Task Mention_Alias_OpensPerson_AmbiguousRedHint()
    {
        data.WriteNote("people", "# people\n");
        Directory.CreateDirectory(Path.Combine(data.Root, "people"));
        File.WriteAllText(Path.Combine(data.Root, "people", "Anna Schmidt.md"), "# Anna Schmidt\naliases:: AS, Anna\n");
        File.WriteAllText(Path.Combine(data.Root, "people", "Anna Berg.md"), "# Anna Berg\naliases:: Anna\n");
        data.WriteNote("Plan", "@[AS] @[Anna]\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName);

        await cut.InvokeAsync(() => js.Page().OnPerson("@[Anna]", false));

        cut.WaitForAssertion(() => Assert.Contains(
            cut.FindAll(".red"),
            e => e.TextContent == "@[Anna] is an alias of more than one person: Anna Berg, Anna Schmidt."), Wait);
        Assert.Equal("Plan", cut.Find(".note-title").TextContent);
        Assert.Equal(before, FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName));

        await cut.InvokeAsync(() => js.Page().OnPerson("@[AS]", false));

        cut.WaitForAssertion(() => Assert.Equal("Anna Schmidt", cut.Find(".note-title").TextContent), Wait);
        Assert.Equal(before, FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName));
    }

    // 157 AC-10: the palette lists /find with its usage.
    [Fact]
    public void Palette_ListsFind()
    {
        PaletteCommand find = Assert.Single(CommandPalette.Commands, c => c.Name == "/find");
        Assert.Equal("/find <attribute> <value>", find.Usage);
    }

    // 157 AC-10: /find shows FindPanel in the main region; its button opens the note, which hides the panel.
    [Fact]
    public async Task Find_ShowsFindPanel_OpenHidesIt()
    {
        data.WriteNote("Anna", "role:: Bereichsleiter\n");
        data.WriteNote("Plan", "x\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await RunPalette(cut, "/find Role   bereichsleiter");

        cut.WaitForAssertion(() => Assert.Equal(
            ["Anna"], cut.FindAll(".find-panel .note-button").Select(b => b.TextContent).ToArray()), Wait);
        Assert.Equal("role:: bereichsleiter", cut.Find(".find-panel h2").TextContent);

        await StaleClick.ClickAsync(cut, ".find-panel .note-button");

        cut.WaitForAssertion(() => Assert.Equal("Anna", cut.Find(".note-title").TextContent), Wait);
        Assert.Empty(cut.FindAll(".find-panel"));

        await RunPalette(cut, "/find role nobody");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".find-panel")), Wait);
        await StaleClick.ClickAsync(cut, "button.today-open");
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".find-panel")), Wait);
    }

    // 157 AC-10: /find with a missing value or a bad key is the red usage line, and no panel.
    [Theory]
    [InlineData("/find")]
    [InlineData("/find role")]
    [InlineData("/find role   ")]
    [InlineData("/find 1role x")]
    [InlineData("/find role:: x")]
    public async Task Find_BadQuery_RedUsage(string line)
    {
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await RunPalette(cut, line);

        cut.WaitForAssertion(() => Assert.Equal("Type /find <attribute> <value>.", cut.Find(".main-status").TextContent), Wait);
        Assert.True(cut.Find(".main-status").ClassList.Contains("red"));
        Assert.Empty(cut.FindAll(".find-panel"));
    }

    // 170 AC-10: the palette lists /search with its usage.
    [Fact]
    public void Palette_ListsSearch()
    {
        PaletteCommand search = Assert.Single(CommandPalette.Commands, c => c.Name == "/search");
        Assert.Equal("/search <text>", search.Usage);
    }

    // 170 AC-10: /search shows SearchPanel; its button opens the note, which hides the panel; Today hides it too.
    [Fact]
    public async Task Search_ShowsSearchPanel_OpenHidesIt()
    {
        data.WriteNote("Anna", "# Anna\nBudget 2027\n");
        data.WriteNote("Plan", "x\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await RunPalette(cut, "/search budget");

        cut.WaitForAssertion(() => Assert.Equal(
            ["Anna"], cut.FindAll(".search-panel .note-button").Select(b => b.TextContent).ToArray()), Wait);
        Assert.Equal("Search: budget", cut.Find(".search-panel h2").TextContent);
        Assert.Equal("Budget 2027", cut.Find(".search-panel .line").TextContent);

        await StaleClick.ClickAsync(cut, ".search-panel .note-button");

        cut.WaitForAssertion(() => Assert.Equal("Anna", cut.Find(".note-title").TextContent), Wait);
        Assert.Empty(cut.FindAll(".search-panel"));

        await RunPalette(cut, "/search nobody");
        cut.WaitForAssertion(() => Assert.Equal(
            "No notes contain nobody.", cut.Find(".search-panel p[role=status]").TextContent), Wait);
        await StaleClick.ClickAsync(cut, "button.today-open");
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".search-panel")), Wait);
    }

    // 170 AC-10, 207 AC-4: /search alone shows the panel with the grey hint line.
    [Theory]
    [InlineData("/search")]
    [InlineData("/search    ")]
    public async Task Search_Blank_GreyHint(string line)
    {
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await RunPalette(cut, line);

        cut.WaitForAssertion(() => Assert.Equal(
            "Type text or a tag filter like #project and not #done, or #1234 and #work for a work item.", cut.Find(".search-panel p[role=status]").TextContent), Wait);
        Assert.True(cut.Find(".search-panel p[role=status]").ClassList.Contains("grey"));
    }

    // The element ids the focus went to, in order.
    private string[] FocusIds() =>
        data.JsCalls()
            .Where(i => i.Identifier == "Blazor._internal.domWrapper.focus" && i.Arguments[0] is ElementReference)
            .Select(i => ((ElementReference)i.Arguments[0]!).Id)
            .ToArray();

    // Top bar Search (job 218): opens the popover, types the text and presses Return.
    private static async Task TopBarSearch(IRenderedComponent<Main> cut, string text)
    {
        await StaleClick.ClickAsync(cut, ".top-bar button.search-open");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".search-pop input")), Wait);
        await StaleClick.InputAsync(cut, ".search-pop input", new ChangeEventArgs { Value = text });
        await StaleClick.KeyDownAsync(cut, ".search-pop input", new KeyboardEventArgs { Key = "Enter" });
    }

    // 207 AC-3, 218 AC-5: the top bar's Search with an empty field shows the panel with an empty, focused input and
    // the grey hint; the popover is gone.
    [Fact]
    public async Task SearchButton_ShowsPanel_EmptyInputFocused()
    {
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await TopBarSearch(cut, string.Empty);

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".search-panel")), Wait);
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Find(".search-panel").TextContent, StringComparison.Ordinal), Wait);
        Assert.Empty(cut.FindAll(".search-pop"));
        IElement input = cut.Find(".search-panel input.search-input");
        Assert.Equal(string.Empty, input.GetAttribute("value"));
        Assert.Equal("Search", cut.Find(".search-panel h2").TextContent);
        IElement status = cut.Find(".search-panel p[role=status]");
        Assert.Equal("Type text or a tag filter like #project and not #done, or #1234 and #work for a work item.", status.TextContent);
        Assert.True(status.ClassList.Contains("grey"));
        AssertFocused<SearchPanel>(cut, "input");
    }

    // 218 AC-5: the top bar's Search with typed text shows its results; each search gives the focus to the panel's
    // input (the same element both times, never the popover's field, which is gone).
    [Fact]
    public async Task TopBarSearch_Text_ShowsResults_PanelInputFocusedEachTime()
    {
        data.WriteNote("Anna", "# Anna\nBudget 2027\n#work\n");
        data.WriteNote("Plan", "x\n");
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await StaleClick.ClickAsync(cut, ".top-bar button.search-open");
        string popField = ElementRefs.Id<TopBar, Main>(cut, "searchField");
        await StaleClick.InputAsync(cut, ".search-pop input", new ChangeEventArgs { Value = "budget" });
        int before = FocusIds().Length;
        await StaleClick.KeyDownAsync(cut, ".search-pop input", new KeyboardEventArgs { Key = "Enter" });

        cut.WaitForAssertion(() => Assert.Equal(
            ["Anna"], cut.FindAll(".search-panel .note-button").Select(b => b.TextContent).ToArray()), Wait);
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Find(".search-panel").TextContent, StringComparison.Ordinal), Wait);
        Assert.Equal("Search: budget", cut.Find(".search-panel h2").TextContent);
        Assert.Empty(cut.FindAll(".search-pop"));
        cut.WaitForAssertion(() => Assert.True(FocusIds().Length > before), Wait);
        string panelInput = FocusIds()[^1];
        Assert.NotEqual(popField, panelInput);
        before = FocusIds().Length;

        await TopBarSearch(cut, string.Empty);

        cut.WaitForAssertion(() => Assert.Equal("Search", cut.Find(".search-panel h2").TextContent), Wait);
        cut.WaitForAssertion(() => Assert.Equal(
            "Type text or a tag filter like #project and not #done, or #1234 and #work for a work item.", cut.Find(".search-panel p[role=status]").TextContent), Wait);
        cut.WaitForAssertion(() => Assert.Equal(panelInput, FocusIds()[^1]), Wait);
        Assert.True(FocusIds().Length > before + 1);
    }

    // 207 AC-4: Return in the panel's input shows the typed text's results, as /search would.
    [Fact]
    public async Task SearchInput_Return_ShowsResults()
    {
        data.WriteNote("Anna", "# Anna\nBudget 2027\n#work\n");
        data.WriteNote("Plan", "x\n");
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await TopBarSearch(cut, string.Empty);
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".search-panel")), Wait);
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Find(".search-panel").TextContent, StringComparison.Ordinal), Wait);

        await StaleClick.InputAsync(cut, ".search-input", new ChangeEventArgs { Value = "budget" });
        await StaleClick.KeyDownAsync(cut, ".search-input", new KeyboardEventArgs { Key = "Enter" });

        cut.WaitForAssertion(() => Assert.Equal(
            ["Anna"], cut.FindAll(".search-panel .note-button").Select(b => b.TextContent).ToArray()), Wait);
        Assert.Equal("Search: budget", cut.Find(".search-panel h2").TextContent);

        await StaleClick.InputAsync(cut, ".search-input", new ChangeEventArgs { Value = "#work" });
        await StaleClick.KeyDownAsync(cut, ".search-input", new KeyboardEventArgs { Key = "Enter" });

        cut.WaitForAssertion(() => Assert.Equal("Search: #work", cut.Find(".search-panel h2").TextContent), Wait);
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".search-panel .line")), Wait);
        Assert.Equal(["Anna"], cut.FindAll(".search-panel .note-button").Select(b => b.TextContent).ToArray());
    }

    // 207 AC-8, AC-9: a saved search from settings.json shows in the sidebar; clicking it shows its current results,
    // which follow a note edited to add #done; removing it takes it out of the sidebar and the file.
    [Fact]
    public async Task SavedSearch_ShowsCurrentResults_ThenRemoved()
    {
        data.WriteNote("Alpha", "# Alpha\n#job1234\n");
        data.WriteNote("Beta", "# Beta\n#job1234\n");
        data.WriteNote("Gamma", "# Gamma\n#job1234 #done\n");
        data.WriteFile(
            SettingsStore.FileName,
            "{\"dayEnd\":{},\"savedSearches\":[{\"name\":\"Open job1234\",\"query\":\"#job1234 and not #done\"}]}");
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        cut.WaitForAssertion(() => Assert.Equal(
            ["Open job1234"], cut.FindAll("nav.saved-searches button.saved-search").Select(b => b.TextContent).ToArray()), Wait);
        await StaleClick.ClickAsync(cut, "nav.saved-searches button.saved-search");

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".search-panel")), Wait);
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Find(".search-panel").TextContent), Wait);
        Assert.Equal("#job1234 and not #done", cut.Find(".search-panel .search-input").GetAttribute("value"));
        Assert.Equal(["Alpha", "Beta"], cut.FindAll(".search-panel .note-button").Select(b => b.TextContent).ToArray());

        EditableNote? opened = await data.State!.ReadForEdit("Alpha");
        Assert.NotNull(opened);
        ActionResult saved = await data.Actions!.SaveNote(opened, "# Alpha\n#job1234 #done\n");
        Assert.Equal(ActionKind.Done, saved.Kind);

        cut.WaitForAssertion(() => Assert.Equal(
            ["Beta"], cut.FindAll(".search-panel .note-button").Select(b => b.TextContent).ToArray()), Wait);

        await StaleClick.ClickAsync(cut, "nav.saved-searches button.saved-search-remove");

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("nav.saved-searches")), Wait);
        Bar.WaitForAssertion(() => Assert.Equal(
            "Removed saved search Open job1234.", data.StatusBar.Text), Wait);
        Assert.Equal("grey", data.StatusBar.Css);
        Assert.Empty(new SettingsStore(data.Root).ReadSavedSearches());
        Assert.Contains("dayEnd", File.ReadAllText(Path.Combine(data.Root, SettingsStore.FileName)), StringComparison.Ordinal);
    }

    // 180 AC-8: the palette lists /decisions with its usage.
    [Fact]
    public void Palette_ListsDecisions()
    {
        PaletteCommand decisions = Assert.Single(CommandPalette.Commands, c => c.Name == "/decisions");
        Assert.Equal("/decisions [tag]", decisions.Usage);
    }

    // 180 AC-8: /decisions shows DecisionsPanel; its note button opens the note, which hides the panel; Today hides
    // it too; a tag filters.
    [Fact]
    public async Task Decisions_ShowsDecisionsPanel_OpenHidesIt()
    {
        data.WriteDecisionFolder();
        data.WriteNote("2026-11-10 Anna", "# Anna\n#work\n\n!d ship it\n");
        data.WriteNote("2026-11-11 Plan", "!d paint\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await RunPalette(cut, "/decisions");

        cut.WaitForAssertion(() => Assert.Equal(
            ["2026-11-11 Plan", "2026-11-10 Anna"], cut.FindAll(".decisions-panel .note-button").Select(b => b.TextContent).ToArray()), Wait);
        Assert.Equal("Decisions", cut.Find(".decisions-panel h2").TextContent);

        await StaleClick.FireAsync(cut, () => cut.FindAll(".decisions-panel .note-button")[1], e => e.ClickAsync(new MouseEventArgs()));

        cut.WaitForAssertion(() => Assert.Equal("2026-11-10 Anna", cut.Find(".note-title").TextContent), Wait);
        Assert.Empty(cut.FindAll(".decisions-panel"));

        await RunPalette(cut, "/decisions #work");
        cut.WaitForAssertion(() => Assert.Equal(
            ["2026-11-10 Anna"], cut.FindAll(".decisions-panel .note-button").Select(b => b.TextContent).ToArray()), Wait);
        Assert.Equal("Decisions: #work", cut.Find(".decisions-panel h2").TextContent);
        await StaleClick.ClickAsync(cut, "button.today-open");
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".decisions-panel")), Wait);
    }

    // 488 AC-5, AC-7: the notes bar's Decisions button shows every decision, as /decisions does; a note button opens
    // the note and hides the panel; Close hides it too.
    [Fact]
    public async Task DecisionsButton_ShowsAllDecisions_CloseAndOpenHideIt()
    {
        data.WriteDecisionFolder();
        data.WriteNote("2026-11-10 Anna", "# Anna\n#work\n\n!d ship it\n");
        data.WriteNote("2026-11-11 Plan", "!d paint\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await StaleClick.ClickAsync(cut, "button.decisions-open");

        cut.WaitForAssertion(() => Assert.Equal(
            ["2026-11-11 Plan", "2026-11-10 Anna"], cut.FindAll(".decisions-panel .note-button").Select(b => b.TextContent).ToArray()), Wait);
        Assert.Equal("Decisions", cut.Find(".decisions-panel h2").TextContent);

        await StaleClick.FireAsync(cut, () => cut.FindAll(".decisions-panel .note-button")[1], e => e.ClickAsync(new MouseEventArgs()));

        cut.WaitForAssertion(() => Assert.Equal("2026-11-10 Anna", cut.Find(".note-title").TextContent), Wait);
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".decisions-panel")), Wait);

        await StaleClick.ClickAsync(cut, "button.decisions-open");
        cut.WaitForAssertion(() => Assert.Equal(
            ["2026-11-11 Plan", "2026-11-10 Anna"], cut.FindAll(".decisions-panel .note-button").Select(b => b.TextContent).ToArray()), Wait);
        await StaleClick.ClickAsync(cut, ".decisions-panel button.close");
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".decisions-panel")), Wait);
    }

    // 488 AC-6: the Decisions button while /decisions #work is shown replaces the tagged view with the full one.
    [Fact]
    public async Task DecisionsButton_ReplacesTaggedView()
    {
        data.WriteDecisionFolder();
        data.WriteNote("2026-11-10 Anna", "# Anna\n#work\n\n!d ship it\n");
        data.WriteNote("2026-11-11 Plan", "!d paint\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await RunPalette(cut, "/decisions #work");
        cut.WaitForAssertion(() => Assert.Equal(
            ["2026-11-10 Anna"], cut.FindAll(".decisions-panel .note-button").Select(b => b.TextContent).ToArray()), Wait);
        Assert.Equal("Decisions: #work", cut.Find(".decisions-panel h2").TextContent);

        await StaleClick.ClickAsync(cut, "button.decisions-open");

        cut.WaitForAssertion(() => Assert.Equal(
            ["2026-11-11 Plan", "2026-11-10 Anna"], cut.FindAll(".decisions-panel .note-button").Select(b => b.TextContent).ToArray()), Wait);
        Assert.Equal("Decisions", cut.Find(".decisions-panel h2").TextContent);
    }

    // 343 AC-12, 349 AC-9: a decision's label in the panel opens its note and puts the editor at that decision; the same number
    // with the note already open jumps in place without remounting.
    [Fact]
    public async Task Decisions_Number_OpensNoteAtDecision()
    {
        data.WriteDecisionFolder();
        data.WriteNote("2026-11-10 Anna", $"# Anna\n{DesktopFixture.DecisionFolderLine}\n\n!d ab12-7 ship it\n");
        EditorJs js = new EditorJs(data.Bunit);
        js.HasDecision("ab12-7");
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await RunPalette(cut, "/decisions");
        cut.WaitForAssertion(() => Assert.Equal("Decision 7", cut.Find(".decisions-panel .decision-number button").TextContent), Wait);
        await StaleClick.ClickAsync(cut, ".decisions-panel .decision-number button");

        cut.WaitForAssertion(() => Assert.Equal("2026-11-10 Anna", cut.Find(".note-title").TextContent), Wait);
        cut.WaitForAssertion(() => Assert.Equal(["ab12-7"], js.DecisionJumps()), Wait);
        Assert.Empty(cut.FindAll(".decisions-panel"));
        int mounts = js.Calls("ContextEditor.mount").Count;

        await RunPalette(cut, "/decisions");
        cut.WaitForAssertion(() => Assert.Equal("Decision 7", cut.Find(".decisions-panel .decision-number button").TextContent), Wait);
        await StaleClick.ClickAsync(cut, ".decisions-panel .decision-number button");

        cut.WaitForAssertion(() => Assert.Equal(["ab12-7", "ab12-7"], js.DecisionJumps()), Wait);
        Assert.Equal(mounts, js.Calls("ContextEditor.mount").Count);
    }

    // 180 AC-8: an invalid tag shows the panel with the red usage line; Close hides it.
    [Fact]
    public async Task Decisions_InvalidTag_RedUsage_CloseHides()
    {
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await RunPalette(cut, "/decisions #1x");

        cut.WaitForAssertion(() => Assert.Equal(
            "Type /decisions [tag].", cut.Find(".decisions-panel p[role=status]").TextContent), Wait);
        Assert.True(cut.Find(".decisions-panel p[role=status]").ClassList.Contains("red"));
        await StaleClick.ClickAsync(cut, ".decisions-panel button.close");
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".decisions-panel")), Wait);
    }

    // 343 round 2 feedback 1: while no decision numbers are left, Main shows the red alert line (the flag clearing on
    // the next numbered save is DecisionActionsTests.SaveNote_NoNumbersLeft_SavedAsTyped_Told).
    [Fact]
    public async Task Decisions_NumbersRanOut_AlertLine()
    {
        data.WriteDecisionFolder();
        data.WriteNote("inbox", "# inbox\n\n!d keep it\n");
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        Assert.Empty(cut.FindAll("p.decision-notice"));
        Assert.Equal(1, new TagIndex(data.Root).ReserveDecisionNumbers("ab12", DecisionParser.MaxNumber));

        await data.Actions!.CaptureText("one");

        cut.WaitForAssertion(() => Assert.Equal(
            DesktopActions.DecisionNumbersRanOutText, cut.Find("p.decision-notice[role=alert]").TextContent), Wait);
        Assert.True(cut.Find("p.decision-notice").ClassList.Contains("red"));
    }

    // 1110 AC-7: decision-numbers.json can't be read: the red line shows, the file stays, and it goes once numbering works.
    [Fact]
    public async Task Decisions_NumbersFileUnreadable_AlertLine()
    {
        data.WriteDecisionFolder();
        data.WriteNote("inbox", "# inbox\n\n?d keep it\n");
        string path = DecisionNumberFile.PathIn(data.Root);
        byte[] good = File.ReadAllBytes(path);
        File.WriteAllText(path, "{broken");
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await data.Actions!.CaptureText("one");

        cut.WaitForAssertion(() => Assert.Equal(
            "Can't read decision-numbers.json. Decisions are not numbered.",
            cut.Find("p.decision-numbers-unreadable[role=alert]").TextContent), Wait);
        Assert.True(cut.Find("p.decision-numbers-unreadable").ClassList.Contains("red"));
        Assert.Equal("{broken", File.ReadAllText(path));
        Assert.Contains("\n?d keep it\n", File.ReadAllText(Path.Combine(data.Root, "inbox.md")), StringComparison.Ordinal);

        Assert.Null(data.State!.NumberDecisions("Links", "see https://example.org/page?d=1\n"));
        Assert.True(data.State.DecisionNumbersUnreadable);

        File.WriteAllBytes(path, good);
        await data.Actions.CaptureText("two");

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("p.decision-numbers-unreadable")), Wait);
        Assert.Contains("\n?d ab12-1 keep it\n", File.ReadAllText(Path.Combine(data.Root, "inbox.md")), StringComparison.Ordinal);
    }

    // 349 AC-6: a note of another folder whose markers use the own prefix gets an alias; Main shows the grey clash line
    // once (taking it marks the folder warned), Dismiss hides it, and a later Main shows it no more.
    [Fact]
    public async Task Decisions_PrefixClash_LineOnce_Dismiss()
    {
        data.WriteDecisionFolder();
        data.WriteNote("Theirs", "# Theirs\ndecision-folder:: 99999999-8888-7777-6666-555555555555\n\n!d ab12-3 theirs\n");
        new TagIndex(data.Root).Sync(new NoteStore(data.Root));
        DecisionFolderAlias alias = Assert.Single(new TagIndex(data.Root).DecisionFolderAliases());
        Assert.False(alias.Warned);
        // As Program does at start: the stored clash makes one due.
        data.CreateState().CheckDecisionClashes();
        Assert.True(data.State!.DecisionClashesDue);

        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        cut.WaitForAssertion(() => Assert.Equal(
            $"Notes from another folder also use the decision prefix ab12. Here they show as {alias.Alias}.Dismiss",
            cut.Find("p.decision-clash[role=status]").TextContent), Wait);
        Assert.False(cut.Find("p.decision-clash").ClassList.Contains("red"));
        Assert.True(Assert.Single(new TagIndex(data.Root).DecisionFolderAliases()).Warned);

        await StaleClick.ClickAsync(cut, "p.decision-clash button");
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("p.decision-clash")), Wait);

        IRenderedComponent<Main> again = data.Bunit.Render<Main>();
        await data.RefreshAsync();
        again.WaitForAssertion(() => Assert.NotEmpty(again.FindAll("main")), Wait);
        Assert.Empty(again.FindAll("p.decision-clash"));
    }

    // 349 AC-6: a clash the desktop's own sync stores while Main is open shows on the next state change, once; a state
    // change with no clash due starts no clash read.
    [Fact]
    public async Task Decisions_PrefixClash_StoredWhileOpen_ShowsOnNextStateChange()
    {
        data.WriteDecisionFolder();
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await data.RefreshAsync();
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("main")), Wait);
        Assert.False(data.State!.DecisionClashesDue);
        Assert.Empty(cut.FindAll("p.decision-clash"));

        data.WriteNote("Theirs", "# Theirs\ndecision-folder:: 99999999-8888-7777-6666-555555555555\n\n!d ab12-3 theirs\n");
        await data.State.Tags();
        Assert.True(data.State.DecisionClashesDue);
        await data.RefreshAsync();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("p.decision-clash[role=status]")), Wait);
        cut.WaitForAssertion(() => Assert.False(data.State.DecisionClashesDue), Wait);
        await data.RefreshAsync();
        Assert.Single(cut.FindAll("p.decision-clash"));
    }

    // 349 AC-2: a decision-folder.json that can't be read numbers nothing and Main shows the red alert line; the file is
    // never overwritten.
    [Fact]
    public async Task Decisions_FolderFileUnreadable_RedLine()
    {
        data.WriteFile(DecisionFolder.FileName, "not json");
        data.WriteNote("inbox", "# inbox\n\n!d keep it\n");
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        Assert.Empty(cut.FindAll("p.decision-folder-unreadable"));

        await data.Actions!.CaptureText("one");

        cut.WaitForAssertion(() => Assert.Equal(
            DecisionFolder.UnreadableText, cut.Find("p.decision-folder-unreadable[role=alert]").TextContent), Wait);
        Assert.True(cut.Find("p.decision-folder-unreadable").ClassList.Contains("red"));
        Assert.Equal("not json", File.ReadAllText(Path.Combine(data.Root, DecisionFolder.FileName)));
        Assert.Contains("!d keep it\n", File.ReadAllText(Path.Combine(data.Root, "inbox.md")), StringComparison.Ordinal);
    }

    // ---- 804: the Decisions view is its own page in the middle column ----

    private const string AnnaNote = "2026-11-10 Anna";

    // Writes Plan (no decision), Other and Anna (tagged #work, numbered decision ab12-7) in a numbered folder.
    private void WriteDecisionNotes()
    {
        data.WriteDecisionFolder();
        data.WriteNote("Plan", "# Plan\n\nSome text\n");
        data.WriteNote("Other", "# Other\n");
        data.WriteNote(AnnaNote, $"# Anna\n#work\n{DesktopFixture.DecisionFolderLine}\n\n!d ab12-7 ship it\n");
    }

    // Clicks selector once the page's own reloads are settled.
    private async Task ClickSettled(IRenderedComponent<Main> cut, string selector)
    {
        await data.State!.ReloadsSettled().WaitAsync(Wait);
        await StaleClick.ClickAsync(cut, selector);
    }

    // Waits until the Decisions view shows its rows under heading, in place of the note area.
    private static void WaitForDecisionsView(IRenderedComponent<Main> cut, string heading)
    {
        cut.WaitForAssertion(() => Assert.Equal(heading, cut.Find(".decisions-panel h2").TextContent), Wait);
        cut.WaitForAssertion(
            () => Assert.DoesNotContain("Loading…", cut.Find(".decisions-panel").TextContent, StringComparison.Ordinal), Wait);
        cut.WaitForAssertion(() => Assert.True(cut.Find(".note-area").HasAttribute("hidden")), Wait);
    }

    // Waits until name is the shown note (the editor mounted mountsAfter times in all, ready, its panels loaded) and no
    // Decisions view is shown.
    private static void WaitForShownNote(IRenderedComponent<Main> cut, EditorJs js, string name, int mountsAfter)
    {
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".decisions-panel")), Wait);
        cut.WaitForAssertion(() => Assert.Equal(mountsAfter, js.Calls("ContextEditor.mount").Count), Wait);
        cut.WaitForAssertion(() => Assert.Equal(name, cut.Find(".note-title").GetAttribute("title")), Wait);
        cut.WaitForAssertion(() => Assert.True(cut.FindComponent<NoteEditor>().Instance.IsReady), Wait);
        cut.WaitForAssertion(
            () =>
            {
                IReadOnlyList<IElement> links = cut.FindAll(".links-panel");
                Assert.NotEmpty(links);
                Assert.All(links, p => Assert.DoesNotContain("Loading…", p.TextContent, StringComparison.Ordinal));
            },
            Wait);
        Assert.False(cut.Find(".note-area").HasAttribute("hidden"));
    }

    // 804 AC-1, AC-6: the Decisions icon opens the view in the middle column in place of the note area, at the top of
    // the column; both sidebars stay as they were (the left one collapsed or not). /decisions #work opens the same view.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DecisionsView_Icon_FillsMiddleColumn_SidebarsStay(bool leftCollapsed)
    {
        WriteDecisionNotes();
        data.WriteFile(SettingsStore.FileName, "{\"sidebars\":{\"left\":{\"width\":240,\"collapsed\":"
            + (leftCollapsed ? "true" : "false") + "},\"right\":{\"width\":280,\"collapsed\":false}}}");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        cut.WaitForAssertion(() => Assert.Equal(leftCollapsed, cut.Find(".layout").ClassList.Contains("left-collapsed")), Wait);
        await Open(cut, js, "Plan");
        Task top = data.RegionScrolledTo(0);

        await ClickSettled(cut, "button.decisions-open");

        WaitForDecisionsView(cut, "Decisions");
        await top.WaitAsync(Wait);
        Assert.Single(cut.FindAll("main.current-region > .panes > .pane > section.page.decisions-panel"));
        Assert.False(cut.Find("aside.notes-region").HasAttribute("hidden"));
        Assert.False(cut.Find("aside.todos-region").HasAttribute("hidden"));
        Assert.Equal(leftCollapsed, cut.Find("aside.notes-region .sidebar-panels").HasAttribute("hidden"));
        Assert.Equal(leftCollapsed, cut.Find(".layout").ClassList.Contains("left-collapsed"));
        Assert.False(cut.Find("aside.todos-region .sidebar-panels").HasAttribute("hidden"));
        Assert.Equal("Plan", cut.Find(".note-title").GetAttribute("title"));

        await RunPalette(cut, "/decisions #work");

        WaitForDecisionsView(cut, "Decisions: #work");
        Assert.Single(cut.FindAll(".decisions-panel"));
    }

    // 804 AC-2: a decision's label in the view opens its note at the decision paragraph and closes the view.
    [Fact]
    public async Task DecisionsView_DecisionClick_OpensNoteAtDecision_ClosesView()
    {
        WriteDecisionNotes();
        EditorJs js = new EditorJs(data.Bunit);
        js.HasDecision("ab12-7");
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        int mounts = js.Calls("ContextEditor.mount").Count;
        await ClickSettled(cut, "button.decisions-open");
        WaitForDecisionsView(cut, "Decisions");

        await ClickSettled(cut, ".decisions-panel .decision-number button");

        WaitForShownNote(cut, js, AnnaNote, mounts + 1);
        cut.WaitForAssertion(() => Assert.Equal(["ab12-7"], js.DecisionJumps()), Wait);
        Assert.Empty(cut.FindAll(".decisions-panel"));
    }

    // 804 AC-3, AC-7: Close (and Back) on the view shows the note it was opened over at its scroll place; the editor
    // stays mounted. Back is enabled while the view is open, even with one note in the trail.
    [Theory]
    [InlineData(".decisions-panel button.close")]
    [InlineData("button.note-back")]
    public async Task DecisionsView_Close_RestoresNoteAtScrollPlace(string selector)
    {
        WriteDecisionNotes();
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        // After the render: the fixture plans regionScrollTop (0) when it builds the state, and the latest plan answers.
        js.SetRegionScrollTop(420);
        await Open(cut, js, "Plan");
        int mounts = js.Calls("ContextEditor.mount").Count;
        Assert.True(cut.Find("button.note-back").HasAttribute("disabled"));
        await ClickSettled(cut, "button.decisions-open");
        WaitForDecisionsView(cut, "Decisions");
        cut.WaitForAssertion(() => Assert.False(cut.Find("button.note-back").HasAttribute("disabled")), Wait);
        Task restored = data.RegionScrolledTo(420);

        await ClickSettled(cut, selector);

        await restored.WaitAsync(Wait);
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".decisions-panel")), Wait);
        Assert.False(cut.Find(".note-area").HasAttribute("hidden"));
        Assert.Equal("Plan", cut.Find(".note-title").GetAttribute("title"));
        Assert.Equal(mounts, js.Calls("ContextEditor.mount").Count);
        Assert.Equal(420, data.RegionScrolls()[^1]);
        Assert.Equal(420, js.RegionScrolls()[^1]);
    }

    // 804 AC-4, AC-7: Back from a note opened from the view shows the view again with the same tag; Back from that list
    // shows the note the view was opened over, mounted again at its scroll place, with the trail moved to it so Forward
    // reaches the note opened from the list.
    [Fact]
    public async Task DecisionsView_Back_ListThenOriginNote_ForwardReachesOpened()
    {
        WriteDecisionNotes();
        EditorJs js = new EditorJs(data.Bunit);
        js.HasDecision("ab12-7");
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        // After the render: the fixture plans regionScrollTop (0) when it builds the state, and the latest plan answers.
        js.SetRegionScrollTop(420);
        await Open(cut, js, "Plan");
        int mounts = js.Calls("ContextEditor.mount").Count;
        await RunPalette(cut, "/decisions #work");
        WaitForDecisionsView(cut, "Decisions: #work");
        await ClickSettled(cut, ".decisions-panel .decision-number button");
        WaitForShownNote(cut, js, AnnaNote, mounts + 1);
        // Job 1150: the view was left at 420 as well, and comes back there once its rows show.
        Task viewScrolled = data.RegionScrolledTo(420);

        await ClickSettled(cut, "button.note-back");

        WaitForDecisionsView(cut, "Decisions: #work");
        Assert.Equal(AnnaNote, cut.Find(".note-title").GetAttribute("title"));
        await viewScrolled.WaitAsync(Wait);
        Task restored = data.RegionScrolledTo(420);

        await ClickSettled(cut, "button.note-back");

        WaitForShownNote(cut, js, "Plan", mounts + 2);
        await restored.WaitAsync(Wait);
        Assert.Equal(420, data.RegionScrolls()[^1]);
        cut.WaitForAssertion(() => Assert.False(cut.Find("button.note-forward").HasAttribute("disabled")), Wait);

        await ClickSettled(cut, "button.note-forward");
        WaitForDecisionsView(cut, "Decisions: #work");
        await ClickSettled(cut, "button.note-forward");

        WaitForShownNote(cut, js, AnnaNote, mounts + 3);
    }

    // 804 AC-7, job 1150: after a third note opened another way, Back steps through the note and then the view it was
    // opened from.
    [Fact]
    public async Task DecisionsView_OtherOpen_EndsBackToList()
    {
        WriteDecisionNotes();
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        int mounts = js.Calls("ContextEditor.mount").Count;
        await ClickSettled(cut, "button.decisions-open");
        WaitForDecisionsView(cut, "Decisions");
        await ClickSettled(cut, ".decisions-panel .note-button");
        WaitForShownNote(cut, js, AnnaNote, mounts + 1);

        await Open(cut, js, "Other");
        await ClickSettled(cut, "button.note-back");

        WaitForShownNote(cut, js, AnnaNote, mounts + 3);
        await ClickSettled(cut, "button.note-back");
        WaitForDecisionsView(cut, "Decisions");
        await ClickSettled(cut, "button.note-back");
        WaitForShownNote(cut, js, "Plan", mounts + 4);
        Assert.Empty(cut.FindAll(".decisions-panel"));
    }

    // 804 AC-5: a run that ended with the view closed starts without it. 1156 AC-2: one that ended with it
    // open starts with it again, over the start note.
    [Fact]
    public async Task DecisionsView_NewStart_BackOnlyWhenItWasOpen()
    {
        WriteDecisionNotes();
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        await ClickSettled(cut, "button.decisions-open");
        WaitForDecisionsView(cut, "Decisions");
        LayoutSnapshot.WaitSaved(cut);
        await data.Bunit.DisposeComponentsAsync();

        IRenderedComponent<Main> again = data.Bunit.Render<Main>();

        again.WaitForAssertion(() => Assert.Single(again.FindAll(".layout")), Wait);
        again.WaitForAssertion(() => Assert.DoesNotContain("Loading…", again.Find(".layout").TextContent, StringComparison.Ordinal), Wait);
        WaitForDecisionsView(again, "Decisions");

        await StaleClick.ClickAsync(again, ".decisions-panel .panel-bar button.close");
        again.WaitForAssertion(() => Assert.Empty(again.FindAll(".decisions-panel")), Wait);
        LayoutSnapshot.WaitSaved(again);
        await data.Bunit.DisposeComponentsAsync();

        IRenderedComponent<Main> last = data.Bunit.Render<Main>();

        last.WaitForAssertion(() => Assert.Single(last.FindAll(".layout")), Wait);
        last.WaitForAssertion(() => Assert.DoesNotContain("Loading…", last.Find(".layout").TextContent, StringComparison.Ordinal), Wait);
        Assert.Empty(last.FindAll(".decisions-panel"));
        Assert.False(last.Find(".note-area").HasAttribute("hidden"));
    }

    // 804 AC-8: Back from the list to another note than the open one saves first; when that save fails the discard
    // dialog asks, the view stays until it is confirmed, and Discard then shows the origin note.
    [Fact]
    public async Task DecisionsView_BackFromList_UnsavedChanges_AsksToDiscard()
    {
        WriteDecisionNotes();
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        int mounts = js.Calls("ContextEditor.mount").Count;
        await ClickSettled(cut, "button.decisions-open");
        WaitForDecisionsView(cut, "Decisions");
        await ClickSettled(cut, ".decisions-panel .note-button");
        WaitForShownNote(cut, js, AnnaNote, mounts + 1);
        await ClickSettled(cut, "button.note-back");
        WaitForDecisionsView(cut, "Decisions");
        js.EditUnsavable("# Anna\n\nUnsaved\n");

        await ClickSettled(cut, "button.note-back");

        cut.WaitForAssertion(() => Assert.Equal(
            $"Discard changes to {AnnaNote}?", cut.Find("[role=dialog] .question").TextContent), Wait);
        Assert.Single(cut.FindAll(".decisions-panel"));
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");
        WaitForShownNote(cut, js, "Plan", mounts + 2);
    }

    // 804 AC-8: with no note open before, Close shows No note open., also after a note was opened from the view and Back
    // showed the list again.
    [Fact]
    public async Task DecisionsView_NoNoteBefore_CloseShowsNoNote()
    {
        WriteDecisionNotes();
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await ClickSettled(cut, "button.decisions-open");
        WaitForDecisionsView(cut, "Decisions");

        await ClickSettled(cut, ".decisions-panel button.close");

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".decisions-panel")), Wait);
        Assert.StartsWith("No note open.", cut.Find(".current-region p.no-note").TextContent, StringComparison.Ordinal);

        await ClickSettled(cut, "button.decisions-open");
        WaitForDecisionsView(cut, "Decisions");
        await ClickSettled(cut, ".decisions-panel .note-button");
        WaitForShownNote(cut, js, AnnaNote, 1);
        await ClickSettled(cut, "button.note-back");
        WaitForDecisionsView(cut, "Decisions");

        await ClickSettled(cut, ".decisions-panel button.close");

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".decisions-panel")), Wait);
        Assert.StartsWith("No note open.", cut.Find(".current-region p.no-note").TextContent, StringComparison.Ordinal);
    }

    // ---- 1125: the page of one open question, opened from its row in the Decisions view ----

    // Adds the note Ask (tagged #work) with the open question ab12-9 to WriteDecisionNotes; its row stands on top.
    private void WriteQuestionNotes()
    {
        WriteDecisionNotes();
        data.WriteNote("Ask", $"# Ask\n#work\n{DesktopFixture.DecisionFolderLine}\n\n?d ab12-9 Which database?\n\n- SQLite\n- Postgres\n");
    }

    // Waits until question 9's page shows its cards, in place of the Decisions view and the note area.
    private static void WaitForQuestion(IRenderedComponent<Main> cut)
    {
        cut.WaitForAssertion(() => Assert.Equal("Question 9", cut.Find(".decision-panel h2").TextContent), Wait);
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".decision-panel .option-card").Count), Wait);
        Assert.Empty(cut.FindAll(".decisions-panel"));
        Assert.True(cut.Find(".note-area").HasAttribute("hidden"));
    }

    // 1125 AC-6: label and headline open the question's page; Close and Back show the view again with its tag, and Back
    // there still shows the note the view was opened over.
    [Theory]
    [InlineData(".question-rows .decision-number button", ".decision-panel button.close")]
    [InlineData(".question-rows .text button", "button.note-back")]
    public async Task Question_OpensPage_CloseAndBack_ReturnToViewWithTag(string open, string close)
    {
        WriteQuestionNotes();
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        await RunPalette(cut, "/decisions #work");
        WaitForDecisionsView(cut, "Decisions: #work");

        await ClickSettled(cut, open);

        WaitForQuestion(cut);
        Assert.False(cut.Find("button.note-back").HasAttribute("disabled"));

        await ClickSettled(cut, close);

        WaitForDecisionsView(cut, "Decisions: #work");
        Assert.Empty(cut.FindAll(".decision-panel"));

        await ClickSettled(cut, "button.note-back");

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".decisions-panel")), Wait);
        Assert.False(cut.Find(".note-area").HasAttribute("hidden"));
        Assert.Equal("Plan", cut.Find(".note-title").GetAttribute("title"));
    }

    // 1125 AC-6: Show in note opens the note at the question.
    [Fact]
    public async Task Question_ShowInNote_JumpsToTheQuestion()
    {
        WriteQuestionNotes();
        EditorJs js = new EditorJs(data.Bunit);
        js.HasDecision("ab12-9");
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        int mounts = js.Calls("ContextEditor.mount").Count;
        await ClickSettled(cut, "button.decisions-open");
        WaitForDecisionsView(cut, "Decisions");
        await ClickSettled(cut, ".question-rows .decision-number button");
        WaitForQuestion(cut);

        await ClickSettled(cut, "button.show-in-note");

        WaitForShownNote(cut, js, "Ask", mounts + 1);
        cut.WaitForAssertion(() => Assert.Equal(["ab12-9"], js.DecisionJumps()), Wait);
        Assert.Empty(cut.FindAll(".decision-panel"));
    }

    // 1125 AC-9, AC-15: the open note's unsaved text is saved before the page opens; after the decision the view shows
    // the row under Decisions with question and answer, the status line names the number, and the open note's editor has
    // the new text and is clean.
    [Fact]
    public async Task Question_Decided_ViewStatusAndOpenNoteShowIt()
    {
        WriteQuestionNotes();
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Ask");
        string path = Path.Combine(data.Root, "Ask.md");
        await ClickSettled(cut, "button.decisions-open");
        WaitForDecisionsView(cut, "Decisions");
        string typed = File.ReadAllText(path) + "\nTyped\n";
        js.Edit(typed);

        await ClickSettled(cut, ".question-rows .decision-number button");

        WaitForQuestion(cut);
        Assert.Equal(typed, File.ReadAllText(path));
        await StaleClick.ChangeAsync(cut, "input.option-radio[value='0']", new ChangeEventArgs { Value = "on" });
        await ClickSettled(cut, "button.give-verdict");

        WaitForDecisionsView(cut, "Decisions");
        cut.WaitForAssertion(() => Assert.Equal("Question 9 is decided.", data.StatusBar.Text), Wait);
        Assert.Equal("accent", data.StatusBar.Css);
        cut.WaitForAssertion(() => Assert.Contains(
            "Which database? SQLite", cut.FindAll(".decision-rows .text").Select(e => e.TextContent)), Wait);
        Assert.Empty(cut.FindAll(".question-rows > li"));
        string decided = typed.Replace("?d ab12-9 Which database?", "!d ab12-9 Which database? SQLite", StringComparison.Ordinal);
        Assert.Equal(decided, File.ReadAllText(path));
        cut.WaitForAssertion(() => Assert.Equal(decided, js.MountedText()), Wait);
        Assert.False(js.Dirty);
    }

    // 1125 AC-3, AC-15: an added option also reaches the open note's editor, and the page stays.
    [Fact]
    public async Task Question_OptionAdded_OpenNoteShowsIt()
    {
        WriteQuestionNotes();
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Ask");
        await ClickSettled(cut, "button.decisions-open");
        WaitForDecisionsView(cut, "Decisions");
        await ClickSettled(cut, ".question-rows .decision-number button");
        WaitForQuestion(cut);
        await ClickSettled(cut, "button.suggest-add-option");
        await StaleClick.ChangeAsync(cut, "input.suggest-text", new ChangeEventArgs { Value = "DuckDB" });

        await ClickSettled(cut, "button.send-suggestion");

        cut.WaitForAssertion(() => Assert.Equal(3, cut.FindAll(".decision-panel .option-card").Count), Wait);
        cut.WaitForAssertion(() => Assert.EndsWith("- Postgres\n- DuckDB\n", js.MountedText(), StringComparison.Ordinal), Wait);
        Assert.False(js.Dirty);
        Assert.Single(cut.FindAll(".decision-panel"));
    }

    // 1125 AC-15: when the open note can't be saved the page doesn't open, and the red line of that save shows.
    [Fact]
    public async Task Question_OpenNoteCantBeSaved_PageStaysClosed()
    {
        WriteQuestionNotes();
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        await ClickSettled(cut, "button.decisions-open");
        WaitForDecisionsView(cut, "Decisions");
        js.EditUnsavable("# Plan\n\nUnsaved\n");

        await ClickSettled(cut, ".question-rows .decision-number button");

        cut.WaitForAssertion(() => Assert.Equal(DesktopActions.TooLargeText("Plan"), data.StatusBar.Text), Wait);
        Assert.Equal("red", data.StatusBar.Css);
        Assert.Single(cut.FindAll(".decisions-panel"));
        Assert.Empty(cut.FindAll(".decision-panel"));
        Assert.True(js.Dirty);
    }

    // 169 AC-7: the palette lists /review with its description.
    [Fact]
    public void Palette_ListsReview()
    {
        PaletteCommand review = Assert.Single(CommandPalette.Commands, c => c.Name == "/review");
        Assert.Equal("/review", review.Usage);
        Assert.Equal("Show the last week and the next one", review.Description);
    }

    // 169 AC-7, AC-9: /review (argument ignored) shows the panel in the main region under the capture box; Close hides it.
    [Theory]
    [InlineData("/review")]
    [InlineData("/review next")]
    public async Task Review_ShowsPanel_CloseHides(string line)
    {
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        Assert.Empty(cut.FindAll(".review-panel"));

        await RunPalette(cut, line);

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".review-panel .review-range")), Wait);
        // 695: the top bar left the main region, so the panel is its pane's first child (1144).
        Assert.True(cut.Find("main.current-region > .panes > .pane").Children[0].ClassList.Contains("review-panel"));
        Assert.Equal("Week review", cut.Find(".review-panel h2").TextContent);
        Assert.Empty(cut.FindAll(".palette"));
        Assert.Empty(cut.FindAll(".main-status.red"));

        await StaleClick.ClickAsync(cut, ".review-panel button.close");

        Assert.Empty(cut.FindAll(".review-panel"));
    }

    // 169 AC-9: opening a note (also the one already open) or Today hides the review.
    [Fact]
    public async Task Review_OpeningANoteOrToday_HidesIt()
    {
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await RunPalette(cut, "/review");
        Assert.Single(cut.FindAll(".review-panel"));
        await Open(cut, js, "Plan");
        Assert.Empty(cut.FindAll(".review-panel"));

        await RunPalette(cut, "/review");
        Assert.Single(cut.FindAll(".review-panel"));
        await NoteOpener.OpenAsync(cut, "Plan");
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".review-panel")), Wait);

        await RunPalette(cut, "/review");
        Assert.Single(cut.FindAll(".review-panel"));
        await StaleClick.ClickAsync(cut, "button.today-open");
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".review-panel")), Wait);
    }

    // 169 AC-8: a changed note's button opens it in the editor, which hides the review.
    [Fact]
    public async Task Review_NoteButton_OpensTheNote()
    {
        data.WriteNote("Plan", "# Plan\n");
        File.SetLastWriteTimeUtc(Path.Combine(data.Root, "Plan.md"), new DateTime(2026, 10, 28, 9, 0, 0, DateTimeKind.Utc));
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await RunPalette(cut, "/review");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".review-panel .review-note button")), Wait);

        await StaleClick.ClickAsync(cut, ".review-panel .review-note button");

        cut.WaitForAssertion(() => Assert.Equal("Plan", cut.Find(".note-title").TextContent), Wait);
        cut.WaitForAssertion(() => Assert.Single(js.Calls("ContextEditor.mount")), Wait);
        Assert.Empty(cut.FindAll(".review-panel"));
    }

    // 169 AC-8: with unsaved changes in the open note, a changed note's button asks to discard first.
    [Fact]
    public async Task Review_NoteButton_DirtyEditor_AsksFirst()
    {
        data.WriteNote("Plan", "# Plan\n");
        data.WriteNote("Other", "# Other\n");
        File.SetLastWriteTimeUtc(Path.Combine(data.Root, "Other.md"), new DateTime(2026, 10, 28, 9, 0, 0, DateTimeKind.Utc));
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        js.EditUnsavable("# Plan\n\nUnsaved\n");
        await RunPalette(cut, "/review");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".review-panel .review-note button")), Wait);

        await StaleClick.ClickAsync(cut, ".review-panel .review-note button");

        cut.WaitForAssertion(() => Assert.Equal("Discard changes to Plan?", cut.Find("[role=dialog] .question").TextContent), Wait);
        Assert.Equal("Plan", cut.Find(".note-title").TextContent);
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");
        cut.WaitForAssertion(() => Assert.Equal("Other", cut.Find(".note-title").TextContent), Wait);
    }

    // 198 AC-2: both buttons sit in .top-bar-buttons after .top-bar-start, each with an inline svg. 695 AC-3: the
    // search pill's slot sits between them.
    [Fact]
    public async Task TopBar_HasTodayAndPickADayButtons()
    {
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        IElement bar = cut.Find(".top-bar");
        Assert.Equal(["top-bar-start", "top-bar-search", "top-bar-buttons"], bar.Children.Select(c => c.ClassName ?? string.Empty).ToArray());
        Assert.Equal(["search-open"], cut.Find(".top-bar-search").Children.Select(c => c.ClassName ?? string.Empty).ToArray());
        // Job 582: the start holds only Back and Forward.
        Assert.Equal(
            ["note-back", "note-forward"],
            cut.Find(".top-bar-start").Children.Select(c => c.ClassName ?? string.Empty).ToArray());
        foreach ((string css, string label) in new[] { ("today-open", "Today"), ("day-pick-open", "Pick a day") })
        {
            IElement button = cut.Find(".top-bar-buttons button." + css);
            Assert.Equal(label, button.GetAttribute("aria-label"));
            Assert.Equal(label, button.GetAttribute("title"));
            Assert.Equal("true", button.QuerySelector("svg")!.GetAttribute("aria-hidden"));
        }
    }

    // 216: clicks Today and waits until today's note is in the editor, mounted and ready, with its links panel loaded.
    private static async Task TodayAndOpen(IRenderedComponent<Main> cut, EditorJs js)
    {
        int mounts = js.Calls("ContextEditor.mount").Count;
        await StaleClick.ClickAsync(cut, "button.today-open");
        cut.WaitForAssertion(() => Assert.Equal("2026-10-29", cut.Find(".note-title").TextContent), Wait);
        cut.WaitForAssertion(() => Assert.Equal(mounts + 1, js.Calls("ContextEditor.mount").Count), Wait);
        cut.WaitForAssertion(() => Assert.True(cut.FindComponent<NoteEditor>().Instance.IsReady), Wait);
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Find(".links-panel").TextContent, StringComparison.Ordinal), Wait);
    }

    // 216 AC-1: with no note open, Today creates today's note (DailyNote.Compose) and opens it in the page editor.
    [Fact]
    public async Task TopBar_Today_NoNote_CreatesAndOpensTodaysNote()
    {
        data.AddTodo("call Anna", DesktopFixture.Today);
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        Assert.Single(cut.FindAll(".current-region p.no-note"));

        await TodayAndOpen(cut, js);

        Assert.Equal("Created 2026-10-29", cut.Find(".main-status").TextContent);
        Assert.True(cut.Find(".main-status").ClassList.Contains("accent"));
        Assert.Equal(
            "# 2026-10-29\n- ## Appointments\n  - No appointments.\n- ## Todos\n  - call Anna\n",
            File.ReadAllText(Path.Combine(data.Root, "2026-10-29.md")));
        Assert.Equal("2026-10-29", js.MountedName());
        Assert.Single(cut.FindAll(".note-editor"));
        Assert.Empty(cut.FindAll("p.no-note"));
        Assert.Empty(cut.FindAll("section.current"));
    }

    // 216 AC-1: with another clean note open, an existing today's note opens unchanged, with no status.
    [Fact]
    public async Task TopBar_Today_OtherCleanNote_OpensExistingUnchanged()
    {
        data.WriteNote("Plan", "# Plan\n");
        data.WriteNote("2026-10-29", "# mine\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName);

        await TodayAndOpen(cut, js);

        Assert.Equal("# mine\n", js.MountedText());
        Assert.Equal(string.Empty, cut.Find(".main-status").TextContent);
        Assert.Equal(before, FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName));
    }

    // 216 AC-2: with today's note open (clean or dirty), Today keeps the editor and its unsaved text, and closes a
    // shown Appointment, Settings, Tags or Triage page.
    [Fact]
    public async Task TopBar_Today_TodaysNoteOpen_KeepsEditorClosesPages()
    {
        data.WriteCalendar("work.ics", DesktopFixture.Calendar(
            DesktopFixture.Event("Budget", "20261029T140000", "20261029T150000")));
        data.WriteNote("Tagged", "#work\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await TodayAndOpen(cut, js);
        int mounts = js.Calls("ContextEditor.mount").Count;

        // The appointment page saves a dirty editor first, so it is shown over the clean note.
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".day-appointments button.appointment-item")), Wait);
        await StaleClick.ClickAsync(cut, ".day-appointments button.appointment-item");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".appointment-page")), Wait);
        await StaleClick.ClickAsync(cut, "button.today-open");
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".appointment-page")), Wait);
        Assert.Equal(mounts, js.Calls("ContextEditor.mount").Count);
        js.EditUnsavable("# 2026-10-29\n\nUnsaved\n");
        SortedDictionary<string, string> before = LayoutSnapshot.Take(cut, data.Root, TagIndex.FileName, RecentNotesStore.FileName);

        await StaleClick.ClickAsync(cut, "button.settings-open");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".settings-panel")), Wait);
        await StaleClick.ClickAsync(cut, "button.today-open");
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".settings-panel")), Wait);
        Assert.False(cut.Find(".note-area").HasAttribute("hidden"));

        await RunPalette(cut, "/tags");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".tags-panel")), Wait);
        await StaleClick.ClickAsync(cut, "button.today-open");
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".tags-panel")), Wait);

        await RunPalette(cut, "/triage");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".triage-panel")), Wait);
        await StaleClick.ClickAsync(cut, "button.today-open");
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".triage-panel")), Wait);


        Assert.False(cut.Find(".note-area").HasAttribute("hidden"));
        Assert.Equal("2026-10-29", cut.Find(".note-title").TextContent);
        Assert.Equal(mounts, js.Calls("ContextEditor.mount").Count);
        Assert.True(js.Dirty);
        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Equal(before, LayoutSnapshot.Take(cut, data.Root, TagIndex.FileName, RecentNotesStore.FileName));
    }

    // 216 AC-2: another dirty note is saved first, then today's note opens.
    [Fact]
    public async Task TopBar_Today_OtherDirtyNote_SavedFirst()
    {
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        js.Edit("# Plan\n\nTyped\n");

        await TodayAndOpen(cut, js);

        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Equal("# Plan\n\nTyped\n", File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
        Assert.Equal("Created 2026-10-29", cut.Find(".main-status").TextContent);
    }

    // 216 AC-2 (198 AC-4): when that save fails Today asks: Cancel keeps the note and writes nothing, Discard opens
    // today's note.
    [Fact]
    public async Task TopBar_Today_SaveFails_CancelOrDiscard()
    {
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        int mounts = js.Calls("ContextEditor.mount").Count;
        js.EditUnsavable("# Plan\n\nUnsaved\n");

        await StaleClick.ClickAsync(cut, "button.today-open");

        cut.WaitForAssertion(() => Assert.Equal("Discard changes to Plan?", cut.Find("[role=dialog] .question").TextContent), Wait);
        await StaleClick.ClickAsync(cut, "[role=dialog] button.cancel");
        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Equal("Plan", cut.Find(".note-title").TextContent);
        Assert.Equal(mounts, js.Calls("ContextEditor.mount").Count);
        Assert.True(js.Dirty);
        Assert.Equal("# Plan\n", File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
        Assert.False(File.Exists(Path.Combine(data.Root, "2026-10-29.md")));

        await StaleClick.ClickAsync(cut, "button.today-open");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[role=dialog]")), Wait);
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");
        cut.WaitForAssertion(() => Assert.Equal("2026-10-29", cut.Find(".note-title").TextContent), Wait);
        cut.WaitForAssertion(() => Assert.Equal(mounts + 1, js.Calls("ContextEditor.mount").Count), Wait);
        Assert.Equal("Created 2026-10-29", cut.Find(".main-status").TextContent);
        Assert.Equal("# Plan\n", File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
    }

    // 216 AC-3: a sensitive today's note opens through the unlock flow and is never rewritten.
    [Fact]
    public async Task TopBar_Today_SensitiveNote_OpensThroughUnlock()
    {
        data.Keys = FakeKeyStore.Ready();
        data.WriteSensitive("2026-10-29", "# secret day\n");
        data.Keys.AgreeThrows = true;
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        byte[] before = File.ReadAllBytes(Path.Combine(data.Root, "2026-10-29.ctxs"));

        await StaleClick.ClickAsync(cut, "button.today-open");

        cut.WaitForAssertion(() => Assert.Equal("Can't unlock 2026-10-29.", cut.Find(".unreadable").TextContent), Wait);
        Assert.Equal(1, data.Keys.Agrees);
        Assert.Equal(before, File.ReadAllBytes(Path.Combine(data.Root, "2026-10-29.ctxs")));
        Assert.False(File.Exists(Path.Combine(data.Root, "2026-10-29.md")));
        Assert.DoesNotContain("Created", cut.Find(".main-status").TextContent, StringComparison.Ordinal);
    }

    // 216 AC-3: a failed write shows the red line and opens nothing; an open note stays.
    [Fact]
    public async Task TopBar_Today_WriteFails_RedLineOpensNothing()
    {
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        string path = Path.Combine(data.Root, "2026-10-29.md");
        data.Actions!.BeforeWrite = () => Directory.CreateDirectory(path);

        await StaleClick.ClickAsync(cut, "button.today-open");

        cut.WaitForAssertion(
            () => Assert.Equal(DesktopActions.DailyNoteFailedText("2026-10-29"), cut.Find(".main-status").TextContent), Wait);
        Assert.Equal("Can't write 2026-10-29. Nothing was done.", cut.Find(".main-status").TextContent);
        Assert.True(cut.Find(".main-status").ClassList.Contains("red"));
        Assert.Empty(js.Calls("ContextEditor.mount"));
        Assert.Single(cut.FindAll(".current-region p.no-note"));

        await Open(cut, js, "Plan");
        int mounts = js.Calls("ContextEditor.mount").Count;
        await StaleClick.ClickAsync(cut, "button.today-open");
        cut.WaitForAssertion(
            () => Assert.Equal("Can't write 2026-10-29. Nothing was done.", cut.Find(".main-status").TextContent), Wait);
        Assert.Equal("Plan", cut.Find(".note-title").TextContent);
        Assert.Equal(mounts, js.Calls("ContextEditor.mount").Count);
        Assert.False(File.Exists(path));
    }

    // 216 AC-5: with no note open and no page shown, the note area holds only the grey placeholder.
    [Fact]
    public async Task NoNote_NoteAreaHoldsOnlyThePlaceholder()
    {
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        IElement area = cut.Find(".current-region .note-area");
        IElement only = Assert.Single(area.Children);
        Assert.Equal("P", only.TagName);
        Assert.Equal(["grey", "no-note"], only.ClassList.ToArray());
        Assert.Equal("No note open. Click Today to open today's note.", only.TextContent);
        Assert.Empty(cut.FindAll("section.current"));
        Assert.Empty(cut.FindAll("button.page-menu-open"));
    }

    // 198 AC-5: the popover opens and closes by button, Esc and backdrop; the view and the open note stay.
    [Fact]
    public async Task TopBar_Picker_OpensAndCloses_NothingElseChanges()
    {
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        int mounts = js.Calls("ContextEditor.mount").Count;

        await StaleClick.ClickAsync(cut, "button.day-pick-open");
        Assert.Single(cut.FindAll(".day-pick table[role=grid]"));
        Assert.Empty(cut.FindAll(".day-pick input"));
        Assert.Equal("true", cut.Find("button.day-pick-open").GetAttribute("aria-expanded"));
        await StaleClick.KeyDownAsync(cut, "button.day-pick-open", new KeyboardEventArgs { Key = "Escape" });
        Assert.Empty(cut.FindAll(".day-pick-backdrop"));
        Assert.Equal("false", cut.Find("button.day-pick-open").GetAttribute("aria-expanded"));
        await StaleClick.ClickAsync(cut, "button.day-pick-open");
        await StaleClick.KeyDownAsync(cut, ".day-pick button.day[tabindex='0']", new KeyboardEventArgs { Key = "Escape" });
        Assert.Empty(cut.FindAll(".day-pick-backdrop"));
        await StaleClick.ClickAsync(cut, "button.day-pick-open");
        await StaleClick.ClickAsync(cut, ".day-pick-backdrop");
        Assert.Empty(cut.FindAll(".day-pick"));
        await StaleClick.ClickAsync(cut, "button.day-pick-open");
        await StaleClick.ClickAsync(cut, "button.day-pick-open");
        Assert.Empty(cut.FindAll(".day-pick"));

        Assert.Equal("Plan", cut.Find(".note-title").TextContent);
        Assert.Equal(mounts, js.Calls("ContextEditor.mount").Count);
    }

    // 213: opens the calendar, steps to value's month with the month buttons and clicks that day's button (not a
    // neighbouring month's copy of it).
    private static async Task PickDate(IRenderedComponent<Main> cut, string value)
    {
        DateOnly day = DateOnly.ParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        string month = day.ToString("MMMM yyyy", CultureInfo.InvariantCulture);
        await StaleClick.ClickAsync(cut, "button.day-pick-open");
        DateOnly shown = DateOnly.ParseExact(cut.Find(".day-pick table[role=grid]").GetAttribute("aria-label") ?? string.Empty, "MMMM yyyy", CultureInfo.InvariantCulture);
        for (int i = 0; i < 2400 && shown.ToString("MMMM yyyy", CultureInfo.InvariantCulture) != month; i++)
        {
            await StaleClick.ClickAsync(cut, shown < day ? ".day-pick button.day-pick-next" : ".day-pick button.day-pick-prev");
            shown = DateOnly.ParseExact(cut.Find(".day-pick table[role=grid]").GetAttribute("aria-label") ?? string.Empty, "MMMM yyyy", CultureInfo.InvariantCulture);
        }

        string label = day.ToString("dddd, d MMMM yyyy", CultureInfo.InvariantCulture);
        await StaleClick.ClickAsync(cut, $".day-pick button.day:not(.outside)[aria-label^='{label}']");
    }

    // 212: picks value and waits until the day's note named name is in the editor, mounted and ready, with its links
    // panel loaded.
    private static async Task PickAndOpen(IRenderedComponent<Main> cut, EditorJs js, string value, string name)
    {
        int mounts = js.Calls("ContextEditor.mount").Count;
        await PickDate(cut, value);
        cut.WaitForAssertion(() => Assert.Equal(name, cut.Find(".note-title").GetAttribute("title")), Wait);
        cut.WaitForAssertion(() => Assert.Equal(mounts + 1, js.Calls("ContextEditor.mount").Count), Wait);
        cut.WaitForAssertion(() => Assert.True(cut.FindComponent<NoteEditor>().Instance.IsReady), Wait);
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Find(".links-panel").TextContent, StringComparison.Ordinal), Wait);
    }

    // 212: types text into the open editor, lets the auto save pause end and waits for grey Saved.
    private async Task TypeAndAutoSave(IRenderedComponent<Main> cut, EditorJs js, string text)
    {
        await js.Change(cut, text);
        cut.WaitForAssertion(() => Assert.Equal(1, data.AutoSave.Pending), Wait);
        data.AutoSave.Elapse();
        cut.WaitForAssertion(() => Assert.Equal("Saved.", cut.Find(".main-status").TextContent), Wait);
        Assert.Contains("grey", cut.Find(".main-status").ClassList);
    }

    // 212 AC-1: a picked day with no note creates it with that day's compose and opens it in the page editor.
    [Fact]
    public async Task TopBar_PickDay_CreatesThatDaysNoteAndOpensTheEditor()
    {
        data.WriteCalendar("work.ics", DesktopFixture.Calendar(
            DesktopFixture.Event("Planning", "20261120T090000Z", "20261120T093000Z"),
            DesktopFixture.Event("Today only", "20261029T090000Z", "20261029T093000Z")));
        data.AddTodo("Ship", new DateOnly(2026, 11, 20));
        data.AddTodo("Other day", new DateOnly(2026, 11, 21));
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await PickAndOpen(cut, js, "2026-11-20", "2026-11-20");

        Assert.Empty(cut.FindAll(".day-pick-backdrop"));
        Assert.Empty(cut.FindAll(".day-pick"));
        Assert.Equal("Created 2026-11-20", cut.Find(".main-status").TextContent);
        Assert.True(cut.Find(".main-status").ClassList.Contains("accent"));
        Assert.Equal(
            "# 2026-11-20\n- ## Appointments\n  - 10:00-10:30 Planning\n- ## Todos\n  - Ship\n",
            File.ReadAllText(Path.Combine(data.Root, "2026-11-20.md")));
        Assert.Single(cut.FindAll(".note-editor"));
        Assert.Empty(cut.FindAll("p.no-note"));
        Assert.Empty(cut.FindAll("section.current"));
    }

    // 212 AC-2: the story's test: typing into a picked day's note is saved by auto save.
    [Fact]
    public async Task TopBar_PickDay_TypingIsAutoSaved()
    {
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await PickAndOpen(cut, js, "2026-11-20", "2026-11-20");

        await TypeAndAutoSave(cut, js, "# 2026-11-20\n\nTyped at once\n");

        Assert.Equal("# 2026-11-20\n\nTyped at once\n", File.ReadAllText(Path.Combine(data.Root, "2026-11-20.md")));
    }

    // 212 AC-3: an existing plain day note opens as it is: nothing written, no Created text.
    [Fact]
    public async Task TopBar_PickDay_ExistingNote_OpensUnchanged()
    {
        data.WriteNote("2026-11-20", "# mine\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName);

        await PickAndOpen(cut, js, "2026-11-20", "2026-11-20");

        Assert.Equal("# mine\n", js.MountedText());
        Assert.Equal(before, FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName));
        Assert.DoesNotContain("Created", cut.Find(".main-status").TextContent, StringComparison.Ordinal);
    }

    // 212 AC-3: an existing sensitive day note goes through the unlock flow like /today and is never rewritten.
    [Fact]
    public async Task TopBar_PickDay_SensitiveNote_OpensThroughUnlock()
    {
        data.Keys = FakeKeyStore.Ready();
        data.WriteSensitive("2026-11-20", "# secret day\n");
        data.Keys.AgreeThrows = true;
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName);

        await PickDate(cut, "2026-11-20");

        cut.WaitForAssertion(() => Assert.Equal("Can't unlock 2026-11-20.", cut.Find(".unreadable").TextContent), Wait);
        Assert.Equal(1, data.Keys.Agrees);
        Assert.Equal(before, FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName));
        Assert.False(File.Exists(Path.Combine(data.Root, "2026-11-20.md")));
        Assert.DoesNotContain("Created", cut.Find(".main-status").TextContent, StringComparison.Ordinal);
    }

    // 212 AC-4: picking today's date opens today's daily note in the editor, and typing is auto saved.
    [Fact]
    public async Task TopBar_PickToday_OpensTodaysNoteInTheEditor()
    {
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await PickAndOpen(cut, js, "2026-10-29", "2026-10-29");

        Assert.Empty(cut.FindAll("p.no-note"));
        Assert.Equal("Created 2026-10-29", cut.Find(".main-status").TextContent);
        await TypeAndAutoSave(cut, js, "# 2026-10-29\n\nToday typed\n");
        Assert.Equal("# 2026-10-29\n\nToday typed\n", File.ReadAllText(Path.Combine(data.Root, "2026-10-29.md")));
        int mounts = js.Calls("ContextEditor.mount").Count;
        await StaleClick.ClickAsync(cut, "button.settings-open");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".settings-panel")), Wait);
        await StaleClick.ClickAsync(cut, "button.today-open");
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".settings-panel")), Wait);
        Assert.Equal("2026-10-29", cut.Find(".note-title").TextContent);
        Assert.Equal(mounts, js.Calls("ContextEditor.mount").Count);
        Assert.Equal("end-day", (await MenuIdsAsync(cut))[0]);
    }

    // 216 AC-7: End the day is the first More actions item on today's daily note only: not with no note open, not on
    // another note, not while a page is shown.
    [Fact]
    public async Task EndDay_InTheMenuOnlyOnTodaysNote()
    {
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        Assert.Empty(cut.FindAll("button.page-menu-open"));

        await Open(cut, js, "Plan");
        string[] plan = await MenuIdsAsync(cut);
        Assert.DoesNotContain("end-day", plan);

        await TodayAndOpen(cut, js);
        string[] today = await MenuIdsAsync(cut);
        Assert.Equal(["end-day", "standup", .. plan], today);
        await OpenMenuAsync(cut);
        IElement item = cut.Find(".page-menu button.end-day");
        Assert.Equal("End the day", item.TextContent);
        Assert.Equal("menuitem", item.GetAttribute("role"));
        await StaleClick.ClickAsync(cut, ".page-menu-backdrop");

        await StaleClick.ClickAsync(cut, "button.settings-open");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".settings-panel")), Wait);
        Assert.Empty(cut.FindAll("button.page-menu-open"));
    }

    // 216 AC-8 (200 AC-6, 171 AC-13): End the day on today's clean note closes the day, shows the grey result in the
    // main status line and reloads the editor, so the new sections show and a later save is not refused. 632 AC-6:
    // no ## Worked section is written.
    [Fact]
    public async Task EndDay_FromTheMenu_ClosesTheDay_GreyStatus_Reloads()
    {
        data.AddTodo("call Anna", DesktopFixture.Today);
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await TodayAndOpen(cut, js);
        int mounts = js.Calls("ContextEditor.mount").Count;

        await ChooseAsync(cut, "end-day");

        cut.WaitForAssertion(() => Assert.Equal(mounts + 1, js.Calls("ContextEditor.mount").Count), Wait);
        IElement line = cut.Find("p.main-status");
        Assert.Equal("Day closed. Moved 1 todo(s) to 2026-10-30.", line.TextContent);
        Assert.Equal("status", line.GetAttribute("role"));
        Assert.Equal(line.TextContent, line.GetAttribute("title"));
        Assert.True(line.ClassList.Contains("grey"));
        string closed = File.ReadAllText(Path.Combine(data.Root, "2026-10-29.md"));
        Assert.DoesNotContain("Worked", closed, StringComparison.Ordinal);
        Assert.Contains("- ## Moved to tomorrow\n  - call Anna\n", closed, StringComparison.Ordinal);
        Assert.Equal(closed, js.MountedText());
        Assert.False(File.Exists(Path.Combine(data.Root, SettingsStore.FileName)));
        Assert.Empty(cut.FindAll(".page-menu"));
        Assert.Empty(cut.FindAll(".day-end-status"));
        cut.WaitForAssertion(() => Assert.True(cut.FindComponent<NoteEditor>().Instance.IsReady), Wait);

        await TypeAndAutoSave(cut, js, closed + "\nAfter the day\n");
        Assert.Equal(closed + "\nAfter the day\n", File.ReadAllText(Path.Combine(data.Root, "2026-10-29.md")));
    }

    // 216 AC-8: unsaved text in today's note is saved first, then the day is closed on top of it.
    [Fact]
    public async Task EndDay_DirtyEditor_SavesFirst()
    {
        data.AddTodo("call Anna", DesktopFixture.Today);
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await TodayAndOpen(cut, js);
        int mounts = js.Calls("ContextEditor.mount").Count;
        js.Edit("# 2026-10-29\n\nTyped first\n");

        await ChooseAsync(cut, "end-day");

        cut.WaitForAssertion(() => Assert.Equal(mounts + 1, js.Calls("ContextEditor.mount").Count), Wait);
        string closed = File.ReadAllText(Path.Combine(data.Root, "2026-10-29.md"));
        Assert.StartsWith("# 2026-10-29\n\nTyped first\n", closed, StringComparison.Ordinal);
        Assert.Contains("## Moved to tomorrow\n", closed, StringComparison.Ordinal);
        Assert.Equal(closed, js.MountedText());
        Assert.True(cut.Find("p.main-status").ClassList.Contains("grey"));
    }

    // 216 AC-8: when that save fails, the red line asks to save first and nothing is written.
    [Fact]
    public async Task EndDay_SaveFails_RedLine_NothingWritten()
    {
        data.AddTodo("call Anna", DesktopFixture.Today);
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await TodayAndOpen(cut, js);
        int mounts = js.Calls("ContextEditor.mount").Count;
        js.EditUnsavable("# 2026-10-29\n\nUnsaved\n");
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName);

        await ChooseAsync(cut, "end-day");

        cut.WaitForAssertion(() => Assert.Equal("Save 2026-10-29 first.", cut.Find("p.main-status").TextContent), Wait);
        Assert.True(cut.Find("p.main-status").ClassList.Contains("red"));
        Assert.Equal(before, FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName));
        Assert.Equal(mounts, js.Calls("ContextEditor.mount").Count);
        Assert.True(js.Dirty);
    }

    // 216 AC-7, AC-8 (200 AC-6): a sensitive today's note has End the day first in its menu; the refusal shows the red
    // main status line and no key-store call is made for it.
    [Fact]
    public async Task EndDay_FromTheMenu_Sensitive_RedStatus()
    {
        data.Keys = FakeKeyStore.Ready();
        data.WriteSensitive("2026-10-29", "# secret day\n");
        data.Keys.AgreeThrows = true;
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await StaleClick.ClickAsync(cut, "button.today-open");
        cut.WaitForAssertion(() => Assert.Equal("Can't unlock 2026-10-29.", cut.Find(".unreadable").TextContent), Wait);
        cut.WaitForAssertion(() => Assert.Contains(cut.FindAll(".links-panel p"), p => p.TextContent == "Sensitive notes have no links."), Wait);
        Assert.Equal(["end-day", "standup", "rename", "delete", "history", "clean-escapes", "pin", "focus", "summarize", "suggest-todos", "make-plain", "lock"], await MenuIdsAsync(cut));
        int agrees = data.Keys.Agrees;
        byte[] bytes = File.ReadAllBytes(Path.Combine(data.Root, "2026-10-29.ctxs"));

        await ChooseAsync(cut, "end-day");

        cut.WaitForAssertion(() => Assert.Equal("2026-10-29 is sensitive. Nothing was written to it.", cut.Find("p.main-status").TextContent), Wait);
        Assert.True(cut.Find("p.main-status").ClassList.Contains("red"));
        Assert.Equal(agrees, data.Keys.Agrees);
        Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(data.Root, "2026-10-29.ctxs")));
    }

    // 265 AC-10: Standup is right after End the day, on today's daily note only.
    [Fact]
    public async Task Standup_InTheMenuOnlyOnTodaysNote_AfterEndDay()
    {
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await Open(cut, js, "Plan");
        Assert.DoesNotContain("standup", await MenuIdsAsync(cut));

        await TodayAndOpen(cut, js);
        string[] ids = await MenuIdsAsync(cut);
        Assert.Equal(["end-day", "standup"], ids[..2]);
        await OpenMenuAsync(cut);
        IElement item = cut.Find(".page-menu button.standup");
        Assert.Equal("Standup", item.TextContent);
        Assert.Equal("menuitem", item.GetAttribute("role"));
    }

    // 265 AC-8, AC-10: Standup on today's note writes the section, shows the grey status line and reloads the editor
    // so it shows ## Standup; settings.json is not written (AC-11).
    [Fact]
    public async Task Standup_FromTheMenu_GreyStatus_EditorShowsSection()
    {
        data.AddTodo("call Anna", DesktopFixture.Today);
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await TodayAndOpen(cut, js);
        int mounts = js.Calls("ContextEditor.mount").Count;

        await ChooseAsync(cut, "standup");

        cut.WaitForAssertion(() => Assert.Equal(mounts + 1, js.Calls("ContextEditor.mount").Count), Wait);
        IElement line = cut.Find("p.main-status");
        Assert.Equal("Standup written to 2026-10-29.", line.TextContent);
        Assert.True(line.ClassList.Contains("grey"));
        string text = File.ReadAllText(Path.Combine(data.Root, "2026-10-29.md"));
        Assert.Contains("\n- ## Standup\n  - Yesterday (", text, StringComparison.Ordinal);
        Assert.Contains("\n  - Today\n    - call Anna\n", text, StringComparison.Ordinal);
        Assert.Equal(text, js.MountedText());
        Assert.False(File.Exists(Path.Combine(data.Root, SettingsStore.FileName)));
        cut.WaitForAssertion(() => Assert.True(cut.FindComponent<NoteEditor>().Instance.IsReady), Wait);
    }

    // 265 AC-10: unsaved text is saved first, then the section is written on top of it.
    [Fact]
    public async Task Standup_DirtyEditor_SavesFirst()
    {
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await TodayAndOpen(cut, js);
        int mounts = js.Calls("ContextEditor.mount").Count;
        js.Edit("# 2026-10-29\n\nTyped first\n");

        await ChooseAsync(cut, "standup");

        cut.WaitForAssertion(() => Assert.Equal(mounts + 1, js.Calls("ContextEditor.mount").Count), Wait);
        string text = File.ReadAllText(Path.Combine(data.Root, "2026-10-29.md"));
        Assert.StartsWith("# 2026-10-29\n\nTyped first\n\n## Standup\n\n", text, StringComparison.Ordinal);
        Assert.Equal(text, js.MountedText());
        Assert.Equal("Standup written to 2026-10-29.", cut.Find("p.main-status").TextContent);
    }

    // 265 AC-10: when that save fails, the red line asks to save first and nothing is written.
    [Fact]
    public async Task Standup_SaveFails_RedLine_NothingWritten()
    {
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await TodayAndOpen(cut, js);
        int mounts = js.Calls("ContextEditor.mount").Count;
        js.EditUnsavable("# 2026-10-29\n\nUnsaved\n");
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName);

        await ChooseAsync(cut, "standup");

        cut.WaitForAssertion(() => Assert.Equal("Save 2026-10-29 first.", cut.Find("p.main-status").TextContent), Wait);
        Assert.True(cut.Find("p.main-status").ClassList.Contains("red"));
        Assert.Equal(before, FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName));
        Assert.Equal(mounts, js.Calls("ContextEditor.mount").Count);
        Assert.True(js.Dirty);
    }

    // 265 AC-9: a sensitive today's note: the red line, no key-store call, the file unchanged.
    [Fact]
    public async Task Standup_Sensitive_RedStatus()
    {
        data.Keys = FakeKeyStore.Ready();
        data.WriteSensitive("2026-10-29", "# secret day\n");
        data.Keys.AgreeThrows = true;
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await StaleClick.ClickAsync(cut, "button.today-open");
        cut.WaitForAssertion(() => Assert.Equal("Can't unlock 2026-10-29.", cut.Find(".unreadable").TextContent), Wait);
        cut.WaitForAssertion(() => Assert.Contains(cut.FindAll(".links-panel p"), p => p.TextContent == "Sensitive notes have no links."), Wait);
        int agrees = data.Keys.Agrees;
        byte[] bytes = File.ReadAllBytes(Path.Combine(data.Root, "2026-10-29.ctxs"));

        await ChooseAsync(cut, "standup");

        cut.WaitForAssertion(() => Assert.Equal("2026-10-29 is sensitive, so no standup can be written.", cut.Find("p.main-status").TextContent), Wait);
        Assert.True(cut.Find("p.main-status").ClassList.Contains("red"));
        Assert.Equal(agrees, data.Keys.Agrees);
        Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(data.Root, "2026-10-29.ctxs")));
    }

    // 265 AC-10: /standup (an argument ignored) with another note open opens today's note, writes the section, shows
    // the grey line and the editor shows ## Standup. 958 AC-5, AC-7: today's note opens first (its first mount has no
    // ## Standup), then the Standup item writes and reloads (the next mount shows it, equal to the file).
    [Theory]
    [InlineData("/standup")]
    [InlineData("/standup extra words")]
    public async Task PaletteStandup_OpensTodayAndWrites(string command)
    {
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        int mounts = js.Calls("ContextEditor.mount").Count;

        await RunPalette(cut, command);

        cut.WaitForAssertion(() => Assert.Equal("Standup written to 2026-10-29.", cut.Find("p.main-status").TextContent), Wait);
        cut.WaitForAssertion(() => Assert.Contains("## Standup", js.MountedText(), StringComparison.Ordinal), Wait);
        cut.WaitForAssertion(() => Assert.Equal(mounts + 2, js.Calls("ContextEditor.mount").Count), Wait);
        Assert.Equal("2026-10-29", cut.Find(".note-title").TextContent);
        Assert.True(cut.Find("p.main-status").ClassList.Contains("grey"));
        Assert.Equal(File.ReadAllText(Path.Combine(data.Root, "2026-10-29.md")), js.MountedText());
        Assert.Equal("# Plan\n", File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
        AssertStandupMountOrder(js, mounts);
    }

    // 958 AC-7: the first mount after `before` is today's note without ## Standup, the next (the Standup item's
    // reload) is today's note with it, equal to the file on disk.
    private void AssertStandupMountOrder(EditorJs js, int before)
    {
        IReadOnlyList<JSRuntimeInvocation> calls = js.Calls("ContextEditor.mount");
        Assert.Equal("2026-10-29", (string)calls[before].Arguments[4]!);
        Assert.DoesNotContain("## Standup", (string)calls[before].Arguments[1]!, StringComparison.Ordinal);
        Assert.Equal("2026-10-29", (string)calls[before + 1].Arguments[4]!);
        Assert.Contains("## Standup", (string)calls[before + 1].Arguments[1]!, StringComparison.Ordinal);
        Assert.Equal(File.ReadAllText(Path.Combine(data.Root, "2026-10-29.md")), (string)calls[before + 1].Arguments[1]!);
    }

    // 958 AC-5, AC-7: /standup with no note open opens today's note first, then writes the section.
    [Fact]
    public async Task PaletteStandup_FromNoNote_OpensThenWrites()
    {
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("p.no-note")), Wait);
        int mounts = js.Calls("ContextEditor.mount").Count;

        await RunPalette(cut, "/standup");

        cut.WaitForAssertion(() => Assert.Equal("Standup written to 2026-10-29.", cut.Find("p.main-status").TextContent), Wait);
        cut.WaitForAssertion(() => Assert.Equal(mounts + 2, js.Calls("ContextEditor.mount").Count), Wait);
        Assert.Equal("2026-10-29", cut.Find(".note-title").TextContent);
        AssertStandupMountOrder(js, mounts);
    }

    // 958 AC-5: another note's unsaved text that can't be saved asks first; Cancel opens nothing and writes nothing,
    // Discard on a second try opens today's note and then writes the section.
    [Fact]
    public async Task PaletteStandup_DirtyEditor_CancelWritesNothing()
    {
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        int mounts = js.Calls("ContextEditor.mount").Count;
        js.EditUnsavable("# Plan\n\nUnsaved\n");
        string today = Path.Combine(data.Root, "2026-10-29.md");

        await RunPalette(cut, "/standup");

        cut.WaitForAssertion(() => Assert.Equal("Discard changes to Plan?", cut.Find("[role=dialog] .question").TextContent), Wait);
        await StaleClick.ClickAsync(cut, "[role=dialog] button.cancel");
        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Equal("Plan", cut.Find(".note-title").TextContent);
        Assert.False(File.Exists(today));
        Assert.Equal(mounts, js.Calls("ContextEditor.mount").Count);

        await RunPalette(cut, "/standup");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[role=dialog]")), Wait);
        // Today's note mounts as a new editor, without Plan's discarded edit.
        js.CleanOnMount = true;
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");

        cut.WaitForAssertion(() => Assert.Equal("Standup written to 2026-10-29.", cut.Find("p.main-status").TextContent), Wait);
        cut.WaitForAssertion(() => Assert.Equal(mounts + 2, js.Calls("ContextEditor.mount").Count), Wait);
        Assert.Equal("2026-10-29", cut.Find(".note-title").TextContent);
        Assert.Equal("# Plan\n", File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
        AssertStandupMountOrder(js, mounts);
    }

    // 265 AC-10: /standup with today's note already open writes into it and reloads the editor.
    [Fact]
    public async Task PaletteStandup_TodayOpen_WritesAndReloads()
    {
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await TodayAndOpen(cut, js);
        int mounts = js.Calls("ContextEditor.mount").Count;

        await RunPalette(cut, "/standup");

        cut.WaitForAssertion(() => Assert.Equal(mounts + 1, js.Calls("ContextEditor.mount").Count), Wait);
        Assert.Equal("Standup written to 2026-10-29.", cut.Find("p.main-status").TextContent);
        Assert.Contains("\n- ## Standup\n  - ", js.MountedText(), StringComparison.Ordinal);
    }

    // 212 AC-5: another note's unsaved changes are saved first, then the picked day's note opens.
    [Fact]
    public async Task TopBar_PickDay_DirtyEditor_SavesFirstThenOpens()
    {
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        js.Edit("# Plan\n\nTyped\n");

        await PickAndOpen(cut, js, "2026-11-20", "2026-11-20");

        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Equal("# Plan\n\nTyped\n", File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
        Assert.True(File.Exists(Path.Combine(data.Root, "2026-11-20.md")));
    }

    // 212 AC-5: when that save fails the discard dialog asks: Cancel keeps the note and its text, Confirm opens the day.
    [Fact]
    public async Task TopBar_PickDay_SaveFails_CancelOrConfirm()
    {
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        int mounts = js.Calls("ContextEditor.mount").Count;
        js.EditUnsavable("# Plan\n\nUnsaved\n");

        await PickDate(cut, "2026-11-20");

        cut.WaitForAssertion(() => Assert.Equal("Discard changes to Plan?", cut.Find("[role=dialog] .question").TextContent), Wait);
        Assert.False(File.Exists(Path.Combine(data.Root, "2026-11-20.md")));
        await StaleClick.ClickAsync(cut, "[role=dialog] button.cancel");
        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Equal("Plan", cut.Find(".note-title").TextContent);
        Assert.Equal(mounts, js.Calls("ContextEditor.mount").Count);
        Assert.True(js.Dirty);
        Assert.Equal("# Plan\n", File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
        Assert.False(File.Exists(Path.Combine(data.Root, "2026-11-20.md")));

        await PickDate(cut, "2026-11-20");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[role=dialog]")), Wait);
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");
        cut.WaitForAssertion(() => Assert.Equal("2026-11-20", cut.Find(".note-title").TextContent), Wait);
        cut.WaitForAssertion(() => Assert.Equal(mounts + 1, js.Calls("ContextEditor.mount").Count), Wait);
        Assert.Equal("Created 2026-11-20", cut.Find(".main-status").TextContent);
        Assert.Equal("# Plan\n", File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
    }

    // 212 AC-5: picking the day of the note already open changes nothing: no dialog, no remount, unsaved text kept.
    [Fact]
    public async Task TopBar_PickDay_SameDay_KeepsTheEditor()
    {
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await PickAndOpen(cut, js, "2026-11-20", "2026-11-20");
        js.EditUnsavable("# 2026-11-20\n\nUnsaved\n");
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName);

        await PickDate(cut, "2026-11-20");

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".day-pick")), Wait);
        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Equal("2026-11-20", cut.Find(".note-title").TextContent);
        Assert.Single(js.Calls("ContextEditor.mount"));
        Assert.True(js.Dirty);
        Assert.Empty(js.Calls("ContextEditor.getMarkdown"));
        Assert.Equal(before, FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName));
    }

    // 212 AC-6: a day note that can't be written gives the red line, opens no editor and keeps the shown view.
    [Fact]
    public async Task TopBar_PickDay_WriteFails_RedLineViewKept()
    {
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        string first = Path.Combine(data.Root, "2026-11-20.md");
        string second = Path.Combine(data.Root, "2026-11-21.md");
        data.Actions!.BeforeWrite = () =>
        {
            Directory.CreateDirectory(first);
            Directory.CreateDirectory(second);
        };

        await PickDate(cut, "2026-11-20");

        cut.WaitForAssertion(
            () => Assert.Equal("Can't write 2026-11-20. Nothing was done.", cut.Find(".main-status").TextContent), Wait);
        Assert.True(cut.Find(".main-status").ClassList.Contains("red"));
        Assert.Empty(js.Calls("ContextEditor.mount"));
        Assert.Equal("No note open. Click Today to open today's note.", cut.Find(".note-area p.no-note").TextContent);
        Assert.False(File.Exists(first));

        await Open(cut, js, "Plan");
        int mounts = js.Calls("ContextEditor.mount").Count;
        await PickDate(cut, "2026-11-21");
        cut.WaitForAssertion(
            () => Assert.Equal("Can't write 2026-11-21. Nothing was done.", cut.Find(".main-status").TextContent), Wait);
        Assert.Equal("Plan", cut.Find(".note-title").TextContent);
        Assert.Equal(mounts, js.Calls("ContextEditor.mount").Count);
        Assert.False(File.Exists(second));
    }

    // 216 AC-10 (213 AC-7, replaces 198 AC-8, the typed date input): Main passes Today and Selected: a daily note selects
    // its day (also behind a page), no note or another note selects nothing and the calendar opens on today's month.
    [Fact]
    public async Task TopBar_Calendar_SelectedFollowsTheShownDay()
    {
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName);

        await StaleClick.ClickAsync(cut, "button.day-pick-open");
        Assert.Equal("October 2026", cut.Find(".day-pick table[role=grid]").GetAttribute("aria-label"));
        Assert.Empty(cut.FindAll(".day-pick button.day.selected"));
        Assert.Single(cut.FindAll(".day-pick button.day.today"));
        Assert.Equal("Thursday, 29 October 2026", cut.Find(".day-pick button.day[tabindex='0']").GetAttribute("aria-label"));
        await StaleClick.ClickAsync(cut, ".day-pick-backdrop");
        Assert.Equal(before, FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName));

        await Open(cut, js, "Plan");
        await StaleClick.ClickAsync(cut, "button.day-pick-open");
        Assert.Empty(cut.FindAll(".day-pick button.day.selected"));
        Assert.Single(cut.FindAll(".day-pick button.day.today"));
        Assert.Equal("Thursday, 29 October 2026", cut.Find(".day-pick button.day[tabindex='0']").GetAttribute("aria-label"));
        await StaleClick.ClickAsync(cut, ".day-pick-backdrop");

        // 1171: a picked day gets its note, so its label ends in "has notes".
        await PickAndOpen(cut, js, "2026-11-20", "2026-11-20");
        await StaleClick.ClickAsync(cut, "button.day-pick-open");
        Assert.Equal("November 2026", cut.Find(".day-pick table[role=grid]").GetAttribute("aria-label"));
        Assert.StartsWith("Friday, 20 November 2026", cut.Find(".day-pick button.day.selected").GetAttribute("aria-label"), StringComparison.Ordinal);
        Assert.StartsWith("Friday, 20 November 2026", cut.Find(".day-pick button.day[tabindex='0']").GetAttribute("aria-label"), StringComparison.Ordinal);
        Assert.Contains("outside", cut.Find(".day-pick button.day.today").ClassList);
        await StaleClick.ClickAsync(cut, ".day-pick-backdrop");

        await TodayAndOpen(cut, js);
        await StaleClick.ClickAsync(cut, "button.day-pick-open");
        Assert.Equal("October 2026", cut.Find(".day-pick table[role=grid]").GetAttribute("aria-label"));
        Assert.StartsWith("Thursday, 29 October 2026", cut.Find(".day-pick button.day.today.selected").GetAttribute("aria-label"), StringComparison.Ordinal);
        await StaleClick.ClickAsync(cut, ".day-pick-backdrop");
        await StaleClick.ClickAsync(cut, "button.settings-open");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".settings-panel")), Wait);
        await StaleClick.ClickAsync(cut, "button.day-pick-open");
        Assert.StartsWith("Thursday, 29 October 2026", cut.Find(".day-pick button.day.today.selected").GetAttribute("aria-label"), StringComparison.Ordinal);
        await StaleClick.ClickAsync(cut, ".day-pick-backdrop");
    }

    // 212 AC-7: Today then a note name, and Today then /today, end in an editor whose change auto save saves.
    [Fact]
    public async Task Routes_TodayThenNoteOrToday_EditorSaves()
    {
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await TodayAndOpen(cut, js);
        await Open(cut, js, "Plan");
        await TypeAndAutoSave(cut, js, "# Plan\n\nFrom a name\n");
        Assert.Equal("# Plan\n\nFrom a name\n", File.ReadAllText(Path.Combine(data.Root, "Plan.md")));

        await TodayAndOpen(cut, js);
        int mounts = js.Calls("ContextEditor.mount").Count;
        await RunPalette(cut, "/today");
        cut.WaitForAssertion(() => Assert.Equal("2026-10-29", cut.Find(".note-title").TextContent), Wait);
        Assert.Equal(mounts, js.Calls("ContextEditor.mount").Count);
        cut.WaitForAssertion(() => Assert.True(cut.FindComponent<NoteEditor>().Instance.IsReady), Wait);
        await TypeAndAutoSave(cut, js, "# 2026-10-29\n\nFrom today\n");
        Assert.Equal("# 2026-10-29\n\nFrom today\n", File.ReadAllText(Path.Combine(data.Root, "2026-10-29.md")));
    }

    // 212 AC-7: day A then day B opens B (A left as saved); a day then a note name opens the note; each saves.
    [Fact]
    public async Task Routes_DayThenDayOrNote_EditorSaves()
    {
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await PickAndOpen(cut, js, "2026-11-20", "2026-11-20");
        await TypeAndAutoSave(cut, js, "# 2026-11-20\n\nDay A\n");
        await PickAndOpen(cut, js, "2026-11-21", "2026-11-21");
        Assert.Equal("# 2026-11-20\n\nDay A\n", File.ReadAllText(Path.Combine(data.Root, "2026-11-20.md")));
        await TypeAndAutoSave(cut, js, "# 2026-11-21\n\nDay B\n");
        Assert.Equal("# 2026-11-21\n\nDay B\n", File.ReadAllText(Path.Combine(data.Root, "2026-11-21.md")));

        await Open(cut, js, "Plan");
        await TypeAndAutoSave(cut, js, "# Plan\n\nAfter a day\n");
        Assert.Equal("# Plan\n\nAfter a day\n", File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
        Assert.Equal("# 2026-11-21\n\nDay B\n", File.ReadAllText(Path.Combine(data.Root, "2026-11-21.md")));
    }

    // 212 AC-8: a picked day's note has the plain-note menu, a sensitive one the sensitive-note menu; no End the day.
    [Fact]
    public async Task TopBar_PickDay_MenuHasTheNotesItems()
    {
        data.Keys = FakeKeyStore.Ready();
        data.WriteSensitive("2026-11-21", "# secret day\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await PickAndOpen(cut, js, "2026-11-20", "2026-11-20");
        // Job 584: the new daily note is an outline note, so Outline note shows (checked).
        Assert.Equal(
            [
                "rename", "delete", "history", "clean-escapes", "pin", "focus", "summarize", "suggest-todos", "new-subpage", "move", "outline-note", "open-external", "export", "share",
                "mark-sensitive",
            ],
            await MenuIdsAsync(cut));

        await PickDate(cut, "2026-11-21");
        cut.WaitForAssertion(() => Assert.Equal("2026-11-21", cut.Find(".note-title").TextContent), Wait);
        cut.WaitForAssertion(() => Assert.Contains(cut.FindAll(".links-panel p"), p => p.TextContent == "Sensitive notes have no links."), Wait);
        Assert.Equal(["rename", "delete", "history", "clean-escapes", "pin", "focus", "summarize", "suggest-todos", "make-plain", "lock"], await MenuIdsAsync(cut));
    }

    // 199 AC-1, 241: Today is the first icon button, then (703) Journal, Capture and Pick a day; no popover at first
    // (695: Search is the pill in the middle, not one of these). (216: with no note open the menu has no items, so
    // there is no … button.)
    [Fact]
    public async Task TopBar_TodayButtonFirst_NoPopoverAtFirst()
    {
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        Assert.Equal(
            ["today-open", "journal-page-open", "capture-open", "day-pick-open"],
            cut.FindAll(".top-bar-buttons > button").Select(b => b.ClassName ?? string.Empty).ToArray());
        IElement button = cut.Find("button.capture-open");
        Assert.Equal("Capture", button.GetAttribute("aria-label"));
        Assert.Equal("Capture", button.GetAttribute("title"));
        Assert.Equal("false", button.GetAttribute("aria-expanded"));
        IElement svg = Assert.Single(button.QuerySelectorAll("svg"));
        Assert.Equal("true", svg.GetAttribute("aria-hidden"));
        Assert.Equal("currentColor", svg.GetAttribute("stroke"));
        Assert.Equal("18", svg.GetAttribute("width"));
        Assert.Equal("18", svg.GetAttribute("height"));
        Assert.Empty(cut.FindAll(".capture-pop"));
        Assert.Empty(cut.FindAll(".capture-pop-backdrop"));
    }

    // 199 AC-2: Capture opens the popover with its text field, which takes the focus.
    [Fact]
    public async Task TopBar_Capture_OpensPopoverAndFocusesTheField()
    {
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await StaleClick.ClickAsync(cut, "button.capture-open");

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".capture-pop")), Wait);
        Assert.Single(cut.FindAll(".capture-pop-backdrop"));
        IElement input = cut.Find(".capture-pop input[aria-label=Capture]");
        Assert.Equal("text", input.GetAttribute("type"));
        Assert.Equal("Capture to inbox", input.GetAttribute("placeholder"));
        Assert.Equal("1000", input.GetAttribute("maxlength"));
        Assert.Equal("true", cut.Find("button.capture-open").GetAttribute("aria-expanded"));
        cut.WaitForAssertion(
            () => Assert.Contains(
                data.JsCalls().Where(i => i.Identifier == "Blazor._internal.domWrapper.focus"),
                i => i.Arguments[0] is ElementReference r && r.Id == ElementRefs.Id<TopBar, Main>(cut, "captureField")),
            Wait);
    }

    // 199 AC-3: Esc, the backdrop and a second click each close the popover; nothing is written.
    [Fact]
    public async Task TopBar_Capture_ClosesByEscBackdropAndButton_NothingWritten()
    {
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await StaleClick.ClickAsync(cut, "button.capture-open");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".capture-pop")), Wait);
        await StaleClick.InputAsync(cut, ".capture-pop input", new ChangeEventArgs { Value = "buy milk" });
        await StaleClick.KeyDownAsync(cut, ".capture-pop input", new KeyboardEventArgs { Key = "Escape" });
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".capture-pop")), Wait);
        Assert.Equal("false", cut.Find("button.capture-open").GetAttribute("aria-expanded"));

        await StaleClick.ClickAsync(cut, "button.capture-open");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".capture-pop")), Wait);
        await StaleClick.ClickAsync(cut, ".capture-pop-backdrop");
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".capture-pop-backdrop")), Wait);

        await StaleClick.ClickAsync(cut, "button.capture-open");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".capture-pop")), Wait);
        await StaleClick.ClickAsync(cut, "button.capture-open");
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".capture-pop")), Wait);

        Assert.False(File.Exists(Path.Combine(data.Root, "inbox.md")));
    }

    // 199 AC-4: opening one popover closes the other; at most one exists at any time.
    [Fact]
    public async Task TopBar_CaptureAndDayPick_OnlyOneOpen()
    {
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await StaleClick.ClickAsync(cut, "button.day-pick-open");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".day-pick")), Wait);
        await StaleClick.ClickAsync(cut, "button.capture-open");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".capture-pop")), Wait);
        Assert.Empty(cut.FindAll(".day-pick"));
        Assert.Empty(cut.FindAll(".day-pick-backdrop"));

        await StaleClick.ClickAsync(cut, "button.day-pick-open");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".day-pick")), Wait);
        Assert.Empty(cut.FindAll(".capture-pop"));
        Assert.Empty(cut.FindAll(".capture-pop-backdrop"));
        Assert.Equal("false", cut.Find("button.capture-open").GetAttribute("aria-expanded"));
    }

    private static async Task CaptureByIcon(IRenderedComponent<Main> cut, string text)
    {
        if (cut.FindAll(".capture-pop").Count == 0)
        {
            await StaleClick.ClickAsync(cut, "button.capture-open");
            cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".capture-pop")), Wait);
        }

        await StaleClick.InputAsync(cut, ".capture-pop input", new ChangeEventArgs { Value = text });
        await StaleClick.KeyDownAsync(cut, ".capture-pop input", new KeyboardEventArgs { Key = "Enter" });
    }

    // 199 AC-5: Return captures to a new inbox, says Captured., closes the popover and empties the field.
    [Fact]
    public async Task TopBar_Capture_Return_WritesClosesAndEmpties()
    {
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await CaptureByIcon(cut, "buy milk");

        cut.WaitForAssertion(() => Assert.Equal("Captured.", cut.Find(".main-status").TextContent), Wait);
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".capture-pop")), Wait);
        Assert.True(cut.Find(".main-status").ClassList.Contains("accent"));
        Assert.Equal("# inbox\n- 2026-10-29 10:05 buy milk\n", File.ReadAllText(Path.Combine(data.Root, "inbox.md")));

        await StaleClick.ClickAsync(cut, "button.capture-open");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".capture-pop")), Wait);
        Assert.Equal(string.Empty, cut.Find(".capture-pop input").GetAttribute("value") ?? string.Empty);
    }

    // 199 AC-6: a dirty open inbox refuses, writes nothing and keeps the popover and the text.
    [Fact]
    public async Task TopBar_Capture_DirtyOpenInbox_RefusedPopoverKept()
    {
        data.WriteNote("inbox", "# inbox\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "inbox");
        js.EditUnsavable("# inbox\n\nUnsaved\n");
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName);

        await CaptureByIcon(cut, "buy milk");

        cut.WaitForAssertion(() => Assert.Equal("Save inbox first.", cut.Find(".main-status").TextContent), Wait);
        Assert.True(cut.Find(".main-status").ClassList.Contains("red"));
        Assert.Single(cut.FindAll(".capture-pop"));
        Assert.Equal("buy milk", cut.Find(".capture-pop input").GetAttribute("value"));
        Assert.Equal(before, FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName));
    }

    // 199 AC-6: a clean open inbox is reloaded after the capture and shows the new line.
    [Fact]
    public async Task TopBar_Capture_CleanOpenInbox_Reloads()
    {
        data.WriteNote("inbox", "# inbox\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "inbox");
        int mounts = js.Calls("ContextEditor.mount").Count;

        await CaptureByIcon(cut, "buy milk");

        cut.WaitForAssertion(() => Assert.Equal("Captured.", cut.Find(".main-status").TextContent), Wait);
        cut.WaitForAssertion(() => Assert.Equal(mounts + 1, js.Calls("ContextEditor.mount").Count), Wait);
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".capture-pop")), Wait);
        Assert.Equal("# inbox\n- 2026-10-29 10:05 buy milk\n", js.MountedText());
    }

    // 199 AC-7: an empty field is refused by CaptureText; a dirty inbox is reported first; popover and text kept.
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task TopBar_Capture_Empty_RefusedPopoverKept(string text)
    {
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await CaptureByIcon(cut, text);

        cut.WaitForAssertion(() => Assert.Equal("Type something to capture.", cut.Find(".main-status").TextContent), Wait);
        Assert.True(cut.Find(".main-status").ClassList.Contains("red"));
        Assert.Single(cut.FindAll(".capture-pop"));
        Assert.Equal(text, cut.Find(".capture-pop input").GetAttribute("value") ?? string.Empty);
        Assert.False(File.Exists(Path.Combine(data.Root, "inbox.md")));
    }

    // 199 AC-7: with a dirty inbox open, an empty Return reports the unsaved inbox (CaptureHeld runs first).
    [Fact]
    public async Task TopBar_Capture_EmptyWithDirtyInbox_SaveFirst()
    {
        data.WriteNote("inbox", "# inbox\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "inbox");
        js.EditUnsavable("# inbox\n\nUnsaved\n");

        await CaptureByIcon(cut, " ");

        cut.WaitForAssertion(() => Assert.Equal("Save inbox first.", cut.Find(".main-status").TextContent), Wait);
        Assert.Single(cut.FindAll(".capture-pop"));
    }

    // 199 AC-7: a sensitive inbox is refused without any key-store call; popover and text kept.
    [Fact]
    public async Task TopBar_Capture_SensitiveInbox_RefusedNoKeyStore()
    {
        data.Keys = FakeKeyStore.Ready();
        data.WriteSensitive("inbox", "# inbox\n");
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName);

        await CaptureByIcon(cut, "buy milk");

        cut.WaitForAssertion(() => Assert.Equal("inbox is sensitive. Nothing was captured.", cut.Find(".main-status").TextContent), Wait);
        Assert.True(cut.Find(".main-status").ClassList.Contains("red"));
        Assert.Equal(0, data.Keys.Agrees);
        Assert.Single(cut.FindAll(".capture-pop"));
        Assert.Equal("buy milk", cut.Find(".capture-pop input").GetAttribute("value"));
        Assert.Equal(before, FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName));
    }

    // 199 AC-7: a failed save is a red line; popover and text kept.
    [Fact]
    public async Task TopBar_Capture_SaveFails_RedLinePopoverKept()
    {
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        data.Actions!.BeforeCaptureSave = () => throw new IOException("disk full");

        await CaptureByIcon(cut, "buy milk");

        cut.WaitForAssertion(() => Assert.Equal("Can't write inbox. Nothing was captured.", cut.Find(".main-status").TextContent), Wait);
        Assert.True(cut.Find(".main-status").ClassList.Contains("red"));
        Assert.Single(cut.FindAll(".capture-pop"));
        Assert.Equal("buy milk", cut.Find(".capture-pop input").GetAttribute("value"));
        Assert.DoesNotContain("disk full", cut.Markup);
    }

    // 199 AC-8: the palette's /capture x still captures through the same flow.
    [Fact]
    public async Task PaletteCapture_StillCaptures_AfterTopBarCapture()
    {
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await CaptureByIcon(cut, "first");
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".capture-pop")), Wait);
        await RunPalette(cut, "/capture x");

        cut.WaitForAssertion(
            () => Assert.Equal("# inbox\n- 2026-10-29 10:05 first\n- 2026-10-29 10:05 x\n", File.ReadAllText(Path.Combine(data.Root, "inbox.md"))),
            Wait);
        Assert.Equal("Captured.", cut.Find(".main-status").TextContent);
    }

    // 223 AC-1: with Outlook on, the right sidebar shows the Outlook appointment and has no Mail section.
    [Fact]
    public async Task Outlook_On_SidebarShowsAppointments_AndNoMail()
    {
        new SettingsStore(data.Root).SaveOutlook(true);
        data.Outlook.Days[DesktopFixture.Today] =
        [
            new Appointment("From Outlook", null, new DateTime(2026, 10, 29, 10, 30, 0), new DateTime(2026, 10, 29, 11, 0, 0), false),
        ];

        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        cut.WaitForAssertion(() =>
        {
            IElement day = cut.Find(".todos-region .day-appointments");
            Assert.DoesNotContain("Loading…", day.TextContent, StringComparison.Ordinal);
            Assert.Equal(
                ["From Outlook"],
                day.QuerySelectorAll(".appointment-item .appointment-title").Select(t => t.TextContent).ToArray());
        }, Wait);
        IElement aside = cut.Find("aside.todos-region");
        Assert.Empty(aside.QuerySelectorAll("section.recent-mail"));
        Assert.Empty(aside.QuerySelectorAll(".mail-item"));
        Assert.Empty(aside.QuerySelectorAll("[aria-label=Mail]"));
        Assert.Empty(cut.FindAll(".recent-mail, .mail-item"));
    }

    // 280 AC-11: the work item page items/1234 shows the ItemPanel between the editor and the links panel; a note
    // button opens that note, and another note has no panel.
    [Fact]
    public async Task ItemPage_ShowsItemPanel_OtherNoteNot()
    {
        data.WriteNote("items", "# items\n");
        data.WriteFile(Path.Combine("items", "1234.md"), "# 1234\n");
        data.WriteNote("Plan", "Work on #1234\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await Open(cut, js, "Plan");
        Assert.Empty(cut.FindAll(".item-panel"));

        await Open(cut, js, "items/1234");
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Find(".item-panel").TextContent, StringComparison.Ordinal), Wait);
        Assert.Equal(["Plan"], cut.FindAll(".item-panel .note-button").Select(b => b.TextContent).ToArray());
        IElement region = cut.Find(".note-area");
        int item = region.Children.Index().Single(c => c.Item.ClassList.Contains("item-panel")).Index;
        Assert.True(region.Children.Index().Single(c => c.Item.ClassList.Contains("note-editor")).Index < item);
        Assert.True(item < region.Children.Index().Single(c => c.Item.ClassList.Contains("links-panel")).Index);

        await StaleClick.ClickAsync(cut, ".item-panel .note-button");

        cut.WaitForAssertion(() => Assert.Equal("Plan", cut.Find(".note-title").TextContent), Wait);
        Assert.Empty(cut.FindAll(".item-panel"));
    }

    // 280 AC-10: a request from the command line (DesktopActions.OpenRequestedItem, as the watcher calls it) creates
    // items and the page and opens it in the editor in place of the open note.
    [Fact]
    public async Task RequestedItem_CreatesAndOpensPage()
    {
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        int mounts = js.Calls("ContextEditor.mount").Count;

        ActionResult result = await data.Actions!.OpenRequestedItem(1234);

        Assert.Equal((ActionKind.Done, "items/1234"), (result.Kind, result.Text));
        cut.WaitForAssertion(() => Assert.Equal("1234", cut.Find(".note-title").TextContent), Wait);
        cut.WaitForAssertion(() => Assert.Equal(mounts + 1, js.Calls("ContextEditor.mount").Count), Wait);
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Find(".item-panel").TextContent, StringComparison.Ordinal), Wait);
        Assert.Equal("# items\n", File.ReadAllText(Path.Combine(data.Root, "items.md")));
        Assert.Equal("# 1234\n", File.ReadAllText(Path.Combine(data.Root, "items", "1234.md")));
        Assert.Null(data.State!.TakeItemPage());
    }

    // 280 AC-10: a request for an existing page writes nothing and still opens it.
    [Fact]
    public async Task RequestedItem_ExistingPage_OpensWithoutWrite()
    {
        data.WriteNote("items", "# items\n");
        data.WriteFile(Path.Combine("items", "77.md"), "# 77\n\nMy notes.\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        cut.WaitForAssertion(() => Assert.NotNull(data.State!.Snapshot), Wait);
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName);

        ActionResult result = await data.Actions!.OpenRequestedItem(77);

        Assert.Equal((ActionKind.Done, ActionReason.Unchanged), (result.Kind, result.Reason));
        cut.WaitForAssertion(() => Assert.Equal("77", cut.Find(".note-title").TextContent), Wait);
        cut.WaitForAssertion(() => Assert.True(cut.FindComponent<NoteEditor>().Instance.IsReady), Wait);
        Assert.Equal(before, FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName));
    }

    // 287 AC-12: an open meeting note Meetings/<part>/yyyy-MM-dd shows the meeting todos panel above the editor, with
    // the todos tied to that day's appointment whose note it is; a note that isn't a meeting note shows no panel.
    [Fact]
    public async Task MeetingNote_ShowsMeetingTodosAboveEditor_OtherNoteNone()
    {
        EditorJs js = new EditorJs(data.Bunit);
        MeetingCalendar.WriteAll(data);
        data.WriteNote("Meetings", "# Meetings\n");
        data.WriteFile(Path.Combine("Meetings", "Sync.md"), "# Sync\n");
        data.WriteFile(Path.Combine("Meetings", "Sync", "2026-10-29.md"), "# 2026-10-29\n\n#meeting\n");
        data.WriteNote("Plan", "# Plan\n");
        TodoStore store = MeetingCalendar.Store(data);
        store.Add("Bring budget", DesktopFixture.Today, null, null, MeetingCalendar.SyncLink());
        store.Add("Elsewhere", DesktopFixture.Today, null, null, MeetingCalendar.OnceLink());
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await NoteOpener.OpenAsync(cut, "Meetings/Sync/2026-10-29");

        cut.WaitForAssertion(() => Assert.Equal("Meetings/Sync/2026-10-29", cut.Find(".note-title").GetAttribute("title")), Wait);
        cut.WaitForAssertion(() => Assert.Single(js.Calls("ContextEditor.mount")), Wait);
        cut.WaitForAssertion(() => Assert.Equal("Todos", cut.Find("section.meeting-todos h3").TextContent), Wait);
        Assert.Equal(
            ["Bring budget"], cut.FindAll(".meeting-todos .meeting-todo-list .text").Select(e => e.TextContent).ToArray());
        Assert.Single(cut.FindAll("section.meeting-todos ~ .note-editor"));

        await NoteOpener.OpenAsync(cut, "Plan");

        cut.WaitForAssertion(() => Assert.Equal("Plan", cut.Find(".note-title").GetAttribute("title")), Wait);
        Assert.Empty(cut.FindAll(".meeting-todos"));
    }

    // 1061 AC-9: the panel above a meeting note shows no todos of the series' other occurrences.
    [Fact]
    public async Task MeetingNote_ShowsNoSeriesTodos()
    {
        EditorJs js = new EditorJs(data.Bunit);
        MeetingCalendar.WriteAll(data);
        data.WriteNote("Meetings", "# Meetings\n");
        data.WriteFile(Path.Combine("Meetings", "Sync.md"), "# Sync\n");
        data.WriteFile(Path.Combine("Meetings", "Sync", "2026-10-29.md"), "# 2026-10-29\n\n#meeting\n");
        TodoStore store = MeetingCalendar.Store(data);
        store.Add("Here", DesktopFixture.Today, null, null, MeetingCalendar.SyncLink());
        store.Add("Last", DesktopFixture.Today, null, null, MeetingCalendar.SyncLink(-1));
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await NoteOpener.OpenAsync(cut, "Meetings/Sync/2026-10-29");

        cut.WaitForAssertion(() => Assert.Single(js.Calls("ContextEditor.mount")), Wait);
        cut.WaitForAssertion(
            () => Assert.Equal(["Here"], cut.FindAll(".meeting-todos .text").Select(e => e.TextContent).ToArray()), Wait);
        Assert.Equal(["Todos"], cut.FindAll(".meeting-todos h3").Select(e => e.TextContent).ToArray());
    }

    // 287 AC-12: the panel's appointments are the day's appointments whose meeting note is the open note; a note named
    // like a meeting note of no appointment has none (so no panel), and a plain note's name has no meeting day.
    [Fact]
    public async Task MeetingNote_Appointments_OnlyThoseWhoseNoteItIs()
    {
        MeetingCalendar.WriteAll(data);
        await data.RefreshAsync();

        IReadOnlyList<Appointment> sync = await data.State!.MeetingAppointments(DesktopFixture.Today, null, "Meetings/Sync/2026-10-29");
        IReadOnlyList<Appointment> other = await data.State.MeetingAppointments(DesktopFixture.Today, null, "Meetings/Other/2026-10-29");

        Assert.Equal(["Sync"], sync.Select(a => a.Title).ToArray());
        Assert.Empty(other);
        Assert.Equal(DesktopFixture.Today, DesktopState.MeetingNoteDay("Meetings/Sync/2026-10-29"));
        Assert.Null(DesktopState.MeetingNoteDay("Plan"));
        Assert.Null(DesktopState.MeetingNoteDay("Meetings/Sync/notadate"));
        Assert.Null(DesktopState.MeetingNoteDay("Meetings/2026-10-29"));
    }

    // 632 AC-11: with a Times folder and a tm file next to the data folder, the sidebar shows no Times panel once
    // every load the page starts has rendered.
    [Fact]
    public async Task Sidebar_NoTimesPanel_WhateverExists()
    {
        string times = Path.Combine(Path.GetDirectoryName(data.Root)!, "Times");
        Directory.CreateDirectory(times);
        File.WriteAllText(Path.Combine(times, "tm"), "#!/bin/sh\n");
        File.WriteAllText(
            Path.Combine(times, "2026-10-29.json"),
            "{\"entries\":[{\"kind\":\"arrival\",\"time\":\"08:00\"}]}");

        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup, StringComparison.Ordinal), Wait);
        Assert.Empty(cut.FindAll(".times-today"));
        Assert.Empty(cut.FindAll("[aria-label=Times]"));
        Assert.DoesNotContain("Times", cut.Markup, StringComparison.Ordinal);
    }

    // 660 AC-2: the Sources box sits right after the editor and shows the open note's sources.
    [Fact]
    public async Task Sources_PanelAfterEditor()
    {
        data.WriteNote("Plan", "# Plan\n\nsource:: https://ex.com/a\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await Open(cut, js, "Plan");

        IElement panel = cut.Find("section.sources-panel");
        Assert.False(panel.HasAttribute("hidden"));
        Assert.True(panel.PreviousElementSibling!.ClassList.Contains("note-editor"));
        Assert.Equal("https://ex.com/a", cut.Find(".source-row .source-text").TextContent);
    }

    // 660 AC-7: Ctrl+Shift+O and Cmd+Shift+O open the first source with an Open button (the text row has none), as
    // its button does.
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task SourceKey_OpensFirstOpenableSource(bool ctrl, bool meta)
    {
        data.WriteNote("Plan", "# Plan\n\nsource:: see ticket\nsource:: https://ex.com/a\nsource:: #12\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");

        await StaleClick.KeyDownAsync(cut, ".layout", new KeyboardEventArgs { Key = "O", CtrlKey = ctrl, MetaKey = meta, ShiftKey = true });

        Uri uri = Assert.Single(data.UrlLauncher.Opened);
        Assert.Equal("https://ex.com/a", uri.OriginalString);
        Assert.False(File.Exists(Path.Combine(data.Root, "items", "12.md")));
    }

    // 660 AC-7 (AC-4): the keys on a work item source create items/<n> and open that page, as the button does.
    [Fact]
    public async Task SourceKey_WorkItem_OpensItemPage()
    {
        data.WriteNote("Plan", "# Plan\n\nsource:: AB#12\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");

        await StaleClick.KeyDownAsync(cut, ".layout", new KeyboardEventArgs { Key = "o", CtrlKey = true, ShiftKey = true });

        cut.WaitForAssertion(() => Assert.Equal("items/12", cut.FindComponent<NoteEditor>().Instance.Name), Wait);
        Assert.True(File.Exists(Path.Combine(data.Root, "items", "12.md")));
    }

    // 660 AC-4: the Open button on a work item row in the page opens the item page.
    [Fact]
    public async Task SourceButton_WorkItem_OpensItemPage()
    {
        data.WriteNote("Plan", "# Plan\n\nsource:: #12\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");

        await StaleClick.ClickAsync(cut, "button.source-open");

        cut.WaitForAssertion(() => Assert.Equal("items/12", cut.FindComponent<NoteEditor>().Instance.Name), Wait);
        Assert.True(File.Exists(Path.Combine(data.Root, "items", "12.md")));
    }

    // 660 AC-7: with no source that has an Open button, the grey status line says so (932 AC-7: also with only a
    // text source).
    [Theory]
    [InlineData("# Plan\n")]
    [InlineData("# Plan\n\nsource:: see ticket\n")]
    public async Task SourceKey_NoOpenableSource_GreyLine(string text)
    {
        data.WriteNote("Plan", text);
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");

        await StaleClick.KeyDownAsync(cut, ".layout", new KeyboardEventArgs { Key = "o", CtrlKey = true, ShiftKey = true });

        cut.WaitForAssertion(() => Assert.Equal("This note has no source to open.", cut.Find(".main-status").TextContent), Wait);
        Assert.True(cut.Find(".main-status").ClassList.Contains("grey"));
        Assert.Empty(data.UrlLauncher.Opened);
        Assert.Empty(data.Outlook.OpenCalls);
    }

    // 932 AC-2, AC-6: with Outlook off, a note whose only openable-kind source is a mail gives the grey
    // Outlook-off line, and nothing opens.
    [Theory]
    [InlineData("# Plan\n\nsource:: mail: Anna, 2026-11-02 09:15\n")]
    [InlineData("# Plan\n\nsource:: see ticket\nsource:: mail: Anna, 2026-11-02 09:15\n")]
    public async Task SourceKey_MailOnly_OutlookOff_OutlookOffLine(string text)
    {
        data.WriteNote("Plan", text);
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");

        await StaleClick.KeyDownAsync(cut, ".layout", new KeyboardEventArgs { Key = "o", CtrlKey = true, ShiftKey = true });

        cut.WaitForAssertion(
            () => Assert.Equal("Turn on Outlook in Settings to open mail.", cut.Find(".main-status").TextContent),
            Wait);
        Assert.True(cut.Find(".main-status").ClassList.Contains("grey"));
        Assert.Empty(data.Outlook.OpenCalls);
        Assert.Empty(data.UrlLauncher.Opened);
    }

    // 932 AC-2, AC-7: with Outlook on, the key opens the mail as before and never shows the Outlook-off line.
    [Fact]
    public async Task SourceKey_MailOnly_OutlookOn_OpensMail()
    {
        data.WriteNote("Plan", "# Plan\n\nsource:: mail: Anna, 2026-11-02 09:15\n");
        new SettingsStore(data.Root).SaveOutlook(true);
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");

        await StaleClick.KeyDownAsync(cut, ".layout", new KeyboardEventArgs { Key = "o", CtrlKey = true, ShiftKey = true });

        Assert.Single(data.Outlook.OpenCalls);
        Assert.DoesNotContain(
            cut.FindAll(".main-status"),
            s => s.TextContent.Contains("Turn on Outlook in Settings to open mail.", StringComparison.Ordinal));
    }

    // 932 AC-7: with Outlook off, a note with a mail and a link still opens the link.
    [Fact]
    public async Task SourceKey_MailAndLink_OutlookOff_OpensLink()
    {
        data.WriteNote("Plan", "# Plan\n\nsource:: mail: Anna, 2026-11-02 09:15\nsource:: https://ex.com/a\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");

        await StaleClick.KeyDownAsync(cut, ".layout", new KeyboardEventArgs { Key = "o", CtrlKey = true, ShiftKey = true });

        Uri uri = Assert.Single(data.UrlLauncher.Opened);
        Assert.Equal("https://ex.com/a", uri.OriginalString);
        Assert.Empty(data.Outlook.OpenCalls);
    }

    // 660 AC-7: the keys do nothing with Alt held, while the palette, the switcher or a dialog is open, or with no
    // note open.
    [Theory]
    [InlineData("alt")]
    [InlineData("palette")]
    [InlineData("switcher")]
    [InlineData("dialog")]
    [InlineData("none")]
    public async Task SourceKey_Blocked_DoesNothing(string blocker)
    {
        data.WriteNote("Plan", "# Plan\n\nsource:: https://ex.com/a\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        if (blocker != "none")
        {
            await Open(cut, js, "Plan");
        }

        switch (blocker)
        {
            case "palette":
                await StaleClick.KeyDownAsync(cut, ".layout", new KeyboardEventArgs { Key = "k", CtrlKey = true });
                Assert.NotEmpty(cut.FindAll(".palette-input"));
                break;
            case "switcher":
                await StaleClick.KeyDownAsync(cut, ".layout", new KeyboardEventArgs { Key = "p", CtrlKey = true });
                Assert.NotEmpty(cut.FindAll(".switcher-input"));
                break;
            case "dialog":
                await ChooseAsync(cut, "delete");
                Assert.NotEmpty(cut.FindAll("[role=dialog]"));
                break;
        }

        string status = cut.FindAll(".main-status").Select(e => e.TextContent).FirstOrDefault() ?? string.Empty;
        await StaleClick.KeyDownAsync(
            cut, ".layout", new KeyboardEventArgs { Key = "o", CtrlKey = true, ShiftKey = true, AltKey = blocker == "alt" });

        Assert.Empty(data.UrlLauncher.Opened);
        Assert.Equal(status, cut.FindAll(".main-status").Select(e => e.TextContent).FirstOrDefault() ?? string.Empty);
        Assert.True(File.Exists(Path.Combine(data.Root, "Plan.md")));
    }

    // 660 AC-7: while an open runs (Outlook holds the mail call), the keys start no second one.
    [Fact]
    public async Task SourceKey_WhileOpenRuns_DoesNothing()
    {
        data.WriteNote("Plan", "# Plan\n\nsource:: mail: Anna, 2026-11-02 09:15\nsource:: https://ex.com/a\n");
        new SettingsStore(data.Root).SaveOutlook(true);
        data.Outlook.Block();
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");

        Task first = StaleClick.KeyDownAsync(cut, ".layout", new KeyboardEventArgs { Key = "o", CtrlKey = true, ShiftKey = true });
        await data.Outlook.OpenEntered.Task.WaitAsync(Wait);
        await StaleClick.KeyDownAsync(cut, ".layout", new KeyboardEventArgs { Key = "o", MetaKey = true, ShiftKey = true });

        Assert.Single(data.Outlook.OpenCalls);
        Assert.Empty(data.UrlLauncher.Opened);
        data.Outlook.Release();
        await first.WaitAsync(Wait);
        Assert.Single(data.Outlook.OpenCalls);
    }

    // Job 1065 AC-3: a meeting's own page lists its notes, old and new, by their dates alone.
    [Fact]
    public async Task Subpages_MeetingPage_ListsJustDates()
    {
        data.WriteMeeting("Weekly sync", "2026-10-22", "# 2026-10-22\n");
        data.WriteMeeting("Weekly sync", "2026-10-29", "# Weekly sync 2026-10-29\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await Open(cut, js, "Meetings/Weekly sync");

        Assert.Equal(
            ["2026-10-22", "2026-10-29"],
            cut.FindAll("nav.subpages button.subpage-link").Select(l => l.TextContent).Order(StringComparer.Ordinal).ToArray());
    }

    // Job 1065 AC-8, AC-9: opening an old meeting note changes no file; Export suggests its title and date and writes
    // the file's own bytes.
    [Fact]
    public async Task Export_OldMeetingNote_SuggestsTitleAndDate_SameBytes()
    {
        const string Text = "# 2026-10-29\n\nText\n";
        data.WriteMeeting("Weekly sync", "2026-10-29", Text);
        string target = data.Outside("Copy.md");
        data.Dialog.ExportPath = target;
        EditorJs js = new EditorJs(data.Bunit);
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Meetings/Weekly sync/2026-10-29");

        await RunPalette(cut, "/export");

        cut.WaitForAssertion(() => Assert.EndsWith(target, cut.Find(".main-status").TextContent, StringComparison.Ordinal), Wait);
        Assert.Equal("Weekly sync 2026-10-29.md", data.Dialog.SuggestedName);
        Assert.Equal(System.Text.Encoding.UTF8.GetBytes(Text), File.ReadAllBytes(target));
        data.WaitForRecentWrites();
        Assert.Equal(before, data.SnapshotUnderIndexGate(syncFirst: false, TagIndex.FileName, RecentNotesStore.FileName));
    }

    // 1070: an old meeting note with its parent pages, and Other with a link to its old heading.
    private const string OldMeeting = "Meetings/Weekly/2026-10-22";

    private void WriteOldMeeting()
    {
        data.WriteNote("Meetings", "# Meetings\n");
        data.WriteFile(Path.Combine("Meetings", "Weekly.md"), "# Weekly\n");
        data.WriteFile(Path.Combine("Meetings", "Weekly", "2026-10-22.md"), "# 2026-10-22\n\nText\n");
        data.WriteNote("Other", "See [[" + OldMeeting + "#2026-10-22]]\n");
    }

    private string MeetingText() => File.ReadAllText(Path.Combine(data.Root, "Meetings", "Weekly", "2026-10-22.md"));

    private static async Task CheckHeadings(IRenderedComponent<Main> cut)
    {
        await RunPalette(cut, "/settings");
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Find(".settings-panel").TextContent, StringComparison.Ordinal), Wait);
        await StaleClick.ClickAsync(cut, "button.meeting-headings-check");
        cut.WaitForAssertion(
            () => Assert.Single(cut.FindAll("[role=dialog] .question, .meeting-headings-result")), Wait);
    }

    // 1070 AC-14: the open note's unsaved text is saved before the check; after the change the note shows the new
    // heading, and an edit made then saves without a conflict.
    [Fact]
    public async Task MeetingHeadings_OpenNote_SavedFirst_ReloadedAfter()
    {
        WriteOldMeeting();
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, OldMeeting);
        await js.Change(cut, "# 2026-10-22\n\nTyped\n");

        await CheckHeadings(cut);
        Assert.Equal("# 2026-10-22\n\nTyped\n", MeetingText());
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");
        cut.WaitForAssertion(
            () => Assert.Equal(
                "Changed the heading of 1 meeting note. Updated links in 1 note.",
                cut.Find(".meeting-headings-result").TextContent),
            Wait);

        cut.WaitForAssertion(() => Assert.False(cut.Find("button.meeting-headings-check").HasAttribute("disabled")), Wait);
        Assert.Equal("# Weekly 2026-10-22\n\nTyped\n", js.MountedText());

        await js.Change(cut, "# Weekly 2026-10-22\n\nTyped more\n");
        bool saved = await cut.InvokeAsync(() => cut.FindComponent<NoteEditor>().Instance.SaveFirstAsync());
        Assert.True(saved);
        Assert.Equal("# Weekly 2026-10-22\n\nTyped more\n", MeetingText());
    }

    // 1070 AC-14: a save that fails before the check, or between the question and the change, holds it back in red.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MeetingHeadings_SaveFails_HeldBack(bool afterQuestion)
    {
        WriteOldMeeting();
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Other");
        if (!afterQuestion)
        {
            js.EditUnsavable("x");
        }

        await CheckHeadings(cut);
        if (afterQuestion)
        {
            js.EditUnsavable("x");
            await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");
        }

        cut.WaitForAssertion(() => Assert.Equal("Save Other first.", cut.Find(".meeting-headings-result").TextContent), Wait);
        Assert.True(cut.Find(".meeting-headings-result").ClassList.Contains("red"));
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[role=dialog]")), Wait);
        Assert.Equal("# 2026-10-22\n\nText\n", MeetingText());
    }

    // 1079 AC-13: the open note's unsaved text is saved before the backup, so the ZIP holds it; when that save fails no
    // backup is made and the red line names the note.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Backup_OpenNote_SavedFirst(bool saveFails)
    {
        data.WriteNote("Other", "# Other\n");
        string target = data.Outside("backups");
        Directory.CreateDirectory(target);
        data.Dialog.BackupFolder = target;
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Other");
        if (saveFails)
        {
            js.EditUnsavable("x");
        }
        else
        {
            await js.Change(cut, "# Other\n\nTyped\n");
        }

        await RunPalette(cut, "/settings");
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Find(".settings-panel").TextContent, StringComparison.Ordinal), Wait);
        await StaleClick.ClickAsync(cut, "button.backup-now");

        if (saveFails)
        {
            cut.WaitForAssertion(() => Assert.Equal("Save Other first.", cut.Find(".backup-result.red").TextContent), Wait);
            Assert.Empty(Directory.GetFileSystemEntries(target));
            Assert.Equal("# Other\n", File.ReadAllText(Path.Combine(data.Root, "Other.md")));
            return;
        }

        cut.WaitForAssertion(() => Assert.StartsWith("Backed up ", cut.Find(".backup-result.accent").TextContent, StringComparison.Ordinal), Wait);
        using System.IO.Compression.ZipArchive zip = System.IO.Compression.ZipFile.OpenRead(Assert.Single(Directory.GetFiles(target)));
        using StreamReader reader = new StreamReader(zip.GetEntry("Other.md")!.Open());
        Assert.Equal("# Other\n\nTyped\n", await reader.ReadToEndAsync());
    }
}
