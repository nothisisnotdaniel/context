using System.Text.Json.Nodes;
using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace Context.Tests;

// 688: Settings' Key bindings section: the rows, recording a key, the blocked keys, Reset and Reset all, a failed
// save, and Main and the note editor using a changed key at once.
public sealed class KeyBindingSettingsTests : IDisposable
{
    // Load and every save run behind Task.Run (DesktopState reads, DesktopActions writes).
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private const string FocusKey = ".key-binding[data-action=focusMode] button.key";
    private const string FocusReset = ".key-binding[data-action=focusMode] button.reset";

    private readonly DesktopFixture data = new();

    public void Dispose() => data.Dispose();

    private string SettingsPath => Path.Combine(data.Root, SettingsStore.FileName);

    // AC-5: the heading, one row per action in registry order with its name, key and a disabled Reset; Reset all
    // disabled; Cmd on a Mac.
    [Fact]
    public async Task Render_Mac_RowsInRegistryOrder_ResetsDisabled()
    {
        IRenderedComponent<SettingsPanel> cut = await Show();

        Assert.Contains("Key bindings", cut.FindAll("h3").Select(h => h.TextContent));
        IReadOnlyList<IElement> rows = cut.FindAll(".key-binding");
        Assert.Equal(
            ["commandPalette", "quickSwitcher", "focusMode", "search", "openSource", "saveNote"],
            rows.Select(r => r.GetAttribute("data-action") ?? "").ToArray());
        Assert.Equal(
            ["Command palette", "Quick switcher", "Focus mode", "Search notes", "Open first source", "Save note"],
            rows.Select(r => r.QuerySelector(".key-binding-name")!.TextContent).ToArray());
        Assert.Equal(
            ["Cmd+K", "Cmd+P", "Cmd+Shift+F", "Cmd+Shift+U", "Cmd+Shift+O", "Cmd+S"],
            rows.Select(r => r.QuerySelector("button.key")!.TextContent).ToArray());
        Assert.All(rows, r =>
        {
            Assert.Equal("polite", r.GetAttribute("aria-live"));
            Assert.Equal("button", r.QuerySelector("button.key")!.GetAttribute("type"));
            IElement reset = r.QuerySelector("button.reset")!;
            Assert.Equal("Reset", reset.TextContent);
            Assert.Equal("button", reset.GetAttribute("type"));
            Assert.True(reset.HasAttribute("disabled"));
        });
        IElement resetAll = cut.Find("button.reset-all");
        Assert.Equal("Reset all to defaults", resetAll.TextContent);
        Assert.Equal("button", resetAll.GetAttribute("type"));
        Assert.True(resetAll.HasAttribute("disabled"));
        Assert.Empty(cut.FindAll(".key-binding-error"));
    }

    // AC-5: Ctrl elsewhere.
    [Fact]
    public async Task Render_NotMac_ShowsCtrl()
    {
        data.IsMac = false;
        IRenderedComponent<SettingsPanel> cut = await Show();

        Assert.Equal("Ctrl+Shift+F", cut.Find(FocusKey).TextContent);
        Assert.Equal("Ctrl+K", cut.Find(".key-binding[data-action=commandPalette] button.key").TextContent);
    }

    // AC-6: a click records; Ctrl+Shift+G saves only focusMode, the row shows it, and the page is told.
    [Theory]
    [InlineData(true, false, "G")]
    [InlineData(false, true, "g")]
    public async Task Record_CtrlOrCmdShiftLetter_SavesAndShows(bool ctrl, bool meta, string key)
    {
        List<BoundKeys> told = [];
        IRenderedComponent<SettingsPanel> cut = await Show(told);

        await StartRecording(cut, FocusKey);
        await StaleClick.KeyDownAsync(cut, FocusKey, new KeyboardEventArgs { Key = key, CtrlKey = ctrl, MetaKey = meta, ShiftKey = true });

        cut.WaitForAssertion(() => Assert.Equal("Cmd+Shift+G", cut.Find(FocusKey).TextContent), Wait);
        Assert.Equal("{\"focusMode\":\"Mod+Shift+G\"}", KeyBindingsJson());
        Assert.False(cut.Find(FocusReset).HasAttribute("disabled"));
        Assert.False(cut.Find("button.reset-all").HasAttribute("disabled"));
        Assert.Equal(new KeyBinding(true, 'G'), Assert.Single(told).Map.Of(KeyAction.FocusMode));
        Assert.Empty(cut.FindAll(".key-binding-error"));
    }

