namespace Context.Tests;

// 216 AC-4: DesktopActions.AutoOpenToday (the start-up call) against real files and the fixture's fixed local clock
// (2026-10-29 10:05): it makes sure today's note exists and offers it once through DesktopState. 1062: a new release's
// changelog notes, written and offered in the same call.
public sealed class StartNoteActionsTests : IDisposable
{
    private readonly DesktopFixture data = new();

    public void Dispose()
    {
        data.Dispose();
    }

    // AC-4: a missing note is created like OpenDailyNote() (DailyNote.Compose) and offered once.
    [Fact]
    public async Task AutoOpenToday_Missing_CreatesAndOffersOnce()
    {
        data.AddTodo("call Anna", DesktopFixture.Today);
        await data.RefreshAsync();

        ActionResult result = await data.Actions!.AutoOpenToday();

        Assert.Equal((ActionKind.Done, ActionReason.None, "2026-10-29"), (result.Kind, result.Reason, result.Text));
        string text = File.ReadAllText(Path.Combine(data.Root, "2026-10-29.md"));
        Assert.StartsWith("# 2026-10-29\n", text, StringComparison.Ordinal);
        Assert.Contains("call Anna", text, StringComparison.Ordinal);
        Assert.Equal("2026-10-29", data.State!.TakeStartNote());
        Assert.Null(data.State.TakeStartNote());
        Assert.False(File.Exists(Path.Combine(data.Root, SettingsStore.FileName)));
    }

    // AC-4: the day comes from the injected local clock, not from the snapshot's day.
    [Fact]
    public async Task AutoOpenToday_UsesTheLocalClock()
    {
        await data.RefreshAsync();
        data.LocalNow = new DateTime(2026, 10, 30, 0, 1, 0, DateTimeKind.Local);

        ActionResult result = await data.Actions!.AutoOpenToday();

        Assert.Equal("2026-10-30", result.Text);
        Assert.True(File.Exists(Path.Combine(data.Root, "2026-10-30.md")));
        Assert.Equal("2026-10-30", data.State!.TakeStartNote());
    }

    // AC-4: an existing note is left as it is and still offered; the state is refreshed so Main sees the offer.
    [Fact]
    public async Task AutoOpenToday_Existing_UnchangedOfferedAndRefreshed()
    {
        data.WriteNote("2026-10-29", "# mine\n");
        await data.RefreshAsync();
        int builds = data.State!.Builds;
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName);

        ActionResult result = await data.Actions!.AutoOpenToday();

