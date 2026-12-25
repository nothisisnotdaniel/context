using System.Text;

namespace Context.Tests;

// 970: Clean up old escapes through DesktopActions.CleanOldEscapes, against real files, the fixture's fixed clock (the
// history id) and a key store in memory.
public sealed class CleanOldEscapesActionsTests : IDisposable
{
    private const string Id = "20261029T090000000Z";

    private readonly DesktopFixture data = new();

    public void Dispose() => data.Dispose();

    // AC-2, AC-11: confirmed, the note holds the cleaned text and the newest version the old bytes.
    [Fact]
    public async Task CleanOldEscapes_Confirmed_SavesAndKeepsTheOldVersion()
    {
        data.WriteNote("Plan", "# Plan\na \\* b\n");
        await data.RefreshAsync();
        EditableNote opened = (await data.State!.ReadForEdit("Plan"))!;

        ActionResult result = await data.Actions!.CleanOldEscapes(opened, opened.Text, "# Plan\na * b\n", new Confirmation());

        Assert.Equal(ActionKind.Done, result.Kind);
        Assert.Equal("# Plan\na * b\n", result.Note!.Text);
        Assert.Equal("# Plan\na * b\n", Read("Plan.md"));
        HistoryView history = await data.State.History("Plan");
        Assert.Equal(Id, history.Versions[0].Id);
        Assert.Equal("# Plan\na \\* b\n", Read(".history/Plan/" + Id + ".md"));
    }

    // AC-11: CRLF line endings and the byte order mark stay.
    [Fact]
    public async Task CleanOldEscapes_CrlfAndBom_Kept()
    {
        byte[] old = [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("# Plan\r\nsnake\\_case\r\n")];
        Directory.CreateDirectory(data.Root);
        File.WriteAllBytes(Path.Combine(data.Root, "Plan.md"), old);
        await data.RefreshAsync();
        EditableNote opened = (await data.State!.ReadForEdit("Plan"))!;

        ActionResult result = await data.Actions!.CleanOldEscapes(opened, opened.Text, "# Plan\nsnake_case\n", new Confirmation());

        Assert.Equal(ActionKind.Done, result.Kind);
        Assert.Equal(
            [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("# Plan\r\nsnake_case\r\n")],
            File.ReadAllBytes(Path.Combine(data.Root, "Plan.md")));
        Assert.Equal(old, File.ReadAllBytes(Path.Combine(data.Root, ".history", "Plan", Id + ".md")));
    }

    // AC-2, AC-11: a sensitive note is cleaned the same way; its old bytes are kept as a sealed version.
    [Fact]
    public async Task CleanOldEscapes_Sensitive_SavesAndKeepsTheOldVersion()
    {
        data.Keys.Dispose();
        data.Keys = FakeKeyStore.Ready();
        data.WriteSensitive("Plan", "a \\* b\n");
        await data.RefreshAsync();
        EditableNote opened = (await data.State!.ReadSensitive("Plan"))!;
        byte[] before = File.ReadAllBytes(opened.Path);

        ActionResult result = await data.Actions!.CleanOldEscapes(opened, opened.Text, "a * b\n", new Confirmation());

        Assert.Equal(ActionKind.Done, result.Kind);
        Assert.Equal("a * b\n", Unseal(opened.Path, "Plan"));
        Assert.Equal(before, File.ReadAllBytes(Path.Combine(data.Root, ".history", "Plan", Id + "~Plan.ctxs")));
    }

    // AC-11: without a confirmation nothing is written.
    [Fact]
    public async Task CleanOldEscapes_NotConfirmed_WritesNothing()
    {
        EditableNote opened = await Plain("a \\* b\n");
        SortedDictionary<string, string> before = Files();

        ActionResult result = await data.Actions!.CleanOldEscapes(opened, opened.Text, "a * b\n", null);

        Assert.Equal((ActionKind.Refused, ActionReason.NotConfirmed), (result.Kind, result.Reason));
        Assert.Equal(before, Files());
    }

    // AC-11: when the note's text is no longer the previewed one, nothing is written.
    [Fact]
    public async Task CleanOldEscapes_ChangedSincePreview_WritesNothing()
    {
        EditableNote opened = await Plain("a \\* b\n");
        SortedDictionary<string, string> before = Files();

        ActionResult result = await data.Actions!.CleanOldEscapes(opened, "a \\* b\nmore\n", "a * b\nmore\n", new Confirmation());

        Assert.Equal((ActionKind.Refused, ActionReason.Changed), (result.Kind, result.Reason));
        Assert.Equal("Plan changed since the preview. Run Clean up old escapes again.", result.Text);
        Assert.Equal(before, Files());
    }

    // AC-11: a cleaned text that changes more than escape backslashes is refused.
    [Theory]
    [InlineData("a * c\n")]
    [InlineData("a \\* b\n")]
    [InlineData("a \\* b\nadded\n")]
    public async Task CleanOldEscapes_NotOnlyEscapes_WritesNothing(string cleaned)
    {
        EditableNote opened = await Plain("a \\* b\n");
        SortedDictionary<string, string> before = Files();

        ActionResult result = await data.Actions!.CleanOldEscapes(opened, opened.Text, cleaned, new Confirmation());

        Assert.Equal((ActionKind.Refused, ActionReason.Invalid), (result.Kind, result.Reason));
        Assert.Equal("Can't clean up this note.", result.Text);
        Assert.Equal(before, Files());
    }

    private async Task<EditableNote> Plain(string text)
    {
        data.WriteNote("Plan", text);
        await data.RefreshAsync();
        return (await data.State!.ReadForEdit("Plan"))!;
    }

    private string Read(string relative) => File.ReadAllText(Path.Combine([data.Root, .. relative.Split('/')]));

    private string Unseal(string path, string title) =>
        SealedNote.Open(title, File.ReadAllBytes(path), data.Keys.MachinePublicKey()!, data.Keys.Agree);

    private SortedDictionary<string, string> Files() => FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName);
}
