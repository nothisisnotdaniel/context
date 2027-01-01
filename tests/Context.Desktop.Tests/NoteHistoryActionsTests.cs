using System.Text;

namespace Context.Tests;

// 174: the note history through DesktopActions and DesktopState, against real files, the fixture's fixed clock and a
// key store in memory that counts Agree calls.
public sealed class NoteHistoryActionsTests : IDisposable
{
    private const string Id = "20261029T090000000Z";

    private readonly DesktopFixture data = new();

    public void Dispose() => data.Dispose();

    // AC-1: a desktop save keeps the previous bytes, unchanged, in <folder>/.history/<Title>/.
    [Fact]
    public async Task SaveNote_KeepsThePreviousBytes()
    {
        data.WriteNote("Plan", "# Plan\r\nold\r\n");
        await data.RefreshAsync();
        EditableNote opened = (await data.State!.ReadForEdit("Plan"))!;

        ActionResult result = await data.Actions!.SaveNote(opened, "# Plan\nnew\n");

        Assert.Equal(ActionKind.Done, result.Kind);
        Assert.Equal("# Plan\r\nold\r\n", Read(".history/Plan/" + Id + ".md"));
        Assert.Equal("# Plan\r\nnew\r\n", Read("Plan.md"));
    }

    // AC-1: a subpage keeps its versions next to it.
    [Fact]
    public async Task SaveNote_Subpage_KeepsNextToIt()
    {
        data.WriteNote("Work", "w\n");
        data.WriteFile(Path.Combine("Work", "Projects.md"), "p\n");
        data.WriteFile(Path.Combine("Work", "Projects", "N.md"), "old\n");
        await data.RefreshAsync();
        EditableNote opened = (await data.State!.ReadForEdit("Work/Projects/N"))!;

        await data.Actions!.SaveNote(opened, "new\n");

        Assert.Equal("old\n", Read("Work/Projects/.history/N/" + Id + ".md"));
    }

    // AC-1: an unchanged save and a save refused as changed on disk keep nothing.
    [Fact]
    public async Task SaveNote_UnchangedOrChangedOnDisk_KeepsNothing()
    {
        data.WriteNote("Plan", "old\n");
        await data.RefreshAsync();
        EditableNote opened = (await data.State!.ReadForEdit("Plan"))!;

        ActionResult same = await data.Actions!.SaveNote(opened, "old\n");
        data.WriteNote("Plan", "outside\n");
        ActionResult changed = await data.Actions.SaveNote(opened, "mine\n");

        Assert.Equal(ActionReason.Unchanged, same.Reason);
        Assert.Equal(ActionReason.ChangedOnDisk, changed.Reason);
        Assert.False(Directory.Exists(Path.Combine(data.Root, ".history")));
    }

    // AC-4: a broken .history fails the save with its own message and changes nothing.
    [Fact]
    public async Task SaveNote_KeepFails_NothingSaved()
    {
        data.WriteNote("Plan", "old\n");
        data.WriteFile(".history", "in the way");
        await data.RefreshAsync();
        EditableNote opened = (await data.State!.ReadForEdit("Plan"))!;
        SortedDictionary<string, string> before = Files();

        ActionResult result = await data.Actions!.SaveNote(opened, "new\n");

        Assert.Equal(
            (ActionKind.Failed, "Can't keep the old version of Plan. Nothing was saved."), (result.Kind, result.Text));
        Assert.Equal(DesktopActions.KeepFailedText("Plan"), result.Text);
        Assert.Equal(before, Files());
    }

    // AC-4: the same for a sensitive note; the sealed file is not changed.
    [Fact]
    public async Task SaveNote_Sensitive_KeepFails_NothingSaved()
    {
        await Sealed("Plan", "old\n");
        data.WriteFile(".history", "in the way");
        EditableNote opened = (await data.State!.ReadSensitive("Plan"))!;
        SortedDictionary<string, string> before = Files();

        ActionResult result = await data.Actions!.SaveNote(opened, "new\n");

        Assert.Equal((ActionKind.Failed, DesktopActions.KeepFailedText("Plan")), (result.Kind, result.Text));
        Assert.Equal(before, Files());
    }

    // AC-5: capture, the day's end, the briefing and import write no versions.
    [Fact]
    public async Task OtherWriters_KeepNoVersions()
    {
        data.WriteNote(Inbox.NoteName, "# inbox\n");
        data.WriteNote("2026-10-29", "# 2026-10-29\n");
        data.WriteNote("Plan", "old\n");
        string source = data.Outside("Plan.md");
        File.WriteAllText(source, "imported\n");
        await data.RefreshAsync();

        Assert.Equal(ActionKind.Done, (await data.Actions!.CaptureText("call Anna")).Kind);
        await data.Actions.EndDay(DesktopFixture.Today);
        await data.Actions.OpenBriefing();
        Assert.Equal(ActionKind.Done, (await data.Actions.ImportNote(source, new Confirmation())).Kind);

        Assert.Contains("call Anna", Read("inbox.md"), StringComparison.Ordinal);
        Assert.Equal("imported\n", Read("Plan.md"));
        Assert.Empty(Directory.EnumerateDirectories(data.Root, ".history", SearchOption.AllDirectories));
    }

    // AC-6: a plain rename takes the history along.
    [Fact]
    public async Task RenameNote_MovesTheHistory()
    {
        data.WriteNote("Plan", "now\n");
        WriteVersion("Plan", Id, "old\n");
        await data.RefreshAsync();

        ActionResult result = await data.Actions!.RenameNote("Plan", "Project", null);

        Assert.Equal(ActionKind.Done, result.Kind);
        Assert.Equal([".history/Project/" + Id + ".md", "Project.md"], RootFiles());
    }

    // AC-6: the user's Delete removes the history of the note and of every subpage.
    [Fact]
    public async Task DeleteNote_Plain_RemovesTheSubtreesHistory()
    {
        data.WriteNote("Plan", "p\n");
        data.WriteFile(Path.Combine("Plan", "Step.md"), "s\n");
        data.WriteNote("Other", "o\n");
        WriteVersion("Plan", Id, "old plan\n");
        WriteVersion("Plan/Step", Id, "old step\n");
        WriteVersion("Other", Id, "old other\n");
        await data.RefreshAsync();

        ActionResult result = await data.Actions!.DeleteNote("Plan", new Confirmation());

        Assert.Equal(ActionKind.Done, result.Kind);
        Assert.Equal([".history/Other/" + Id + ".md", "Other.md"], RootFiles());
        Assert.False(Directory.Exists(Path.Combine(data.Root, "Plan")));
    }

    // AC-6: deleting a sensitive note removes its sealed versions and the emptied .history.
    [Fact]
    public async Task DeleteNote_Sensitive_RemovesTheHistory()
    {
        await Sealed("Plan", "old\n");
        EditableNote opened = (await data.State!.ReadSensitive("Plan"))!;
        await data.Actions!.SaveNote(opened, "new\n");
        Assert.Equal([".history/Plan/" + Id + "~Plan.ctxs", "Plan.ctxs"], RootFiles());

        ActionResult result = await data.Actions.DeleteNote("Plan", new Confirmation());

        Assert.Equal(ActionKind.Done, result.Kind);
        Assert.Empty(RootFiles());
        Assert.False(Directory.Exists(Path.Combine(data.Root, ".history")));
    }

