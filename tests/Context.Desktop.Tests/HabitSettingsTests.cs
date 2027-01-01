using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace Context.Tests;

// Job 1182: the Habits section of the Settings page.
public sealed class HabitSettingsTests : IDisposable
{
    // The settings page loads behind Task.Run; every wait passes this bounded timeout.
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private static readonly DateOnly Day = DesktopFixture.Today;

    private readonly DesktopFixture data = new();

    public void Dispose() => data.Dispose();

    private string HabitsPath => Path.Combine(data.Root, HabitStore.FileName);

    private static IRenderedComponent<SettingsPanel> Show(DesktopFixture fixture)
    {
        fixture.CreateState();
        IRenderedComponent<SettingsPanel> cut = fixture.Bunit.Render<SettingsPanel>();
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup, StringComparison.Ordinal), Wait);
        return cut;
    }

    private static string[] Names(IRenderedComponent<SettingsPanel> cut) =>
        cut.FindAll(".habit-row .habit-name").Select(e => e.TextContent).ToArray();

    private static async Task AddAsync(IRenderedComponent<SettingsPanel> cut, string name)
    {
        await StaleClick.InputAsync(cut, "input.habit-name-field", new ChangeEventArgs { Value = name });
        await StaleClick.ClickAsync(cut, "button.habit-add");
    }

    // AC-3: add, rename and remove through the section; the earlier ticks stay under the same id.
    [Fact]
    public async Task AddRenameRemove_TicksStay()
    {
        IRenderedComponent<SettingsPanel> cut = Show(data);
        Assert.Equal(SettingsPanel.HabitsNoneText, cut.Find(".habits-state").TextContent);
        Assert.True(cut.Find(".habits-state").ClassList.Contains("grey"));
        Assert.Equal(SettingsPanel.HabitsHintText, cut.Find(".habits-hint").TextContent);

        await AddAsync(cut, "Walk");
        cut.WaitForAssertion(() => Assert.Equal(["Walk"], Names(cut)), Wait);
        await StaleClick.InputAsync(cut, "input.habit-name-field", new ChangeEventArgs { Value = "Read" });
        await StaleClick.KeyDownAsync(cut, "input.habit-name-field", new KeyboardEventArgs { Key = "Enter" });
        cut.WaitForAssertion(() => Assert.Equal(["Walk", "Read"], Names(cut)), Wait);
        Assert.Equal(DesktopActions.HabitAddedText("Read"), data.StatusBar.Text);
        Assert.Equal("accent", data.StatusBar.Css);
        Assert.Null(cut.Find("input.habit-name-field").GetAttribute("value"));
        Assert.Equal(ActionKind.Done, (await data.Actions!.SetHabitTick(Day, "h1", true)).Kind);
        Assert.Equal(ActionKind.Done, (await data.Actions.SetHabitTick(Day, "h2", true)).Kind);

        await StaleClick.ClickAsync(cut, ".habit-row[data-id=h1] button.habit-rename");
        cut.WaitForAssertion(() => Assert.Equal("Walk", cut.Find("input.habit-rename-field").GetAttribute("value")), Wait);
        await StaleClick.InputAsync(cut, "input.habit-rename-field", new ChangeEventArgs { Value = "Walk outside" });
        await StaleClick.ClickAsync(cut, "button.habit-save");
        cut.WaitForAssertion(() => Assert.Equal(["Walk outside", "Read"], Names(cut)), Wait);
        Assert.Empty(cut.FindAll("input.habit-rename-field"));
        Assert.Equal(DesktopActions.HabitRenamedText("Walk outside"), data.StatusBar.Text);

        await StaleClick.ClickAsync(cut, ".habit-row[data-id=h2] button.habit-remove");
        cut.WaitForAssertion(() => Assert.Contains(SettingsPanel.RemoveHabitQuestion("Read"), cut.Markup, StringComparison.Ordinal), Wait);
        Assert.Equal(["Walk outside", "Read"], Names(cut));
        await StaleClick.ClickAsync(cut, "button.confirm");
        cut.WaitForAssertion(() => Assert.Equal(["Walk outside"], Names(cut)), Wait);
        Assert.Equal(DesktopActions.HabitRemovedText("Read"), data.StatusBar.Text);

        HabitFile file = new HabitStore(data.Root).Read();
        Assert.Equal(["h1", "h2"], file.Ticks[Day]);
        Assert.Contains(file.Habits, h => h.Id == "h1" && h.Name == "Walk outside" && !h.Removed);
        Assert.Contains(file.Habits, h => h.Id == "h2" && h.Name == "Read" && h.Removed);
    }

    // AC-3: Cancel in the remove dialog keeps the habit; Cancel of a rename keeps the name.
    [Fact]
    public async Task CancelRemoveAndRename_KeepsHabit()
    {
        Assert.Equal(HabitChange.Done, new HabitStore(data.Root).AddHabit("Walk", out _));
        IRenderedComponent<SettingsPanel> cut = Show(data);
        byte[] bytes = File.ReadAllBytes(HabitsPath);

        await StaleClick.ClickAsync(cut, "button.habit-remove");
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("button.cancel")), Wait);
        await StaleClick.ClickAsync(cut, "button.cancel");
        cut.WaitForAssertion(() => Assert.DoesNotContain(SettingsPanel.RemoveHabitQuestion("Walk"), cut.Markup, StringComparison.Ordinal), Wait);

        await StaleClick.ClickAsync(cut, "button.habit-rename");
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("input.habit-rename-field")), Wait);
        await StaleClick.InputAsync(cut, "input.habit-rename-field", new ChangeEventArgs { Value = "Run" });
        await StaleClick.ClickAsync(cut, "button.habit-cancel");
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("input.habit-rename-field")), Wait);

        Assert.Equal(["Walk"], Names(cut));
        Assert.Equal(bytes, File.ReadAllBytes(HabitsPath));
    }

    // AC-9 in Settings: a refused name shows its fixed text in red and keeps the typed text; nothing is written.
    [Fact]
    public async Task Refused_RedTextNothingWritten()
    {
        Assert.Equal(HabitChange.Done, new HabitStore(data.Root).AddHabit("Walk", out _));
        IRenderedComponent<SettingsPanel> cut = Show(data);
        byte[] bytes = File.ReadAllBytes(HabitsPath);

        await AddAsync(cut, "walk");

        cut.WaitForAssertion(() => Assert.Equal(DesktopActions.HabitDuplicateText, data.StatusBar.Text), Wait);
        Assert.Equal("red", data.StatusBar.Css);
        Assert.Equal(["Walk"], Names(cut));
        Assert.Equal(bytes, File.ReadAllBytes(HabitsPath));
    }

    // AC-3: two graphs keep separate lists.
    [Fact]
    public async Task TwoGraphs_SeparateLists()
    {
        using DesktopFixture other = new DesktopFixture("Other");
        IRenderedComponent<SettingsPanel> first = Show(data);
        IRenderedComponent<SettingsPanel> second = Show(other);

        await AddAsync(first, "Walk");
        first.WaitForAssertion(() => Assert.Equal(["Walk"], Names(first)), Wait);
        await AddAsync(second, "Stretch");
        second.WaitForAssertion(() => Assert.Equal(["Stretch"], Names(second)), Wait);

        Assert.Equal(["Walk"], new HabitStore(data.Root).Read().Active.Select(h => h.Name).ToArray());
        Assert.Equal(["Stretch"], new HabitStore(other.Root).Read().Active.Select(h => h.Name).ToArray());
        using DesktopFixture restarted = new DesktopFixture(data);
        Assert.Equal(["Walk"], Names(Show(restarted)));
    }

    // AC-4: an unreadable habits.json shows the red line, no list and no name field (no add can be saved), and the
    // file stays as it is.
    [Fact]
    public void Unreadable_RedLineFileUnchanged()
    {
        data.WriteFile(HabitStore.FileName, "[1,2");
        DateTime time = new DateTime(2026, 10, 1, 8, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(HabitsPath, time);
        byte[] bytes = File.ReadAllBytes(HabitsPath);
        IRenderedComponent<SettingsPanel> cut = Show(data);

        IElement line = cut.Find(".habits-state");
        Assert.Equal(SettingsPanel.HabitsUnreadableText, line.TextContent);
        Assert.Equal("Can't read habits.json.", line.TextContent);
        Assert.True(line.ClassList.Contains("red"));
        Assert.Empty(cut.FindAll(".habit-row"));
        Assert.Empty(cut.FindAll(".habit-entry"));
        Assert.Empty(cut.FindAll("button.habit-add"));
        Assert.NotNull(cut.Find(".habits-hint"));

        Assert.Equal(bytes, File.ReadAllBytes(HabitsPath));
        Assert.Equal(time, File.GetLastWriteTimeUtc(HabitsPath));
    }

    // AC-11: a habit name shows through DesktopText.OneLine: markup shows as its characters, never as markup.
    [Fact]
    public void Names_ShowAsOneLineText()
    {
        data.WriteFile(HabitStore.FileName, "{\"habits\":[{\"id\":\"h1\",\"name\":\"<b>x</b>\",\"removed\":false}],\"ticks\":{}}");
        IRenderedComponent<SettingsPanel> cut = Show(data);

        IElement name = cut.Find(".habit-row .habit-name");
        Assert.Equal("<b>x</b>", name.TextContent);
        Assert.Empty(name.Children);
        Assert.Equal(DesktopText.OneLine("<b>x</b>"), name.TextContent);
        Assert.Equal("Remove <b>x</b>", cut.Find("button.habit-remove").GetAttribute("aria-label"));
        Assert.All(cut.FindAll(".habit-row button, .habit-entry button"), b => Assert.Equal("button", b.GetAttribute("type")));
    }
}
