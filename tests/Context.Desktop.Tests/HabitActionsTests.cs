using System.Text.Json;

namespace Context.Tests;

// Job 1182: the habit writes through DesktopActions and DesktopState.Habits.
public sealed class HabitActionsTests : IDisposable
{
    private static readonly DateOnly Day = DesktopFixture.Today;

    private readonly DesktopFixture data = new();

    public void Dispose() => data.Dispose();

    private string HabitsPath => Path.Combine(data.Root, HabitStore.FileName);

    private string NotePath => Path.Combine(data.Root, DailyNote.NameFor(Day) + ".md");

    // AC-1: a tick survives a restart; other days and the note's bytes stay as they were.
    [Fact]
    public async Task Tick_SurvivesRestart_OtherDaysAndNoteUnchanged()
    {
        data.WriteNote(DailyNote.NameFor(Day), "# Today\n{{habits}}\n");
        await data.RefreshAsync();
        Assert.Equal(ActionKind.Done, (await data.Actions!.AddHabit("Walk")).Kind);
        Assert.Equal(ActionKind.Done, (await data.Actions.AddHabit("Read")).Kind);
        Assert.Equal(ActionKind.Done, (await data.Actions.SetHabitTick(Day.AddDays(-1), "h2", true)).Kind);
        IReadOnlyList<string> before = new HabitStore(data.Root).Read().Ticks[Day.AddDays(-1)];
        byte[] note = File.ReadAllBytes(NotePath);

        ActionResult ticked = await data.Actions.SetHabitTick(Day, "h1", true);

        Assert.Equal(ActionKind.Done, ticked.Kind);
        Assert.Equal(DesktopActions.HabitTickSavedText, ticked.Text);
        using DesktopFixture restarted = new DesktopFixture(data);
        await restarted.RefreshAsync();
        HabitsView view = await restarted.State!.Habits();
        Assert.False(view.Unreadable);
        Assert.True(view.IsTicked(Day, "h1"));
        Assert.False(view.IsTicked(Day, "h2"));
        Assert.Equal(before, view.Ticks[Day.AddDays(-1)]);
        Assert.Equal(note, File.ReadAllBytes(NotePath));
    }

    // AC-8: a removed habit leaves the view's active list, its ticks stay; a rename keeps the id and its ticks.
    [Fact]
    public async Task RemoveAndRename_ViewAndTicks()
    {
        await data.RefreshAsync();
        await data.Actions!.AddHabit("Walk");
        await data.Actions.AddHabit("Read");
        await data.Actions.SetHabitTick(Day, "h1", true);
        await data.Actions.SetHabitTick(Day, "h2", true);

        ActionResult removed = await data.Actions.RemoveHabit("h1", new Confirmation());
        ActionResult renamed = await data.Actions.RenameHabit("h2", " Read a book ");

        Assert.Equal(DesktopActions.HabitRemovedText("Walk"), removed.Text);
        Assert.Equal(DesktopActions.HabitRenamedText("Read a book"), renamed.Text);
        HabitsView view = await data.State!.Habits();
        Assert.Equal([("h2", "Read a book")], view.Active.Select(h => (h.Id, h.Name)).ToArray());
        Assert.Equal(["h1", "h2"], view.Ticks[Day]);
        Assert.Equal("{\"habits\":[{\"id\":\"h2\",\"name\":\"Read a book\",\"ticked\":true}]}", view.WidgetJson(Day));
        Assert.Equal("{\"habits\":[{\"id\":\"h2\",\"name\":\"Read a book\",\"ticked\":false}]}", view.WidgetJson(Day.AddDays(1)));

        ActionResult again = await data.Actions.AddHabit("walk");
        Assert.Equal(ActionKind.Done, again.Kind);
        Assert.Contains(new HabitStore(data.Root).Read().Active, h => h.Id == "h3" && h.Name == "walk");
        Assert.Equal(ActionReason.Missing, (await data.Actions.SetHabitTick(Day, "h1", false)).Reason);
        Assert.Equal(DesktopActions.HabitMissingText, (await data.Actions.SetHabitTick(Day, "h1", false)).Text);
    }

    // RemoveHabit without a confirmation writes nothing.
    [Fact]
    public async Task Remove_NotConfirmed_WritesNothing()
    {
        await data.RefreshAsync();
        await data.Actions!.AddHabit("Walk");
        byte[] bytes = File.ReadAllBytes(HabitsPath);

        ActionResult result = await data.Actions.RemoveHabit("h1", null);

        Assert.Equal(ActionKind.Refused, result.Kind);
        Assert.Equal(ActionReason.NotConfirmed, result.Reason);
        Assert.Equal(bytes, File.ReadAllBytes(HabitsPath));
    }

    // AC-9: each refusal has its fixed text and writes nothing.
    [Fact]
    public async Task Refusals_FixedTextsWriteNothing()
    {
        await data.RefreshAsync();
        await data.Actions!.AddHabit("Walk");
        byte[] bytes = File.ReadAllBytes(HabitsPath);

        Assert.Equal(DesktopActions.HabitNameInvalidText, (await data.Actions.AddHabit(" ")).Text);
        Assert.Equal(DesktopActions.HabitNameInvalidText, (await data.Actions.AddHabit(new string('x', 61))).Text);
        Assert.Equal(DesktopActions.HabitNameInvalidText, (await data.Actions.RenameHabit("h1", "a\u0007b")).Text);
        Assert.Equal(DesktopActions.HabitDuplicateText, (await data.Actions.AddHabit("WALK")).Text);
        Assert.Equal(DesktopActions.HabitMissingText, (await data.Actions.RenameHabit("h9", "Run")).Text);
        Assert.Equal(ActionReason.Unchanged, (await data.Actions.RenameHabit("h1", "Walk")).Reason);

        Assert.Equal(bytes, File.ReadAllBytes(HabitsPath));
    }

