namespace Context.Tests;

// Job 1061: MeetingSeriesTodos.Select over in-memory todo lists.
public sealed class MeetingSeriesTodosTests
{
    private const string SeriesUid = "sync-1";

    private static readonly DateTime Page = new(2026, 11, 19, 11, 0, 0);

    private static readonly DateTime Created = new(2026, 10, 2, 9, 0, 0, DateTimeKind.Utc);

    private static Appointment At(DateTime start, string? uid = SeriesUid, string title = "Sync") =>
        new(title, null, start, start.AddMinutes(30), false, uid: uid);

    private static TodoItem Todo(string text, Appointment? tiedTo, bool done = false, Guid? id = null) =>
        new(
            id ?? Guid.NewGuid(), text, DateOnly.FromDateTime(Page), Created, done ? Created.AddDays(1) : null,
            meeting: tiedTo is null ? null : MeetingLink.For(tiedTo));

    private static string[] Texts(IReadOnlyList<TodoItem> todos) => todos.Select(t => t.Text).ToArray();

    // AC-1, AC-5: only todos of another occurrence with the page's Uid; not this occurrence's, not an untied one, not
    // another Uid's with the same title, and a Uid that differs only in case is another one. A new title still counts.
    [Fact]
    public void Select_OnlyOtherOccurrencesWithTheUid()
    {
        TodoItem[] open =
        [
            Todo("Here", At(Page)),
            Todo("Before", At(Page.AddDays(-7))),
            Todo("After", At(Page.AddDays(7), title: "Renamed")),
            Todo("Same title", At(Page.AddDays(-7), "other-1")),
            Todo("Other case", At(Page.AddDays(-7), "SYNC-1")),
            Todo("Untied", null),
        ];
        TodoItem[] done = [Todo("Done here", At(Page), true), Todo("Done before", At(Page.AddDays(-14)), true), Todo("Done untied", null, true)];

        MeetingSeriesTodosView view = MeetingSeriesTodos.Select(open, done, [At(Page)]);

        Assert.Equal(["Before", "After"], Texts(view.Open));
        Assert.Equal(["Done before"], Texts(view.Done));
    }

    // AC-1: the open todos by their occurrence, earliest first, ties in the given order; the done ones as given.
    [Fact]
    public void Select_OpenByOccurrence_DoneAsGiven()
    {
        TodoItem[] open =
        [
            Todo("Later", At(Page.AddDays(7))),
            Todo("Tie one", At(Page.AddDays(-7))),
            Todo("Tie two", At(Page.AddDays(-7))),
            Todo("First", At(Page.AddDays(-21))),
        ];
        TodoItem[] done = [Todo("New", At(Page.AddDays(-21)), true), Todo("Old", At(Page.AddDays(-7)), true)];

        MeetingSeriesTodosView view = MeetingSeriesTodos.Select(open, done, [At(Page)]);

        Assert.Equal(["First", "Tie one", "Tie two", "Later"], Texts(view.Open));
        Assert.Equal(["New", "Old"], Texts(view.Done));
    }

    // AC-5: a done todo whose id is still open shows once, as the open one.
    [Fact]
    public void Select_IdOpenAndDone_OnlyTheOpenOne()
    {
        Guid id = Guid.NewGuid();
        Appointment before = At(Page.AddDays(-7));

        MeetingSeriesTodosView view = MeetingSeriesTodos.Select(
            [Todo("Open copy", before, id: id)], [Todo("Done copy", before, true, id), Todo("Done", before, true)], [At(Page)]);

        Assert.Equal(["Open copy"], Texts(view.Open));
        Assert.Equal(["Done"], Texts(view.Done));
    }

    // AC-5: every Uid of the page's appointments counts, and a todo of any of them is left out.
    [Fact]
    public void Select_SeveralAppointments_AllUids()
    {
        Appointment second = At(Page.AddHours(3), "sync-2");
        TodoItem[] open =
        [
            Todo("One", At(Page.AddDays(-7))),
            Todo("Two", At(Page.AddDays(-6), "sync-2")),
            Todo("Second here", second),
        ];

        MeetingSeriesTodosView view = MeetingSeriesTodos.Select(open, [], [At(Page), At(Page, null), second]);

        Assert.Equal(["One", "Two"], Texts(view.Open));
    }

    // AC-9: appointments without a Uid have no series.
    [Fact]
    public void Select_NoUid_Nothing()
    {
        TodoItem before = Todo("Before", At(Page.AddDays(-7)));

        MeetingSeriesTodosView view = MeetingSeriesTodos.Select([before], [before], [At(Page, null)]);

        Assert.Empty(view.Open);
        Assert.Empty(view.Done);
    }

    [Fact]
    public void View_ToString_OnlyTheTypeName() =>
        Assert.Equal(
            "MeetingSeriesTodosView",
            MeetingSeriesTodos.Select([Todo("Secret", At(Page.AddDays(-7)))], [], [At(Page)]).ToString());
}
