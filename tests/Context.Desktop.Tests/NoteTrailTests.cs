namespace Context.Tests;

// Job 582: the trail of notes opened in this session, without any UI.
public sealed class NoteTrailTests
{
    private static readonly HashSet<string> All = new HashSet<string>(StringComparer.Ordinal) { "A", "B", "B2", "C", "D" };

    private static bool Exists(string name) => All.Contains(name);

    private static NoteTrail Trail(params string[] names)
    {
        NoteTrail trail = new NoteTrail();
        foreach (string name in names)
        {
            trail.Visit(name);
        }

        return trail;
    }

    private static string? Back(NoteTrail trail, Func<string, bool> exists)
    {
        NoteTrail.Target? target = trail.BackTarget(exists);
        if (target is null)
        {
            return null;
        }

        Assert.True(trail.MoveTo(target));
        return target.Name;
    }

    private static string? Forward(NoteTrail trail, Func<string, bool> exists)
    {
        NoteTrail.Target? target = trail.ForwardTarget(exists);
        if (target is null)
        {
            return null;
        }

        Assert.True(trail.MoveTo(target));
        return target.Name;
    }

    [Fact]
    public void Empty_NoTargets()
    {
        NoteTrail trail = new NoteTrail();

        Assert.Null(trail.BackTarget(Exists));
        Assert.Null(trail.ForwardTarget(Exists));
        Assert.Equal(-1, trail.Position);
    }

    // AC-1, AC-2 (without the UI): one entry has no targets; A, B: Back gives A, then Forward gives B.
    [Fact]
    public void BackThenForward_StepsBetweenEntries()
    {
        NoteTrail trail = Trail("A");
        Assert.Null(trail.BackTarget(Exists));
        trail.Visit("B");

        Assert.Equal("A", Back(trail, Exists));
        Assert.Null(trail.BackTarget(Exists));
        Assert.Equal("B", Forward(trail, Exists));
        Assert.Null(trail.ForwardTarget(Exists));
    }

    // AC-3: a visit after going back drops every later entry.
    [Fact]
    public void VisitAfterBack_DropsLaterEntries()
    {
        NoteTrail trail = Trail("A", "B");
        Assert.Equal("A", Back(trail, Exists));

        trail.Visit("C");

        Assert.Equal(["A", "C"], trail.Entries);
        Assert.Null(trail.ForwardTarget(Exists));
        Assert.Equal("A", Back(trail, Exists));
    }

    // AC-4: the note that is already current adds no entry.
    [Fact]
    public void VisitCurrent_AddsNothing()
    {
        NoteTrail trail = Trail("A", "A", "B");

        Assert.Equal(["A", "B"], trail.Entries);
        Assert.Equal("A", Back(trail, Exists));
        Assert.Null(trail.BackTarget(Exists));
    }

    // AC-6: entries that no longer exist are skipped; with none earlier, there is no Back target.
    [Fact]
    public void MissingEntries_AreSkipped()
    {
        NoteTrail trail = Trail("A", "B", "C");
        HashSet<string> left = new HashSet<string>(StringComparer.Ordinal) { "A", "C" };

        Assert.Equal("A", trail.BackTarget(left.Contains)!.Name);

        left.Remove("A");
        Assert.Null(trail.BackTarget(left.Contains));
        Assert.Equal(2, trail.Position);
    }

    // AC-6: forward skips missing entries too, and an entry equal to the current note is no target.
    [Fact]
    public void Forward_SkipsMissingAndCurrent()
    {
        NoteTrail trail = Trail("A", "B", "A", "C");
        Assert.Equal("A", Back(trail, Exists));
        Assert.Equal("B", Back(trail, Exists));
        Assert.Equal("A", Back(trail, Exists));
        Assert.Equal(0, trail.Position);

        HashSet<string> left = new HashSet<string>(StringComparer.Ordinal) { "A", "C" };
        NoteTrail.Target forward = trail.ForwardTarget(left.Contains)!;
        Assert.Equal("C", forward.Name);
        Assert.Equal(3, forward.Index);
    }

