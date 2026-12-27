using Bunit;

namespace Context.Tests;

// 986 AC-3, AC-6: Main's in-app Teams call offer, shown after the reminder tick raised the call's notification. Its
// Open meeting note button opens the meeting note, creating it with MeetingNote.Ensure when there is none; Dismiss
// writes nothing. Every wait is for an element or text, bounded by Wait.
public sealed class CallOfferTests : IDisposable
{
    // Opening a note reads it behind Task.Run; a busy runner can take longer than bUnit's 1 s default.
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private const string Link = "https://teams.microsoft.com/l/meetup-join/19%3ameeting_abc%40thread.v2/0";

    private const string NoteName = "Meetings/Weekly sync/2026-10-29";

    private readonly DesktopFixture data = new();

    public void Dispose() => data.Dispose();

    private string PathOf(string name) => Path.Combine(data.Root, Path.Combine(name.Split('/')) + ".md");

    // A 10:00-10:30 Teams call (link in its LOCATION), notifications on, the clock at its start.
    private void WriteCall()
    {
        data.WriteCalendar("work.ics", DesktopFixture.Calendar(
            DesktopFixture.Event("Weekly sync", "20261029T100000", "20261029T103000", Link)));
        new SettingsStore(data.Root).SaveCallNotify(true);
        data.LocalNow = new DateTime(2026, 10, 29, 10, 0, 0, DateTimeKind.Local);
    }

    private async Task<IRenderedComponent<Main>> RenderWithOffer()
    {
        IRenderedComponent<Main> cut = await data.RenderAsync<Main>();
        await data.Actions!.AutoReminders();
        cut.WaitForAssertion(
            () => Assert.Equal("Teams call started: Weekly sync", cut.Find("div.call-offer .call-offer-text").TextContent),
            Wait);
        Assert.Single(data.Notifier.Shown);
        await data.State!.ReloadsSettled().WaitAsync(Wait);
        return cut;
    }

    // AC-3: with no meeting note, Open meeting note creates Meetings/Weekly sync/2026-10-29 (MeetingNote.Format)
    // and opens it; the offer goes away.
    [Fact]
    public async Task Open_NoNote_CreatesAndOpensIt()
    {
        WriteCall();
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await RenderWithOffer();
        Assert.False(File.Exists(PathOf(NoteName)));

        await StaleClick.ClickAsync(cut, "button.call-offer-open");

        cut.WaitForAssertion(() => Assert.True(cut.FindComponent<NoteEditor>().Instance.IsReady), Wait);
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("div.call-offer")), Wait);
        Assert.Contains("2026-10-29", cut.Find(".note-title").TextContent, StringComparison.Ordinal);
        Assert.StartsWith("# Weekly sync 2026-10-29\n\n#meeting\n", File.ReadAllText(PathOf(NoteName)), StringComparison.Ordinal);
        Assert.NotEmpty(js.Calls("ContextEditor.mount"));
    }

    // AC-3: an existing meeting note is opened as it is: not one byte changes.
    [Fact]
    public async Task Open_ExistingNote_OpensItUnchanged()
    {
        WriteCall();
        data.WriteFile("Meetings.md", "# Meetings\n");
        data.WriteFile(Path.Combine("Meetings", "Weekly sync.md"), "# Weekly sync\n");
        data.WriteFile(Path.Combine("Meetings", "Weekly sync", "2026-10-29.md"), "# mine\n- agenda\n");
        byte[] before = File.ReadAllBytes(PathOf(NoteName));
        EditorJs js = new EditorJs(data.Bunit);
        IRenderedComponent<Main> cut = await RenderWithOffer();

        await StaleClick.ClickAsync(cut, "button.call-offer-open");

        cut.WaitForAssertion(() => Assert.True(cut.FindComponent<NoteEditor>().Instance.IsReady), Wait);
        Assert.Contains("2026-10-29", cut.Find(".note-title").TextContent, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(PathOf(NoteName)));
        Assert.NotEmpty(js.Calls("ContextEditor.mount"));
    }

    // AC-6: Dismiss hides the offer and writes nothing; nothing opened by itself before the click either.
    [Fact]
    public async Task Dismiss_HidesTheOffer_WritesNothing()
    {
        WriteCall();
        IRenderedComponent<Main> cut = await RenderWithOffer();
        Assert.Empty(cut.FindAll(".note-title"));

        await StaleClick.ClickAsync(cut, "button.call-offer-dismiss");

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("div.call-offer")), Wait);
        Assert.False(File.Exists(PathOf(NoteName)));
        Assert.False(File.Exists(PathOf("Meetings")));
    }
}
