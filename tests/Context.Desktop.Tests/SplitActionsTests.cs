namespace Context.Tests;

// Job 806: the split view setting: DesktopActions.SetSplit and DesktopState.SplitSetting.
public sealed class SplitActionsTests : IDisposable
{
    private readonly DesktopFixture data = new();

    public void Dispose() => data.Dispose();

    private string SettingsPath => Path.Combine(data.Root, SettingsStore.FileName);

    // AC-12: a save answers Done with no text and stores the split, keeping the other properties; null removes it.
    [Fact]
    public async Task SetSplit_Done_StoresIt_NullRemoves()
    {
        data.WriteFile(SettingsStore.FileName, "{\"appearance\":{\"theme\":\"dark\"}}");
        await data.RefreshAsync();

        ActionResult result = await data.Actions!.SetSplit(new SplitLayout("A", "B", 35));

        Assert.Equal((ActionKind.Done, ActionReason.None, string.Empty), (result.Kind, result.Reason, result.Text));
        Assert.Equal(new SplitLayout("A", "B", 35), data.State!.SplitSetting());
        Assert.Equal(AppTheme.Dark, new SettingsStore(data.Root).ReadTheme());

        result = await data.Actions!.SetSplit(null);

        Assert.Equal(ActionKind.Done, result.Kind);
        Assert.Null(data.State!.SplitSetting());
        Assert.Equal(AppTheme.Dark, new SettingsStore(data.Root).ReadTheme());
    }

    // AC-12: a broken file is Failed, an over-64-KiB result and the same note twice are Refused, all with
    // SplitNotSavedText and nothing written.
    [Theory]
    [InlineData("broken", nameof(ActionKind.Failed))]
    [InlineData("large", nameof(ActionKind.Refused))]
    [InlineData("same", nameof(ActionKind.Refused))]
    public async Task SetSplit_NotSaved_Unchanged(string state, string kind)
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

        ActionResult result = await data.Actions!.SetSplit(new SplitLayout("A", state == "same" ? "a" : "B", 50));

        Assert.Equal((kind, DesktopActions.SplitNotSavedText), (result.Kind.ToString(), result.Text));
        Assert.Equal("Can't save the split view.", DesktopActions.SplitNotSavedText);
        Assert.Equal(before, File.ReadAllBytes(SettingsPath));
    }

    // AC-13: SplitSetting never throws; a missing, broken or unreadable file gives no split.
    [Theory]
    [InlineData(null)]
    [InlineData("not json")]
    [InlineData("[1]")]
    [InlineData("{\"split\":{\"left\":\"A\"}}")]
    public async Task SplitSetting_MissingOrBroken_IsNull(string? text)
    {
        if (text is not null)
        {
            data.WriteFile(SettingsStore.FileName, text);
        }

        await data.RefreshAsync();

        Assert.Null(data.State!.SplitSetting());
    }
}