    // BackTarget and ForwardTarget change nothing.
    [Fact]
    public void Targets_ChangeNothing()
    {
        NoteTrail trail = Trail("A", "B", "C");

        _ = trail.BackTarget(Exists);
        _ = trail.ForwardTarget(Exists);

        Assert.Equal(2, trail.Position);
        Assert.Equal(["A", "B", "C"], trail.Entries);
    }

    // MoveTo refuses a target the trail no longer holds.
    [Fact]
    public void MoveTo_StaleTarget_DoesNothing()
    {
        NoteTrail trail = Trail("A", "B");
        NoteTrail.Target target = trail.BackTarget(Exists)!;
        trail.Renamed("A", "D");

        Assert.False(trail.MoveTo(target));
        Assert.False(trail.MoveTo(new NoteTrail.Target(7, "A")));
        Assert.Equal(1, trail.Position);
    }

    // AC-7: a rename gives every entry of the note the new name, and its subpages the new prefix.
    [Fact]
    public void Renamed_RenamesEntriesAndSubpages()
    {
        NoteTrail trail = Trail("A", "B", "B/Child", "Bx", "B");
        trail.Renamed("B", "B2");
        trail.Visit("C");

        Assert.Equal(["A", "B2", "B2/Child", "Bx", "B2", "C"], trail.Entries);
        Assert.Equal("B2", Back(trail, Exists));
    }

    // AC-10: at most 100 entries; after 101 visits, 99 steps back reach visit 2 and Back then has no target.
    [Fact]
    public void Cap_KeepsTheLatestHundred()
    {
        NoteTrail trail = new NoteTrail();
        for (int i = 1; i <= 101; i++)
        {
            trail.Visit("N" + i);
        }

        Assert.Equal(NoteTrail.MaxEntries, trail.Entries.Count);
        Assert.Equal(100, NoteTrail.MaxEntries);
        string? shown = null;
        for (int i = 0; i < 99; i++)
        {
            shown = Back(trail, _ => true);
        }

        Assert.Equal("N2", shown);
        Assert.Null(trail.BackTarget(_ => true));
    }

    [Fact]
    public void Target_ToString_IsTypeName()
    {
        Assert.Equal("Target", new NoteTrail.Target(0, "secret").ToString());
    }

    private static PaneShown Shown(Page page, string? note = null) => new PaneShown { Page = page, Note = note };

    // Job 1150: notes and pages are stops in the order they were shown; one shown again adds none, and a new one drops
    // every later one.
    [Fact]
    public void PagesAndNotes_InOrder_NewOneDropsLater()
    {
        NoteTrail trail = Trail("A");
        trail.Visit(Shown(Page.Todos, "A"));
        trail.Visit(Shown(Page.Todos, "A"));
        trail.Visit("B");
        Assert.Equal(["A", "Todos", "B"], trail.Entries);

        Assert.Equal("Todos", Back(trail, _ => true));
        Assert.Equal("A", Back(trail, _ => true));
        Assert.Equal("Todos", Forward(trail, _ => true));
        trail.Visit(Shown(Page.People, "A"));

        Assert.Equal(["A", "Todos", "People"], trail.Entries);
        Assert.Null(trail.ForwardTarget(_ => true));
    }

    // Job 1150: another text or tag in a page that exists once updates its entry; another board, question, tag panel or
    // appointment is a new one.
    [Fact]
    public void Subject_UpdatesOrAdds()
    {
        NoteTrail trail = new NoteTrail();
        trail.Visit(new PaneShown { Page = Page.Search, Search = "one" });
        trail.Visit(new PaneShown { Page = Page.Search, Search = "two" });
        Assert.Equal("two", Assert.Single(trail.Stops).Shown.Search);
        trail.Visit(new PaneShown { Page = Page.Decisions, Decisions = "work" });
        trail.Visit(new PaneShown { Page = Page.Decisions, Decisions = "home" });
        Assert.Equal(2, trail.Stops.Count);

        trail.Visit(new PaneShown { Page = Page.Board, Board = "work" });
        trail.Visit(new PaneShown { Page = Page.Board, Board = "home" });
        trail.Visit(new PaneShown { Page = Page.Decide, Question = "8" });
        trail.Visit(new PaneShown { Page = Page.Decide, Question = "9" });
        trail.Visit(new PaneShown { Note = "A", Tag = "work" });
        trail.Visit(new PaneShown { Note = "A", Tag = "home" });
        trail.Visit(new PaneShown { Page = Page.Appointment, Appointment = ("Sync", new DateOnly(2026, 10, 29)) });
        trail.Visit(new PaneShown { Page = Page.Appointment, Appointment = ("Sync", new DateOnly(2026, 10, 30)) });
        Assert.Equal(10, trail.Stops.Count);
    }

