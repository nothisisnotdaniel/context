namespace Context.Tests;

// 1070: DesktopActions.PreviewMeetingHeadings and ChangeMeetingHeadings: the count, the question, the confirmation and
// the lines of skipped notes. What changes in a note's text is tested in MeetingHeadingsTests (Core).
public sealed class MeetingHeadingsActionsTests : IDisposable
{
    private const string Old = "Meetings/Weekly/2026-10-22";

    private readonly DesktopFixture data = new();

    public void Dispose() => data.Dispose();

    private string Read(string name) => File.ReadAllText(Path.Combine(data.Root, name.Replace('/', Path.DirectorySeparatorChar) + ".md"));

    private async Task WriteMeetings(params string[] days)
    {
        data.WriteNote("Meetings", "# Meetings\n");
        data.WriteFile(Path.Combine("Meetings", "Weekly.md"), "# Weekly\n");
        foreach (string day in days)
        {
            data.WriteFile(Path.Combine("Meetings", "Weekly", day + ".md"), $"# {day}\n\nText\n");
        }

        await data.RefreshAsync();
    }

    // AC-1, AC-11: the preview counts the notes and the notes with links, and writes nothing.
    [Fact]
    public async Task Preview_CountsAndWritesNothing()
    {
        data.WriteNote("Other", $"See [[{Old}#2026-10-22]]\n");
        await WriteMeetings("2026-10-15", "2026-10-22");
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root);

        MeetingHeadingsPreview preview = await data.Actions!.PreviewMeetingHeadings();

        Assert.Equal(ActionKind.Done, preview.Result.Kind);
        Assert.Equal(ActionReason.Unchanged, preview.Result.Reason);
        Assert.Equal(2, preview.Notes.Count);
        Assert.Equal(
            "Change the heading of 2 meeting notes to title and date? Links in 1 note are updated too.",
            preview.Question);
        Assert.Empty(preview.Skipped);
        Assert.Equal(before, FileSnapshot.Take(data.Root));
    }

    // AC-11: the question's forms.
    [Theory]
    [InlineData(1, 0, "Change the heading of 1 meeting note to title and date?")]
    [InlineData(3, 0, "Change the heading of 3 meeting notes to title and date?")]
    [InlineData(1, 1, "Change the heading of 1 meeting note to title and date? Links in 1 note are updated too.")]
    [InlineData(3, 2, "Change the heading of 3 meeting notes to title and date? Links in 2 notes are updated too.")]
    public void Question_Forms(int count, int links, string expected) =>
        Assert.Equal(expected, DesktopActions.MeetingHeadingsQuestion(count, links));

    // AC-11: without a Confirmation the change is refused and nothing is written.
    [Fact]
    public async Task Change_NotConfirmed_RefusedNothingWritten()
    {
        await WriteMeetings("2026-10-22");
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root);

        MeetingHeadingsChange change = await data.Actions!.ChangeMeetingHeadings([Old], null);

        Assert.Equal(ActionKind.Refused, change.Result.Kind);
        Assert.Equal(ActionReason.NotConfirmed, change.Result.Reason);
        Assert.Equal(before, FileSnapshot.Take(data.Root));
    }

    // AC-3, AC-4: the headings and links change, and a second check finds nothing.
    [Fact]
    public async Task Change_ThenPreview_FindsNothing()
    {
        data.WriteNote("Other", $"See [[{Old}#2026-10-22]]\n");
        await WriteMeetings("2026-10-22");
        MeetingHeadingsPreview preview = await data.Actions!.PreviewMeetingHeadings();

        MeetingHeadingsChange change = await data.Actions.ChangeMeetingHeadings(preview.Notes, new Confirmation());

        Assert.Equal(ActionKind.Done, change.Result.Kind);
        Assert.Equal("Changed the heading of 1 meeting note. Updated links in 1 note.", change.Result.Text);
        Assert.Empty(change.Skipped);
        Assert.Equal("# Weekly 2026-10-22\n\nText\n", Read(Old));
        Assert.Equal($"See [[{Old}#Weekly 2026-10-22]]\n", Read("Other"));

        MeetingHeadingsPreview again = await data.Actions.PreviewMeetingHeadings();
        Assert.Empty(again.Notes);
        Assert.Null(again.Question);
        Assert.Equal("No meeting note headings to change.", again.Result.Text);
    }

    // AC-12: a note edited after the check is judged by its current text, and one written after it is left alone.
    [Fact]
    public async Task Change_OnlyCheckedNotesThatStillQualify()
    {
        await WriteMeetings("2026-10-15", "2026-10-22");
        MeetingHeadingsPreview preview = await data.Actions!.PreviewMeetingHeadings();
        data.WriteFile(Path.Combine("Meetings", "Weekly", "2026-10-22.md"), "# My own\n");
        data.WriteFile(Path.Combine("Meetings", "Weekly", "2026-10-08.md"), "# 2026-10-08\n");

        MeetingHeadingsChange change = await data.Actions.ChangeMeetingHeadings(preview.Notes, new Confirmation());

        Assert.Equal("Changed the heading of 1 meeting note.", change.Result.Text);
        Assert.Equal("# Weekly 2026-10-15\n\nText\n", Read("Meetings/Weekly/2026-10-15"));
        Assert.Equal("# My own\n", Read(Old));
        Assert.Equal("# 2026-10-08\n", Read("Meetings/Weekly/2026-10-08"));
    }

    // AC-9, AC-13: a failing save names the note, and the exception's message is never shown.
    [Fact]
    public async Task Change_SaveThrows_NoteNamedNoMessage()
    {
        await WriteMeetings("2026-10-22");
        data.Actions!.BeforeLinkSave = _ => throw new IOException("secret detail");

        MeetingHeadingsChange change = await data.Actions.ChangeMeetingHeadings([Old], new Confirmation());

        Assert.Equal([$"Skipped {Old}."], change.Skipped);
        Assert.DoesNotContain("secret", change.Result.Text, StringComparison.Ordinal);
        Assert.Equal("# 2026-10-22\n\nText\n", Read(Old));
    }

    // AC-13: a control character in a note's name (where the file system allows it) never reaches the lines.
    [Fact]
    public async Task Preview_ControlCharacterInName_CleanedLine()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        const string Name = "Odd\u001bname";
        await WriteMeetings();
        data.WriteNote(Name, new string('x', (int)DesktopActions.MaxNoteBytes + 1));

        MeetingHeadingsPreview preview = await data.Actions!.PreviewMeetingHeadings();

        string line = Assert.Single(preview.Skipped);
        Assert.Equal($"Skipped {DesktopText.OneLine(Name)}.", line);
        Assert.DoesNotContain(line, char.IsControl);
    }
    // 1070: when every note was skipped, the line doesn't read as a success.
    [Theory]
    [InlineData(0, 0, "No heading was changed.")]
    [InlineData(0, 1, "Changed the heading of 0 meeting notes. Updated links in 1 note.")]
    [InlineData(1, 0, "Changed the heading of 1 meeting note.")]
    public void ChangedText_NothingChanged(int count, int linkNotes, string text) =>
        Assert.Equal(text, DesktopActions.MeetingHeadingsChangedText(count, linkNotes));

}
