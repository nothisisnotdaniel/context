using Bunit;
using Microsoft.AspNetCore.Components;

namespace Context.Tests;

// Job 1182 AC-5, AC-6, AC-7: the page's side of the habits widget, with the editor mocked through bunit's JS interop
// (EditorJs): which editors get setHabits, for which day, and where a tick goes.
public sealed class HabitWidgetTests : IDisposable
{
    // Opening a note and every habit read run behind Task.Run; every wait passes this bounded timeout.
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private static readonly DateOnly Opened = new(2026, 12, 30);

    private const string Habits =
        "{\"habits\":[{\"id\":\"h1\",\"name\":\"Walk\",\"removed\":false},{\"id\":\"h2\",\"name\":\"Read\",\"removed\":false}],"
        + "\"ticks\":{\"2026-10-29\":[\"h2\"],\"2026-12-30\":[\"h1\"]}}";

    private readonly DesktopFixture data = new();

    public void Dispose() => data.Dispose();

    private string HabitsPath => Path.Combine(data.Root, HabitStore.FileName);

    // The JSON of every setHabits sent to the editor element of the latest mount, oldest first.
    private static string[] SentToLatest(EditorJs js)
    {
        ElementReference host = (ElementReference)js.Calls("ContextEditor.mount")[^1].Arguments[0]!;
        return js.Calls("ContextEditor.setHabits")
            .Where(c => ((ElementReference)c.Arguments[0]!).Id == host.Id)
            .Select(c => (string)c.Arguments[1]!)
            .ToArray();
    }

    private static string WidgetFor(string root, DateOnly day)
    {
        HabitFile file = new HabitStore(root).Read();
        return new HabitsView(file.Active, file.Ticks, unreadable: false).WidgetJson(day);
    }