    // AC-7: a sensitive save keeps the previous sealed file byte for byte, under the note's title, with no Agree.
    [Fact]
    public async Task SaveNote_Sensitive_KeepsTheSealedBytes()
    {
        // Base64 never has a "-", so the random sealed bytes cannot hold this by chance (job 1167).
        const string Marker = "old-text-7c1d";
        await Sealed("Plan", Marker + "\n");
        EditableNote opened = (await data.State!.ReadSensitive("Plan"))!;
        byte[] before = File.ReadAllBytes(opened.Path);

        ActionResult result = await data.Actions!.SaveNote(opened, "new\n");

        Assert.Equal(ActionKind.Done, result.Kind);
        Assert.Equal(1, data.Keys.Agrees);
        Assert.Equal(before, File.ReadAllBytes(Path.Combine(data.Root, ".history", "Plan", Id + "~Plan.ctxs")));
        Assert.DoesNotContain(Marker, Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(data.Root, ".history", "Plan", Id + "~Plan.ctxs"))), StringComparison.Ordinal);
    }

    // AC-8: a sensitive rename moves every version to .history/<New>/; an old one still opens, with one Agree.
    [Fact]
    public async Task RenameNote_Sensitive_MovesTheVersions_OldOnesStillOpen()
    {
        await Sealed("Plan", "first\n");
        EditableNote opened = (await data.State!.ReadSensitive("Plan"))!;
        ActionResult saved = await data.Actions!.SaveNote(opened, "second\n");
        Assert.Equal(ActionKind.Done, saved.Kind);

        ActionResult renamed = await data.Actions.RenameNote("Plan", "Project", null);

        Assert.Equal(ActionKind.Done, renamed.Kind);
        Assert.Equal([".history/Project/" + Id + "~Plan.ctxs", "Project.ctxs"], RootFiles());
        int agrees = data.Keys.Agrees;
        Assert.Equal("first\n", await data.State.ReadVersion("Project", Id));
        Assert.Equal(agrees + 1, data.Keys.Agrees);
        HistoryView view = await data.State.History("Project");
        Assert.Equal("Plan", Assert.Single(view.Versions).SealedTitle);
    }

    // AC-8: when .history/<New>/ already exists the new file goes again and nothing else changes.
    [Fact]
    public async Task RenameNote_Sensitive_HistoryClash_RefusedAndUnchanged()
    {
        await Sealed("Plan", "first\n");
        EditableNote opened = (await data.State!.ReadSensitive("Plan"))!;
        await data.Actions!.SaveNote(opened, "second\n");
        data.WriteFile(Path.Combine(".history", "Project", "20261001T090000000Z.md"), "left over\n");
        SortedDictionary<string, string> before = Files();

        ActionResult renamed = await data.Actions.RenameNote("Plan", "Project", null);

        Assert.Equal((ActionKind.Refused, ActionReason.Exists), (renamed.Kind, renamed.Reason));
        Assert.Equal(DesktopActions.ExistsText("Project"), renamed.Text);
        Assert.Equal(before, Files());
    }

    // AC-9: marking seals every plain version under the same id, with no Agree, then removes the plain ones.
    [Fact]
    public async Task MarkSensitive_SealsTheVersions_SameIds()
    {
        data.Keys = FakeKeyStore.Ready();
        data.WriteNote("Plan", "now\n");
        WriteVersion("Plan", "20261028T090000000Z", "older\n");
        WriteVersion("Plan", Id, "old\n");
        await data.RefreshAsync();

        ActionResult result = await data.Actions!.MarkSensitive("Plan", new Confirmation());

        Assert.Equal(ActionKind.Done, result.Kind);
        Assert.Equal(0, data.Keys.Agrees);
        Assert.Equal(
            [".history/Plan/20261028T090000000Z~Plan.ctxs", ".history/Plan/" + Id + "~Plan.ctxs", "Plan.ctxs"], RootFiles());
        AssertPrivate(Path.Combine(data.Root, ".history", "Plan", Id + "~Plan.ctxs"));
        Assert.Equal("old\n", Unseal(Path.Combine(data.Root, ".history", "Plan", Id + "~Plan.ctxs"), "Plan"));
        Assert.Equal("older\n", Unseal(Path.Combine(data.Root, ".history", "Plan", "20261028T090000000Z~Plan.ctxs"), "Plan"));
    }

    // AC-9 (nit): when the plain versions can't be removed after the mark, the note stays sealed and the result says so.
    [Fact]
    public async Task MarkSensitive_PlainVersionsLeft_IsReported()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        data.Keys = FakeKeyStore.Ready();
        data.WriteNote("Plan", "now\n");
        WriteVersion("Plan", Id, "old\n");
        await data.RefreshAsync();
        string folder = Path.Combine(data.Root, ".history", "Plan");
        UnixFileMode mode = File.GetUnixFileMode(folder);
        data.Actions!.AfterHistorySealed = () =>
        {
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            }
        };
        ActionResult result;
        try
        {
            result = await data.Actions.MarkSensitive("Plan", new Confirmation());
        }
        finally
        {
            File.SetUnixFileMode(folder, mode);
        }

        Assert.Equal((ActionKind.Done, ActionReason.PlainHistoryLeft, "Plan"), (result.Kind, result.Reason, result.Text));
        Assert.Equal(
            [".history/Plan/" + Id + ".md", ".history/Plan/" + Id + "~Plan.ctxs", "Plan.ctxs"], RootFiles());
        string warning = DesktopActions.PlainHistoryLeftText(result);
        Assert.Contains(folder, warning);
        Assert.Contains(Path.Combine(folder, Id + ".md"), warning);
        Assert.Contains("Keep the .ctxs files.", warning);
    }

    // PR #7 review: an incomplete recovery says where the recovered files are, what to do and what is safe to remove,
    // and leaves a path with special characters (line breaks, bidi controls) out of the sentence.
    [Fact]
    public void RecoveryLocationText_GuidesAndKeepsSpecialPathsOutOfTheSentence()
    {
        const string Next = " Copy back what you need; delete a kept file only once you have it.";
        Assert.Equal(" Recovered files are kept at /notes/.a.tmp." + Next,
            DesktopActions.RecoveryLocationText(new(["/notes/.a.tmp", "/notes/.a.tmp"])));
        Assert.Equal(" Recovered files are kept at /notes/.a.tmp. Open Recovery paths for the exact locations." + Next,
            DesktopActions.RecoveryLocationText(
                new(["/notes/.a.tmp", "/notes/b\n.tmp", "/notes/\u202Egpj.tmp", "/notes/\u2066d.tmp"])));
        Assert.Equal(" Recovered files are kept. Open Recovery paths for the exact locations." + Next,
            DesktopActions.RecoveryLocationText(new(["/notes/c\n.tmp", "/notes/\u202Egpj.tmp"])));
        Assert.Equal(" No recovery location could be verified. Look for hidden .tmp files next to the note, in its history "
            + "and attachments folders and at the top of the notes folder, and keep them until you have copied what you need.",
            DesktopActions.RecoveryLocationText(RecoveryPathList.Empty));
    }

    // 1148 AC-4, AC-12, AC-13: the sentence names the file that may differ, or points to its mark when its path is coded,
    // and never calls an unchecked file recovered or readable.
    [Fact]
    public void RecoveryLocationText_ChangedAndNotChecked()
    {
        const string Next = " Copy back what you need; delete a kept file only once you have it.";
        const string NotChecked =
            " Some files couldn't be checked. Open Recovery paths to see them, and look at each one before you delete it.";
        Assert.Equal(" Recovered files are kept at /notes/a.md, /notes/.a.tmp. May differ from the original: /notes/.a.tmp."
            + " Compare before deleting." + Next,
            DesktopActions.RecoveryLocationText(new(["/notes/a.md", "/notes/.a.tmp"], null, ["/notes/.a.tmp"])));
        Assert.Equal(" Recovered files are kept at /notes/a.md. Open Recovery paths for the exact locations."
            + " Recovery paths marks each file that may differ from the original. Compare before deleting." + Next,
            DesktopActions.RecoveryLocationText(new(["/notes/a.md", "/notes/b\n.tmp"], null, ["/notes/b\n.tmp"])));
        Assert.Equal(" Recovered files are kept at /notes/a.md." + Next + NotChecked,
            DesktopActions.RecoveryLocationText(new(["/notes/a.md"], ["/notes/.b.tmp"])));
        Assert.Equal(NotChecked, DesktopActions.RecoveryLocationText(new([], ["/notes/.b.tmp"])));
        Assert.DoesNotContain("recovered", NotChecked, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("readable", NotChecked, StringComparison.OrdinalIgnoreCase);
    }

    // 1148 AC-12: a mark with only unchecked files left points to Recovery paths and calls none of them readable.
    [Fact]
    public void PlainHistoryLeftText_OnlyNotChecked_PointsToRecoveryPaths()
    {
        ActionResult result = new(ActionKind.Done, ActionReason.PlainHistoryLeft, "Plan") { NotCheckedFiles = ["/notes/.b.tmp"] };

        string text = DesktopActions.PlainHistoryLeftText(result);

        Assert.Contains("Some files couldn't be checked. Open Recovery paths to see them", text);
        Assert.DoesNotContain("/notes/.b.tmp", text);
        Assert.DoesNotContain("Readable recovery files", text);
        Assert.Equal(["/notes/.b.tmp"], result.RecoveryPaths.NotChecked);
    }

    // AC-9: a version that isn't UTF-8 fails the mark; no sealed version is left and the plain ones stay byte for byte.
    [Fact]
    public async Task MarkSensitive_VersionNotUtf8_FailsAndChangesNothing()
    {
        data.Keys = FakeKeyStore.Ready();
        data.WriteNote("Plan", "now\n");
        WriteVersion("Plan", "20261028T090000000Z", "older\n");
        string bad = Path.Combine(data.Root, ".history", "Plan", Id + ".md");
        File.WriteAllBytes(bad, [0xFF, 0xFE, 0x41]);
        await data.RefreshAsync();
        SortedDictionary<string, string> before = Files();

        ActionResult result = await data.Actions!.MarkSensitive("Plan", new Confirmation());

        Assert.Equal(
            (ActionKind.Failed, "Can't seal the history of Plan. Nothing was changed."), (result.Kind, result.Text));
        Assert.Equal(DesktopActions.SealHistoryFailedText("Plan"), result.Text);
        Assert.Equal(before, Files());
    }

    // AC-9: the changed-on-disk rollback removes the sealed versions too and never the plain ones.
    [Fact]
    public async Task MarkSensitive_ChangedOnDisk_RollsBackTheSealedVersions()
    {
        data.Keys = FakeKeyStore.Ready();
        data.WriteNote("Plan", "now\n");
        WriteVersion("Plan", Id, "old\n");
        await data.RefreshAsync();
        SortedDictionary<string, string> versions = FileSnapshot.Take(Path.Combine(data.Root, ".history"));
        data.Actions!.AfterHistorySealed = () =>
        {
            Assert.Contains(Id + "~Plan.ctxs", Directory.GetFiles(Path.Combine(data.Root, ".history", "Plan")).Select(Path.GetFileName));
            File.WriteAllText(Path.Combine(data.Root, "Plan.md"), "changed outside\n");
        };

        ActionResult result = await data.Actions.MarkSensitive("Plan", new Confirmation());

        Assert.Equal((ActionKind.Refused, ActionReason.ChangedOnDisk), (result.Kind, result.Reason));
        Assert.Equal([".history/Plan/" + Id + ".md", "Plan.md"], RootFiles());
        Assert.Equal(versions, FileSnapshot.Take(Path.Combine(data.Root, ".history")));
    }

    // AC-10: Make plain removes the sealed versions; without a confirmation nothing goes.
    [Fact]
    public async Task MakePlain_RemovesTheSealedVersions_OnlyWhenConfirmed()
    {
        await Sealed("Plan", "old\n");
        EditableNote opened = (await data.State!.ReadSensitive("Plan"))!;
        ActionResult saved = await data.Actions!.SaveNote(opened, "new\n");
        SortedDictionary<string, string> before = Files();

        ActionResult cancelled = await data.Actions.MakePlain("Plan", null);
        Assert.Equal(ActionReason.NotConfirmed, cancelled.Reason);
        Assert.Equal(before, Files());

        ActionResult made = await data.Actions.MakePlain("Plan", new Confirmation());

        Assert.Equal(ActionKind.Done, made.Kind);
        Assert.Equal(["Plan.md"], RootFiles());
        Assert.Equal("new\n", Read("Plan.md"));
        Assert.Equal("new\n", saved.Note!.Text);
    }

    // AC-13: restoring saves the version's text through the save path; the current text becomes a version.
    [Fact]
    public async Task RestoreVersion_SavesTheVersion_KeepsTheCurrentText()
    {
        data.WriteNote("Plan", "first\n");
        await data.RefreshAsync();
        EditableNote opened = (await data.State!.ReadForEdit("Plan"))!;
        ActionResult saved = await data.Actions!.SaveNote(opened, "second\n");

        ActionResult restored = await data.Actions.RestoreVersion("Plan", Id, saved.Note!, new Confirmation());

        Assert.Equal((ActionKind.Done, "Plan"), (restored.Kind, restored.Text));
        Assert.Equal("first\n", restored.Note!.Text);
        Assert.Equal("first\n", Read("Plan.md"));
        Assert.Equal("second\n", Read(".history/Plan/" + Id + "-1.md"));
        HistoryView view = await data.State.History("Plan");
        Assert.Equal([Id + "-1", Id], view.Versions.Select(v => v.Id));
        Assert.Equal("first\n", view.Current);
    }

    // AC-13: without a confirmation nothing is read or written.
    [Fact]
    public async Task RestoreVersion_NotConfirmed_WritesNothing()
    {
        await Sealed("Plan", "first\n");
        EditableNote opened = (await data.State!.ReadSensitive("Plan"))!;
        ActionResult saved = await data.Actions!.SaveNote(opened, "second\n");
        SortedDictionary<string, string> before = Files();
        int agrees = data.Keys.Agrees;

        ActionResult result = await data.Actions.RestoreVersion("Plan", Id, saved.Note!, null);

        Assert.Equal((ActionKind.Refused, ActionReason.NotConfirmed), (result.Kind, result.Reason));
        Assert.Equal(before, Files());
        Assert.Equal(agrees, data.Keys.Agrees);
    }

    // AC-13: a sensitive restore opens the sealed version with one Agree and seals the result again.
    [Fact]
    public async Task RestoreVersion_Sensitive_OneAgree()
    {
        await Sealed("Plan", "first\n");
        EditableNote opened = (await data.State!.ReadSensitive("Plan"))!;
        ActionResult saved = await data.Actions!.SaveNote(opened, "second\n");
        int agrees = data.Keys.Agrees;

        ActionResult restored = await data.Actions.RestoreVersion("Plan", Id, saved.Note!, new Confirmation());

        Assert.Equal(ActionKind.Done, restored.Kind);
        Assert.Equal(agrees + 1, data.Keys.Agrees);
        Assert.Equal("first\n", Unseal(Path.Combine(data.Root, "Plan.ctxs"), "Plan"));
        Assert.Equal(
            [".history/Plan/" + Id + "-1~Plan.ctxs", ".history/Plan/" + Id + "~Plan.ctxs", "Plan.ctxs"], RootFiles());
    }

    // AC-12/AC-13: a version that can't be read is "Can't read this version." and writes nothing.
    [Fact]
    public async Task RestoreVersion_Unreadable_Fails()
    {
        data.WriteNote("Plan", "now\n");
        await data.RefreshAsync();
        EditableNote opened = (await data.State!.ReadForEdit("Plan"))!;
        SortedDictionary<string, string> before = Files();

        ActionResult result = await data.Actions!.RestoreVersion("Plan", Id, opened, new Confirmation());

        Assert.Equal((ActionKind.Failed, "Can't read this version."), (result.Kind, result.Text));
        Assert.Equal(before, Files());
    }

    // AC-12: History lists newest first with the saved text; a broken .history is Unreadable; a locked note too.
    [Fact]
    public async Task History_ListsNewestFirst_OrUnreadable()
    {
        data.WriteNote("Plan", "now\r\n");
        WriteVersion("Plan", "20261028T090000000Z", "older\n");
        WriteVersion("Plan", Id, "old\n");
        data.WriteNote("Other", "o\n");
        await data.RefreshAsync();

        HistoryView view = await data.State!.History("Plan");

        Assert.Equal(HistoryKind.Shown, view.Kind);
        Assert.Equal([Id, "20261028T090000000Z"], view.Versions.Select(v => v.Id));
        Assert.Equal("now\n", view.Current);
        Assert.Empty((await data.State.History("Other")).Versions);
        Assert.Equal(HistoryKind.Unreadable, (await data.State.History("Missing")).Kind);

        Directory.Delete(Path.Combine(data.Root, ".history"), recursive: true);
        data.WriteFile(".history", "in the way");
        Assert.Equal(HistoryKind.Unreadable, (await data.State.History("Plan")).Kind);
    }

    // 203 AC-10: automatic saves within AutoVersionGap keep one version (the text as opened); once the newest version
    // is 5 minutes old the next one keeps another; explicit saves keep one every time.
    [Fact]
    public async Task SaveNote_Auto_KeepsAVersionOnlyAfterTheGap()
    {
        data.WriteNote("Plan", "opened\n");
        await data.RefreshAsync();
        EditableNote opened = (await data.State!.ReadForEdit("Plan"))!;

        foreach (string text in new[] { "one\n", "two\n", "three\n" })
        {
            ActionResult saved = await data.Actions!.SaveNote(opened, text, auto: true);
            Assert.Equal(ActionKind.Done, saved.Kind);
            opened = saved.Note!;
            data.UtcNow = data.UtcNow.AddSeconds(20);
        }

        Assert.Equal([".history/Plan/" + Id + ".md", "Plan.md"], RootFiles());
        Assert.Equal("opened\n", Read(".history/Plan/" + Id + ".md"));
        Assert.Equal("three\n", Read("Plan.md"));

        data.UtcNow = new DateTime(2026, 10, 29, 9, 5, 0, DateTimeKind.Utc);
        opened = (await data.Actions!.SaveNote(opened, "four\n", auto: true)).Note!;
        Assert.Equal(2, (await data.State.History("Plan")).Versions.Count);
        Assert.Equal("three\n", Read(".history/Plan/20261029T090500000Z.md"));

        opened = (await data.Actions.SaveNote(opened, "five\n")).Note!;
        await data.Actions.SaveNote(opened, "six\n", auto: false);
        Assert.Equal(4, (await data.State.History("Plan")).Versions.Count);
        Assert.Equal("six\n", Read("Plan.md"));
    }

    // 203 AC-10: the gap is measured from the newest version, also when it was kept by an explicit save.
    [Fact]
    public async Task SaveNote_Auto_AfterExplicitSave_WaitsForTheGap()
    {
        data.WriteNote("Plan", "opened\n");
        await data.RefreshAsync();
        EditableNote opened = (await data.State!.ReadForEdit("Plan"))!;

        opened = (await data.Actions!.SaveNote(opened, "explicit\n")).Note!;
        data.UtcNow = data.UtcNow.AddMinutes(4).AddSeconds(59);
        opened = (await data.Actions.SaveNote(opened, "auto\n", auto: true)).Note!;
        Assert.Single((await data.State.History("Plan")).Versions);

        data.UtcNow = data.UtcNow.AddSeconds(1);
        await data.Actions.SaveNote(opened, "later\n", auto: true);
        Assert.Equal(2, (await data.State.History("Plan")).Versions.Count);
    }

    // 203 AC-10/AC-11: sensitive automatic saves follow the same gap for their sealed versions, with no Agree.
    [Fact]
    public async Task SaveNote_Sensitive_Auto_KeepsASealedVersionOnlyAfterTheGap()
    {
        await Sealed("Plan", "opened\n");
        EditableNote opened = (await data.State!.ReadSensitive("Plan"))!;
        int agrees = data.Keys.Agrees;

        opened = (await data.Actions!.SaveNote(opened, "one\n", auto: true)).Note!;
        data.UtcNow = data.UtcNow.AddSeconds(30);
        opened = (await data.Actions.SaveNote(opened, "two\n", auto: true)).Note!;
        Assert.Equal([".history/Plan/" + Id + "~Plan.ctxs", "Plan.ctxs"], RootFiles());

        data.UtcNow = data.UtcNow.AddMinutes(5);
        ActionResult last = await data.Actions.SaveNote(opened, "three\n", auto: true);

        Assert.Equal(ActionKind.Done, last.Kind);
        Assert.Equal(3, RootFiles().Length);
        Assert.Equal(agrees, data.Keys.Agrees);
        Assert.Equal("opened\n", Unseal(Path.Combine(data.Root, ".history", "Plan", Id + "~Plan.ctxs"), "Plan"));
    }

    // 1085 AC-4: a note with 50 protected and 50 other versions can be saved; the oldest unprotected version goes.
    [Fact]
    public async Task FullHistory_Save_KeepsTheProtected()
    {
        string[] marked = await FullHistory();
        EditableNote opened = (await data.State!.ReadForEdit("Plan"))!;

        ActionResult result = await data.Actions!.SaveNote(opened, "changed\n");

        Assert.Equal((ActionKind.Done, "changed\n"), (result.Kind, Read("Plan.md")));
        AssertFull("Plan", marked);
        Assert.Equal("now\n", Read(".history/Plan/" + Id + ".md"));
        Assert.False(File.Exists(Path.Combine(data.Root, ".history", "Plan", OtherId(0) + ".md")));
    }

    // 1085 AC-4: the same for an automatic save.
    [Fact]
    public async Task FullHistory_AutoSave_KeepsTheProtected()
    {
        string[] marked = await FullHistory();
        EditableNote opened = (await data.State!.ReadForEdit("Plan"))!;

        ActionResult result = await data.Actions!.SaveNote(opened, "changed\n", auto: true);

        Assert.Equal((ActionKind.Done, "changed\n"), (result.Kind, Read("Plan.md")));
        AssertFull("Plan", marked);
        Assert.Equal("now\n", Read(".history/Plan/" + Id + ".md"));
    }

    // 1085 AC-4: a rename takes all 100 versions along, with their protection and names.
    [Fact]
    public async Task FullHistory_Rename_KeepsProtectionAndNames()
    {
        string[] marked = await FullHistory();

        ActionResult result = await data.Actions!.RenameNote("Plan", "Project", null);

        Assert.Equal(ActionKind.Done, result.Kind);
        AssertFull("Project", marked);
        Assert.False(Directory.Exists(Path.Combine(data.Root, ".history", "Plan")));
        HistoryView view = await data.State!.History("Project");
        Assert.Equal(50, view.Versions.Count(v => v.Protected));
        Assert.Equal("Draft 7?", Assert.Single(view.Versions, v => v.Id == ProtectedId(7)).Name);
        Assert.Equal("kept 7\n", await data.State.ReadVersion("Project", ProtectedId(7)));
    }

    // 1085 AC-4: a move under another note does the same.
    [Fact]
    public async Task FullHistory_Move_KeepsProtectionAndNames()
    {
        data.WriteNote("Work", "w\n");
        string[] marked = await FullHistory();

        ActionResult result = await data.Actions!.MoveNote("Plan", "Work");

        Assert.Equal(ActionKind.Done, result.Kind);
        Assert.Equal(marked, ProtectedFiles(Path.Combine(data.Root, "Work", ".history", "Plan")));
        Assert.Equal(100, (await data.State!.History("Work/Plan")).Versions.Count);
    }

    // 1085 AC-4, AC-10: marking sensitive seals all 100 versions and keeps the protection, without the names.
    [Fact]
    public async Task FullHistory_MarkSensitive_KeepsTheProtection_DropsTheNames()
    {
        data.Keys = FakeKeyStore.Ready();
        await FullHistory();

        ActionResult result = await data.Actions!.MarkSensitive("Plan", new Confirmation());

        Assert.Equal((ActionKind.Done, ActionReason.None), (result.Kind, result.Reason));
        string folder = Path.Combine(data.Root, ".history", "Plan");
        Assert.Equal(Enumerable.Range(0, 50).Select(i => ProtectedId(i) + "!~Plan.ctxs"), ProtectedFiles(folder));
        Assert.Equal(100, Directory.GetFiles(folder).Length);
        Assert.Equal("kept 7\n", Unseal(Path.Combine(folder, ProtectedId(7) + "!~Plan.ctxs"), "Plan"));
        AssertNowhere("Draft", "kept 7", "other 7");
    }

    // 1085 AC-4: Delete removes the whole history, protected versions included.
    [Fact]
    public async Task FullHistory_Delete_RemovesEverything()
    {
        await FullHistory();

        ActionResult result = await data.Actions!.DeleteNote("Plan", new Confirmation());

        Assert.Equal(ActionKind.Done, result.Kind);
        Assert.Empty(RootFiles());
        Assert.False(Directory.Exists(Path.Combine(data.Root, ".history")));
    }

    // 1085 AC-4, AC-10: a sensitive note with 50 + 50 sealed versions can be saved, renamed (also only in case) and
    // deleted; the protection stays with the versions.
    [Fact]
    public async Task FullHistory_Sensitive_SaveRenameDelete()
    {
        await Sealed("Plan", "now\n");
        string folder = Directory.CreateDirectory(Path.Combine(data.Root, ".history", "Plan")).FullName;
        byte[] version = File.ReadAllBytes(Path.Combine(data.Root, "Plan.ctxs"));
        for (int i = 0; i < 50; i++)
        {
            File.WriteAllBytes(Path.Combine(folder, ProtectedId(i) + "!~Plan.ctxs"), version);
            File.WriteAllBytes(Path.Combine(folder, OtherId(i) + "~Plan.ctxs"), version);
        }
        string[] marked = ProtectedFiles(folder);
        EditableNote opened = (await data.State!.ReadSensitive("Plan"))!;

        Assert.Equal(ActionKind.Done, (await data.Actions!.SaveNote(opened, "changed\n")).Kind);
        AssertFull("Plan", marked);

        Assert.Equal(ActionKind.Done, (await data.Actions.RenameNote("Plan", "Project", null)).Kind);
        AssertFull("Project", marked);

        Assert.Equal(ActionKind.Done, (await data.Actions.RenameNote("Project", "PROJECT", null)).Kind);
        AssertFull("PROJECT", marked);
        Assert.Equal(50, (await data.State.History("PROJECT")).Versions.Count(v => v.Protected));
        Assert.Equal("now\n", await data.State.ReadVersion("PROJECT", ProtectedId(7)));

        Assert.Equal(ActionKind.Done, (await data.Actions.DeleteNote("PROJECT", new Confirmation())).Kind);
        Assert.Empty(RootFiles());
    }

    // 1085 AC-7: with 51 unprotected versions after a removed protection the note can still be saved without keeping a
    // version, renamed and deleted.
    [Fact]
    public async Task Unprotect_WithAFullHistory_TheNoteStillWorks()
    {
        await FullHistory();
        Assert.Equal(ActionKind.Done, (await data.Actions!.UnprotectVersion(NoteReference.Stored("Plan"), ProtectedId(7))).Kind);
        Assert.Equal(100, Directory.GetFiles(Path.Combine(data.Root, ".history", "Plan")).Length);
        string recent = data.State!.HistoryStore.Keep(Path.Combine(data.Root, "Plan.md"), "recent\n"u8.ToArray())!;
        WriteVersion("Plan", ProtectedId(7), "kept 7\n");
        EditableNote opened = (await data.State.ReadForEdit("Plan"))!;

        Assert.Equal(ActionKind.Done, (await data.Actions.SaveNote(opened, "auto\n", auto: true)).Kind);
        Assert.Equal([recent], (await data.State.History("Plan")).Versions.Take(1).Select(v => v.Id));
        Assert.Equal(51, (await data.State.History("Plan")).Versions.Count(v => !v.Protected));
        Assert.Equal(ActionKind.Done, (await data.Actions.RenameNote("Plan", "Project", null)).Kind);
        Assert.Equal(51, (await data.State.History("Project")).Versions.Count(v => !v.Protected));
        Assert.Equal(ActionKind.Done, (await data.Actions.DeleteNote("Project", new Confirmation())).Kind);
        Assert.Empty(RootFiles());
    }

    // 1085 AC-6: the texts of both actions; only the version's file name changes.
    [Fact]
    public async Task ProtectVersion_ThenUnprotect_SaysSo()
    {
        data.WriteNote("Plan", "now\n");
        WriteVersion("Plan", Id, "old\n");
        await data.RefreshAsync();

        ActionResult done = await data.Actions!.ProtectVersion(NoteReference.Stored("Plan"), Id, " Before review? 50% <a/b>~ ");

        Assert.Equal((ActionKind.Done, "Protected the version from 2026-10-29 10:00:00."), (done.Kind, done.Text));
        Assert.Equal([".history/Plan/" + Id + "!Before review%3F 50%25 %3Ca%2Fb%3E%7E.md", "Plan.md"], RootFiles());
        Assert.Equal("Before review? 50% <a/b>~", Assert.Single((await data.State!.History("Plan")).Versions).Name);

        ActionResult removed = await data.Actions.UnprotectVersion(NoteReference.Stored("Plan"), Id);

        Assert.Equal(
            (ActionKind.Done, "Removed the protection from the version from 2026-10-29 10:00:00."), (removed.Kind, removed.Text));
        Assert.Equal([".history/Plan/" + Id + ".md", "Plan.md"], RootFiles());
        Assert.Equal("old\n", Read(".history/Plan/" + Id + ".md"));
    }

    // 1085 AC-3, AC-6, AC-8: the 51st protection, a bad name, a version that is gone and a missing note are refused with
    // a fixed text, and no file changes.
    [Fact]
    public async Task ProtectVersion_Refused_ChangesNoFile()
    {
        await FullHistory();
        NoteReference plan = NoteReference.Stored("Plan");
        SortedDictionary<string, string> before = Files();

        ActionResult limit = await data.Actions!.ProtectVersion(plan, OtherId(0), null);
        ActionResult name = await data.Actions.ProtectVersion(plan, OtherId(0), "a\nb");
        ActionResult gone = await data.Actions.ProtectVersion(plan, "20200101T000000000Z", null);
        ActionResult already = await data.Actions.UnprotectVersion(plan, OtherId(0));
        ActionResult missing = await data.Actions.ProtectVersion(NoteReference.Stored("Missing"), Id, null);

        Assert.All(new[] { limit, name, gone, already, missing }, r => Assert.Equal(ActionKind.Refused, r.Kind));
        Assert.Equal("Plan already has 50 protected versions. Remove a protection first.", limit.Text);
        Assert.Equal(
            "A version name has at most 60 characters, no line breaks and no invisible characters. Nothing was changed.", name.Text);
        Assert.Equal("This version no longer exists or has changed. Nothing was changed.", gone.Text);
        Assert.Equal(gone.Text, already.Text);
        Assert.Equal(before, Files());
    }

    // 1085 AC-6: a rename that fails, because the target name is taken, says so and leaves both files.
    [Fact]
    public async Task UnprotectVersion_RenameFails_LeavesTheFiles()
    {
        data.WriteNote("Plan", "now\n");
        WriteVersion("Plan", Id + "!One", "protected\n");
        WriteVersion("Plan", Id, "sync copy\n");
        await data.RefreshAsync();
        SortedDictionary<string, string> before = Files();

        ActionResult result = await data.Actions!.UnprotectVersion(NoteReference.Stored("Plan"), Id);

        Assert.Equal(
            (ActionKind.Failed, "Can't change the protection of this version. Nothing was changed."), (result.Kind, result.Text));
        Assert.Equal(before, Files());
    }

    // 1085 AC-9: a sealed version is protected and unprotected while the note is open, with no key-store call; a name and
    // a locked note are refused.
    [Fact]
    public async Task ProtectVersion_Sensitive_NoKeyCall()
    {
        await Sealed("Plan", "old\n");
        EditableNote opened = (await data.State!.ReadSensitive("Plan"))!;
        await data.Actions!.SaveNote(opened, "new\n");
        NoteReference plan = NoteReference.Stored("Plan", true);
        int agrees = data.Keys.Agrees;

        ActionResult named = await data.Actions.ProtectVersion(plan, Id, "Secret");
        Assert.Equal(
            (ActionKind.Refused, "Versions of a sensitive note can't have a name. Nothing was changed."), (named.Kind, named.Text));
        Assert.Equal([".history/Plan/" + Id + "~Plan.ctxs", "Plan.ctxs"], RootFiles());

        Assert.Equal(ActionKind.Done, (await data.Actions.ProtectVersion(plan, Id, null)).Kind);
        Assert.Equal([".history/Plan/" + Id + "!~Plan.ctxs", "Plan.ctxs"], RootFiles());
        Assert.Equal(ActionKind.Done, (await data.Actions.UnprotectVersion(plan, Id)).Kind);
        Assert.Equal([".history/Plan/" + Id + "~Plan.ctxs", "Plan.ctxs"], RootFiles());
        Assert.Equal(agrees, data.Keys.Agrees);

        data.Session!.Lock();
        ActionResult locked = await data.Actions.ProtectVersion(plan, Id, null);
        Assert.Equal((ActionKind.Refused, ActionReason.Locked), (locked.Kind, locked.Reason));
        Assert.Equal([".history/Plan/" + Id + "~Plan.ctxs", "Plan.ctxs"], RootFiles());
        Assert.Equal(agrees, data.Keys.Agrees);
    }

    // 1085 AC-10: a conversion that is rolled back leaves the plain versions with their protection and names.
    [Fact]
    public async Task MarkSensitive_RolledBack_KeepsProtectionAndNames()
    {
        data.Keys = FakeKeyStore.Ready();
        data.WriteNote("Plan", "now\n");
        WriteVersion("Plan", Id + "!Before review%3F", "old\n");
        await data.RefreshAsync();
        data.Actions!.AfterHistorySealed = () => File.WriteAllText(Path.Combine(data.Root, "Plan.md"), "changed outside\n");

        ActionResult result = await data.Actions.MarkSensitive("Plan", new Confirmation());

        Assert.Equal((ActionKind.Refused, ActionReason.ChangedOnDisk), (result.Kind, result.Reason));
        Assert.Equal([".history/Plan/" + Id + "!Before review%3F.md", "Plan.md"], RootFiles());
        Assert.Equal("Before review?", Assert.Single((await data.State!.History("Plan")).Versions).Name);
    }

    // 1085: marking a note sensitive never leaves a sync copy with a repeated id unnoticed: it is readable text.
    [Fact]
    public async Task MarkSensitive_DuplicateIdLeft_IsReported()
    {
        data.Keys = FakeKeyStore.Ready();
        data.WriteNote("Plan", "now\n");
        WriteVersion("Plan", Id + "!One", "protected\n");
        WriteVersion("Plan", Id, "sync copy\n");
        await data.RefreshAsync();

        ActionResult result = await data.Actions!.MarkSensitive("Plan", new Confirmation());

        Assert.Equal((ActionKind.Done, ActionReason.PlainHistoryLeft), (result.Kind, result.Reason));
        Assert.Equal([".history/Plan/" + Id + "!~Plan.ctxs", ".history/Plan/" + Id + ".md", "Plan.ctxs"], RootFiles());
        Assert.Contains(Id + ".md", DesktopActions.PlainHistoryLeftText(result), StringComparison.Ordinal);
    }

    // 1085: a rename takes the listed version of a repeated id along; the sync copy stays in the old folder, as any
    // stray file does.
    [Fact]
    public async Task Rename_DuplicateId_MovesTheListedVersion()
    {
        data.WriteNote("Plan", "now\n");
        WriteVersion("Plan", Id + "!One", "protected\n");
        WriteVersion("Plan", Id, "sync copy\n");
        await data.RefreshAsync();

        ActionResult result = await data.Actions!.RenameNote("Plan", "Project", null);

        Assert.Equal(ActionKind.Done, result.Kind);
        Assert.Equal([".history/Plan/" + Id + ".md", ".history/Project/" + Id + "!One.md", "Project.md"], RootFiles());
        Assert.Equal("protected\n", Read(".history/Project/" + Id + "!One.md"));
        Assert.Equal("sync copy\n", Read(".history/Plan/" + Id + ".md"));
    }

    // 1085 AC-11: a protected version can be read and restored, and stays protected.
    [Fact]
    public async Task RestoreVersion_Protected_StaysProtected()
    {
        data.WriteNote("Plan", "now\n");
        WriteVersion("Plan", "20261028T090000000Z!Start", "first\n");
        await data.RefreshAsync();
        EditableNote opened = (await data.State!.ReadForEdit("Plan"))!;
        Assert.Equal("first\n", await data.State.ReadVersion("Plan", "20261028T090000000Z"));

        ActionResult restored = await data.Actions!.RestoreVersion("Plan", "20261028T090000000Z", opened, new Confirmation());

        Assert.Equal((ActionKind.Done, "first\n"), (restored.Kind, Read("Plan.md")));
        Assert.Equal([".history/Plan/20261028T090000000Z!Start.md", ".history/Plan/" + Id + ".md", "Plan.md"], RootFiles());
    }

    private const string OldId = "20260910T080000000Z";
    private const string OldDayId = "20260910T090000000Z";

    // A note with two versions of one day long ago (one goes by age) and one of today.
    private void WriteOldVersions(string name)
    {
        WriteVersion(name, OldId, "one\n");
        WriteVersion(name, OldDayId, "two\n");
        WriteVersion(name, Id, "three\n");
    }

    // The same, sealed, for the sensitive note Secret; the content is no valid sealed file.
    private async Task WriteOldSealed()
    {
        await Sealed("Secret", "s\n");
        string folder = Path.Combine(data.Root, NoteHistory.FolderName, "Secret");
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, OldId + "~Secret.ctxs"), [1]);
        File.WriteAllBytes(Path.Combine(folder, OldDayId + "~Secret.ctxs"), [2]);
    }

    private static (string, bool, int)[] Rows(HistoryThinPreview? preview) =>
        preview!.Notes.Select(n => (n.Name, n.Sensitive, n.Count)).ToArray();

    // 1092 AC-4, AC-7: the preview counts per note, for a plain note, a subpage and a locked sensitive note; it writes
    // nothing and never asks the key store. A note that loses nothing has no line.
    [Fact]
    public async Task PreviewHistoryThinning_CountsPerNote_WritesNothing()
    {
        await WriteOldSealed();
        data.WriteNote("Plan", "p\n");
        data.WriteNote("Quiet", "q\n");
        data.WriteFile(Path.Combine("Plan", "Step.md"), "s\n");
        WriteOldVersions("Plan");
        WriteVersion("Plan", "20260910T070000000Z", "zero\n");
        WriteOldVersions("Plan/Step");
        WriteVersion("Quiet", OldId, "q\n");
        await data.RefreshAsync();
        SortedDictionary<string, string> before = Files();
        int agrees = data.Keys.Agrees;

        HistoryThinPreview? preview = await data.State!.PreviewHistoryThinning();

        Assert.Equal([("Plan", false, 2), ("Plan/Step", false, 1), ("Secret", true, 1)], Rows(preview));
        Assert.Equal(4, preview!.Versions);
        Assert.Equal(ThinByAgeAnswer.NotAnswered, await data.State.ThinByAgeSetting());
        Assert.Equal(before, Files());
        Assert.Equal(agrees, data.Keys.Agrees);
        Assert.Equal(nameof(HistoryThinPreview), preview.ToString());
        Assert.Equal(nameof(HistoryThinNote), preview.Notes[0].ToString());
    }

    // 1092 AC-7, AC-10: agreeing stores the answer and removes exactly the versions counted, with no key-store call.
    [Fact]
    public async Task ThinHistory_StoresTheAnswer_RemovesExactlyTheCounted()
    {
        await WriteOldSealed();
        data.WriteNote("Plan", "p\n");
        WriteOldVersions("Plan");
        await data.RefreshAsync();
        SortedDictionary<string, string> expected = Files();
        expected.Remove(".history/Plan/" + OldId + ".md");
        expected.Remove(".history/Secret/" + OldId + "~Secret.ctxs");
        int agrees = data.Keys.Agrees;
        HistoryThinPreview shown = (await data.State!.PreviewHistoryThinning())!;

        HistoryThinning done = await data.Actions!.ThinHistory(shown, new Confirmation());

        Assert.Equal((ActionKind.Done, 0), (done.Result.Kind, done.FailedNotes));
        Assert.Equal("Removed 2 versions in 2 notes. Old note versions are thinned out by age from now on.", done.Result.Text);
        Assert.Null(done.Changed);
        SortedDictionary<string, string> after = Files();
        Assert.True(after.Remove(SettingsStore.FileName));
        Assert.Equal(expected, after);
        Assert.Equal(ThinByAgeAnswer.Agreed, await data.State.ThinByAgeSetting());
        Assert.Equal(agrees, data.Keys.Agrees);
        Assert.Empty((await data.State.PreviewHistoryThinning())!.Notes);
    }

    // 1092 AC-10: without a confirmation, or when the answer can't be stored, nothing changes.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ThinHistory_NotConfirmedOrNotStored_ChangesNothing(bool confirmed)
    {
        data.WriteNote("Plan", "p\n");
        WriteOldVersions("Plan");
        await data.RefreshAsync();
        HistoryThinPreview shown = (await data.State!.PreviewHistoryThinning())!;
        if (confirmed)
        {
            data.WriteFile(SettingsStore.FileName, "not json");
        }

        SortedDictionary<string, string> before = Files();

        HistoryThinning done = await data.Actions!.ThinHistory(shown, confirmed ? new Confirmation() : null);

        Assert.Equal(confirmed ? ActionReason.Unreadable : ActionReason.NotConfirmed, done.Result.Reason);
        Assert.NotEqual(ActionKind.Done, done.Result.Kind);
        Assert.Equal(before, Files());
    }

    // 1092 AC-10: counts that are no longer the shown ones are refused, with the new ones to show.
    [Fact]
    public async Task ThinHistory_CountsChanged_RefusedWithTheNewCounts()
    {
        data.WriteNote("Plan", "p\n");
        WriteOldVersions("Plan");
        await data.RefreshAsync();
        HistoryThinPreview shown = (await data.State!.PreviewHistoryThinning())!;
        WriteVersion("Plan", "20260910T070000000Z", "zero\n");
        SortedDictionary<string, string> before = Files();

        HistoryThinning refused = await data.Actions!.ThinHistory(shown, new Confirmation());

        Assert.Equal((ActionKind.Refused, ActionReason.ChangedOnDisk), (refused.Result.Kind, refused.Result.Reason));
        Assert.Equal([("Plan", false, 2)], Rows(refused.Changed));
        Assert.Equal(before, Files());

        HistoryThinning done = await data.Actions.ThinHistory(refused.Changed!, new Confirmation());
        Assert.Equal("Removed 2 versions in 1 note. Old note versions are thinned out by age from now on.", done.Result.Text);
    }

    // 1092 AC-11: a note whose versions can't be removed (its .history went away meanwhile) doesn't stop the others.
    [Fact]
    public async Task ThinHistory_OneNoteFails_TheOthersGo()
    {
        data.WriteNote("Work", "w\n");
        data.WriteFile(Path.Combine("Work", "Alpha.md"), "a\n");
        data.WriteNote("Zulu", "z\n");
        WriteOldVersions("Work/Alpha");
        WriteOldVersions("Zulu");
        await data.RefreshAsync();
        HistoryThinPreview shown = (await data.State!.PreviewHistoryThinning())!;
        Assert.Equal([("Work/Alpha", false, 1), ("Zulu", false, 1)], Rows(shown));
        string history = Path.Combine(data.Root, "Work", NoteHistory.FolderName);
        data.Actions!.BeforeHistoryThinning = () =>
        {
            Directory.Delete(history, recursive: true);
            File.WriteAllText(history, "in the way");
        };

        HistoryThinning done = await data.Actions.ThinHistory(shown, new Confirmation());

        Assert.Equal((ActionKind.Done, 1), (done.Result.Kind, done.FailedNotes));
        Assert.StartsWith("Removed 1 version in 1 note.", done.Result.Text, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(data.Root, ".history", "Zulu", OldId + ".md")));
        Assert.True(File.Exists(Path.Combine(data.Root, ".history", "Zulu", OldDayId + ".md")));
    }

    // 1092 AC-10: a note that would lose another number than shown, after the recount, loses nothing.
    [Fact]
    public async Task ThinHistory_VersionsAddedAfterTheRecount_NoteKeepsAll()
    {
        data.WriteNote("Alpha", "a\n");
        data.WriteNote("Zulu", "z\n");
        WriteOldVersions("Alpha");
        WriteOldVersions("Zulu");
        await data.RefreshAsync();
        HistoryThinPreview shown = (await data.State!.PreviewHistoryThinning())!;
        data.Actions!.BeforeHistoryThinning = () => WriteVersion("Alpha", "20260910T070000000Z", "late\n");

        HistoryThinning done = await data.Actions.ThinHistory(shown, new Confirmation());

        Assert.Equal((ActionKind.Done, 1), (done.Result.Kind, done.FailedNotes));
        Assert.StartsWith("Removed 1 version in 1 note.", done.Result.Text, StringComparison.Ordinal);
        Assert.Equal(4, Directory.GetFiles(Path.Combine(data.Root, ".history", "Alpha")).Length);
    }

    // 1092 AC-11: when a failed note can't be put back either, the status says where its versions are.
    [Fact]
    public async Task ThinHistory_RollbackFails_SaysWhereTheVersionsAre()
    {
        data.WriteNote("Plan", "p\n");
        WriteVersion("Plan", "20260910T070000000Z", "zero\n");
        WriteOldVersions("Plan");
        await data.RefreshAsync();
        HistoryThinPreview shown = (await data.State!.PreviewHistoryThinning())!;
        Assert.Equal([("Plan", false, 2)], Rows(shown));
        string? first = null;
        data.Actions!.BeforeNoteThinning = binding => binding.RemovalAvailable = path =>
        {
            if (first is null)
            {
                first = path;
                return true;
            }

            // The second removal is refused, and the first version's name is taken, so it can't go back.
            File.WriteAllText(first, "in the way");
            return false;
        };

        HistoryThinning done = await data.Actions.ThinHistory(shown, new Confirmation());

        Assert.Equal((ActionKind.Done, 1), (done.Result.Kind, done.FailedNotes));
        Assert.True(done.Result.HasRecoveryDetails);
        Assert.NotEmpty(done.Result.RecoveryFiles);
        Assert.Contains(DesktopActions.NotThinnedText(1), done.Result.Text, StringComparison.Ordinal);
        Assert.All(done.Result.RecoveryFiles, file => Assert.Contains(file, done.Result.Text, StringComparison.Ordinal));
    }

    // 1092 AC-12: after agreeing, a save thins its note, also after a restart; another graph still has no answer.
    [Fact]
    public async Task Agreed_EachSaveThins_AfterARestartToo_OtherGraphAsks()
    {
        data.WriteNote("Plan", "p\n");
        await data.RefreshAsync();
        HistoryThinning done = await data.Actions!.ThinHistory(new HistoryThinPreview([]), new Confirmation());
        Assert.Equal("No versions were removed. Old note versions are thinned out by age from now on.", done.Result.Text);
        WriteVersion("Plan", OldId, "one\n");
        WriteVersion("Plan", OldDayId, "two\n");

        using DesktopFixture restarted = new DesktopFixture(data);
        await restarted.RefreshAsync();
        EditableNote opened = (await restarted.State!.ReadForEdit("Plan"))!;
        Assert.Equal(ActionKind.Done, (await restarted.Actions!.SaveNote(opened, "new\n")).Kind);

        Assert.Equal([".history/Plan/" + OldDayId + ".md", ".history/Plan/" + Id + ".md", "Plan.md", SettingsStore.FileName], RootFiles());

        using DesktopFixture other = new DesktopFixture("Other");
        await other.RefreshAsync();
        Assert.Equal(ThinByAgeAnswer.NotAnswered, await other.State!.ThinByAgeSetting());
    }

    // 1092 AC-13: Not now is stored and thins nothing; it never takes an earlier yes back.
    [Fact]
    public async Task DeclineHistoryThinning_StoresNo_KeepsAnEarlierYes()
    {
        data.WriteNote("Plan", "p\n");
        WriteOldVersions("Plan");
        await data.RefreshAsync();

        Assert.Equal(ActionKind.Done, (await data.Actions!.DeclineHistoryThinning()).Kind);
        Assert.Equal(ThinByAgeAnswer.Declined, await data.State!.ThinByAgeSetting());
        Assert.Equal(3, Directory.GetFiles(Path.Combine(data.Root, ".history", "Plan")).Length);

        new SettingsStore(data.Root).SaveThinByAge(true);
        Assert.Equal(ActionReason.Unchanged, (await data.Actions.DeclineHistoryThinning()).Reason);
        Assert.Equal(ThinByAgeAnswer.Agreed, await data.State.ThinByAgeSetting());

        data.WriteFile(SettingsStore.FileName, "not json");
        Assert.Equal(ActionKind.Failed, (await data.Actions.DeclineHistoryThinning()).Kind);
        Assert.Equal(ThinByAgeAnswer.Unreadable, await data.State.ThinByAgeSetting());
    }

    private static string ProtectedId(int i) => $"20260101T0000{i:00}000Z";

    private static string OtherId(int i) => $"20260201T0000{i:00}000Z";

    // The plain note Plan with 50 protected, named versions and 50 others; returns the protected ones' file names.
    private async Task<string[]> FullHistory()
    {
        data.WriteNote("Plan", "now\n");
        for (int i = 0; i < 50; i++)
        {
            WriteVersion("Plan", ProtectedId(i) + "!Draft " + i + "%3F", $"kept {i}\n");
            WriteVersion("Plan", OtherId(i), $"other {i}\n");
        }
        await data.RefreshAsync();
        return ProtectedFiles(Path.Combine(data.Root, ".history", "Plan"));
    }

    private static string[] ProtectedFiles(string folder) => Directory.GetFiles(folder).Select(p => Path.GetFileName(p))
        .Where(n => n.Contains('!', StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToArray();

    private void AssertFull(string name, string[] marked)
    {
        string folder = Path.Combine(data.Root, ".history", name);
        Assert.Equal(50, marked.Length);
        Assert.Equal(marked, ProtectedFiles(folder));
        Assert.Equal(100, Directory.GetFiles(folder).Length);
    }

    // No file or folder name and no file content under the data folder holds one of the texts, as UTF-8 or UTF-16.
    private void AssertNowhere(params string[] texts)
    {
        foreach (string path in Directory.EnumerateFileSystemEntries(data.Root, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(data.Root, path);
            byte[] bytes = File.Exists(path) ? File.ReadAllBytes(path) : [];
            foreach (string text in texts)
            {
                Assert.DoesNotContain(text, relative, StringComparison.Ordinal);
                Assert.True(bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(text)) < 0, relative);
                Assert.True(bytes.AsSpan().IndexOf(Encoding.Unicode.GetBytes(text)) < 0, relative);
            }
        }
    }

    private async Task Sealed(string name, string text)
    {
        data.Keys.Dispose();
        data.Keys = FakeKeyStore.Ready();
        data.WriteSensitive(name, text);
        await data.RefreshAsync();
    }

    private void WriteVersion(string name, string id, string text)
    {
        string[] parts = name.Split('/');
        string folder = Path.Combine([data.Root, .. parts[..^1], NoteHistory.FolderName, parts[^1]]);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, id + ".md"), text);
    }

    private string Read(string relative) => File.ReadAllText(Path.Combine([data.Root, .. relative.Split('/')]));

    private string Unseal(string path, string title) =>
        SealedNote.Open(title, File.ReadAllBytes(path), data.Keys.MachinePublicKey()!, data.Keys.Agree);

    private string[] RootFiles() => FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName).Keys.ToArray();

    private SortedDictionary<string, string> Files() => FileSnapshot.Take(data.Root, TagIndex.FileName, RecentNotesStore.FileName);

    private static void AssertPrivate(string path)
    {
        Assert.True(File.Exists(path));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        }
    }
}
