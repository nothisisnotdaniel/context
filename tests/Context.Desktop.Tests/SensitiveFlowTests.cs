using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components.Web;

namespace Context.Tests;

// 136 AC-5 to AC-7: sensitive notes through Main, with the page's editor mocked and a key store in memory.
public sealed class SensitiveFlowTests : IDisposable
{
    // 147: opening a sensitive note runs real ECDH and AES-GCM on Task.Run, which can take over bUnit's 1 s default on a
    // busy runner. Every wait passes this bounded timeout; a real failure still fails within it.
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private readonly DesktopFixture data = new();

    public SensitiveFlowTests()
    {
        data.Keys = FakeKeyStore.Ready();
    }

    public void Dispose() => data.Dispose();

    // AC-7: sensitive notes are in the list with the plain ones (since job 240 in recently opened order), with a
    // text marker.
    [Fact]
    public async Task NotesPanel_ListsSensitiveNotesSortedWithALockedMarker()
    {
        data.WriteNote("Beta", "b");
        data.WriteSensitive("alpha", "a");
        data.WriteSensitive("Gamma", "c");
        data.WriteRecent("alpha", "Beta", "Gamma");

        IRenderedComponent<NotesPanel> cut = await data.RenderAsync<NotesPanel>();

        Assert.Equal(["alpha", "Beta", "Gamma"], cut.FindAll("li.note button.name").Select(b => b.TextContent).ToArray());
        Assert.Equal(
            ["locked", string.Empty, "locked"],
            cut.FindAll("li.note").Select(l => l.QuerySelector(".locked")?.TextContent ?? string.Empty).ToArray());
        Assert.Equal(0, data.Keys.Agrees);
    }

    // AC-5: opening asks for the private key once and mounts the unsealed text.
    [Fact]
    public async Task Open_Sensitive_AgreesOnce_AndMountsTheText()
    {
        data.WriteSensitive("Plan", "# Plan\r\n\r\nSecret\r\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await Open(cut, js, "Plan");

        Assert.Equal("# Plan\n\nSecret\n", js.MountedText());
        Assert.Equal("Plan", cut.Find(".note-title").TextContent);
        Assert.Equal(1, data.Keys.Agrees);
        Assert.Empty(cut.FindAll(".unreadable"));
    }

    // AC-7: a sensitive note's toolbar has Make plain and Lock, and nothing that hands the file to another app.
    [Fact]
    public async Task Toolbar_Sensitive_HasNoOpenInDefaultEditor()
    {
        data.WriteSensitive("Plan", "text\n");
        data.WriteNote("Other", "other\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await Open(cut, js, "Plan");

        Assert.Equal(["Rename", "Delete", "History", "Clean up old escapes", "Pinned", "Focus mode", "Summarize", "Suggest todos", "Make plain", "Lock"], await MenuLabelsAsync(cut));
        Assert.Empty(cut.FindAll("button.open-external"));
        Assert.Empty(cut.FindAll(".note-toolbar"));

        await Open(cut, js, "Other");
        Assert.Equal(["Rename", "Delete", "History", "Clean up old escapes", "Pinned", "Focus mode", "Summarize", "Suggest todos", "New subpage", "Move", "Open in default editor", "Export", "Share", "Mark sensitive"], await MenuLabelsAsync(cut));
    }

    // AC-5: a refused OS prompt, a lost key or a changed file shows one red line and no editor.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Open_Sensitive_CannotUnlock_ShowsRedLine(bool refused)
    {
        data.WriteSensitive("Plan", "Secret\n");
        if (refused)
        {
            data.Keys.AgreeThrows = true;
        }
        else
        {
            data.Keys.LoseMachineKey();
        }

        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await NoteOpener.OpenAsync(cut, "Plan");

        cut.WaitForAssertion(() => Assert.Equal("Can't unlock Plan.", cut.Find(".unreadable").TextContent), Wait);
        Assert.Contains("red", cut.Find(".unreadable").ClassList);
        Assert.Empty(js.Calls("ContextEditor.mount"));
        Assert.False(cut.FindComponent<NoteEditor>().Instance.IsReady);
        Assert.Empty(cut.FindAll("button.save"));
        Assert.DoesNotContain("Secret", cut.Markup, StringComparison.Ordinal);
    }

    // 1130 AC-2, AC-6: a note that can't be unlocked has the More actions pill in the same place, with exactly the items
    // it had in the top bar; on today's daily note End the day and Standup come first.
    [Theory]
    [InlineData("Plan")]
    [InlineData("2026-10-29")]
    public async Task MoreActions_LockedNote_SamePillAndItems(string name)
    {
        data.WriteSensitive(name, "Secret\n");
        data.Keys.LoseMachineKey();
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await NoteOpener.OpenAsync(cut, name);
        cut.WaitForAssertion(() => Assert.Equal($"Can't unlock {name}.", cut.Find(".unreadable").TextContent), Wait);
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Find(".links-panel").TextContent, StringComparison.Ordinal), Wait);

        MainTests.AssertPill(cut);
        await MainTests.OpenMenuAsync(cut);
        string[] expected = ["rename", "delete", "history", "clean-escapes", "pin", "focus", "summarize", "suggest-todos", "make-plain", "lock"];
        Assert.Equal(
            name == "Plan" ? expected : ["end-day", "standup", .. expected],
            cut.FindAll(".page-menu button").Select(b => b.ClassName ?? string.Empty).ToArray());
        await StaleClick.KeyDownAsync(cut, ".page-menu", new KeyboardEventArgs { Key = "Escape" });
        Assert.Empty(cut.FindAll(".page-menu"));
        Assert.Empty(js.Calls("ContextEditor.mount"));
    }