    private static async Task OpenFull(IRenderedComponent<Main> cut, EditorJs js, string name)
    {
        int mounts = js.Calls("ContextEditor.mount").Count;
        await NoteOpener.OpenAsync(cut, name);
        cut.WaitForAssertion(() => Assert.Equal(mounts + 1, js.Calls("ContextEditor.mount").Count), Wait);
        cut.WaitForAssertion(() => Assert.True(cut.FindComponent<NoteEditor>().Instance.IsReady), Wait);

        // The links panel loads behind Task.Run on its own schedule; wait until it is in before reading the page.
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Find(".links-panel").TextContent, StringComparison.Ordinal), Wait);
    }

    // AC-6, AC-5: opening 2026-12-30 sends that day's ticks; a tick goes to habits.json for that day only, the note's
    // bytes and the editor's text stay, the status bar stays quiet, and the widget is drawn again from the file.
    [Fact]
    public async Task DailyNote_SendsItsDay_TickKeepsNote()
    {
        data.WriteFile(HabitStore.FileName, Habits);
        data.WriteNote("2026-12-30", "# Wednesday\n\n{{habits}}\n");
        string notePath = Path.Combine(data.Root, "2026-12-30.md");
        byte[] note = File.ReadAllBytes(notePath);
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await OpenFull(cut, js, "2026-12-30");

        string first = WidgetFor(data.Root, Opened);
        Assert.Contains("\"id\":\"h1\",\"name\":\"Walk\",\"ticked\":true", first, StringComparison.Ordinal);
        Assert.Contains("\"id\":\"h2\",\"name\":\"Read\",\"ticked\":false", first, StringComparison.Ordinal);
        cut.WaitForAssertion(() => Assert.Equal(first, SentToLatest(js)[^1]), Wait);
        int mounts = js.Calls("ContextEditor.mount").Count;

        await cut.InvokeAsync(() => js.Page().OnHabitToggled("h2", true));

        HabitFile file = new HabitStore(data.Root).Read();
        Assert.Equal(["h1", "h2"], file.Ticks[Opened]);
        Assert.Equal(["h2"], file.Ticks[DesktopFixture.Today]);
        cut.WaitForAssertion(() => Assert.Equal(WidgetFor(data.Root, Opened), SentToLatest(js)[^1]), Wait);
        Assert.Equal(note, File.ReadAllBytes(notePath));
        Assert.Equal(mounts, js.Calls("ContextEditor.mount").Count);
        Assert.False(js.Dirty);
        Assert.Equal(string.Empty, data.StatusBar.Text);

        await cut.InvokeAsync(() => js.Page().OnHabitToggled("h1", false));

        Assert.Equal(["h2"], new HabitStore(data.Root).Read().Ticks[Opened]);
        Assert.Equal(["h2"], new HabitStore(data.Root).Read().Ticks[DesktopFixture.Today]);
        Assert.Equal(note, File.ReadAllBytes(notePath));
    }

    // AC-6: a note that isn't a daily note, or whose name only looks like one, gets no setHabits and takes no tick.
    [Theory]
    [InlineData("Plan")]
    [InlineData("2026-12-3")]
    public async Task OtherNote_NoSetHabits(string name)
    {
        data.WriteFile(HabitStore.FileName, Habits);
        data.WriteNote(name, "# Other\n\n{{habits}}\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await OpenFull(cut, js, name);

        Assert.Empty(SentToLatest(js));
        byte[] bytes = File.ReadAllBytes(HabitsPath);
        await cut.InvokeAsync(() => js.Page().OnHabitToggled("h1", true));
        Assert.Equal(bytes, File.ReadAllBytes(HabitsPath));
        Assert.Empty(SentToLatest(js));
    }

    // A checkbox id that isn't a habit id is ignored before it reaches the page.
    [Fact]
    public async Task BadId_Ignored()
    {
        data.WriteFile(HabitStore.FileName, Habits);
        data.WriteNote("2026-12-30", "# Wednesday\n\n{{habits}}\n");
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await OpenFull(cut, js, "2026-12-30");
        cut.WaitForAssertion(() => Assert.NotEmpty(SentToLatest(js)), Wait);
        byte[] bytes = File.ReadAllBytes(HabitsPath);

        await cut.InvokeAsync(() => js.Page().OnHabitToggled("h01", true));
        await cut.InvokeAsync(() => js.Page().OnHabitToggled("../x", true));

        Assert.Equal(bytes, File.ReadAllBytes(HabitsPath));
    }

    // AC-4: an unreadable habits.json sends the problem to the widget, and a tick leaves the file as it is.
    [Fact]
    public async Task Unreadable_SendsProblem_FileUnchanged()
    {
        data.WriteFile(HabitStore.FileName, "{\"habits\":");
        data.WriteNote("2026-12-30", "# Wednesday\n\n{{habits}}\n");
        byte[] bytes = File.ReadAllBytes(HabitsPath);
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();

        await OpenFull(cut, js, "2026-12-30");

        string problem = HabitsView.UnreadableFile.WidgetJson(Opened);
        cut.WaitForAssertion(() => Assert.Equal(problem, SentToLatest(js)[^1]), Wait);
        await cut.InvokeAsync(() => js.Page().OnHabitToggled("h1", true));
        Assert.Equal(DesktopActions.HabitUnreadableText, data.StatusBar.Text);
        Assert.Equal("red", data.StatusBar.Css);
        Assert.Equal(bytes, File.ReadAllBytes(HabitsPath));
    }

    // AC-7: a sealed daily note that can't be unlocked is never mounted and never gets setHabits.
    [Fact]
    public async Task SealedDailyNote_NotUnlocked_NoSetHabits()
    {
        data.Keys = FakeKeyStore.Ready();
        data.WriteFile(HabitStore.FileName, Habits);
        data.WriteSensitive("2026-12-30", "# secret day\n\n{{habits}}\n");
        data.Keys.AgreeThrows = true;
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        int mounts = js.Calls("ContextEditor.mount").Count;
        int sent = js.Calls("ContextEditor.setHabits").Count;

        await NoteOpener.OpenAsync(cut, "2026-12-30");

        cut.WaitForAssertion(() => Assert.Equal("Can't unlock 2026-12-30.", cut.Find(".unreadable").TextContent), Wait);
        Assert.Equal(mounts, js.Calls("ContextEditor.mount").Count);
        Assert.Equal(sent, js.Calls("ContextEditor.setHabits").Count);
    }

    // AC-7: once the session locks, the sealed daily note's editor sends no more habits and takes no tick.
    [Fact]
    public async Task SealedDailyNote_Locked_NoMoreSetHabits()
    {
        data.Keys = FakeKeyStore.Ready();
        data.WriteFile(HabitStore.FileName, Habits);
        data.WriteSensitive("2026-12-30", "# secret day\n\n{{habits}}\n");
        EditorJs js = new EditorJs(data.Bunit);
        await data.RefreshAsync();
        IRenderedComponent<NoteEditor> cut = data.Bunit.Render<NoteEditor>(p => p
            .Add(e => e.Name, "2026-12-30")
            .Add(e => e.Sensitive, true));
        cut.WaitForAssertion(() => Assert.True(cut.Instance.IsReady), Wait);
        cut.WaitForAssertion(() => Assert.Single(js.Calls("ContextEditor.setHabits")), Wait);
        byte[] bytes = File.ReadAllBytes(HabitsPath);

        data.Session!.Lock();
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".format-bar")), Wait);
        await cut.InvokeAsync(() => js.Page().OnHabitToggled("h2", true));

        Assert.Single(js.Calls("ContextEditor.setHabits"));
        Assert.Equal(bytes, File.ReadAllBytes(HabitsPath));
    }
}