    // Job 1150: what comes up from under a closed page is the entry before, else the one after, else a new one.
    [Fact]
    public void Settle_BeforeThenAfterThenNew()
    {
        NoteTrail trail = Trail("A");
        trail.Visit(Shown(Page.Todos, "A"));
        trail.Settle(PaneShown.Plain("A"));
        Assert.Equal(0, trail.Position);
        Assert.Equal(2, trail.Stops.Count);

        Assert.Equal("Todos", Forward(trail, _ => true));
        trail.Visit("B");
        Assert.Equal("Todos", Back(trail, _ => true));
        trail.Settle(PaneShown.Plain("B"));
        Assert.Equal(2, trail.Position);

        trail.Visit(Shown(Page.Todos, "B"));
        trail.Settle(PaneShown.Plain("C"));
        Assert.Equal(["A", "Todos", "B", "Todos", "C"], trail.Entries);
    }

    // Job 1150: a rename reaches a page's note as well, so a panel or page comes back over the renamed one, and a
    // note that is gone is skipped where a page is not.
    [Fact]
    public void Renamed_NoteUnderAPage_DeletedNoteSkipped()
    {
        NoteTrail trail = Trail("A");
        trail.Visit(new PaneShown { Note = "A", Tag = "work" });
        trail.Visit("B");
        trail.Renamed("A", "Z");

        Assert.Equal(["Z", "Z", "B"], trail.Stops.Select(e => e.Shown.Note));
        Assert.Equal("Tag", Back(trail, _ => false));
        Assert.Null(trail.BackTarget(_ => false));
    }

    // Job 1150: the oldest page goes with what it kept, and nothing a trail holds prints more than its type.
    [Fact]
    public void Cap_DropsThePageWithItsState_ToStringIsTypeName()
    {
        NoteTrail trail = new NoteTrail();
        NoteTrail.Entry first = trail.Visit(new PaneShown { Page = Page.Search, Search = "secret" });
        first.Slot.State = new GlossaryState("secret");
        for (int i = 0; i < NoteTrail.MaxEntries; i++)
        {
            trail.Visit("N" + i);
        }

        Assert.Equal(NoteTrail.MaxEntries, trail.Stops.Count);
        Assert.DoesNotContain(first, trail.Stops);
        Assert.Equal(
            ["Entry", "PaneShown", "PageSlot", "GlossaryState"],
            new object[] { first, first.Shown, first.Slot, first.Slot.State }.Select(o => o.ToString()));
    }

    // Job 1150: a kept text is no longer than its field allows, and no cut goes through a surrogate pair.
    [Fact]
    public void KeptText_IsClippedToItsField()
    {
        string wide = new string('x', PageState.MaxDraftLength - 1) + "\U0001F600";
        QuestionState question = new QuestionState("0", wide, true, wide, wide, wide, wide, null);
        Assert.Equal(new string('x', PageState.MaxDraftLength - 1), question.Reason);
        Assert.Equal(question.Reason, question.Cons);
        Assert.Equal(GlossaryView.MaxFilterLength, new GlossaryState(wide).Typed.Length);
        Assert.Equal(AppointmentState.MaxTitleLength, new AppointmentState(wide).Title.Length);
        SearchState search = new SearchState(wide, wide, null, null, wide, 20, 10);
        Assert.Equal((20, 20, 10), (search.Searched.Length, search.Typed.Length, search.SaveName!.Length));
    }
}