    // AC-7: a bare modifier waits, Escape cancels with nothing saved.
    [Fact]
    public async Task Record_ModifierWaits_EscapeCancels()
    {
        IRenderedComponent<SettingsPanel> cut = await Show();

        await StartRecording(cut, FocusKey);
        await StaleClick.KeyDownAsync(cut, FocusKey, new KeyboardEventArgs { Key = "Shift", ShiftKey = true });
        await StaleClick.KeyDownAsync(cut, FocusKey, new KeyboardEventArgs { Key = "Control", CtrlKey = true });
        await StaleClick.KeyDownAsync(cut, FocusKey, new KeyboardEventArgs { Key = "Meta", MetaKey = true, ShiftKey = true });
        Assert.Equal(SettingsPanel.PressKeysText, cut.Find(FocusKey).TextContent);
        Assert.Empty(cut.FindAll(".key-binding-error"));

        await StaleClick.KeyDownAsync(cut, FocusKey, new KeyboardEventArgs { Key = "Escape" });

        cut.WaitForAssertion(() => Assert.Equal("Cmd+Shift+F", cut.Find(FocusKey).TextContent), Wait);
        Assert.False(File.Exists(SettingsPath));
    }

    // AC-7: a key that isn't Ctrl/Cmd (+Shift) with a letter shows the red line and keeps recording.
    [Theory]
    [InlineData(false, "Use Cmd (and Shift if you like) with a letter.")]
    [InlineData(true, "Use Ctrl or Cmd (and Shift if you like) with a letter.")]
    public async Task Record_NotAllowed_RedLineKeepsRecording(bool notMac, string text)
    {
        data.IsMac = !notMac;
        IRenderedComponent<SettingsPanel> cut = await Show();
        KeyboardEventArgs[] presses =
        [
            new KeyboardEventArgs { Key = "g" },
            new KeyboardEventArgs { Key = "G", ShiftKey = true },
            new KeyboardEventArgs { Key = "g", CtrlKey = true, AltKey = true },
            new KeyboardEventArgs { Key = "1", CtrlKey = true },
            new KeyboardEventArgs { Key = "F5", CtrlKey = true },
            new KeyboardEventArgs { Key = "Enter" },
        ];

        await StartRecording(cut, FocusKey);
        foreach (KeyboardEventArgs press in presses)
        {
            await StaleClick.KeyDownAsync(cut, FocusKey, press);
            cut.WaitForAssertion(() => Assert.Equal(text, cut.Find(".key-binding-error").TextContent), Wait);
            Assert.True(cut.Find(".key-binding-error").ClassList.Contains("red"));
            Assert.Equal(SettingsPanel.PressKeysText, cut.Find(FocusKey).TextContent);
        }

        Assert.False(File.Exists(SettingsPath));
    }

    // AC-8: another action's key and a reserved key are blocked with their red lines; nothing is saved and recording
    // goes on, so an allowed key after them is saved.
    [Fact]
    public async Task Record_UsedOrReserved_Blocked_RecordingGoesOn()
    {
        IRenderedComponent<SettingsPanel> cut = await Show();

        await StartRecording(cut, FocusKey);
        await StaleClick.KeyDownAsync(cut, FocusKey, new KeyboardEventArgs { Key = "k", CtrlKey = true });
        cut.WaitForAssertion(
            () => Assert.Equal("Cmd+K is used by Command palette. Choose another.", cut.Find(".key-binding-error").TextContent),
            Wait);
        Assert.Equal(SettingsPanel.PressKeysText, cut.Find(FocusKey).TextContent);

        await StaleClick.KeyDownAsync(cut, FocusKey, new KeyboardEventArgs { Key = "S", MetaKey = true });
        cut.WaitForAssertion(
            () => Assert.Equal("Cmd+S is used by Save note. Choose another.", cut.Find(".key-binding-error").TextContent),
            Wait);

        await StaleClick.KeyDownAsync(cut, FocusKey, new KeyboardEventArgs { Key = "a", CtrlKey = true });
        cut.WaitForAssertion(
            () => Assert.Equal(
                "Cmd+A is reserved by the system or the editor. Choose another.", cut.Find(".key-binding-error").TextContent),
            Wait);

        await StaleClick.KeyDownAsync(cut, FocusKey, new KeyboardEventArgs { Key = "C", CtrlKey = true, ShiftKey = true });
        cut.WaitForAssertion(
            () => Assert.Equal(
                "Cmd+Shift+C is reserved by the system or the editor. Choose another.",
                cut.Find(".key-binding-error").TextContent),
            Wait);
        Assert.Equal(SettingsPanel.PressKeysText, cut.Find(FocusKey).TextContent);
        Assert.False(File.Exists(SettingsPath));

        await StaleClick.KeyDownAsync(cut, FocusKey, new KeyboardEventArgs { Key = "D", CtrlKey = true });
        cut.WaitForAssertion(() => Assert.Equal("Cmd+D", cut.Find(FocusKey).TextContent), Wait);
        Assert.Empty(cut.FindAll(".key-binding-error"));
        Assert.Equal("{\"focusMode\":\"Mod+D\"}", KeyBindingsJson());
    }

