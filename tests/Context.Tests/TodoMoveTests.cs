namespace Context.Tests;

// 599 AC-1 to AC-8: the move plan in Core: the marked lines, the line edits, meeting names, the next instance against
// a NoteStore and a CalendarStore over .ics files in a temp folder, the carry-over filter and the status texts.
public sealed class TodoMoveTests : IDisposable
{
    private static readonly DateOnly Today = new(2026, 10, 29);

    private readonly string root = Path.Combine(Path.GetTempPath(), "context-todomove-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private void WriteNote(string name, string text)
    {
        string path = Path.Combine([root, .. name.Split('/')]) + ".md";
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private void WriteCalendar(params string[] events)
    {
        string folder = Path.Combine(root, CalendarStore.FolderName);
        Directory.CreateDirectory(folder);
        File.WriteAllText(
            Path.Combine(folder, "m.ics"), "BEGIN:VCALENDAR\r\n" + string.Concat(events) + "END:VCALENDAR\r\n");
    }

    private static string Event(string title, string start, params string[] extra) =>
        "BEGIN:VEVENT\r\nSUMMARY:" + title + "\r\nDTSTART:" + start + "\r\nDTEND:" + start[..9] + "235900\r\n"
        + string.Concat(extra.Select(e => e + "\r\n")) + "END:VEVENT\r\n";

    private MeetingInstance? Next(string part, DateOnly from)
    {
        WriteNote("Meetings", "# Meetings\n");
        NoteStore notes = new NoteStore(root);
        return TodoMove.Next(notes.List(), new CalendarStore(root, IcsParserTests.Zone), _ => [], part, from);
    }

    private static TodoMoveLine Line(string raw)
    {
        TodoMoveLine line = Assert.Single(TodoMove.Find(raw + "\n"));
        return line;
    }

    // AC-1: only open local checkbox lines (LATER or NOW, job 602) outside fences with text before the marker; the moved
    // line is "- LATER text" or "- NOW text". An old "- [ ]" box is no checkbox any more.
    [Fact]
    public void Find_OnlyOpenLocalCheckboxes()
    {
        string text = "# A\r\n- LATER Call  Bob [=>P Q]\r\n- DONE a [=>P]\r\n- GLATER b [=>P]\r\n- [>] c [=>P]\r\n- d [=>P]\r\n"
            + "```\r\n- LATER e [=>P]\r\n```\r\n  * LATER nested [=>@next]\r\n- LATER  [=>P]\r\n- LATER f [=>P] due:2026-12-20\r\n"
            + "- NOW g [=>P]\r\n- [ ] old [=>P]\r\n";

        IReadOnlyList<TodoMoveLine> found = TodoMove.Find(text);

        Assert.Equal(
            [
                (1, "- LATER Call  Bob [=>P Q]", "- LATER Call  Bob", "P Q"),
                (9, "  * LATER nested [=>@next]", "- LATER nested", ""),
                (12, "- NOW g [=>P]", "- NOW g", "P"),
            ],
            found.Select(f => (f.Index, f.Raw, f.Moved, f.Target.Name)));
        Assert.Equal(nameof(TodoMoveLine), found[0].ToString());
    }

    // 685 AC-1, AC-2: Find gives each todo its block, outdented by the todo's indent (a tab that doesn't start with it
    // stays), "\r" dropped, inner blank lines as empty strings, trailing ones left out; a line at the todo's indent or
    // less, or a fence, ends it. Indexes lists the todo's line and its block's, which Without drops.
    [Fact]
    public void Find_Children_BlockRule()
    {
        string text = "# A\r\n  - LATER x [=>P]\r\n    - y\r\n\t- z\r\n\r\n      - w\r\n\r\n  - after\r\n"
            + "- LATER f [=>P]\n  - g\n  ```\n  - fenced\n  ```\n- LATER bare [=>P]\n";

        IReadOnlyList<TodoMoveLine> found = TodoMove.Find(text);

        Assert.Equal(3, found.Count);
        Assert.Equal(["  - y", "\t- z", "", "    - w"], found[0].Children);
        Assert.Equal([1, 2, 3, 4, 5], found[0].Indexes);
        Assert.Equal(["  - g"], found[1].Children);
        Assert.Empty(found[2].Children);
        Assert.Equal([13], found[2].Indexes);
        Assert.Equal(
            "# A\r\n\r\n  - after\r\n  ```\n  - fenced\n  ```\n",
            TodoMove.Without(text, found.SelectMany(f => f.Indexes)));
    }

    // 685 AC-4: a marked todo inside a found todo's block is skipped; one under an unmarked parent is found with its
    // own block.
    [Fact]
    public void Find_NestedMarkers()
    {
        TodoMoveLine parent = Assert.Single(TodoMove.Find("- LATER a [=>P]\n  - LATER b [=>Q]\n"));
        Assert.Equal((0, "P"), (parent.Index, parent.Target.Name));
        Assert.Equal(["  - LATER b [=>Q]"], parent.Children);

        TodoMoveLine nested = Assert.Single(TodoMove.Find("- LATER a\n  - LATER b [=>Q]\n    - c\n  - d\n"));
        Assert.Equal((1, "Q"), (nested.Index, nested.Target.Name));
        Assert.Equal(["  - c"], nested.Children);
    }

    // 685: the block rule and Outdented on their own.
    [Theory]
    [InlineData("- a\n  - b\n\n", 0, 1)]
    [InlineData("- a\n\n  - b\n- c", 0, 2)]
    [InlineData("  - a\n\t- b\n  - c", 0, 1)]
    [InlineData("- a\n  ```\n  - b", 0, 0)]
    [InlineData("- a\n\t```\n", 0, 0)]
    [InlineData("- a", 0, 0)]
    public void BlockLength(string text, int at, int expected) =>
        Assert.Equal(expected, NoteTodoParser.BlockLength(text.Split('\n'), at));

    // 685: BlockLength and job 675's Children share one end rule; with only bullet lines in the block, Children holds
    // exactly the block's non-blank lines.
    [Theory]
    [InlineData("- GLATER a\n  - b\n\n    - c\n- d\n")]
    [InlineData("  - GLATER a\n\t- b\n  - c\n")]
    [InlineData("- GLATER a\n  - b\n  ```\n  - c\n  ```\n")]
    [InlineData("- GLATER a\r\n  - b\r\n\r\n\r\n")]
    [InlineData("- GLATER a\n- b\n")]
    public void BlockLength_MatchesParsedChildren(string text)
    {
        string[] lines = text.Split('\n');
        int block = NoteTodoParser.BlockLength(lines, 0);

        Assert.Equal(
            lines.Skip(1).Take(block).Count(l => l.Trim().Length > 0),
            Assert.Single(NoteTodoParser.Parse(text)).Children.Count);
    }

    [Theory]
    [InlineData("    - y", "  ", "  - y")]
    [InlineData("\t- z", "  ", "\t- z")]
    [InlineData("- y", "", "- y")]
    public void Outdented(string line, string prefix, string expected) =>
        Assert.Equal(expected, NoteTodoParser.Outdented(line, prefix));

    // 685 AC-1: the target gets the moved line, then each child line.
    [Fact]
    public void Appended_AddsTheChildrenAfterTheLine() =>
        Assert.Equal("a\n- LATER x\n  - y\n\n  - z\n", TodoMove.Appended("a", "- LATER x", ["  - y", "", "  - z"]));

    // AC-8: at most 20 per save.
    [Fact]
    public void Find_AtMostTwenty()
    {
        string text = string.Concat(Enumerable.Range(0, 25).Select(i => $"- LATER t{i} [=>P]\n"));
        Assert.Equal(Enumerable.Range(0, 20), TodoMove.Find(text).Select(f => f.Index));
    }

    // AC-2: lines leave with their line end; a target gets a newline first when it lacks one.
    [Theory]
    [InlineData("a\nb\nc\n", new[] { 1 }, "a\nc\n")]
    [InlineData("a\r\nb\r\nc", new[] { 2 }, "a\r\nb\r\n")]
    [InlineData("a\nb\nc\n", new[] { 0, 2 }, "b\n")]
    public void Without_DropsLines(string text, int[] indexes, string expected) =>
        Assert.Equal(expected, TodoMove.Without(text, indexes));

    [Theory]
    [InlineData("", "- LATER x\n")]
    [InlineData("a", "a\n- LATER x\n")]
    [InlineData("a\n", "a\n- LATER x\n")]
    public void Appended_AddsTheLineLast(string text, string expected) =>
        Assert.Equal(expected, TodoMove.Appended(text, "- LATER x"));

    // AC-2: the exact name first, then one ignoring case.
    [Fact]
    public void FindPage_ExactThenIgnoringCase()
    {
        NoteInfo upper = new NoteInfo("Plan", Today.ToDateTime(TimeOnly.MinValue), "/a");
        NoteInfo lower = new NoteInfo("plan", Today.ToDateTime(TimeOnly.MinValue), "/b");
        Assert.Same(lower, TodoMove.FindPage([upper, lower], "plan"));
        Assert.Same(upper, TodoMove.FindPage([upper], "PLAN"));
        Assert.Null(TodoMove.FindPage([upper], "Plans"));
    }

    [Theory]
    [InlineData("Meetings/Standup/2026-12-10", true, "Standup")]
    [InlineData("meetings/Standup/2026-12-10", true, "Standup")]
    [InlineData("Meetings/Standup", false, "")]
    [InlineData("Meetings/Standup/2026-13-10", false, "")]
    [InlineData("Meetings/Standup/notes", false, "")]
    [InlineData("Other/Standup/2026-12-10", false, "")]
    public void TryOccurrence(string name, bool expected, string part)
    {
        Assert.Equal(expected, TodoMove.TryOccurrence(name, out string found, out _));
        Assert.Equal(part, found);
    }

    // AC-7: the meeting part of <name>@next.
    [Theory]
    [InlineData("Standup", "Standup")]
    [InlineData("meetings/Standup", "Standup")]
    [InlineData(" Weekly Sync ", "Weekly Sync")]
    [InlineData("A/B", "")]
    [InlineData("Meetings/", "")]
    public void MeetingPart(string name, string expected) => Assert.Equal(expected, TodoMove.MeetingPart(name));

    // AC-4: the earliest later occurrence note.
    [Fact]
    public void Next_EarliestNoteAfterFrom()
    {
        WriteNote("Meetings/Standup", "# Standup\n");
        WriteNote("Meetings/Standup/2026-10-29", "x\n");
        WriteNote("Meetings/Standup/2026-11-12", "x\n");
        WriteNote("Meetings/Standup/2026-11-05", "x\n");

        MeetingInstance? next = Next("standup", Today.AddDays(1));

        Assert.Equal((new DateOnly(2026, 11, 5), "Meetings/Standup/2026-11-05"), (next!.Date, next.Note!.Name));
        Assert.Null(next.Appointment);
    }

    // AC-4, AC-5: a weekly appointment before the first note wins; on a note's date the note wins.
    [Fact]
    public void Next_WeeklyAppointmentBeforeTheNote()
    {
        WriteCalendar(Event("Standup", "20261029T090000", "RRULE:FREQ=WEEKLY"));
        WriteNote("Meetings/Standup", "# Standup\n");
        WriteNote("Meetings/Standup/2026-11-12", "x\n");

        MeetingInstance? next = Next("Standup", Today.AddDays(1));
        Assert.Equal(new DateOnly(2026, 11, 5), next!.Date);
        Assert.Null(next.Note);
        Assert.Equal("Standup", next.Appointment!.Title);

        WriteNote("Meetings/Standup/2026-11-05", "x\n");
        MeetingInstance? noted = Next("Standup", Today.AddDays(1));
        Assert.Equal("Meetings/Standup/2026-11-05", noted!.Note!.Name);
        Assert.Null(noted.Appointment);
    }

    // AC-6: a one-off meeting, an ended series and an instance beyond 35 days give none.
    [Theory]
    [InlineData("20261029T090000", "")]
    [InlineData("20261029T090000", "RRULE:FREQ=WEEKLY;UNTIL=20261030T000000")]
    [InlineData("20261204T090000", "")]
    public void Next_None(string start, string rule)
    {
        WriteCalendar(rule.Length == 0 ? Event("Standup", start) : Event("Standup", start, rule));
        Assert.Null(Next("Standup", Today.AddDays(1)));
    }

    // AC-4: the last day of the window still counts; the feed's events count too.
    [Fact]
    public void Next_WindowAndFeed()
    {
        WriteCalendar(Event("Standup", "20261202T090000"));
        Assert.Equal(new DateOnly(2026, 12, 2), Next("Standup", Today.AddDays(1))!.Date);

        Appointment feed = new Appointment("Review", null, new DateTime(2026, 11, 3, 9, 0, 0), new DateTime(2026, 11, 3, 10, 0, 0), false);
        MeetingInstance? next = TodoMove.Next(
            [], new CalendarStore(root, IcsParserTests.Zone), day => day == new DateOnly(2026, 11, 3) ? [feed] : [], "review", Today);
        Assert.Same(feed, next!.Appointment);
    }

    // AC-5: the filter keeps a carried line unless it is a moved todo, with or without its marker or list marker.
    [Fact]
    public void CarryFilter_LeavesOutTheMovedTodos()
    {
        Func<string, bool> keep = TodoMove.CarryFilter([Line("- LATER Call Bob [=>@next]")]);

        Assert.False(keep("- LATER Call Bob [=>@next]"));
        Assert.False(keep("- LATER Call Bob"));
        Assert.False(keep("  * LATER Call Bob  "));
        Assert.True(keep("- LATER Call Bobby"));
        Assert.True(keep("- NOW Call Bob"));
        Assert.True(keep("- LATER Other"));
    }

    // AC-5: Ensure leaves the moved todo out of the created note's From last time; the other open todo is carried.
    [Fact]
    public void Ensure_KeepCarried_FiltersTheCarryOver()
    {
        WriteNote("Meetings", "# Meetings\n");
        WriteNote("Meetings/Standup", "# Standup\n");
        WriteNote("Meetings/Standup/2026-10-29", "# 2026-10-29\n\n- LATER Call Bob [=>@next]\n- LATER Other\n");
        NoteStore notes = new NoteStore(root);
        Appointment next = new Appointment("Standup", null, new DateTime(2026, 11, 5, 9, 0, 0), new DateTime(2026, 11, 5, 9, 30, 0), false);

        MeetingNoteResult result = MeetingNote.Ensure(
            notes, next, keepCarried: TodoMove.CarryFilter([Line("- LATER Call Bob [=>@next]")]));

        string text = File.ReadAllText(Path.Combine(root, "Meetings", "Standup", "2026-11-05.md"));
        Assert.Equal("Meetings/Standup/2026-11-05", result.Name);
        Assert.Contains("- LATER Other", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Call Bob", text, StringComparison.Ordinal);
    }

    // 685 AC-6: the filter drops a moved todo's whole carried group, its block too; other todos carry their blocks.
    [Fact]
    public void Ensure_KeepCarried_DropsTheMovedBlock()
    {
        WriteNote("Meetings", "# Meetings\n");
        WriteNote("Meetings/Standup", "# Standup\n");
        WriteNote(
            "Meetings/Standup/2026-10-29",
            "# 2026-10-29\n\n- LATER Call Bob [=>@next]\n  - kid\n- LATER Other\n  - other kid\n");
        NoteStore notes = new NoteStore(root);
        Appointment next = new Appointment("Standup", null, new DateTime(2026, 11, 5, 9, 0, 0), new DateTime(2026, 11, 5, 9, 30, 0), false);

        MeetingNote.Ensure(notes, next, keepCarried: TodoMove.CarryFilter([Line("- LATER Call Bob [=>@next]")]));

        string text = File.ReadAllText(Path.Combine(root, "Meetings", "Standup", "2026-11-05.md"));
        Assert.EndsWith(":\n\n- LATER Other\n  - other kid\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Call Bob", text, StringComparison.Ordinal);
        Assert.DoesNotContain("- kid", text, StringComparison.Ordinal);
    }

    // 685 AC-5: the refusal text.
    [Fact]
    public void TooManyLinesText() =>
        Assert.Equal("Too many lines under this todo. The todo stays.", TodoMove.TooManyLinesText("P"));

    // AC-2, AC-3, AC-8: one move, several, a refusal alone and after moves.
    [Fact]
    public void StatusText()
    {
        TodoMoveLine line = Line("- LATER x [=>P]");
        Assert.Null(TodoMove.StatusText(null, out _));
        Assert.Null(TodoMove.StatusText(new TodoMoveEdits("", [], [], []), out _));

        Assert.Equal("Moved to P.", TodoMove.StatusText(new TodoMoveEdits("", [line], ["P"], []), out bool red));
        Assert.False(red);
        Assert.Equal("Moved 2 todos.", TodoMove.StatusText(new TodoMoveEdits("", [line, line], ["P", "Q"], []), out red));
        Assert.False(red);
        Assert.Equal("No page Q. The todo stays.", TodoMove.StatusText(new TodoMoveEdits("", [], [], [TodoMove.NoPageText("Q")]), out red));
        Assert.True(red);
        Assert.Equal(
            "Moved to P. No next Sync meeting. The todo stays.",
            TodoMove.StatusText(new TodoMoveEdits("", [line], ["P"], [TodoMove.NoNextText("Sync")]), out red));
        Assert.True(red);
        Assert.Equal(nameof(TodoMoveEdits), new TodoMoveEdits("", [], [], []).ToString());
    }

    [Fact]
    public void Texts()
    {
        Assert.Equal("This todo is already in A. The todo stays.", TodoMove.SameNoteText("A"));
        Assert.Equal("Can't move todos into A.", TodoMove.SensitiveText("A"));
        Assert.Equal("Can't write A. The todo stays.", TodoMove.WriteFailedText("A"));
        Assert.Equal("No meeting A. The todo stays.", TodoMove.NoMeetingText("A"));
        Assert.Equal("[=>@next] works only in a meeting note. The todo stays.", TodoMove.NotMeetingNoteText);
    }
}
