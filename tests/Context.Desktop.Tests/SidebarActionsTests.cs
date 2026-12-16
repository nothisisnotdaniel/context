namespace Context.Tests;

// 490: the sidebar layout setting: DesktopActions.SetSidebars and DesktopState.SidebarSetting.
public sealed class SidebarActionsTests : IDisposable
{
    private readonly DesktopFixture data = new();

    public void Dispose() => data.Dispose();

    private string SettingsPath => Path.Combine(data.Root, SettingsStore.FileName);

    // 490 AC-2, AC-7: a save answers Done with no text, stores the layout and keeps the other properties.
    [Fact]
    public async Task SetSidebars_Done_StoresIt_KeepsOthers()
    {
        data.WriteFile(SettingsStore.FileName, "{\"outlook\":{\"enabled\":true},\"appearance\":{\"theme\":\"dark\"}}");
        await data.RefreshAsync();
        SidebarLayout layout = new(320, false, 200, true);

        ActionResult result = await data.Actions!.SetSidebars(layout);

        Assert.Equal((ActionKind.Done, ActionReason.None, string.Empty), (result.Kind, result.Reason, result.Text));
        Assert.Equal(layout, new SettingsStore(data.Root).ReadSidebars());
        Assert.True(new SettingsStore(data.Root).ReadOutlook());
        Assert.Equal(AppTheme.Dark, new SettingsStore(data.Root).ReadTheme());
    }

    // 490 AC-7: a broken file is Failed, an over-64-KiB result and an out-of-range width are Refused, all with
    // SidebarsNotSavedText and nothing written.
    [Theory]
    [InlineData("broken", nameof(ActionKind.Failed))]
    [InlineData("large", nameof(ActionKind.Refused))]
    [InlineData("range", nameof(ActionKind.Refused))]
    public async Task SetSidebars_NotSaved_RefusedOrFailed_Unchanged(string state, string kind)
    {
        data.WriteFile(
            SettingsStore.FileName,
            state switch
            {
                "broken" => "{\"savedSearches\":5}",
                "large" => "{\"padding\":\"" + new string('x', 65_516) + "\"}",
                _ => "{}",
            });
        byte[] before = File.ReadAllBytes(SettingsPath);
        await data.RefreshAsync();
        SidebarLayout layout = state == "range" ? new SidebarLayout(100, false, 280, false) : SidebarLayout.Default;

        ActionResult result = await data.Actions!.SetSidebars(layout);

        Assert.Equal((kind, DesktopActions.SidebarsNotSavedText), (result.Kind.ToString(), result.Text));
        Assert.Equal("Can't save the sidebar layout.", DesktopActions.SidebarsNotSavedText);
        Assert.Equal(before, File.ReadAllBytes(SettingsPath));
    }

    // 490 AC-1, AC-8: SidebarSetting never throws; a missing, broken or unreadable file gives the default.
    [Theory]
    [InlineData(null, 240, false, 280, false)]
    [InlineData("{\"sidebars\":{\"left\":{\"width\":400,\"collapsed\":true},\"right\":{\"width\":200,\"collapsed\":false}}}", 400, true, 200, false)]
    [InlineData("not json", 240, false, 280, false)]
    [InlineData("[1]", 240, false, 280, false)]
    [InlineData("{\"sidebars\":", 240, false, 280, false)]
    public async Task SidebarSetting_SavedOrDefault(string? settings, int left, bool leftCollapsed, int right, bool rightCollapsed)
    {
        if (settings is not null)
        {
            data.WriteFile(SettingsStore.FileName, settings);
        }

        data.CreateState();

        Assert.Equal(new SidebarLayout(left, leftCollapsed, right, rightCollapsed), await data.State!.SidebarSetting());
    }

    // 490 AC-8: a folder in place of settings.json gives the default.
    [Fact]
    public async Task SidebarSetting_Folder_IsDefault()
    {
        Directory.CreateDirectory(SettingsPath);
        data.CreateState();

        Assert.Equal(SidebarLayout.Default, await data.State!.SidebarSetting());
    }

    // 696 AC-4: a fold save answers Done with no text, stores exactly the folded ids and keeps the other properties.
    [Fact]
    public async Task SetSidebarFolds_Done_StoresIt_KeepsOthers()
    {
        data.WriteFile(
            SettingsStore.FileName,
            "{\"sidebars\":{\"left\":{\"width\":300,\"collapsed\":false},\"right\":{\"width\":280,\"collapsed\":true}},"
            + "\"savedSearches\":[{\"name\":\"Work\",\"query\":\"#work\"}]}");
        await data.RefreshAsync();

        ActionResult result = await data.Actions!.SetSidebarFolds([SidebarSection.Recent, SidebarSection.Pinned]);

        Assert.Equal((ActionKind.Done, ActionReason.None, string.Empty), (result.Kind, result.Reason, result.Text));
        Assert.Equal(
            [SidebarSection.Pinned, SidebarSection.Recent],
            new SettingsStore(data.Root).ReadSidebarFolds().Order().ToArray());
        Assert.Equal(new SidebarLayout(300, false, 280, true), new SettingsStore(data.Root).ReadSidebars());
        Assert.Equal("Work", Assert.Single(new SettingsStore(data.Root).ReadSavedSearches()).Name);
    }

    // 696 AC-6: a broken file is Failed and an over-64-KiB result Refused, both with SidebarFoldsNotSavedText and
    // nothing written.
    [Theory]
    [InlineData("broken", nameof(ActionKind.Failed))]
    [InlineData("large", nameof(ActionKind.Refused))]
    public async Task SetSidebarFolds_NotSaved_RefusedOrFailed_Unchanged(string state, string kind)
    {
        data.WriteFile(
            SettingsStore.FileName,
            state == "broken" ? "{\"savedSearches\":5}" : "{\"padding\":\"" + new string('x', 65_516) + "\"}");
        byte[] before = File.ReadAllBytes(SettingsPath);
        await data.RefreshAsync();

        ActionResult result = await data.Actions!.SetSidebarFolds([SidebarSection.SavedSearches, SidebarSection.Pinned, SidebarSection.Recent]);

        Assert.Equal((kind, DesktopActions.SidebarFoldsNotSavedText), (result.Kind.ToString(), result.Text));
        Assert.Equal("Can't save the sidebar sections.", DesktopActions.SidebarFoldsNotSavedText);
        Assert.Equal(before, File.ReadAllBytes(SettingsPath));
    }

    // 696 AC-5: SidebarFolds never throws; a missing, broken or unreadable file, or no key, folds nothing.
    [Theory]
    [InlineData(null, "")]
    [InlineData("{\"sidebarFolds\":[\"pinned\",\"recent\"]}", "Pinned,Recent")]
    [InlineData("{\"sidebarFolds\":5}", "")]
    [InlineData("{}", "")]
    [InlineData("not json", "")]
    [InlineData("[1]", "")]
    public async Task SidebarFolds_SavedOrNone(string? settings, string expected)
    {
        if (settings is not null)
        {
            data.WriteFile(SettingsStore.FileName, settings);
        }

        data.CreateState();

        Assert.Equal(expected, string.Join(",", (await data.State!.SidebarFolds()).Order()));
    }

    // 696 AC-5: a folder in place of settings.json folds nothing.
    [Fact]
    public async Task SidebarFolds_Folder_IsNone()
    {
        Directory.CreateDirectory(SettingsPath);
        data.CreateState();

        Assert.Empty(await data.State!.SidebarFolds());
    }
}