    // AC-9: Reset saves that action's default; Reset all removes keyBindings and keeps the rest of the file.
    [Fact]
    public async Task Reset_AndResetAll_SaveDefaults()
    {
        WriteSettings("{\"theme\":\"dark\",\"keyBindings\":{\"focusMode\":\"Mod+Shift+G\",\"saveNote\":\"Mod+D\"}}");
        IRenderedComponent<SettingsPanel> cut = await Show();
        Assert.Equal("Cmd+Shift+G", cut.Find(FocusKey).TextContent);
        Assert.False(cut.Find("button.reset-all").HasAttribute("disabled"));

        await StaleClick.ClickAsync(cut, FocusReset);

        cut.WaitForAssertion(() => Assert.Equal("Cmd+Shift+F", cut.Find(FocusKey).TextContent), Wait);
        cut.WaitForAssertion(() => Assert.True(cut.Find(FocusReset).HasAttribute("disabled")), Wait);
        Assert.Equal("{\"saveNote\":\"Mod+D\"}", KeyBindingsJson());

        await StaleClick.ClickAsync(cut, "button.reset-all");

        cut.WaitForAssertion(
            () => Assert.Equal("Cmd+S", cut.Find(".key-binding[data-action=saveNote] button.key").TextContent), Wait);
        cut.WaitForAssertion(() => Assert.True(cut.Find("button.reset-all").HasAttribute("disabled")), Wait);
        JsonObject saved = Assert.IsType<JsonObject>(JsonNode.Parse(File.ReadAllText(SettingsPath)));
        Assert.False(saved.ContainsKey("keyBindings"));
        Assert.Equal("dark", saved["theme"]!.GetValue<string>());
    }

    // AC-9: a Reset whose default another action now holds is blocked with the AC-8 text; the file is unchanged.
    [Fact]
    public async Task Reset_DefaultHeldByAnother_Blocked()
    {
        const string Swap = "{\"keyBindings\":{\"focusMode\":\"Mod+Shift+U\",\"search\":\"Mod+Shift+F\"}}";
        WriteSettings(Swap);
        IRenderedComponent<SettingsPanel> cut = await Show();
        Assert.Equal("Cmd+Shift+U", cut.Find(FocusKey).TextContent);

        await StaleClick.ClickAsync(cut, FocusReset);

        cut.WaitForAssertion(
            () => Assert.Equal("Cmd+Shift+F is used by Search notes. Choose another.", cut.Find(".key-binding-error").TextContent),
            Wait);
        Assert.Equal("Cmd+Shift+U", cut.Find(FocusKey).TextContent);
        Assert.Equal(Swap, File.ReadAllText(SettingsPath));
    }

    // AC-10: an unreadable settings.json: the save fails with the red line, the row keeps its key, the page is not
    // told.
    [Fact]
    public async Task Record_SaveFails_RedLine_KeepsOldKey()
    {
        Directory.CreateDirectory(SettingsPath);
        List<BoundKeys> told = [];
        IRenderedComponent<SettingsPanel> cut = await Show(told);

        await StartRecording(cut, FocusKey);
        await StaleClick.KeyDownAsync(cut, FocusKey, new KeyboardEventArgs { Key = "G", CtrlKey = true, ShiftKey = true });

        cut.WaitForAssertion(
            () => Assert.Equal(DesktopActions.KeyBindingsNotSavedText, cut.Find(".key-binding-error").TextContent), Wait);
        Assert.Equal("Can't save the key bindings.", DesktopActions.KeyBindingsNotSavedText);
        Assert.True(cut.Find(".key-binding-error").ClassList.Contains("red"));
        Assert.Equal("Cmd+Shift+F", cut.Find(FocusKey).TextContent);
        Assert.Empty(told);
        Assert.True(Directory.Exists(SettingsPath));
    }

