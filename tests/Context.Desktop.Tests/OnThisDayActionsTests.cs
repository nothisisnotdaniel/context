namespace Context.Tests;

// 1005 AC-3, AC-8, AC-11: DesktopActions.AutoOnThisDay (the start-up call) and SaveOnThisDayBanner against real notes,
// settings.json and the fixture's fixed local clock (2026-10-29 10:05). Nothing here waits on time.
public sealed class OnThisDayActionsTests : IDisposable
{
    private readonly DesktopFixture data = new();

    public void Dispose() => data.Dispose();

    private string SettingsPath => Path.Combine(data.Root, SettingsStore.FileName);

    private string? SettingsBytes => File.Exists(SettingsPath) ? Convert.ToBase64String(File.ReadAllBytes(SettingsPath)) : null;

    private SortedDictionary<string, string> Notes() =>
        FileSnapshot.Take(data.Root, SettingsStore.FileName, TagIndex.FileName, RecentNotesStore.FileName);

    private void WriteMatches()
    {
        data.WriteNote("2025-10-29", "# a year ago\n");
        data.WriteNote("2026-09-29 Retro", "# a month ago\n");
    }

    private void WriteSettings(string text)
    {
        Directory.CreateDirectory(data.Root);
        File.WriteAllText(SettingsPath, text);
    }

    // AC-3, AC-8: with daily (the default) and matches the first call writes lastShown = today and offers once; a
    // second call that day offers nothing and leaves settings.json as it is; notes are never written.
    [Fact]
    public async Task Daily_FirstStartOffers_SecondDoesNot()
    {
        WriteMatches();
        WriteSettings("{\"theme\":\"dark\",\"onThisDay\":{\"banner\":\"daily\",\"lastShown\":\"2026-10-28\"}}");
        await data.RefreshAsync();
        SortedDictionary<string, string> notes = Notes();

        ActionResult first = await data.Actions!.AutoOnThisDay();

        Assert.Equal((ActionKind.Done, ActionReason.None), (first.Kind, first.Reason));
        Assert.True(data.State!.TakeOnThisDay());
        Assert.False(data.State.TakeOnThisDay());
        Assert.Equal(
            new OnThisDaySetting(OnThisDayBannerChoice.Daily, new DateOnly(2026, 10, 29)),
            new SettingsStore(data.Root).ReadOnThisDay());
        Assert.Equal("dark", (string?)System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(SettingsPath))!["theme"]);
        string? bytes = SettingsBytes;

        ActionResult second = await data.Actions.AutoOnThisDay();