        Assert.Equal((ActionKind.Done, ActionReason.Unchanged, "2026-10-29"), (result.Kind, result.Reason, result.Text));
        Assert.Equal(before, FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName));
        Assert.True(data.State.Builds > builds);
        Assert.Equal("2026-10-29", data.State.TakeStartNote());
    }

    // AC-4: a sensitive today's note is offered without any key-store call and stays unchanged.
    [Fact]
    public async Task AutoOpenToday_Sensitive_NoKeyCall()
    {
        data.WriteFile("2026-10-29.ctxs", "{\"v\":1,\"text\":\"c2VhbGVk\"}");
        await data.RefreshAsync();
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root);

        ActionResult result = await data.Actions!.AutoOpenToday();

        Assert.Equal((ActionKind.Done, ActionReason.Unchanged), (result.Kind, result.Reason));
        Assert.Equal(0, data.Keys.Agrees);
        Assert.Equal(before, FileSnapshot.Take(data.Root));
        Assert.Equal("2026-10-29", data.State!.TakeStartNote());
    }

    // AC-4: a failed write never throws, gives the existing red text and offers nothing.
    [Fact]
    public async Task AutoOpenToday_WriteFails_OffersNothing()
    {
        await data.RefreshAsync();
        string path = Path.Combine(data.Root, "2026-10-29.md");
        data.Actions!.BeforeWrite = () => Directory.CreateDirectory(path);

        ActionResult result = await data.Actions.AutoOpenToday();

        Assert.Equal(
            (ActionKind.Failed, DesktopActions.DailyNoteFailedText("2026-10-29")), (result.Kind, result.Text));
        Assert.Null(data.State!.TakeStartNote());
        Assert.False(File.Exists(path));
    }

    // AC-4: an exception from inside the call (here the test hook) is a Failed answer, never a throw, and no offer.
    [Fact]
    public async Task AutoOpenToday_NeverThrows()
    {
        await data.RefreshAsync();
        data.Actions!.BeforeWrite = () => throw new IOException("disk");

        ActionResult result = await data.Actions.AutoOpenToday();

        Assert.Equal(ActionKind.Failed, result.Kind);
        Assert.DoesNotContain("disk", result.Text, StringComparison.Ordinal);
        Assert.Null(data.State!.TakeStartNote());
    }

    private const string Text =
        "# Changelog\n\n## 0.10.0\n\n- Ten.\n\n## 0.9.0\n\n- Nine.\n\n## 0.8.0\n\n- Eight.\n\n## 0.7.0\n\n- Seven.\n";

    private const string TodayNote = "2026-10-29";

    private string SettingsPath => Path.Combine(data.Root, SettingsStore.FileName);

    private string Page(string version) => Path.Combine(data.Root, "Changelog", "Changelog " + version + ".md");

    private string[] Pages()
    {
        string folder = Path.Combine(data.Root, "Changelog");
        return Directory.Exists(folder)
            ? [.. Directory.GetFiles(folder).Select(f => Path.GetFileName(f)).Order(StringComparer.Ordinal)]
            : [];
    }

    private Version? LastSeen() => new SettingsStore(data.Root).ReadChangelogSeen();

    // A start of the app released as the given version, on the fixture's folder.
    private static async Task<ActionResult> Start(DesktopFixture app, string? version, string? text = Text)
    {
        app.Changelog = new ShippedChangelog(version, text);
        await app.RefreshAsync();
        return await app.Actions!.AutoOpenToday();
    }

    // 1062 AC-1, AC-5, AC-7: one note for each version above the last seen one (by number), the newest offered once
    // instead of today's note, which is still created; the next start of the same release offers today's note.
    [Fact]
    public async Task Changelog_NewRelease_WritesUnseenVersionsAndOffersNewestOnce()
    {
        new SettingsStore(data.Root).MarkChangelogSeen(new Version(0, 7, 0));

        ActionResult result = await Start(data, "0.10.0");

        Assert.Equal((ActionKind.Done, ActionReason.None, TodayNote), (result.Kind, result.Reason, result.Text));
        Assert.Equal(["Changelog 0.10.0.md", "Changelog 0.8.0.md", "Changelog 0.9.0.md"], Pages());
        Assert.Equal("# Changelog 0.9.0\n\n- Nine.\n", File.ReadAllText(Page("0.9.0")));
        Assert.Equal("Changelog/Changelog 0.10.0", data.State!.TakeStartNote());
        Assert.True(File.Exists(Path.Combine(data.Root, TodayNote + ".md")));
        Assert.Equal(new Version(0, 10, 0), LastSeen());

        using DesktopFixture again = new DesktopFixture(data);
        await Start(again, "0.10.0");
        Assert.Equal(TodayNote, again.State!.TakeStartNote());
        Assert.Null(again.State.ChangelogNote);
    }

    // 1062 AC-2, AC-5: the first run ever (also with a malformed last seen version) writes only the running version's.
    [Theory]
    [InlineData(null)]
    [InlineData("{\"changelog\":{\"lastSeen\":\"soon\"}}")]
    public async Task Changelog_FirstRun_WritesOnlyTheRunningVersion(string? settings)
    {
        if (settings is not null)
        {
            data.WriteFile(SettingsStore.FileName, settings);
        }

        await Start(data, "0.9.0");

        Assert.Equal(["Changelog 0.9.0.md"], Pages());
        Assert.Equal("Changelog/Changelog 0.9.0", data.State!.TakeStartNote());
        Assert.Equal(new Version(0, 9, 0), LastSeen());
    }

    // 1062 AC-3: later starts, of the same and of a newer release, leave an edited note alone and a deleted one deleted.
    [Theory]
    [InlineData("0.9.0")]
    [InlineData("0.10.0")]
    public async Task Changelog_EditedAndDeletedNotes_StayAsTheyAre(string next)
    {
        new SettingsStore(data.Root).MarkChangelogSeen(new Version(0, 7, 0));
        await Start(data, "0.9.0");
        File.WriteAllText(Page("0.9.0"), "# mine\n");
        File.Delete(Page("0.8.0"));

        using DesktopFixture again = new DesktopFixture(data);
        await Start(again, next);

        Assert.Equal("# mine\n", File.ReadAllText(Page("0.9.0")));
        Assert.False(File.Exists(Page("0.8.0")));
        Assert.Equal(next == "0.10.0", File.Exists(Page("0.10.0")));
    }

    // 1062 AC-3, AC-8: a page already there counts as the version's note: unchanged, and offered.
    [Fact]
    public async Task Changelog_ExistingPage_UnchangedAndOffered()
    {
        data.WriteNote("Changelog", "# Changelog\n");
        Directory.CreateDirectory(Path.Combine(data.Root, "Changelog"));
        data.WriteNote("Changelog/Changelog 0.9.0", "# mine\n");

        await Start(data, "0.9.0");

        Assert.Equal("# mine\n", File.ReadAllText(Page("0.9.0")));
        Assert.Equal("Changelog/Changelog 0.9.0", data.State!.TakeStartNote());
    }

    // 1062 AC-4: a develop build and dotnet run (no marker) write no note and leave settings.json as it is.
    [Theory]
    [InlineData("0.6.0-develop.3")]
    [InlineData("")]
    [InlineData(null)]
    public async Task Changelog_NoProperRelease_WritesNothing(string? version)
    {
        const string Stored = "{ \"changelog\": { \"lastSeen\": \"0.1.0\" } }";
        data.WriteFile(SettingsStore.FileName, Stored);

        await Start(data, version);

        Assert.False(File.Exists(Path.Combine(data.Root, "Changelog.md")));
        Assert.Empty(Pages());
        Assert.Equal(Stored, File.ReadAllText(SettingsPath));
        Assert.Equal(TodayNote, data.State!.TakeStartNote());
    }

    // 1062 AC-5: an older release than the last seen one writes and offers nothing and never lowers it.
    [Fact]
    public async Task Changelog_OlderRelease_WritesNothing()
    {
        new SettingsStore(data.Root).MarkChangelogSeen(new Version(0, 10, 0));
        string before = File.ReadAllText(SettingsPath);

        await Start(data, "0.9.0");

        Assert.Empty(Pages());
        Assert.Equal(before, File.ReadAllText(SettingsPath));
        Assert.Equal(TodayNote, data.State!.TakeStartNote());
    }

    // 1062 AC-6: a version without a section writes no note and is no error; the newest note written is offered, and
    // with none (or no changelog at all) today's note. The last seen version moves on.
    [Theory]
    [InlineData("0.11.0", Text, "Changelog/Changelog 0.10.0")]
    [InlineData("0.11.0", "# Changelog\n\n## 0.11.0\n\n", TodayNote)]
    [InlineData("0.11.0", null, TodayNote)]
    public async Task Changelog_NoSection_NoNoteNoError(string version, string? text, string offered)
    {
        new SettingsStore(data.Root).MarkChangelogSeen(new Version(0, 9, 0));

        ActionResult result = await Start(data, version, text);

        Assert.Equal(ActionKind.Done, result.Kind);
        Assert.False(File.Exists(Page("0.11.0")));
        Assert.Equal(offered != TodayNote, File.Exists(Path.Combine(data.Root, "Changelog.md")));
        Assert.Equal(offered, data.State!.TakeStartNote());
        Assert.Equal(new Version(0, 11, 0), LastSeen());
    }

    // 1062 AC-7: when today's note can't be created the changelog note is still written and offered, the state is
    // refreshed so Main sees it, and the result stays today's failure.
    [Fact]
    public async Task Changelog_TodaysNoteFails_StillWrittenAndOffered()
    {
        data.Changelog = new ShippedChangelog("0.9.0", Text);
        await data.RefreshAsync();
        int builds = data.State!.Builds;
        data.Actions!.BeforeWrite = () => Directory.CreateDirectory(Path.Combine(data.Root, TodayNote + ".md"));

        ActionResult result = await data.Actions.AutoOpenToday();

        Assert.Equal((ActionKind.Failed, DesktopActions.DailyNoteFailedText(TodayNote)), (result.Kind, result.Text));
        Assert.True(File.Exists(Page("0.9.0")));
        Assert.Equal("Changelog/Changelog 0.9.0", data.State.TakeStartNote());
        Assert.True(data.State.Builds > builds);
    }

    // 1062 AC-8: a settings.json that can't be read or changed writes and offers no changelog note.
    [Theory]
    [InlineData("not json")]
    [InlineData("{\"savedSearches\":5}")]
    public async Task Changelog_BrokenSettings_WritesNothing(string settings)
    {
        data.WriteFile(SettingsStore.FileName, settings);

        ActionResult result = await Start(data, "0.9.0");

        Assert.Equal(ActionKind.Done, result.Kind);
        Assert.False(File.Exists(Path.Combine(data.Root, "Changelog.md")));
        Assert.Empty(Pages());
        Assert.Equal(settings, File.ReadAllText(SettingsPath));
        Assert.Equal(TodayNote, data.State!.TakeStartNote());
    }

    // 1062 AC-8: a note that can't be written (a folder in its place) is skipped, the others are written. The last seen
    // version was saved before it.
    [Fact]
    public async Task Changelog_OneNoteFails_OthersWritten()
    {
        new SettingsStore(data.Root).MarkChangelogSeen(new Version(0, 7, 0));
        Directory.CreateDirectory(Page("0.10.0"));

        ActionResult result = await Start(data, "0.10.0");

        Assert.Equal(ActionKind.Done, result.Kind);
        Assert.Equal(["Changelog 0.8.0.md", "Changelog 0.9.0.md"], Pages());
        Assert.Equal("Changelog/Changelog 0.9.0", data.State!.TakeStartNote());
        Assert.Equal(new Version(0, 10, 0), LastSeen());
    }

    // 1062 AC-8: a sensitive top-level Changelog gets no notes; today's note is offered and no key is used.
    [Fact]
    public async Task Changelog_SensitiveFolderNote_WritesNothing()
    {
        data.WriteFile("Changelog.ctxs", "{\"v\":1,\"text\":\"c2VhbGVk\"}");

        await Start(data, "0.9.0");

        Assert.Empty(Pages());
        Assert.False(File.Exists(Path.Combine(data.Root, "Changelog.md")));
        Assert.Equal(0, data.Keys.Agrees);
        Assert.Equal(TodayNote, data.State!.TakeStartNote());
    }
}