    // AC-6: while recording, the key down doesn't reach Main: Ctrl+K on the palette row opens no palette and
    // Ctrl+Shift+F on the focus row shows no focus-mode hint. Not recording, the same key down does reach Main (the
    // control).
    [Fact]
    public async Task Main_RecordingKey_DoesNotReachThePage()
    {
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await OpenSettings(cut);
        const string PaletteKey = ".key-binding[data-action=commandPalette] button.key";

        await StartRecording(cut, PaletteKey);
        await StaleClick.KeyDownAsync(cut, PaletteKey, new KeyboardEventArgs { Key = "k", CtrlKey = true });
        cut.WaitForAssertion(() => Assert.Equal("Cmd+K", cut.Find(PaletteKey).TextContent), Wait);
        Assert.Empty(cut.FindAll(".palette"));

        await StartRecording(cut, FocusKey);
        await StaleClick.KeyDownAsync(cut, FocusKey, new KeyboardEventArgs { Key = "F", CtrlKey = true, ShiftKey = true });
        cut.WaitForAssertion(() => Assert.Equal("Cmd+Shift+F", cut.Find(FocusKey).TextContent), Wait);
        Assert.NotEqual(Main.FocusNeedsNoteText, data.StatusBar.Text);
        // Only the open Settings page is saved (job 1156).
        LayoutSnapshot.WaitSaved(cut);
        Assert.Equal("{}", LayoutSnapshot.Settings(data.Root));

        await StaleClick.KeyDownAsync(cut, PaletteKey, new KeyboardEventArgs { Key = "k", CtrlKey = true });
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".palette")), Wait);
    }

    // AC-4, AC-6: focusMode saved as Mod+Shift+G in Settings: Ctrl+Shift+G toggles focus mode at once, Ctrl+Shift+F and
    // Ctrl+Alt+Shift+G don't, and the Focus mode item's tooltip names the new key.
    [Fact]
    public async Task Main_FocusKeyChanged_NewKeyToggles()
    {
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await OpenSettings(cut);
        await StartRecording(cut, FocusKey);
        await StaleClick.KeyDownAsync(cut, FocusKey, new KeyboardEventArgs { Key = "G", CtrlKey = true, ShiftKey = true });
        cut.WaitForAssertion(() => Assert.Equal("Cmd+Shift+G", cut.Find(FocusKey).TextContent), Wait);
        await StaleClick.ClickAsync(cut, ".settings-panel button.close");
        await Open(cut, js, "Plan");

        await StaleClick.KeyDownAsync(cut, ".layout", new KeyboardEventArgs { Key = "F", CtrlKey = true, ShiftKey = true });
        Assert.False(cut.Find(".layout").ClassList.Contains("focus"));
        await StaleClick.KeyDownAsync(cut, ".layout", new KeyboardEventArgs { Key = "G", CtrlKey = true, ShiftKey = true, AltKey = true });
        Assert.False(cut.Find(".layout").ClassList.Contains("focus"));

        await StaleClick.KeyDownAsync(cut, ".layout", new KeyboardEventArgs { Key = "G", CtrlKey = true, ShiftKey = true });
        cut.WaitForAssertion(() => Assert.True(cut.Find(".layout").ClassList.Contains("focus")), Wait);
        await MainTests.OpenMenuAsync(cut);
        Assert.Equal(Main.FocusLeaveHintFor("Cmd+Shift+G"), cut.Find(".page-menu button.focus").GetAttribute("title"));
        Assert.Equal("Press Esc in the editor or Cmd+Shift+G to leave focus mode.", Main.FocusLeaveHintFor("Cmd+Shift+G"));

        await StaleClick.KeyDownAsync(cut, ".layout", new KeyboardEventArgs { Key = "g", CtrlKey = true, ShiftKey = true });
        cut.WaitForAssertion(() => Assert.False(cut.Find(".layout").ClassList.Contains("focus")), Wait);
    }

    // AC-1 with a saved file: Main reads the stored focus key at start, without Settings.
    [Fact]
    public async Task Main_SavedFocusKey_UsedFromTheStart()
    {
        data.WriteNote("Plan", "# Plan\n");
        WriteSettings("{\"keyBindings\":{\"focusMode\":\"Mod+Shift+G\"}}");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        // The first render reads the saved map before it applies the sidebars, so their call shows the map is in use.
        Assert.True(await data.SidebarsSet.WaitAsync(Wait));
        await Open(cut, js, "Plan");
        await StaleClick.KeyDownAsync(cut, ".layout", new KeyboardEventArgs { Key = "F", CtrlKey = true, ShiftKey = true });
        Assert.False(cut.Find(".layout").ClassList.Contains("focus"));
        await StaleClick.KeyDownAsync(cut, ".layout", new KeyboardEventArgs { Key = "G", CtrlKey = true, ShiftKey = true });
        cut.WaitForAssertion(() => Assert.True(cut.Find(".layout").ClassList.Contains("focus")), Wait);
    }

    // AC-4: saveNote saved as Mod+Shift+S: Ctrl+Shift+S saves the open note, Ctrl+S no longer does.
    [Fact]
    public async Task NoteEditor_SaveKeyChanged_NewKeySaves()
    {
        data.WriteNote("Plan", "# Plan\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await OpenSettings(cut);
        const string SaveKey = ".key-binding[data-action=saveNote] button.key";
        await StartRecording(cut, SaveKey);
        await StaleClick.KeyDownAsync(cut, SaveKey, new KeyboardEventArgs { Key = "S", CtrlKey = true, ShiftKey = true });
        cut.WaitForAssertion(() => Assert.Equal("Cmd+Shift+S", cut.Find(SaveKey).TextContent), Wait);
        await StaleClick.ClickAsync(cut, ".settings-panel button.close");
        await Open(cut, js, "Plan");
        js.Edit("# Plan\n\nSaved by key\n");

        await StaleClick.KeyDownAsync(cut, ".note-editor", new KeyboardEventArgs { Key = "s", CtrlKey = true });
        Assert.Equal("# Plan\n", File.ReadAllText(Path.Combine(data.Root, "Plan.md")));

        await StaleClick.KeyDownAsync(cut, ".note-editor", new KeyboardEventArgs { Key = "S", CtrlKey = true, ShiftKey = true });
        cut.WaitForAssertion(() => Assert.Equal("Saved Plan.", data.StatusBar.Text), Wait);
        Assert.Equal("# Plan\n\nSaved by key\n", File.ReadAllText(Path.Combine(data.Root, "Plan.md")));
    }

    private async Task<IRenderedComponent<SettingsPanel>> Show(List<BoundKeys>? told = null)
    {
        data.CreateState();
        IRenderedComponent<SettingsPanel> cut = data.Bunit.Render<SettingsPanel>(
            p => p.Add(x => x.OnKeyBindingsChanged, (BoundKeys b) => told?.Add(b)));
        cut.WaitForAssertion(
            () =>
            {
                Assert.Equal(KeyBindings.Actions.Count, cut.FindAll(".key-binding").Count);
                Assert.DoesNotContain("Loading…", cut.Markup, StringComparison.Ordinal);
            },
            Wait);
        await Task.CompletedTask;
        return cut;
    }

    // Opens Settings in Main and waits until its own loads have rendered.
    private static async Task OpenSettings(IRenderedComponent<Main> cut)
    {
        await StaleClick.ClickAsync(cut, "button.settings-open");
        cut.WaitForAssertion(
            () =>
            {
                Assert.Equal(KeyBindings.Actions.Count, cut.FindAll(".key-binding").Count);
                Assert.DoesNotContain("Loading…", cut.Find(".settings-panel").TextContent, StringComparison.Ordinal);
            },
            Wait);
    }

    private static async Task StartRecording<T>(IRenderedComponent<T> cut, string selector)
        where T : IComponent
    {
        await StaleClick.ClickAsync(cut, selector);
        cut.WaitForAssertion(() => Assert.Equal(SettingsPanel.PressKeysText, cut.Find(selector).TextContent), Wait);
    }

    // Opens a note through /open and waits until its editor is ready and the links panel has loaded.
    private static async Task Open(IRenderedComponent<Main> cut, EditorJs js, string name)
    {
        int mounts = js.Calls("ContextEditor.mount").Count;
        await NoteOpener.OpenAsync(cut, name);
        cut.WaitForAssertion(() => Assert.Equal(mounts + 1, js.Calls("ContextEditor.mount").Count), Wait);
        cut.WaitForAssertion(() => Assert.True(cut.FindComponent<NoteEditor>().Instance.IsReady), Wait);
        cut.WaitForAssertion(
            () =>
            {
                IReadOnlyList<IElement> links = cut.FindAll(".links-panel");
                Assert.NotEmpty(links);
                Assert.All(links, p => Assert.DoesNotContain("Loading…", p.TextContent, StringComparison.Ordinal));
            },
            Wait);
    }

    private void WriteSettings(string text)
    {
        Directory.CreateDirectory(data.Root);
        File.WriteAllText(SettingsPath, text);
    }

    // The keyBindings section as compact JSON, with the stored values' plus signs as written.
    private string KeyBindingsJson()
    {
        JsonObject saved = Assert.IsType<JsonObject>(JsonNode.Parse(File.ReadAllText(SettingsPath)));
        JsonObject section = Assert.IsType<JsonObject>(saved["keyBindings"]);
        return "{" + string.Join(",", section.Select(p => $"\"{p.Key}\":\"{p.Value!.GetValue<string>()}\"")) + "}";
    }
}
