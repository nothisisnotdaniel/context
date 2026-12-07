using Bunit;

namespace Context.Tests;

// 341: the theme setting: DesktopActions.SetTheme, DesktopState.ThemeSetting and Main applying the saved theme.
public sealed class ThemeActionsTests : IDisposable
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private readonly DesktopFixture data = new();

    public void Dispose() => data.Dispose();

    private string SettingsPath => Path.Combine(data.Root, SettingsStore.FileName);

    // 341 AC-4: each theme answers Done with its text, stores it, keeps the other properties and refreshes.
    [Theory]
    [InlineData(nameof(AppTheme.Light), "Theme: Light.", "light")]
    [InlineData(nameof(AppTheme.Dark), "Theme: Dark.", "dark")]
    [InlineData(nameof(AppTheme.System), "Theme: System.", "system")]
    [InlineData(nameof(AppTheme.Cream), "Theme: Cream.", "cream")]
    public async Task SetTheme_Done_StoresIt_KeepsOthers_Refreshes(string themeName, string text, string stored)
    {
        AppTheme theme = Enum.Parse<AppTheme>(themeName);
        data.WriteFile(SettingsStore.FileName, "{\"outlook\":{\"enabled\":true},\"savedSearches\":[{\"name\":\"Work\",\"query\":\"#work\"}]}");
        await data.RefreshAsync();
        int builds = data.State!.Builds;

        ActionResult result = await data.Actions!.SetTheme(theme);

        Assert.Equal((ActionKind.Done, ActionReason.None, text), (result.Kind, result.Reason, result.Text));
        Assert.Equal(text, DesktopActions.ThemeText(theme));
        Assert.Equal(theme, new SettingsStore(data.Root).ReadTheme());
        Assert.Contains("\"theme\": \"" + stored + "\"", File.ReadAllText(SettingsPath), StringComparison.Ordinal);
        Assert.True(new SettingsStore(data.Root).ReadOutlook());
        Assert.Single(new SettingsStore(data.Root).ReadSavedSearches());
        Assert.True(data.State.Builds > builds);
    }

    // 341 AC-4: a broken file is Failed, an over-64-KiB result is Refused, both with SettingsNotSavedText and nothing
    // written (575: Cream too).
    [Theory]
    [InlineData("broken", nameof(ActionKind.Failed), nameof(AppTheme.Dark))]
    [InlineData("large", nameof(ActionKind.Refused), nameof(AppTheme.Dark))]
    [InlineData("broken", nameof(ActionKind.Failed), nameof(AppTheme.Cream))]
    [InlineData("large", nameof(ActionKind.Refused), nameof(AppTheme.Cream))]
    public async Task SetTheme_NotSaved_RefusedOrFailed_Unchanged(string state, string kind, string themeName)
    {
        data.WriteFile(
            SettingsStore.FileName,
            state == "broken" ? "{\"dayEnd\":{\"moved\":5}}" : "{\"padding\":\"" + new string('x', 65_516) + "\"}");
        byte[] before = File.ReadAllBytes(SettingsPath);
        await data.RefreshAsync();

        ActionResult result = await data.Actions!.SetTheme(Enum.Parse<AppTheme>(themeName));

        Assert.Equal((kind, DesktopActions.SettingsNotSavedText), (result.Kind.ToString(), result.Text));
        Assert.Equal(before, File.ReadAllBytes(SettingsPath));
    }

    // 341 AC-5: ThemeSetting never throws; a broken or unreadable file gives System.
    [Theory]
    [InlineData(null, nameof(AppTheme.System))]
    [InlineData("{\"appearance\":{\"theme\":\"dark\"}}", nameof(AppTheme.Dark))]
    [InlineData("{\"appearance\":{\"theme\":\"light\"}}", nameof(AppTheme.Light))]
    [InlineData("{\"appearance\":{\"theme\":\"cream\"}}", nameof(AppTheme.Cream))]
    [InlineData("not json", nameof(AppTheme.System))]
    [InlineData("[1]", nameof(AppTheme.System))]
    public async Task ThemeSetting_SavedOrSystem(string? settings, string expected)
    {
        if (settings is not null)
        {
            data.WriteFile(SettingsStore.FileName, settings);
        }

        data.CreateState();

        Assert.Equal(Enum.Parse<AppTheme>(expected), await data.State!.ThemeSetting());
    }

    // 341 AC-5: a folder in place of settings.json can't be read and gives System.
    [Fact]
    public async Task ThemeSetting_Unreadable_IsSystem()
    {
        Directory.CreateDirectory(SettingsPath);
        data.CreateState();

        Assert.Equal(AppTheme.System, await data.State!.ThemeSetting());
    }

    // 341 AC-5: Main's first render calls setTheme once with the saved theme; a broken or unreadable file gives
    // "system".
    [Theory]
    [InlineData("dark", "dark")]
    [InlineData("light", "light")]
    [InlineData("cream", "cream")]
    [InlineData("broken", "system")]
    [InlineData("folder", "system")]
    [InlineData("none", "system")]
    public async Task Main_FirstRender_AppliesSavedTheme(string state, string expected)
    {
        data.WriteNote("Plan", "# Plan\n");
        if (state == "folder")
        {
            Directory.CreateDirectory(SettingsPath);
        }
        else if (state == "broken")
        {
            data.WriteFile(SettingsStore.FileName, "{\"appearance\":");
        }
        else if (state != "none")
        {
            data.WriteFile(SettingsStore.FileName, "{\"appearance\":{\"theme\":\"" + state + "\"}}");
        }

        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        Assert.True(await data.ThemeSet.WaitAsync(Wait));
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup, StringComparison.Ordinal), Wait);
        await data.State!.ReloadsSettled().WaitAsync(Wait);
        await cut.InvokeAsync(() => { });
        Assert.Equal([expected], data.Themes());
    }

    // ---- 579: custom themes ----

    private string ThemePath(string slug) => Path.Combine(data.Root, ThemeStore.FolderName, slug + ".json");

    private static Dictionary<string, string> Colours(params (string Key, string Value)[] pairs) =>
        pairs.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);

    private static readonly Dictionary<string, string> NoColours = new Dictionary<string, string>(StringComparer.Ordinal);

    // 579 AC-3/AC-4: Create writes the theme, chooses it and keeps the other settings; a second one with the same name
    // gets -2.
    [Fact]
    public async Task CreateTheme_Done_WritesAndChoosesIt()
    {
        data.WriteFile(SettingsStore.FileName, "{\"outlook\":{\"enabled\":true}}");
        await data.RefreshAsync();

        ActionResult first = await data.Actions!.CreateTheme("Ocean", AppTheme.Dark, Colours(("accent", "#00AAFF")), NoColours);
        ActionResult second = await data.Actions.CreateTheme("Ocean", AppTheme.Light, NoColours, NoColours);

        Assert.Equal((ActionKind.Done, "Theme: Ocean.", "ocean"), (first.Kind, first.Text, first.Name));
        Assert.Equal((ActionKind.Done, "ocean-2"), (second.Kind, second.Name));
        Assert.Equal(ThemeChoice.Custom("ocean-2"), new SettingsStore(data.Root).ReadThemeChoice());
        Assert.True(new SettingsStore(data.Root).ReadOutlook());
        Assert.Contains("\"accent\": \"#00aaff\"", File.ReadAllText(ThemePath("ocean")), StringComparison.Ordinal);
        Assert.Equal(["Ocean", "Ocean"], (await data.State!.ThemeList()).Select(t => t.Name));
        ResolvedTheme chosen = await data.State.ChosenTheme();
        Assert.Equal(ThemeChoice.Custom("ocean-2"), chosen.Shown);
    }

    // 579 AC-3: a name that is not 1 to 60 characters is Refused and nothing is written.
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("0123456789012345678901234567890123456789012345678901234567890")]
    public async Task CreateTheme_BadName_Refused_NothingWritten(string name)
    {
        await data.RefreshAsync();

        ActionResult result = await data.Actions!.CreateTheme(name, AppTheme.Light, NoColours, NoColours);

        Assert.Equal((ActionKind.Refused, ActionReason.Invalid, DesktopActions.ThemeNameInvalidText), (result.Kind, result.Reason, result.Text));
        Assert.False(Directory.Exists(Path.Combine(data.Root, ThemeStore.FolderName)));
        Assert.False(File.Exists(SettingsPath));
    }

    // 579: an unreadable settings.json fails before any theme file is written.
    [Fact]
    public async Task CreateTheme_SettingsBroken_Failed_NothingWritten()
    {
        data.WriteFile(SettingsStore.FileName, "[1]");
        byte[] before = File.ReadAllBytes(SettingsPath);
        await data.RefreshAsync();

        ActionResult result = await data.Actions!.CreateTheme("Ocean", AppTheme.Light, NoColours, NoColours);

        Assert.Equal((ActionKind.Failed, DesktopActions.SettingsNotSavedText), (result.Kind, result.Text));
        Assert.False(File.Exists(ThemePath("ocean")));
        Assert.Equal(before, File.ReadAllBytes(SettingsPath));
    }

    // 579 AC-7: Save writes the theme anew (only differing keys) and chooses it; a missing theme is Refused.
    [Fact]
    public async Task SaveTheme_Done_RewritesAndChooses_MissingRefused()
    {
        await data.RefreshAsync();
        await data.Actions!.CreateTheme("Ocean", AppTheme.Dark, Colours(("accent", "#00aaff")), NoColours);
        await data.Actions.SetTheme(ThemeChoice.Of(AppTheme.Light));
        Dictionary<string, string> full = new Dictionary<string, string>(ThemeColours.BuiltIn(AppTheme.Dark), StringComparer.Ordinal)
        {
            ["panel"] = "#202020",
        };

        ActionResult saved = await data.Actions.SaveTheme("ocean", "Ocean", AppTheme.Dark, full, NoColours);
        ActionResult missing = await data.Actions.SaveTheme("gone", "Gone", AppTheme.Dark, full, NoColours);

        Assert.Equal((ActionKind.Done, "Theme: Ocean."), (saved.Kind, saved.Text));
        Assert.Equal(Colours(("panel", "#202020")), new ThemeStore(data.Root).Read("ocean")!.Colours);
        Assert.Equal(ThemeChoice.Custom("ocean"), new SettingsStore(data.Root).ReadThemeChoice());
        Assert.Equal((ActionKind.Refused, ActionReason.Missing, DesktopActions.ThemeMissingText), (missing.Kind, missing.Reason, missing.Text));
        Assert.False(File.Exists(ThemePath("gone")));
    }

    // 579 AC-5: choosing a custom theme stores custom:<slug>; one whose file is gone is Refused, settings unchanged.
    [Fact]
    public async Task SetTheme_Custom_StoresIt_MissingRefused()
    {
        await data.RefreshAsync();
        new ThemeStore(data.Root).Create("Ocean", AppTheme.Light, null, null);

        ActionResult chosen = await data.Actions!.SetTheme(ThemeChoice.Custom("ocean"));
        byte[] before = File.ReadAllBytes(SettingsPath);
        ActionResult missing = await data.Actions.SetTheme(ThemeChoice.Custom("gone"));

        Assert.Equal((ActionKind.Done, "Theme: Ocean."), (chosen.Kind, chosen.Text));
        Assert.Contains("\"theme\": \"custom:ocean\"", File.ReadAllText(SettingsPath), StringComparison.Ordinal);
        Assert.Equal((ActionKind.Refused, DesktopActions.ThemeMissingText), (missing.Kind, missing.Text));
        Assert.Equal(before, File.ReadAllBytes(SettingsPath));
    }

    // 580 AC-5: choosing Dim Cream stores preset:dim-cream and writes no theme file; an unknown preset is Refused with
    // settings.json unchanged; the state resolves the preset to Cream with its card colours.
    [Fact]
    public async Task SetTheme_Preset_StoresIt_UnknownRefused_NoThemeFile()
    {
        data.WriteFile(SettingsStore.FileName, "{\"outlook\":{\"enabled\":true}}");
        await data.RefreshAsync();

        ActionResult chosen = await data.Actions!.SetTheme(ThemeChoice.Preset(ThemePresets.DimCream));
        byte[] before = File.ReadAllBytes(SettingsPath);
        ActionResult unknown = await data.Actions.SetTheme(ThemeChoice.Preset("nope"));

        Assert.Equal((ActionKind.Done, "Theme: Dim Cream."), (chosen.Kind, chosen.Text));
        Assert.Contains("\"theme\": \"preset:dim-cream\"", File.ReadAllText(SettingsPath), StringComparison.Ordinal);
        Assert.True(new SettingsStore(data.Root).ReadOutlook());
        Assert.Equal((ActionKind.Refused, DesktopActions.ThemeMissingText), (unknown.Kind, unknown.Text));
        Assert.Equal(before, File.ReadAllBytes(SettingsPath));
        Assert.False(Directory.Exists(Path.Combine(data.Root, ThemeStore.FolderName)));

        ResolvedTheme shown = await data.State!.ChosenTheme();
        Assert.Equal((ThemeChoice.Preset("dim-cream"), AppTheme.Cream), (shown.Shown, shown.Base));
        Assert.Equal(ThemePresets.Find("dim-cream")!.CardColours, shown.CardColours);
    }

    // 579 AC-9: Rename keeps the slug and the file; a bad name or a missing theme is Refused with the file unchanged.
    [Fact]
    public async Task RenameTheme_KeepsSlug_RefusedLeavesFile()
    {
        await data.RefreshAsync();
        new ThemeStore(data.Root).Create("Ocean", AppTheme.Light, Colours(("text", "#101010")), null);

        ActionResult renamed = await data.Actions!.RenameTheme("ocean", "  Deep sea ");
        byte[] before = File.ReadAllBytes(ThemePath("ocean"));
        ActionResult bad = await data.Actions.RenameTheme("ocean", " ");
        ActionResult missing = await data.Actions.RenameTheme("gone", "Gone");

        Assert.Equal((ActionKind.Done, "Renamed theme to Deep sea."), (renamed.Kind, renamed.Text));
        CustomTheme read = new ThemeStore(data.Root).Read("ocean")!;
        Assert.Equal("Deep sea", read.Name);
        Assert.Equal(Colours(("text", "#101010")), read.Colours);
        Assert.Equal((ActionKind.Refused, DesktopActions.ThemeNameInvalidText), (bad.Kind, bad.Text));
        Assert.Equal((ActionKind.Refused, DesktopActions.ThemeMissingText), (missing.Kind, missing.Text));
        Assert.Equal(before, File.ReadAllBytes(ThemePath("ocean")));
        Assert.Equal(["ocean.json"], Directory.GetFiles(Path.Combine(data.Root, ThemeStore.FolderName)).Select(Path.GetFileName));
    }

    // 579 AC-9: Delete needs a confirmation; deleting the chosen theme removes only the file, settings.json stays and
    // the state shows System.
    [Fact]
    public async Task DeleteTheme_NeedsConfirmation_LeavesSettings_ShowsSystem()
    {
        await data.RefreshAsync();
        await data.Actions!.CreateTheme("Ocean", AppTheme.Dark, NoColours, NoColours);
        byte[] settingsBefore = File.ReadAllBytes(SettingsPath);

        ActionResult unconfirmed = await data.Actions.DeleteTheme("ocean", null);
        Assert.Equal((ActionKind.Refused, ActionReason.NotConfirmed), (unconfirmed.Kind, unconfirmed.Reason));
        Assert.True(File.Exists(ThemePath("ocean")));

        ActionResult deleted = await data.Actions.DeleteTheme("ocean", new Confirmation());
        ActionResult again = await data.Actions.DeleteTheme("ocean", new Confirmation());

        Assert.Equal((ActionKind.Done, "Deleted theme Ocean."), (deleted.Kind, deleted.Text));
        Assert.Equal((ActionKind.Refused, DesktopActions.ThemeMissingText), (again.Kind, again.Text));
        Assert.False(File.Exists(ThemePath("ocean")));
        Assert.Equal(settingsBefore, File.ReadAllBytes(SettingsPath));
        ResolvedTheme chosen = await data.State!.ChosenTheme();
        Assert.Equal((ThemeChoice.Custom("ocean"), ThemeChoice.Of(AppTheme.System), AppTheme.System), (chosen.Stored, chosen.Shown, chosen.Base));
    }

    // 579 AC-5: Main's first render applies a chosen custom theme with its base and only its checked overrides.
    [Fact]
    public async Task Main_FirstRender_AppliesCustomTheme()
    {
        data.WriteNote("Plan", "# Plan\n");
        data.WriteFile(SettingsStore.FileName, "{\"appearance\":{\"theme\":\"custom:ocean\"}}");
        data.WriteFile(
            Path.Combine(ThemeStore.FolderName, "ocean.json"),
            "{\"name\":\"Ocean\",\"base\":\"cream\",\"colours\":{\"accent\":\"#00AAFF\",\"x\":\"#000000\",\"text\":\"red\"},"
                + "\"cardColours\":{\"panel\":\"#eeeeee\"}}");

        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        Assert.True(await data.ThemeSet.WaitAsync(Wait));
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup, StringComparison.Ordinal), Wait);
        await data.State!.ReloadsSettled().WaitAsync(Wait);
        await cut.InvokeAsync(() => { });
        Assert.Equal(["cream"], data.Themes());
        Bunit.JSRuntimeInvocation call = Assert.Single(data.JsCalls("ContextEditor.setTheme"));
        Assert.Equal(2, call.Arguments.Count);
        string overrides = System.Text.Json.JsonSerializer.Serialize(call.Arguments[1]);
        Assert.Equal("{\"colours\":{\"accent\":\"#00aaff\"},\"cardColours\":{\"panel\":\"#eeeeee\"}}", overrides);
    }
}
