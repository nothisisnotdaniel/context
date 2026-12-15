using System.Text;

namespace Context.Tests;

// 599 AC-2 to AC-9: moving marked todos through DesktopActions.SaveNote, against real files, the fixture's clock
// (Thursday 2026-10-29, 10:05 local) and its calendar folder; no feed link, so no network.
public sealed class TodoMoveActionsTests : IDisposable
{
    private const string Id = "20261029T090000000Z";

    private static readonly byte[] Bom = [0xEF, 0xBB, 0xBF];

    private readonly DesktopFixture data = new();

    public void Dispose() => data.Dispose();

    private string PathOf(string name, string extension = ".md") =>
        Path.Combine([data.Root, .. name.Split('/')]) + extension;

    private void Write(string name, string text) => File.WriteAllText(PathOf(name), text);

    // Writes the note, after its missing parent pages (a subpage is listed only under its parent).
    private void WriteAt(string name, string text)
    {
        string[] segments = name.Split('/');
        for (int i = 1; i < segments.Length; i++)
        {
            string parent = string.Join('/', segments[..i]);
            if (!File.Exists(PathOf(parent)))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(PathOf(parent))!);
                Write(parent, "# " + segments[i - 1] + "\n");
            }
        }

        Directory.CreateDirectory(Path.GetDirectoryName(PathOf(name))!);
        Write(name, text);
    }

    private string Read(string name) => File.ReadAllText(PathOf(name));

    private async Task<EditableNote> Open(string name, string text)
    {
        WriteAt(name, text);
        await data.RefreshAsync();
        EditableNote? opened = await data.State!.ReadForEdit(name);
        Assert.NotNull(opened);
        return opened;
    }

    private async Task<ActionResult> Save(string name, string before, string typed)
    {
        EditableNote opened = await Open(name, before);
        return await data.Actions!.SaveNote(opened, typed);
    }

    private static string? Status(ActionResult result, out bool red) => TodoMove.StatusText(result.TodoMoves, out red);

    // AC-2: the todo goes to the end of the page named ignoring case, which keeps its CRLF and BOM and gets a version;
    // the source loses that line and its child (685, which the target gets after it); accent status.
    [Fact]
    public async Task SaveNote_PageMarker_AppendsToTargetAndRemovesLine()
    {
        WriteAt("Projects", "# Projects\n");
        Directory.CreateDirectory(Path.Combine(data.Root, "Projects"));
        File.WriteAllBytes(PathOf("Projects/Alpha"), [.. Bom, .. Encoding.UTF8.GetBytes("# Alpha\r\n\r\n- old")]);
        string typed = "# A\n\n- LATER Call Bob [=>projects/alpha]\n  - child\n- LATER keep\n";

        ActionResult result = await Save("A", "# A\n", typed);

        Assert.Equal((ActionKind.Done, ActionReason.None), (result.Kind, result.Reason));
        Assert.Equal(
            [.. Bom, .. Encoding.UTF8.GetBytes("# Alpha\r\n\r\n- old\r\n- LATER Call Bob\r\n  - child\r\n")],
            File.ReadAllBytes(PathOf("Projects/Alpha")));
        Assert.Equal(
            [.. Bom, .. Encoding.UTF8.GetBytes("# Alpha\r\n\r\n- old")],
            File.ReadAllBytes(Path.Combine(data.Root, "Projects", ".history", "Alpha", Id + ".md")));
        Assert.Equal("# A\n\n- LATER keep\n", Read("A"));
        Assert.Equal("# A\n\n- LATER keep\n", result.Note!.Text);
        Assert.Equal("# A\n\n- LATER keep\n", result.TodoMoves!.Text);
        TodoMoveLine line = Assert.Single(result.TodoMoves.Moved);
        Assert.Equal((2, "- LATER Call Bob [=>projects/alpha]"), (line.Index, line.Raw));
        Assert.Equal("Moved to Projects/Alpha.", Status(result, out bool red));
        Assert.False(red);
    }

    // AC-3: a missing page and the note itself: nothing is written elsewhere, the source keeps the text as typed.
    [Theory]
    [InlineData("- LATER x [=>Nowhere]", "No page Nowhere. The todo stays.")]
    [InlineData("- LATER x [=>a]", "This todo is already in A. The todo stays.")]
    public async Task SaveNote_Refused_KeepsTheMarker(string todo, string text)
    {
        WriteAt("Other", "other\n");
        string typed = "# A\n\n" + todo + "\n";

        ActionResult result = await Save("A", "# A\n", typed);

        Assert.Equal(typed, Read("A"));
        Assert.Equal("other\n", Read("Other"));
        Assert.Empty(result.TodoMoves!.Moved);
        Assert.Equal(text, Status(result, out bool red));
        Assert.True(red);
    }

    // AC-3, AC-8: a sensitive target is refused; a sensitive source never moves.
    [Fact]
    public async Task SaveNote_Sensitive_NeverMoves()
    {
        data.Keys = FakeKeyStore.Ready();
        data.WriteSensitive("Private", "v\n");
        data.WriteSensitive("Secret", "s\n");
        WriteAt("Target", "t\n");
        string typed = "# A\n\n- LATER x [=>private]\n";

        ActionResult result = await Save("A", "# A\n", typed);

        Assert.Equal(typed, Read("A"));
        Assert.Equal("Can't move todos into Private.", Status(result, out bool red));
        Assert.True(red);

        await data.RefreshAsync();
        EditableNote? secret = await data.State!.ReadSensitive("Secret");
        Assert.NotNull(secret);
        ActionResult sealedSave = await data.Actions!.SaveNote(secret, "s\n- LATER y [=>Target]\n");
        Assert.Equal(ActionKind.Done, sealedSave.Kind);
        Assert.Null(sealedSave.TodoMoves);
        Assert.Equal("t\n", Read("Target"));
    }

    // AC-4: @next in an occurrence note goes to the earliest later occurrence note.
    [Fact]
    public async Task SaveNote_AtNext_GoesToTheNextOccurrenceNote()
    {
        WriteAt("Meetings/Standup/2026-11-05", "# 2026-11-05\n");
        WriteAt("Meetings/Standup/2026-11-12", "# 2026-11-12\n");
        string typed = "# 2026-10-29\n\n- LATER Call Bob [=>@next]\n";

        ActionResult result = await Save("Meetings/Standup/2026-10-29", "# 2026-10-29\n", typed);

        Assert.Equal("# 2026-11-05\n- LATER Call Bob\n", Read("Meetings/Standup/2026-11-05"));
        Assert.Equal("# 2026-11-12\n", Read("Meetings/Standup/2026-11-12"));
        Assert.Equal("# 2026-10-29\n\n", Read("Meetings/Standup/2026-10-29"));
        Assert.Equal("Moved to Meetings/Standup/2026-11-05.", Status(result, out _));
    }

    // AC-5: the next instance is a weekly appointment without a note: the note is created as OpenMeetingNote creates
    // it, its From last time holds the other open todo but not the moved one, and opening that meeting later finds it.
    [Fact]
    public async Task SaveNote_AtNext_CreatesTheNextNoteEarly()
    {
        MeetingCalendar.WriteAll(data);
        string typed = "# 2026-10-29\n\n- LATER Call Bob [=>@next]\n- LATER Other\n";

        ActionResult result = await Save("Meetings/Sync/2026-10-29", "# 2026-10-29\n", typed);

        string created = Read("Meetings/Sync/2026-11-05");
        Assert.EndsWith("\n- LATER Call Bob\n", created, StringComparison.Ordinal);
        Assert.Single(created.Split('\n'), l => l.Contains("Call Bob", StringComparison.Ordinal));
        Assert.Contains("- LATER Other", created, StringComparison.Ordinal);
        Assert.Contains("- Title: Sync", created, StringComparison.Ordinal);
        Assert.Equal("# 2026-10-29\n\n- LATER Other\n", Read("Meetings/Sync/2026-10-29"));
        Assert.Equal("Moved to Meetings/Sync/2026-11-05.", Status(result, out bool red));
        Assert.False(red);

        ActionResult opened = await data.Actions!.OpenMeetingNote(
            MeetingCalendar.At("Sync", MeetingCalendar.SyncToday.AddDays(7), MeetingCalendar.SyncUid));

        Assert.Equal((ActionKind.Done, ActionReason.Unchanged, "Meetings/Sync/2026-11-05"), (opened.Kind, opened.Reason, opened.Text));
        Assert.Equal(created, Read("Meetings/Sync/2026-11-05"));
        Assert.Equal(
            ["2026-10-29.md", "2026-11-05.md"],
            Directory.GetFiles(Path.Combine(data.Root, "Meetings", "Sync")).Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    // AC-6: a one-off meeting, an ended series and no calendar entry have no next instance; @next outside an
    // occurrence note is refused. Nothing is created.
    [Theory]
    [InlineData("once", "Meetings/Once/2026-10-29", "No next Once meeting. The todo stays.")]
    [InlineData("ended", "Meetings/Sync/2026-10-29", "No next Sync meeting. The todo stays.")]
    [InlineData("none", "Meetings/Gone/2026-10-29", "No next Gone meeting. The todo stays.")]
    [InlineData("once", "Plan", TodoMove.NotMeetingNoteText)]
    public async Task SaveNote_AtNext_NoInstance_Refused(string calendar, string source, string text)
    {
        if (calendar == "once")
        {
            data.WriteCalendar("m.ics", DesktopFixture.Calendar(MeetingCalendar.Once()));
        }
        else if (calendar == "ended")
        {
            data.WriteCalendar("m.ics", DesktopFixture.Calendar(
                MeetingCalendar.WithUid(
                    DesktopFixture.Event("Sync", "20261029T110000", "20261029T113000"),
                    MeetingCalendar.SyncUid,
                    "RRULE:FREQ=WEEKLY;UNTIL=20261030T000000")));
        }

        string typed = "# x\n\n- LATER Call Bob [=>@next]\n";

        ActionResult result = await Save(source, "# x\n", typed);

        Assert.Equal(typed, Read(source));
        Assert.Equal(text, Status(result, out bool red));
        Assert.True(red);
        string[] meetings = Directory.Exists(Path.Combine(data.Root, "Meetings"))
            ? Directory.GetFiles(Path.Combine(data.Root, "Meetings"), "2026-*.md", SearchOption.AllDirectories)
            : [];
        Assert.Equal(source.StartsWith("Meetings/", StringComparison.Ordinal) ? 1 : 0, meetings.Length);
        Assert.DoesNotContain("[>]", Read(source), StringComparison.Ordinal);
    }

    // AC-7: a named meeting from a daily note resolves its page ignoring case, also with the Meetings/ prefix; today's
    // appointment counts.
    [Theory]
    [InlineData("sync@next")]
    [InlineData("Meetings/Sync@next")]
    public async Task SaveNote_NamedMeeting_GoesToItsNextInstance(string marker)
    {
        MeetingCalendar.WriteAll(data);
        WriteAt("Meetings", "# Meetings\n");
        WriteAt("Meetings/Sync", "# Sync\n");
        string typed = "# 2026-10-29\n\n- LATER Call Bob [=>" + marker + "]\n";

        ActionResult result = await Save("2026-10-29", "# 2026-10-29\n", typed);

        Assert.EndsWith("\n- LATER Call Bob\n", Read("Meetings/Sync/2026-10-29"), StringComparison.Ordinal);
        Assert.Equal("# 2026-10-29\n\n", Read("2026-10-29"));
        Assert.Equal("Moved to Meetings/Sync/2026-10-29.", Status(result, out _));
    }

    // AC-7: no meeting page and no appointment: refused; no page but an appointment: page and note are created.
    [Fact]
    public async Task SaveNote_NamedMeeting_NoPage()
    {
        MeetingCalendar.WriteAll(data);
        string typed = "# d\n\n- LATER Call Bob [=>Nothing@next]\n- LATER Ask Ann [=>sync@next]\n";

        ActionResult result = await Save("2026-10-29", "# d\n", typed);

        Assert.Equal("Moved to Meetings/Sync/2026-10-29. No meeting Nothing. The todo stays.", Status(result, out bool red));
        Assert.True(red);
        Assert.Equal("# d\n\n- LATER Call Bob [=>Nothing@next]\n", Read("2026-10-29"));
        Assert.Equal("# Sync\n", Read("Meetings/Sync"));
        Assert.EndsWith("\n- LATER Ask Ann\n", Read("Meetings/Sync/2026-10-29"), StringComparison.Ordinal);
        Assert.False(File.Exists(PathOf("Meetings/Nothing")));
    }

    // AC-8: at most 20 moves per save, the rest wait; several moves show their count; an unchanged save moves nothing.
    [Fact]
    public async Task SaveNote_MovesAtMostTwenty_AndNothingWhenUnchanged()
    {
        WriteAt("Target", "t\n");
        string typed = "# A\n\n" + string.Concat(Enumerable.Range(1, 21).Select(i => $"- LATER t{i} [=>Target]\n"));

        ActionResult result = await Save("A", "# A\n", typed);

        Assert.Equal(20, result.TodoMoves!.Moved.Count);
        Assert.Equal("# A\n\n- LATER t21 [=>Target]\n", Read("A"));
        Assert.Equal("t\n" + string.Concat(Enumerable.Range(1, 20).Select(i => $"- LATER t{i}\n")), Read("Target"));
        Assert.Equal("Moved 20 todos.", Status(result, out bool red));
        Assert.False(red);

        string target = Read("Target");
        ActionResult unchanged = await data.Actions!.SaveNote(result.Note!, result.Note!.Text);
        Assert.Equal(ActionReason.Unchanged, unchanged.Reason);
        Assert.Null(unchanged.TodoMoves);
        Assert.Equal(target, Read("Target"));
    }

    // AC-1 through SaveNote: done, global, deferred items, a trailing due: and code keep their text; nothing moves.
    [Fact]
    public async Task SaveNote_OnlyOpenLocalTodosMove()
    {
        WriteAt("Target", "t\n");
        string typed = "# A\n\n- DONE a [=>Target]\n- GLATER b [=>Target]\n- [>] c [=>Target]\n- d [=>Target]\n"
            + "- LATER e [=>Target] due:2026-12-20\n- LATER f `[=>Target]`\n```\n- LATER g [=>Target]\n```\n";

        ActionResult result = await Save("A", "# A\n", typed);

        Assert.Null(result.TodoMoves);
        Assert.Equal(typed, Read("A"));
        Assert.Equal("t\n", Read("Target"));
    }

    // 685 AC-1: the todo's whole block (nested and blank lines too) follows it to the target in order; the source
    // loses the todo and its block.
    [Fact]
    public async Task SaveNote_MovesTheBlock()
    {
        WriteAt("P", "p\n");
        string typed = "# A\n\n- LATER Call Bob [=>P]\n  - b\n    - c\n\n  - d\n- LATER keep\n";

        ActionResult result = await Save("A", "# A\n", typed);

        Assert.Equal("p\n- LATER Call Bob\n  - b\n    - c\n\n  - d\n", Read("P"));
        Assert.Equal("# A\n\n- LATER keep\n", Read("A"));
        Assert.Equal("Moved to P.", Status(result, out bool red));
        Assert.False(red);
    }

    // 685 AC-2: the todo's indent leaves its children (a tab that doesn't start with it stays as written); a line at
    // the todo's indent or a fence ends the block, and what follows stays; a CRLF target with a BOM keeps both.
    [Theory]
    [InlineData("  - after\n")]
    [InlineData("  ```\n  - fenced\n  ```\n")]
    public async Task SaveNote_Block_OutdentedAndEnded(string after)
    {
        WriteAt("P", "p\n");
        File.WriteAllBytes(PathOf("P"), [.. Bom, .. Encoding.UTF8.GetBytes("p\r\n")]);
        string typed = "# A\n\n  - LATER x [=>P]\n    - y\n\t- z\n" + after;

        ActionResult result = await Save("A", "# A\n", typed);

        Assert.Equal([.. Bom, .. Encoding.UTF8.GetBytes("p\r\n- LATER x\r\n  - y\r\n\t- z\r\n")], File.ReadAllBytes(PathOf("P")));
        Assert.Equal("# A\n\n" + after, Read("A"));
        Assert.Equal("Moved to P.", Status(result, out _));
    }

    // 685 AC-3: a todo without a block moves the same bytes as before; a refused move keeps the todo and its block
    // and writes nothing to the target.
    [Fact]
    public async Task SaveNote_NoBlock_SameBytes_RefusedKeepsBlock()
    {
        WriteAt("P", "p\n");
        ActionResult moved = await Save("A", "# A\n", "# A\n\n- LATER x [=>P]\n\n- y\n");

        Assert.Equal("p\n- LATER x\n", Read("P"));
        Assert.Equal("# A\n\n\n- y\n", Read("A"));
        Assert.Single(moved.TodoMoves!.Moved);

        string typed = "# B\n\n- LATER x [=>Nowhere]\n  - kid\n";
        ActionResult refused = await Save("B", "# B\n", typed);

        Assert.Equal(typed, Read("B"));
        Assert.Equal("p\n- LATER x\n", Read("P"));
        Assert.Equal("No page Nowhere. The todo stays.", Status(refused, out bool red));
        Assert.True(red);
    }

    // 685 AC-4: a marked todo inside a moved block travels with it (its marker as written); a marked todo whose
    // parent is not marked moves on its own with its own block.
    [Fact]
    public async Task SaveNote_NestedMarkers()
    {
        WriteAt("P", "p\n");
        WriteAt("Q", "q\n");
        ActionResult both = await Save("A", "# A\n", "# A\n\n- LATER a [=>P]\n  - LATER b [=>Q]\n");

        Assert.Equal("p\n- LATER a\n  - LATER b [=>Q]\n", Read("P"));
        Assert.Equal("q\n", Read("Q"));
        Assert.Equal("# A\n\n", Read("A"));
        Assert.Single(both.TodoMoves!.Moved);

        ActionResult nested = await Save("B", "# B\n", "# B\n\n- LATER a\n  - LATER b [=>Q]\n    - c\n  - d\n");

        Assert.Equal("q\n- LATER b\n  - c\n", Read("Q"));
        Assert.Equal("# B\n\n- LATER a\n  - d\n", Read("B"));
        Assert.Equal("Moved to Q.", Status(nested, out _));
    }

    // 685 AC-5: a block of more than 200 lines is refused in red and nothing is written; the save's other moves run.
    [Fact]
    public async Task SaveNote_BlockOverCap_Refused_OthersMove()
    {
        WriteAt("P", "p\n");
        string big = "- LATER big [=>P]\n" + string.Concat(Enumerable.Range(1, 201).Select(i => $"  - c{i}\n"));
        string typed = "# A\n\n" + big + "- LATER small [=>P]\n  - s\n";

        ActionResult result = await Save("A", "# A\n", typed);

        Assert.Equal("p\n- LATER small\n  - s\n", Read("P"));
        Assert.Equal("# A\n\n" + big, Read("A"));
        Assert.Equal("Moved to P. Too many lines under this todo. The todo stays.", Status(result, out bool red));
        Assert.True(red);

        string exact = "- LATER cap [=>P]\n" + string.Concat(Enumerable.Range(1, 200).Select(i => $"  - e{i}\n"));
        ActionResult capped = await Save("B", "# B\n", "# B\n\n" + exact);
        Assert.Equal("# B\n\n", Read("B"));
        Assert.EndsWith("- LATER cap\n" + exact[(exact.IndexOf('\n') + 1)..], Read("P"), StringComparison.Ordinal);
        Assert.Equal("Moved to P.", Status(capped, out _));
    }

    // 685 AC-6: a todo moved with @next into a meeting note created early comes with its children, and the note's
    // From last time holds neither; other todos carry over with their blocks. Opening that meeting later is Unchanged.
    [Fact]
    public async Task SaveNote_AtNext_CreatesEarly_BlockNotCarried()
    {
        MeetingCalendar.WriteAll(data);
        string typed = "# 2026-10-29\n\n- LATER Call Bob [=>@next]\n  - kid\n    - grandkid\n- LATER Other\n  - other kid\n";

        ActionResult result = await Save("Meetings/Sync/2026-10-29", "# 2026-10-29\n", typed);

        string created = Read("Meetings/Sync/2026-11-05");
        Assert.EndsWith("\n- LATER Call Bob\n  - kid\n    - grandkid\n", created, StringComparison.Ordinal);
        Assert.Single(created.Split('\n'), l => l.Contains("Call Bob", StringComparison.Ordinal));
        Assert.Single(created.Split('\n'), l => l.Contains("grandkid", StringComparison.Ordinal));
        Assert.Single(created.Split('\n'), l => l.EndsWith("- kid", StringComparison.Ordinal));
        Assert.Contains("- LATER Other\n  - other kid\n", created, StringComparison.Ordinal);
        Assert.Equal("# 2026-10-29\n\n- LATER Other\n  - other kid\n", Read("Meetings/Sync/2026-10-29"));
        Assert.Equal("Moved to Meetings/Sync/2026-11-05.", Status(result, out _));

        ActionResult opened = await data.Actions!.OpenMeetingNote(
            MeetingCalendar.At("Sync", MeetingCalendar.SyncToday.AddDays(7), MeetingCalendar.SyncUid));

        Assert.Equal((ActionKind.Done, ActionReason.Unchanged), (opened.Kind, opened.Reason));
        Assert.Equal(created, Read("Meetings/Sync/2026-11-05"));
    }

    // AC-9: the picker's targets: @next in an occurrence, then <part>@next per meeting page, then other notes
    // containing the query; the source, occurrence notes and sensitive notes are left out, at most 20.
    [Fact]
    public async Task MoveTargets_OrdersAndFilters()
    {
        data.Keys = FakeKeyStore.Ready();
        data.WriteSensitive("Private", "v\n");
        WriteAt("Meetings", "# Meetings\n");
        WriteAt("Meetings/Sync", "# Sync\n");
        WriteAt("Meetings/Sync/2026-10-29", "x\n");
        WriteAt("Meetings/Sync/2026-11-05", "x\n");
        WriteAt("Plan", "p\n");
        for (int i = 0; i < 25; i++)
        {
            WriteAt($"Note {i:D2}", "n\n");
        }

        await data.RefreshAsync();

        IReadOnlyList<string> all = await data.State!.MoveTargets("Meetings/Sync/2026-10-29", "");
        Assert.Equal(20, all.Count);
        Assert.Equal(["@next", "Sync@next"], all.Take(2));
        Assert.DoesNotContain("Private", all);
        Assert.DoesNotContain(all, n => n.StartsWith("Meetings/Sync/", StringComparison.Ordinal));

        Assert.Equal(["Sync@next", "Meetings/Sync"], await data.State.MoveTargets("Plan", "SYNC"));
        Assert.Equal(["Note 01"], await data.State.MoveTargets("Plan", " note 01 "));
        Assert.Empty(await data.State.MoveTargets("Plan", "plan"));
    }
}
