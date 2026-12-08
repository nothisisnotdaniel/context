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
}
