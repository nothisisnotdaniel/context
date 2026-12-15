namespace Context.Tests;

// 683 AC-1, AC-2: LastClosed.Build over hand-made done-log entries, with no file and a noteExists lambda.
public sealed class LastClosedTests
{
    private static readonly DateOnly Day = new(2026, 11, 19);

    // The entries in DoneLogView order, as the desktop passes them.
    private static IEnumerable<DoneEntry> Ordered(params DoneEntry[] entries) =>
        DoneLogView.Group(entries).Entries;

    // AC-1: 7 entries give the 5 newest, by date descending then line descending.
    [Fact]
    public void Build_SevenEntries_FiveNewestInViewOrder()
    {
        DoneEntry[] entries =
        [
            new(Day.AddDays(-3), "a", null, 2),
            new(Day.AddDays(-2), "b", null, 3),
            new(Day, "c", null, 4),
            new(Day, "d", null, 5),
            new(Day.AddDays(-1), "e", null, 6),
            new(Day.AddDays(-10), "f", null, 7),
            new(Day.AddDays(-1), "g", null, 8),
        ];

        LastClosedView view = LastClosed.Build(Ordered(entries), [], _ => true);

        Assert.False(view.Unreadable);
        Assert.Equal(LastClosed.MaxCount, view.Tasks.Count);
        Assert.Equal(["d", "c", "g", "e", "b"], view.Tasks.Select(t => t.Text).ToArray());
        Assert.Equal([5, 4, 8, 6, 3], view.Tasks.Select(t => t.Line).ToArray());
        Assert.All(view.Tasks, t => Assert.Equal((DoneLog.NoteName, false), (t.Note, t.FromNote)));
    }

    // AC-1: no entries, no tasks.
    [Fact]
    public void Build_NoEntries_Empty()
    {
        LastClosedView view = LastClosed.Build([], [new ClosedNoteSource("Plan", 3, "- 2026-11-19 x")], _ => true);

        Assert.Empty(view.Tasks);
        Assert.False(view.Unreadable);
    }

    // AC-2: a matching source with an existing note targets that note and line; its due date is part of the match.
    [Fact]
    public void Build_MatchingSource_TargetsNoteAndLine()
    {
        DateOnly due = Day.AddDays(-1);
        ClosedNoteSource source = new("Projects/Plan", 12, DoneLog.Line(Day, "call Bob", due));

        LastClosedView view = LastClosed.Build(
            Ordered(new DoneEntry(Day, "call Bob", due, 4)), [source], name => name == "Projects/Plan");

        ClosedTask task = Assert.Single(view.Tasks);
        Assert.Equal(("call Bob", Day, (DateOnly?)due), (task.Text, task.Date, task.Due));
        Assert.Equal(("Projects/Plan", 12, true), (task.Note, task.Line, task.FromNote));
    }

    // AC-2: no matching source (other text, other day, other due date) targets the done log at the entry's line.
    [Theory]
    [InlineData("call Anna", 0, false)]
    [InlineData("call Bob", -1, false)]
    [InlineData("call Bob", 0, true)]
    public void Build_NoMatchingSource_TargetsDoneLog(string text, int dayOffset, bool withDue)
    {
        ClosedNoteSource source = new("Plan", 3, DoneLog.Line(Day.AddDays(dayOffset), text, withDue ? Day : null));

        LastClosedView view = LastClosed.Build(Ordered(new DoneEntry(Day, "call Bob", null, 7)), [source], _ => true);

        ClosedTask task = Assert.Single(view.Tasks);
        Assert.Equal((DoneLog.NoteName, 7, false), (task.Note, task.Line, task.FromNote));
    }

    // AC-2: a matching source whose note no longer exists targets the done log.
    [Fact]
    public void Build_SourceNoteGone_TargetsDoneLog()
    {
        ClosedNoteSource source = new("Plan", 3, DoneLog.Line(Day, "call Bob", null));
        List<string> asked = [];

        LastClosedView view = LastClosed.Build(
            Ordered(new DoneEntry(Day, "call Bob", null, 7)),
            [source],
            name =>
            {
                asked.Add(name);
                return false;
            });

        ClosedTask task = Assert.Single(view.Tasks);
        Assert.Equal((DoneLog.NoteName, 7, false), (task.Note, task.Line, task.FromNote));
        Assert.Equal(["Plan"], asked);
    }

    // AC-2: two identical log lines and one source: only the newer entry (the higher line) gets it.
    [Fact]
    public void Build_TwoSameLinesOneSource_NewerGetsIt()
    {
        ClosedNoteSource source = new("Plan", 3, DoneLog.Line(Day, "Stretch", null));

        LastClosedView view = LastClosed.Build(
            Ordered(new DoneEntry(Day, "Stretch", null, 2), new DoneEntry(Day, "Stretch", null, 5)),
            [source],
            _ => true);

        Assert.Equal(
            [("Plan", 3, true), (DoneLog.NoteName, 2, false)],
            view.Tasks.Select(t => (t.Note, t.Line, t.FromNote)).ToArray());
    }

    // AC-2: two identical lines and two sources (newest first): the newest entry pairs with the newest source.
    [Fact]
    public void Build_TwoSameLinesTwoSources_NewestPairsWithNewest()
    {
        string line = DoneLog.Line(Day, "Stretch", null);

        LastClosedView view = LastClosed.Build(
            Ordered(new DoneEntry(Day, "Stretch", null, 2), new DoneEntry(Day, "Stretch", null, 5)),
            [new ClosedNoteSource("Newer", 9, line), new ClosedNoteSource("Older", 1, line)],
            _ => true);

        Assert.Equal([("Newer", 9), ("Older", 1)], view.Tasks.Select(t => (t.Note, t.Line)).ToArray());
    }

    // The records never print their raw text.
    [Fact]
    public void Records_ToString_TypeNameOnly()
    {
        Assert.Equal(nameof(ClosedNoteSource), new ClosedNoteSource("secret", 1, "- secret").ToString());
        Assert.Equal(nameof(ClosedTask), new ClosedTask("secret", Day, null, "secret", 1, true).ToString());
        Assert.Equal(nameof(LastClosedView), new LastClosedView([], false).ToString());
    }
}