    // 143 AC-6: a sensitive note that unlocks but whose page editor fails to start says so, not "Can't unlock".
    [Fact]
    public async Task Open_Sensitive_MountThrows_ShowsEditorFailedLine()
    {
        data.WriteSensitive("Plan", "Secret\n");
        EditorJs js = new EditorJs(data.Bunit);
        js.Fail("ContextEditor.mount", new Microsoft.JSInterop.JSException("boom-143"));
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await NoteOpener.OpenAsync(cut, "Plan");

        cut.WaitForAssertion(() => Assert.Equal(
            "The editor couldn't start. Plan was not changed.", Assert.Single(cut.FindAll(".editor-failed")).TextContent), Wait);
        Assert.Contains("red", cut.Find(".editor-failed").ClassList);
        Assert.Equal("alert", cut.Find(".editor-failed").GetAttribute("role"));
        Assert.True(Assert.Single(cut.FindAll("div.editor-host")).HasAttribute("hidden"));
        Assert.Empty(cut.FindAll(".unreadable"));
        Assert.DoesNotContain("Can't unlock", cut.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("boom-143", cut.Markup, StringComparison.Ordinal);
        Assert.Equal(1, data.Keys.Agrees);
        Assert.False(cut.FindComponent<NoteEditor>().Instance.IsReady);
    }

    // 174 AC-8/AC-13: a sealed version opens with one more Agree, shows its diff and is restored sealed again.
    [Fact]
    public async Task History_Sensitive_DiffAndRestore()
    {
        data.WriteSensitive("Plan", "first\n");
        string folder = Path.Combine(data.Root, NoteHistory.FolderName, "Plan");
        Directory.CreateDirectory(folder);
        File.Copy(Path.Combine(data.Root, "Plan.ctxs"), Path.Combine(folder, "20261029T080000000Z~Plan.ctxs"));
        data.WriteSensitive("Plan", "second\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");

        await MainTests.ChooseAsync(cut, "history");
        cut.WaitForAssertion(() => Assert.Equal(["2026-10-29 09:00:00"], cut.FindAll(".history-row button").Select(b => b.TextContent)), Wait);
        Assert.Equal(1, data.Keys.Agrees);
        await StaleClick.ClickAsync(cut, ".history-row button");
        cut.WaitForAssertion(() => Assert.Equal(["- first", "+ second", "  "], cut.FindAll(".diff-line").Select(l => l.TextContent)), Wait);
        Assert.Equal(2, data.Keys.Agrees);

        await StaleClick.ClickAsync(cut, "button.restore-version");
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");

        cut.WaitForAssertion(() => Assert.Equal("Restored Plan to 2026-10-29 09:00:00.", cut.Find(".main-status").TextContent), Wait);
        Assert.Equal(3, data.Keys.Agrees);
        Assert.Equal("first\n", Unsealed("Plan"));
        Assert.Equal("first\n", js.MountedText());
        Assert.Equal(
            [".history/Plan/20261029T080000000Z~Plan.ctxs", ".history/Plan/20261029T090000000Z~Plan.ctxs", "Plan.ctxs"], RootFiles());
    }

    // AC-5: saving in the editor seals again without a private-key call.
    [Fact]
    public async Task Save_Sensitive_ReSeals_WithoutAgree()
    {
        data.WriteSensitive("Plan", "old\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        Assert.Empty(cut.FindAll("button.save"));
        js.Edit("new text\n");

        await StaleClick.KeyDownAsync(cut, ".note-editor", new KeyboardEventArgs { Key = "s", CtrlKey = true });

        cut.WaitForAssertion(() => Assert.Equal("Saved Plan.", cut.Find(".main-status").TextContent), Wait);
        Assert.Equal(1, data.Keys.Agrees);
        Assert.Equal("new text\n", Unsealed("Plan"));
        Assert.Equal([".history/Plan/20261029T090000000Z~Plan.ctxs", "Plan.ctxs"], RootFiles());
    }

    // AC-6: the Lock button unmounts the editor; opening again asks for the private key again.
    [Fact]
    public async Task Lock_Button_UnmountsTheEditor_AndReopenAgreesAgain()
    {
        data.WriteSensitive("Plan", "Secret\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");

        await MainTests.ChooseAsync(cut, "lock");

        cut.WaitForAssertion(() => Assert.Single(js.Calls("ContextEditor.destroy")), Wait);
        Assert.Empty(cut.FindAll(".note-editor"));
        Assert.Single(cut.FindAll(".current-region p.no-note"));
        Assert.Equal("Locked Plan.", cut.Find(".main-status").TextContent);
        Assert.Contains("grey", cut.Find(".main-status").ClassList);
        Assert.Null(data.Session!.Note);
        Assert.Equal(1, data.Keys.Agrees);

        await Open(cut, js, "Plan");
        Assert.Equal(2, data.Keys.Agrees);
        Assert.Equal("Secret\n", js.MountedText());
    }

    // AC-6: five minutes without input lock the note at the next tick; a tick before that does nothing.
    [Fact]
    public async Task Tick_AfterFiveMinutesIdle_Locks()
    {
        data.WriteSensitive("Plan", "Secret\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");

        data.UtcNow = data.UtcNow.AddMinutes(5).AddSeconds(-1);
        Assert.False(data.Session!.Tick());
        Assert.Single(cut.FindAll(".note-editor"));

        data.UtcNow = data.UtcNow.AddSeconds(1);
        Assert.True(data.Session.Tick());

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".note-editor")), Wait);
        Assert.Single(js.Calls("ContextEditor.destroy"));
        Assert.Equal("Locked Plan.", cut.Find(".main-status").TextContent);
        Assert.Null(data.Session.Note);
        await Open(cut, js, "Plan");
        Assert.Equal(2, data.Keys.Agrees);
    }

    // AC-6: typing in the editor counts as use and moves the idle time on.
    [Fact]
    public async Task Input_InTheEditor_RestartsTheIdleTime()
    {
        data.WriteSensitive("Plan", "Secret\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");

        data.UtcNow = data.UtcNow.AddMinutes(4);
        await StaleClick.InputAsync(cut, ".note-editor", new Microsoft.AspNetCore.Components.ChangeEventArgs { Value = "x" });
        data.UtcNow = data.UtcNow.AddMinutes(4);

        Assert.False(data.Session!.Tick());
        Assert.Single(cut.FindAll(".note-editor"));
    }

    // AC-6: an idle lock saves a note with unsaved changes first.
    [Fact]
    public async Task Tick_Dirty_SavesThenLocks()
    {
        data.WriteSensitive("Plan", "old\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        js.Edit("typed before idle\n");
        data.UtcNow = data.UtcNow.AddMinutes(5);

        Assert.True(data.Session!.Tick());

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".note-editor")), Wait);
        Assert.Equal("Locked Plan.", cut.Find(".main-status").TextContent);
        Assert.Null(data.Session.Note);
        Assert.Equal(1, data.Keys.Agrees);
        Assert.Equal("typed before idle\n", Unsealed("Plan"));
        Assert.Equal([".history/Plan/20261029T090500000Z~Plan.ctxs", "Plan.ctxs"], RootFiles());
    }

    // AC-6: when that save is refused, the note stays open with the refusal in red and nothing is overwritten.
    [Fact]
    public async Task Tick_Dirty_SaveRefused_KeepsTheNoteOpen()
    {
        data.WriteSensitive("Plan", "old\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        js.Edit("typed before idle\n");
        data.WriteSensitive("Plan", "changed elsewhere\n");
        data.UtcNow = data.UtcNow.AddMinutes(5);

        data.Session!.Tick();

        cut.WaitForAssertion(() => Assert.Equal(
            "Plan changed on disk since you opened it. Nothing was saved.", cut.Find(".main-status").TextContent), Wait);
        Assert.Contains("red", cut.Find(".main-status").ClassList);
        Assert.Single(cut.FindAll(".note-editor"));
        Assert.Empty(js.Calls("ContextEditor.destroy"));
        Assert.NotNull(data.Session.Note);
        Assert.Equal("changed elsewhere\n", Unsealed("Plan"));
    }

    // AC-6: closing the window locks the session, which unmounts the editor.
    [Fact]
    public async Task SessionLock_AsOnWindowClose_UnmountsTheEditor()
    {
        data.WriteSensitive("Plan", "Secret\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");

        data.Session!.Lock();

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".note-editor")), Wait);
        Assert.Single(js.Calls("ContextEditor.destroy"));
        Assert.Null(data.Session.Note);
        Assert.DoesNotContain("Secret", cut.Markup, StringComparison.Ordinal);
    }

    // AC-6: opening another note closes the sensitive one, so coming back asks for the private key again.
    [Fact]
    public async Task OpenOther_ClosesTheSensitiveNote()
    {
        data.WriteSensitive("Plan", "Secret\n");
        data.WriteNote("Other", "other\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");

        await Open(cut, js, "Other");

        Assert.Null(data.Session!.Note);
        await Open(cut, js, "Plan");
        Assert.Equal(2, data.Keys.Agrees);
    }

    // 174 AC-9 (nit): plain versions that can't be removed after the mark are reported in red.
    [Fact]
    public async Task MarkSensitive_PlainVersionsLeft_RedStatus()
    {
        data.WriteNote("Plan", "# Plan\n");
        string folder = Path.Combine(data.Root, NoteHistory.FolderName, "Plan");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "20261029T080000000Z.md"), "old\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        string? later = null;
        data.Actions!.BeforePlainHistoryCleanup = () =>
            later = data.State!.HistoryStore.Keep(Path.Combine(data.Root, "Plan.md"), "Later readable version"u8.ToArray());
        await Open(cut, js, "Plan");
        await MainTests.ChooseAsync(cut, "mark-sensitive");
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");

        cut.WaitForAssertion(() => Assert.Contains("Marked Plan sensitive, but readable history may remain.", cut.Find(".main-status").TextContent), Wait);
        Assert.Contains(Path.Combine(folder, Assert.IsType<string>(later) + ".md"), cut.Find(".main-status").TextContent);
        Assert.Contains("Keep the .ctxs files.", cut.Find(".main-status").TextContent);
        Assert.Contains("red", cut.Find(".main-status").GetAttribute("class"), StringComparison.Ordinal);
        Assert.Contains("Plan.ctxs", RootFiles());
        Assert.Equal("Later readable version", File.ReadAllText(Path.Combine(folder, Assert.IsType<string>(later) + ".md")));
        byte[] sealedVersion = File.ReadAllBytes(Path.Combine(folder, "20261029T080000000Z~Plan.ctxs"));
        Assert.Equal("old\n", SealedNote.Open("Plan", sealedVersion, data.Keys.MachinePublicKey()!, data.Keys.Agree));
    }

    // 1148 AC-16: a kept version the file system really refuses to delete stays on disk, and the red warning lists it.
    [Fact]
    public async Task MarkSensitive_HeldVersion_RedWarningListsIt()
    {
        if (!FileHold.Blocks)
        {
            return;
        }
        data.WriteNote("Plan", "# Plan\n");
        string folder = Path.Combine(data.Root, NoteHistory.FolderName, "Plan");
        Directory.CreateDirectory(folder);
        string version = Path.Combine(folder, "20261029T080000000Z.md");
        File.WriteAllText(version, "old\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        IDisposable? hold = null;
        // The sealed copies are written to this folder before, so the hold starts only now.
        data.Actions!.BeforePlainHistoryCleanup = () => hold = FileHold.HoldOpen(version);
        try
        {
            await Open(cut, js, "Plan");
            await MainTests.ChooseAsync(cut, "mark-sensitive");
            await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");
            cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("p.recovery-status.red")), Wait);
        }
        finally
        {
            hold?.Dispose();
        }

        Assert.NotNull(hold);
        Assert.Equal("old\n", File.ReadAllText(version));
        string[] listed = cut.FindAll("details.recovery-paths input[readonly]").Select(i => i.GetAttribute("value")!).ToArray();
        Assert.Contains(listed, path => Path.GetFileName(path) == Path.GetFileName(version));
    }

    // 618 AC-4, AC-5: with a data folder named "Notes  store" (two spaces) the red recovery warning and the
    // Recovery paths inputs show the kept file's path with both spaces.
    [Fact]
    public async Task MarkSensitive_PlainVersionsLeft_PathWithTwoSpaces()
    {
        using DesktopFixture spaced = new DesktopFixture("Notes  store");
        spaced.Keys = FakeKeyStore.Ready();
        spaced.WriteNote("Plan", "# Plan\n");
        string folder = Path.Combine(spaced.Root, NoteHistory.FolderName, "Plan");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "20261029T080000000Z.md"), "old\n");
        EditorJs js = new EditorJs(spaced.Bunit);
        IRenderedComponent<Main> cut = await spaced.RenderAsync<Main>();
        string? later = null;
        spaced.Actions!.BeforePlainHistoryCleanup = () =>
            later = spaced.State!.HistoryStore.Keep(Path.Combine(spaced.Root, "Plan.md"), "Later readable version"u8.ToArray());
        await Open(cut, js, "Plan");
        await MainTests.ChooseAsync(cut, "mark-sensitive");
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");

        cut.WaitForAssertion(() => Assert.Contains("Marked Plan sensitive, but readable history may remain.", cut.Find(".main-status").TextContent), Wait);
        string kept = Path.Combine(folder, Assert.IsType<string>(later) + ".md");
        Assert.Contains("Notes  store", kept, StringComparison.Ordinal);
        string shown = cut.Find("p.main-status.recovery-status").TextContent;
        Assert.Contains(kept, shown, StringComparison.Ordinal);
        Assert.DoesNotContain("Notes store", shown, StringComparison.Ordinal);
        Assert.Contains("red", cut.Find(".main-status").GetAttribute("class"), StringComparison.Ordinal);
        string[] paths = cut.FindAll("details.recovery-paths input[readonly]").Select(i => i.GetAttribute("value") ?? string.Empty).ToArray();
        // The list holds the real path (on macOS the temp folder resolves to /private/var/...), so match its tail.
        string tail = Path.Combine("Notes  store", NoteHistory.FolderName, "Plan", Path.GetFileName(kept));
        Assert.Contains(paths, p => p.EndsWith(Path.DirectorySeparatorChar + tail, StringComparison.Ordinal));
        Assert.All(paths, p => Assert.DoesNotContain("Notes store", p, StringComparison.Ordinal));
    }

    // AC-3: Mark sensitive asks first; Cancel changes nothing, the confirm button seals the note and closes it.
    [Fact]
    public async Task MarkSensitive_AsksFirst_ThenSealsAndCloses()
    {
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");

        await MainTests.ChooseAsync(cut, "mark-sensitive");

        IElement dialog = cut.Find("[role=dialog]");
        Assert.Equal(
            "Mark Plan sensitive? It will open only in this app, with this machine's key or the recovery file. Protected versions stay protected but lose their names.",
            dialog.QuerySelector(".question")!.TextContent);
        Assert.Equal("Mark sensitive", dialog.QuerySelector("button.confirm")!.TextContent);
        await StaleClick.ClickAsync(cut, "[role=dialog] button.cancel");
        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Equal(["Plan.md"], RootFiles());

        await MainTests.ChooseAsync(cut, "mark-sensitive");
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");

        cut.WaitForAssertion(() => Assert.Equal("Marked Plan sensitive.", cut.Find(".main-status").TextContent), Wait);
        Assert.Contains("accent", cut.Find(".main-status").ClassList);
        Assert.Equal(["Plan.ctxs"], RootFiles());
        Assert.Empty(cut.FindAll(".note-editor"));
        Assert.Equal("locked", cut.Find("li.note .locked").TextContent);
        Assert.Equal(0, data.Keys.Agrees);
    }

    // AC-3: without a recovery key the refusal is shown and the note stays plain and open.
    [Fact]
    public async Task MarkSensitive_NoRecovery_ShowsSetUpRecoveryFirst()
    {
        data.Keys.LoseRecoveryKey();
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");

        await MainTests.ChooseAsync(cut, "mark-sensitive");
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");

        cut.WaitForAssertion(() => Assert.Equal("Set up recovery first.", cut.Find(".main-status").TextContent), Wait);
        Assert.Contains("red", cut.Find(".main-status").ClassList);
        Assert.Equal(["Plan.md"], RootFiles());
        Assert.Single(cut.FindAll(".note-editor"));
    }

    // AC-3 / AC-7: with unsaved changes neither question is asked.
    [Theory]
    [InlineData(false, "mark-sensitive")]
    [InlineData(true, "make-plain")]
    public async Task MarkAndMakePlain_Dirty_AskToSaveFirst(bool sensitive, string button)
    {
        if (sensitive)
        {
            data.WriteSensitive("Plan", "text\n");
        }
        else
        {
            data.WriteNote("Plan", "text\n");
        }

        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        js.EditUnsavable("unsaved\n");
        // The open started a recent.json write on a pool thread; let it finish so neither snapshot catches it.
        data.WaitForRecentWrites();
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName);

        await MainTests.ChooseAsync(cut, button);

        Assert.Equal("Save Plan first.", cut.Find(".main-status").TextContent);
        Assert.Contains("red", cut.Find(".main-status").ClassList);
        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Equal(before, FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName));
    }

    // AC-7: Make plain asks first, then the note is a plain note again, open in the editor.
    [Fact]
    public async Task MakePlain_AsksFirst_ThenWritesThePlainNote()
    {
        data.WriteSensitive("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");

        await MainTests.ChooseAsync(cut, "make-plain");

        Assert.Equal(
            "Make Plan plain? It will be stored as readable text again. Its history, protected versions included, will be removed.", cut.Find("[role=dialog] .question").TextContent);
        Assert.Equal("Make plain", cut.Find("[role=dialog] button.confirm").TextContent);
        Assert.Equal(["Plan.ctxs"], RootFiles());
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");

        cut.WaitForAssertion(() => Assert.Equal("Made Plan plain.", cut.Find(".main-status").TextContent), Wait);
        Assert.Equal(["Plan.md"], RootFiles());
        Assert.Equal("# Plan\n", File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
        Assert.Empty(cut.FindAll("li.note .locked"));
        cut.WaitForAssertion(() => Assert.True(cut.FindComponent<NoteEditor>().Instance.IsReady), Wait);
        // Job 584: the plain note has only its title, so Outline note is offered.
        Assert.Equal(
            [
                "Rename", "Delete", "History", "Clean up old escapes", "Pinned", "Focus mode", "Summarize", "Suggest todos", "New subpage", "Move", "Outline note", "Open in default editor", "Export",
                "Share", "Mark sensitive",
            ],
            await MenuLabelsAsync(cut));
        Assert.Equal(1, data.Keys.Agrees);
    }

    // AC-7: renaming the open sensitive note leaves only <new>.ctxs, still open, without another private-key call.
    [Fact]
    public async Task Rename_Sensitive_ReSealsUnderTheNewName()
    {
        data.WriteSensitive("Plan", "Secret\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");

        await MainTests.ChooseAsync(cut, "rename");
        await StaleClick.InputAsync(cut, "input.rename-title", new Microsoft.AspNetCore.Components.ChangeEventArgs { Value = "Project" });
        await StaleClick.KeyDownAsync(cut, ".rename-title", new KeyboardEventArgs { Key = "Enter" });

        cut.WaitForAssertion(() => Assert.Equal("Project", cut.Find(".note-title").TextContent), Wait);
        Assert.Equal(["Project.ctxs"], RootFiles());
        Assert.Equal(["Rename", "Delete", "History", "Clean up old escapes", "Pinned", "Focus mode", "Summarize", "Suggest todos", "Make plain", "Lock"], await MenuLabelsAsync(cut));
        cut.WaitForAssertion(() => Assert.Equal(2, js.Calls("ContextEditor.mount").Count), Wait);
        Assert.Equal("Secret\n", js.MountedText());
        Assert.Equal(1, data.Keys.Agrees);
        Assert.Equal("Secret\n", Unsealed("Project"));
    }

    // AC-7: deleting the open sensitive note asks, then removes the .ctxs and the note leaves the list.
    [Fact]
    public async Task Delete_Sensitive_RemovesTheSealedFile()
    {
        data.WriteSensitive("Plan", "Secret\n");
        data.WriteNote("Other", "other\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");

        await MainTests.ChooseAsync(cut, "delete");
        Assert.Equal(["Other.md", "Plan.ctxs"], RootFiles());
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");

        cut.WaitForAssertion(() => Assert.Equal(["Other.md"], RootFiles()), Wait);
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("li.note button.name")), Wait);
        Assert.Equal("No recently opened notes.", cut.Find(".recent-empty").TextContent);
        Assert.Empty(cut.FindAll(".note-editor"));
        Assert.Equal(1, data.Keys.Agrees);
    }

    // AC-10: where the OS has no key store, nothing about sensitive notes is offered.
    [Fact]
    public async Task Unsupported_OffersNothingSensitive()
    {
        data.Keys.Supported = false;
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");

        // Job 584: the note has only its title, so Outline note is offered.
        Assert.Equal(
            [
                "Rename", "Delete", "History", "Clean up old escapes", "Pinned", "Focus mode", "Summarize", "Suggest todos", "New subpage", "Move", "Outline note", "Open in default editor", "Export",
                "Share",
            ],
            await MenuLabelsAsync(cut));
        Assert.Empty(cut.FindAll(".sensitive-entry"));
        Assert.Empty(cut.FindAll("button.sensitive-setup-open"));
        Assert.Empty(cut.FindAll("button.sensitive-restore-open"));
    }

    // 903 AC-3: without key-store support the notes panel says so in one muted line where the buttons would be.
    [Fact]
    public async Task Unsupported_NotesPanelShowsOneMutedLine()
    {
        data.Keys.Supported = false;
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await OpenSettled(cut, js, "Plan");

        IElement line = Assert.Single(cut.FindAll("p.sensitive-unsupported"));
        Assert.Contains("grey", line.ClassList);
        Assert.Equal(DesktopActions.UnsupportedText, line.TextContent);
        Assert.Equal("Sensitive notes need macOS or Windows.", DesktopActions.UnsupportedText);
        Assert.Empty(cut.FindAll("button.sensitive-setup-open"));
        Assert.Empty(cut.FindAll("button.sensitive-restore-open"));
    }

    // 903 AC-3: with support (no recovery yet) the set-up and restore buttons show as before, and the muted line does not.
    [Fact]
    public async Task Supported_NotesPanelShowsTheButtons_NoUnsupportedLine()
    {
        data.Keys.Dispose();
        data.Keys = new FakeKeyStore();
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await OpenSettled(cut, js, "Plan");

        Assert.Equal("Set up sensitive notes", cut.Find("button.sensitive-setup-open").TextContent);
        Assert.Equal("Restore from recovery file", cut.Find("button.sensitive-restore-open").TextContent);
        Assert.Empty(cut.FindAll(".sensitive-unsupported"));
    }

    // 139 AC-8 / AC-9: a sensitive note has no Export button, and /export refuses it without a dialog or a key call.
    [Fact]
    public async Task Export_Sensitive_NoButton_PaletteRefused()
    {
        data.WriteSensitive("Plan", "Secret\n");
        data.Dialog.ExportPath = data.Outside("Copy.md");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");
        int agrees = data.Keys.Agrees;

        Assert.Empty(cut.FindAll("button.export"));
        Assert.DoesNotContain("Export", await MenuLabelsAsync(cut));

        await StaleClick.KeyDownAsync(cut, ".layout", new KeyboardEventArgs { Key = "K", CtrlKey = true });
        await StaleClick.InputAsync(cut, ".palette-input", new Microsoft.AspNetCore.Components.ChangeEventArgs { Value = "/export" });
        await StaleClick.KeyDownAsync(cut, ".palette-input", new KeyboardEventArgs { Key = "Enter" });

        Assert.Equal("Plan is sensitive. Make it plain to export it.", cut.Find(".main-status").TextContent);
        Assert.True(cut.Find(".main-status").ClassList.Contains("red"));
        Assert.Equal(0, data.Dialog.ExportSaves);
        Assert.Equal(agrees, data.Keys.Agrees);
        Assert.False(File.Exists(data.Outside("Copy.md")));
    }

    // 200: the labels of the More actions menu's items; the menu is closed again afterwards.
    // 203 AC-11: a sensitive note saves itself after the pause through the same path: sealed again, no .md, no Agree
    // beyond the open, and each automatic save counts as use of the session.
    [Fact]
    public async Task AutoSave_Sensitive_ResealsWithoutAgreeAndTouchesTheSession()
    {
        data.WriteSensitive("Plan", "old\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");

        data.UtcNow = data.UtcNow.AddMinutes(4);
        await js.Change(cut, "auto one\n");
        data.AutoSave.Elapse();
        cut.WaitForAssertion(() => Assert.Equal("Saved.", cut.Find(".main-status").TextContent), Wait);
        data.UtcNow = data.UtcNow.AddMinutes(4);
        Assert.False(data.Session!.Tick());
        await js.Change(cut, "auto two\n");
        data.AutoSave.Elapse();
        cut.WaitForAssertion(() => Assert.Equal(2, js.Calls("ContextEditor.markCleanIf").Count), Wait);
        cut.WaitForAssertion(() => Assert.Equal("Saved.", cut.Find(".main-status").TextContent), Wait);
        data.UtcNow = data.UtcNow.AddMinutes(4);

        Assert.False(data.Session.Tick());
        Assert.Single(cut.FindAll(".note-editor"));
        Assert.Equal(1, data.Keys.Agrees);
        Assert.Equal([".history/Plan/20261029T090400000Z~Plan.ctxs", "Plan.ctxs"], RootFiles());
        Assert.Equal("auto two\n", Unsealed("Plan"));
    }

    // PR #7 review: Delete removes the plain versions a sensitive note kept before it was sealed.
    [Fact]
    public async Task Delete_RemovesFormerPlainVersions()
    {
        data.WriteSensitive("Plan", "Secret\n");
        string folder = Path.Combine(data.Root, NoteHistory.FolderName, "Plan");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "20261029T080000000Z.md"), "old\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");

        await MainTests.ChooseAsync(cut, "delete");
        await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");

        cut.WaitForAssertion(() => Assert.Equal("Deleted Plan", cut.Find(".main-status").TextContent), Wait);
        Assert.Empty(RootFiles());
        Assert.False(Directory.Exists(Path.Combine(data.Root, NoteHistory.FolderName)));
    }

    // PR #7 review: when a plain version can't be removed, Delete shows the red recovery warning, not a plain Done.
    [Fact]
    public async Task Delete_PlainVersionLeft_ShowsRecoveryWarning()
    {
        if (!FileHold.Blocks)
        {
            // Running as root: a read-only folder doesn't stop the delete, so this can't be set up here.
            return;
        }

        data.WriteSensitive("Plan", "Secret\n");
        string folder = Path.Combine(data.Root, NoteHistory.FolderName, "Plan");
        Directory.CreateDirectory(folder);
        string version = Path.Combine(folder, "20261029T080000000Z.md");
        File.WriteAllText(version, "old\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await Open(cut, js, "Plan");

        await MainTests.ChooseAsync(cut, "delete");
        using (FileHold.HoldOpen(version))
        {
            await StaleClick.ClickAsync(cut, "[role=dialog] button.confirm");
            cut.WaitForAssertion(() => Assert.Contains("Deleted Plan, but readable history may remain.", cut.Find(".main-status").TextContent), Wait);
        }

        Assert.Contains(version, cut.Find(".main-status").TextContent);
        Assert.EndsWith("Copy anything you need, then delete these files.", cut.Find(".main-status").TextContent, StringComparison.Ordinal);
        Assert.Contains("red", cut.Find(".main-status").GetAttribute("class"), StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(data.Root, "Plan.ctxs")));
        Assert.Equal("old\n", File.ReadAllText(version));
    }

    private static async Task<string[]> MenuLabelsAsync(IRenderedComponent<Main> cut)
    {
        await MainTests.OpenMenuAsync(cut);
        string[] labels = cut.FindAll(".page-menu button").Select(b => b.TextContent).ToArray();
        await StaleClick.ClickAsync(cut, ".page-menu-backdrop");
        return labels;
    }

    private string[] RootFiles() => FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName).Keys.ToArray();

    // The note's text, opened with the machine key outside the app's session.
    private string Unsealed(string name) => SealedNote.Open(
        name, File.ReadAllBytes(Path.Combine(data.Root, name + ".ctxs")), data.Keys.MachinePublicKey()!, data.Keys.Agree);


    // Open, then wait until the links panel (loaded behind Task.Run on its own) shows no Loading….
    private static async Task OpenSettled(IRenderedComponent<Main> cut, EditorJs js, string name)
    {
        await Open(cut, js, name);
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Find(".links-panel").TextContent, StringComparison.Ordinal), Wait);
    }

    private static async Task Open(IRenderedComponent<Main> cut, EditorJs js, string name)
    {
        int mounts = js.Calls("ContextEditor.mount").Count;
        await NoteOpener.OpenAsync(cut, name);
        cut.WaitForAssertion(() => Assert.Equal(mounts + 1, js.Calls("ContextEditor.mount").Count), Wait);
        cut.WaitForAssertion(() => Assert.True(cut.FindComponent<NoteEditor>().Instance.IsReady), Wait);
    }
}
