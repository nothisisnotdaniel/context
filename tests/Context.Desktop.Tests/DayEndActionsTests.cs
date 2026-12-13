namespace Context.Tests;

// 171: DesktopActions.EndDay (the button), against real files and the fixture's fixed local clock. 632 AC-6/AC-7:
// End the day only moves due todos, writes no ## Worked, keeps an existing one, and nothing ends the day by itself.
public sealed class DayEndActionsTests : IDisposable
{
    private readonly DesktopFixture data = new();

    public void Dispose()
    {
        data.Dispose();
    }

    private string SettingsPath => Path.Combine(data.Root, SettingsStore.FileName);

    private string ReadNote(string name) => File.ReadAllText(Path.Combine(data.Root, name + ".md"));

    // AC-5/AC-6/AC-13: the button closes the day, answers with the accent text, refreshes, writes no settings.json.
    // 632 AC-6: no ## Worked section is written.
    [Fact]
    public async Task EndDay_ClosesTheDay_AndRefreshes()
    {
        data.AddTodo("call Anna", DesktopFixture.Today);
        await data.RefreshAsync();
        int builds = data.State!.Builds;

        ActionResult result = await data.Actions!.EndDay(DesktopFixture.Today);

        Assert.Equal(
            (ActionKind.Done, ActionReason.None, "Day closed. Moved 1 todo(s) to 2026-10-30."),
            (result.Kind, result.Reason, result.Text));
        Assert.Equal(DesktopActions.DayClosedText(1, new DateOnly(2026, 10, 30)), result.Text);
        Assert.EndsWith("- ## Moved to tomorrow\n  - call Anna\n", ReadNote("2026-10-29"), StringComparison.Ordinal);
        Assert.DoesNotContain("Worked", ReadNote("2026-10-29"), StringComparison.Ordinal);
        Assert.EndsWith("- ## Moved from 2026-10-29\n  - call Anna\n", ReadNote("2026-10-30"), StringComparison.Ordinal);
        Assert.True(data.State.Builds > builds);
        Assert.False(File.Exists(SettingsPath));
    }

    // 632 AC-6: an existing ## Worked section in a bullet note stays byte for byte; the moved bullet goes at the end.
    [Fact]
    public async Task EndDay_KeepsAnExistingWorkedSection()
    {
        const string Note = "# 2026-10-29\n- ## Worked\n  - Arrived 08:00, left 17:00, worked 8:30\n- ## Notes\n  - keep\n";
        data.WriteNote("2026-10-29", Note);
        data.AddTodo("call Anna", DesktopFixture.Today);
        await data.RefreshAsync();

        ActionResult result = await data.Actions!.EndDay(DesktopFixture.Today);

        Assert.Equal((ActionKind.Done, ActionReason.None), (result.Kind, result.Reason));
        Assert.Equal(Note + "- ## Moved to tomorrow\n  - call Anna\n", ReadNote("2026-10-29"));
    }

    // 632 AC-6: with nothing due, End the day writes nothing and answers Unchanged.
    [Fact]
    public async Task EndDay_NothingDue_WritesNothing()
    {
        data.AddTodo("later", new DateOnly(2026, 11, 5));
        await data.RefreshAsync();
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root);

        ActionResult result = await data.Actions!.EndDay(DesktopFixture.Today);

        Assert.Equal((ActionKind.Done, ActionReason.Unchanged), (result.Kind, result.Reason));
        Assert.Equal(before, FileSnapshot.Take(data.Root));
    }

    // AC-7: a sensitive daily note: Refused with the fixed text, nothing written, no key-store call.
    [Fact]
    public async Task EndDay_Sensitive_RefusedWithoutAKeyCall()
    {
        data.WriteFile("2026-10-29.ctxs", "{\"v\":1,\"text\":\"c2VhbGVk\"}");
        data.AddTodo("call Anna", DesktopFixture.Today);
        await data.RefreshAsync();
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root);

        ActionResult result = await data.Actions!.EndDay(DesktopFixture.Today);

        Assert.Equal(
            (ActionKind.Refused, ActionReason.Locked, DesktopActions.DayEndSensitiveText("2026-10-29")),
            (result.Kind, result.Reason, result.Text));
        Assert.Equal(0, data.Keys.Agrees);
        Assert.Equal(before, FileSnapshot.Take(data.Root));
    }

    // AC-7 and 632 AC-6: an unreadable todos.json: nothing is written, so it is Failed with the red text; the file is
    // kept.
    [Fact]
    public async Task EndDay_TodosUnreadable_WritesNothing()
    {
        data.WriteFile(TodoStore.FileName, "not json");
        await data.RefreshAsync();
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root, ".todos.lock");

        ActionResult result = await data.Actions!.EndDay(DesktopFixture.Today);

        Assert.Equal(
            (ActionKind.Failed, ActionReason.Unreadable, "Can't read todos.json. No todos moved."),
            (result.Kind, result.Reason, result.Text));
        Assert.Equal(DesktopActions.DayEndTodosUnreadableText, result.Text);
        // The todo store's lock file is no data.
        Assert.Equal(before, FileSnapshot.Take(data.Root, ".todos.lock"));
    }
}