    // AC-9: the 31st active habit is refused with its text.
    [Fact]
    public async Task ThirtyFirst_RefusedWithText()
    {
        await data.RefreshAsync();
        for (int i = 1; i <= HabitStore.MaxActive; i++)
        {
            Assert.Equal(ActionKind.Done, (await data.Actions!.AddHabit("Habit " + i)).Kind);
        }

        ActionResult result = await data.Actions!.AddHabit("One more");

        Assert.Equal(ActionKind.Refused, result.Kind);
        Assert.Equal(DesktopActions.HabitTooManyActiveText, result.Text);
    }

    // AC-9: the 201st habit (removed ones included) is refused with its fixed text and writes nothing.
    [Fact]
    public async Task TwoHundredFirst_RefusedWithText()
    {
        System.Text.StringBuilder json = new System.Text.StringBuilder("{\"habits\":[");
        for (int i = 1; i <= HabitStore.MaxHabits; i++)
        {
            json.Append(i == 1 ? string.Empty : ",").Append("{\"id\":\"h").Append(i).Append("\",\"name\":\"H").Append(i)
                .Append("\",\"removed\":").Append(i > 10 ? "true" : "false").Append('}');
        }

        data.WriteFile(HabitStore.FileName, json.Append("],\"ticks\":{}}").ToString());
        await data.RefreshAsync();
        byte[] bytes = File.ReadAllBytes(HabitsPath);

        ActionResult result = await data.Actions!.AddHabit("One more");

        Assert.Equal(ActionKind.Refused, result.Kind);
        Assert.Equal(DesktopActions.HabitTooManyText, result.Text);
        Assert.Equal(bytes, File.ReadAllBytes(HabitsPath));
    }

    // AC-9: a tick whose write would be over MaxBytes is refused with its fixed text, writes nothing, and the widget
    // JSON sent again after it still holds the stored (unticked) state.
    [Fact]
    public async Task Tick_OverMaxBytes_RefusedWithText()
    {
        System.Text.StringBuilder json = new System.Text.StringBuilder("{\"habits\":[{\"id\":\"h1\",\"name\":\"Walk\",\"removed\":false}],\"ticks\":{");
        DateOnly day = new DateOnly(2000, 1, 1);
        bool first = true;
        while (json.Length < HabitStore.MaxBytes - 40)
        {
            json.Append(first ? string.Empty : ",").Append('"')
                .Append(day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)).Append("\":[\"h1\"]");
            day = day.AddDays(1);
            first = false;
        }

        data.WriteFile(HabitStore.FileName, json.Append("}}").ToString());
        await data.RefreshAsync();

        // The file is just under MaxBytes; a few more days' ticks take it over.
        ActionResult result = await data.Actions!.SetHabitTick(day, "h1", true);
        for (int i = 1; i < 200 && result.Kind == ActionKind.Done; i++)
        {
            result = await data.Actions.SetHabitTick(day.AddDays(i), "h1", true);
        }

        Assert.Equal(ActionKind.Refused, result.Kind);
        Assert.Equal(DesktopActions.HabitTooLargeText, result.Text);
        byte[] bytes = File.ReadAllBytes(HabitsPath);
        DateOnly refused = day.AddDays(300);
        Assert.Equal(DesktopActions.HabitTooLargeText, (await data.Actions.SetHabitTick(refused, "h1", true)).Text);
        Assert.Equal(bytes, File.ReadAllBytes(HabitsPath));
        HabitsView view = await data.State!.Habits();
        Assert.Equal("{\"habits\":[{\"id\":\"h1\",\"name\":\"Walk\",\"ticked\":false}]}", view.WidgetJson(refused));
    }

    // AC-4: an unreadable file fails every action with its text and stays unchanged; the view says it is unreadable.
    [Fact]
    public async Task Unreadable_FailsAndStays()
    {
        data.WriteFile(HabitStore.FileName, "{not json");
        await data.RefreshAsync();
        byte[] bytes = File.ReadAllBytes(HabitsPath);

        ActionResult[] results =
        [
            await data.Actions!.AddHabit("Walk"),
            await data.Actions.RenameHabit("h1", "Run"),
            await data.Actions.RemoveHabit("h1", new Confirmation()),
            await data.Actions.SetHabitTick(Day, "h1", true),
        ];

        Assert.All(results, r => Assert.Equal(DesktopActions.HabitUnreadableText, r.Text));
        Assert.All(results, r => Assert.Equal(ActionReason.Unreadable, r.Reason));
        Assert.Equal(bytes, File.ReadAllBytes(HabitsPath));
        HabitsView view = await data.State!.Habits();
        Assert.True(view.Unreadable);
        using JsonDocument widget = JsonDocument.Parse(view.WidgetJson(Day));
        Assert.Equal("Can't read habits.json.", widget.RootElement.GetProperty("problem").GetString());
        Assert.Single(widget.RootElement.EnumerateObject());
    }
}