        Assert.Equal((ActionKind.Done, ActionReason.Unchanged), (second.Kind, second.Reason));
        Assert.False(data.State.TakeOnThisDay());
        Assert.Equal(bytes, SettingsBytes);
        Assert.Equal(notes, Notes());
    }

    // AC-3, AC-8: with no settings.json the default is daily: the file is created with lastShown only.
    [Fact]
    public async Task NoFile_IsDaily_CreatesLastShown()
    {
        WriteMatches();
        await data.RefreshAsync();

        await data.Actions!.AutoOnThisDay();

        Assert.True(data.State!.TakeOnThisDay());
        Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(
            System.Text.Json.Nodes.JsonNode.Parse("{\"onThisDay\":{\"lastShown\":\"2026-10-29\"}}"),
            System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(SettingsPath))));
    }

    // AC-3: the day comes from the injected local clock: a lastShown of yesterday offers again the next day.
    [Fact]
    public async Task Daily_NextDay_OffersAgain()
    {
        data.WriteNote("2025-10-30", "# a year ago tomorrow\n");
        WriteSettings("{\"onThisDay\":{\"lastShown\":\"2026-10-29\"}}");
        await data.RefreshAsync();
        data.LocalNow = new DateTime(2026, 10, 30, 0, 1, 0, DateTimeKind.Local);

        await data.Actions!.AutoOnThisDay();

        Assert.True(data.State!.TakeOnThisDay());
        Assert.Equal(new DateOnly(2026, 10, 30), new SettingsStore(data.Root).ReadOnThisDay().LastShown);
    }

    // AC-3, AC-8: with always it offers on every call and never writes.
    [Fact]
    public async Task Always_OffersEveryTime_WritesNothing()
    {
        WriteMatches();
        WriteSettings("{\"onThisDay\":{\"banner\":\"always\",\"lastShown\":\"2026-10-29\"}}");
        await data.RefreshAsync();
        string? bytes = SettingsBytes;

        await data.Actions!.AutoOnThisDay();
        bool first = data.State!.TakeOnThisDay();
        await data.Actions.AutoOnThisDay();
        bool second = data.State.TakeOnThisDay();

        Assert.True(first);
        Assert.True(second);
        Assert.Equal(bytes, SettingsBytes);
    }

    // AC-3, AC-8: off, no matches or a broken settings.json offer nothing and write nothing.
    [Theory]
    [InlineData("{\"onThisDay\":{\"banner\":\"off\"}}", true)]
    [InlineData(null, false)]
    [InlineData("not json", true)]
    [InlineData("{\"savedSearches\":5}", true)]
    public async Task OffNoMatchesOrBroken_OffersAndWritesNothing(string? settings, bool matches)
    {
        if (matches)
        {
            WriteMatches();
        }

        data.WriteNote("2026-09-28", "# no offset\n");
        if (settings is not null)
        {
            WriteSettings(settings);
        }

        await data.RefreshAsync();
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName);

        ActionResult result = await data.Actions!.AutoOnThisDay();

        Assert.NotEqual(ActionKind.Refused, result.Kind);
        Assert.False(data.State!.TakeOnThisDay());
        Assert.Equal(before, FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName));
    }

    // AC-8: when the lastShown write fails (settings.json read-only) it still offers, as Failed and never a throw.
    [Fact]
    public async Task Daily_WriteFails_StillOffers()
    {
        WriteMatches();
        WriteSettings("{\"onThisDay\":{\"banner\":\"daily\"}}");
        await data.RefreshAsync();
        string? bytes = SettingsBytes;
        UnixFileMode mode = OperatingSystem.IsWindows() ? UnixFileMode.None : File.GetUnixFileMode(data.Root);
        if (OperatingSystem.IsWindows())
        {
            File.SetAttributes(SettingsPath, FileAttributes.ReadOnly);
        }
        else
        {
            // A folder without the write bit refuses the temp file the store writes before it moves it in place.
            File.SetUnixFileMode(data.Root, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        }

        ActionResult result;
        try
        {
            result = await data.Actions!.AutoOnThisDay();
        }
        finally
        {
            if (OperatingSystem.IsWindows())
            {
                File.SetAttributes(SettingsPath, FileAttributes.Normal);
            }
            else
            {
                File.SetUnixFileMode(data.Root, mode);
            }
        }

        Assert.Equal((ActionKind.Failed, ActionReason.WriteFailed), (result.Kind, result.Reason));
        Assert.True(data.State!.TakeOnThisDay());
        Assert.Equal(bytes, SettingsBytes);
    }

    // AC-8: an exception from inside the call (a data folder that is a file) is an answer, never a throw.
    [Fact]
    public async Task NeverThrows()
    {
        WriteMatches();
        await data.RefreshAsync();
        Directory.CreateDirectory(SettingsPath);

        ActionResult result = await data.Actions!.AutoOnThisDay();

        Assert.Equal(ActionKind.Failed, result.Kind);
        Assert.False(data.State!.TakeOnThisDay());
    }

    // AC-11: SaveOnThisDayBanner stores each choice with its status text and keeps lastShown and the other properties.
    [Theory]
    [InlineData("Off", "On this day banner: Off.")]
    [InlineData("Daily", "On this day banner: Once a day.")]
    [InlineData("Always", "On this day banner: Every start.")]
    public async Task SaveOnThisDayBanner_SavesWithText(string name, string text)
    {
        OnThisDayBannerChoice choice = Enum.Parse<OnThisDayBannerChoice>(name);
        WriteSettings("{\"theme\":\"dark\",\"onThisDay\":{\"lastShown\":\"2026-10-29\"}}");
        await data.RefreshAsync();
        SortedDictionary<string, string> notes = Notes();

        ActionResult result = await data.Actions!.SaveOnThisDayBanner(choice);

        Assert.Equal((ActionKind.Done, text), (result.Kind, result.Text));
        Assert.Equal(new OnThisDaySetting(choice, new DateOnly(2026, 10, 29)), new SettingsStore(data.Root).ReadOnThisDay());
        Assert.Equal("dark", (string?)System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(SettingsPath))!["theme"]);
        Assert.Equal(notes, Notes());
    }

    // AC-11: a broken settings.json is not changed and gives the red "Can't read settings.json. Nothing was saved.".
    [Fact]
    public async Task SaveOnThisDayBanner_Broken_Unchanged()
    {
        WriteSettings("not json");
        await data.RefreshAsync();

        ActionResult result = await data.Actions!.SaveOnThisDayBanner(OnThisDayBannerChoice.Off);

        Assert.Equal((ActionKind.Failed, "Can't read settings.json. Nothing was saved."), (result.Kind, result.Text));
        Assert.Equal("not json", File.ReadAllText(SettingsPath));
    }
}
