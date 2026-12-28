namespace Context.Tests;

// 1088: DesktopActions.CheckBackup and RestoreGraph with their texts, the suggested name and the graph registry, against
// real files in the fixture's own folders.
public sealed class RestoreActionsTests : IDisposable
{
    private readonly DesktopFixture data = new();

    public void Dispose() => data.Dispose();

    private string Target => data.Outside("restored");

    private static Confirmation Yes => new Confirmation();

    // The check of a ZIP with the given files for a new folder.
    private async Task<GraphRestoreCheck> Checked(params (string Name, string Text)[] files)
    {
        string zip = data.WriteZip("backup.zip", files.Length > 0 ? files : [("Plan.md", "old plan")]);
        Directory.CreateDirectory(Target);
        data.CreateState();
        RestorePreview preview = await data.Actions!.CheckBackup(zip, Target);
        Assert.Equal((ActionKind.Done, ActionReason.Unchanged), (preview.Result.Kind, preview.Result.Reason));
        return preview.Check!;
    }

    // AC-1, AC-5: a real backup comes back as a new graph in the list; the open graph's files, the open graph and the
    // saved choice stay.
    [Fact]
    public async Task RestoreGraph_IsInTheList_TheOpenGraphIsUnchanged()
    {
        data.WriteNote("Plan", "# Plan\n");
        data.WriteNote("Second", "two\n");
        data.CreateState();
        string backups = data.Outside("backups");
        Directory.CreateDirectory(backups);
        await data.Actions!.SetBackupFolder(backups);
        Assert.Equal(ActionKind.Done, (await data.Actions.BackUpNow()).Kind);
        Directory.CreateDirectory(Target);
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root, GraphRegistry.FileName);

        RestorePreview preview = await data.Actions.CheckBackup(Assert.Single(Directory.GetFiles(backups)), Target);
        Assert.Equal("default-restored", preview.GraphName);
        Assert.Empty(preview.Problems);
        RestoreReport report = await data.Actions.RestoreGraph(preview.Check!, preview.GraphName, Yes);

        Assert.Equal(
            (ActionKind.Done, "Restored 3 files as graph default-restored. " + DesktopActions.RestorePathsEmptiedText, false),
            (report.Result.Kind, report.Result.Text, report.CanRetry));
        Assert.Equal(before, FileSnapshot.Take(data.Root, GraphRegistry.FileName));
        Assert.Equal("# Plan\n", File.ReadAllText(Path.Combine(Target, "Plan.md")));
        Assert.Null(new SettingsStore(Target).ReadBackup());
        GraphsView graphs = await data.State!.GraphList();
        GraphRow added = Assert.Single(graphs.Rows, r => r.Name == "default-restored");
        Assert.Equal((Target, false, false, true), (added.Path, added.Open, added.Saved, added.Registered));
        GraphRow open = Assert.Single(graphs.Rows, r => r.Open);
        Assert.Equal((GraphRegistry.DefaultName, true), (open.Name, open.Saved));
        Assert.Equal(GraphRegistry.DefaultName, data.ActiveGraph);
        Assert.Equal(GraphRegistry.DefaultName, data.Graphs!.Read().Saved);
    }

    // AC-15: without the user's confirmation nothing is written.
    [Fact]
    public async Task RestoreGraph_NotConfirmed_Refused()
    {
        GraphRestoreCheck check = await Checked();

        RestoreReport report = await data.Actions!.RestoreGraph(check, "back", null);

        Assert.Equal(
            (ActionKind.Refused, ActionReason.NotConfirmed, DesktopActions.RestoreNotConfirmedText),
            (report.Result.Kind, report.Result.Reason, report.Result.Text));
        Assert.Empty(Directory.GetFileSystemEntries(Target));
    }

    // AC-6, AC-14: sealed files are restored without asking the key store, and the text says what opening them needs.
    [Fact]
    public async Task RestoreGraph_Sealed_SaysTheRecoveryFile()
    {
        data.Keys = FakeKeyStore.Ready();
        GraphRestoreCheck check = await Checked(("Secret.ctxs", "sealed bytes"));

        RestoreReport report = await data.Actions!.RestoreGraph(check, "back", Yes);

        Assert.Equal("Restored 1 file as graph back. " + DesktopActions.BackupSealedText, report.Result.Text);
        Assert.Equal(0, data.Keys.Agrees);
        Assert.Equal("sealed bytes", File.ReadAllText(Path.Combine(Target, "Secret.ctxs")));
    }

    // AC-11: an unreadable settings.json is restored as it is, and the text says so.
    [Fact]
    public async Task RestoreGraph_BrokenSettings_SaysSo()
    {
        GraphRestoreCheck check = await Checked(("settings.json", "{ broken"));

        RestoreReport report = await data.Actions!.RestoreGraph(check, "back", Yes);

        Assert.Equal("Restored 1 file as graph back. " + DesktopActions.RestorePathsUnreadableText, report.Result.Text);
        Assert.Equal("{ broken", File.ReadAllText(Path.Combine(Target, "settings.json")));
    }

    // AC-12: a refused name can be tried again and writes nothing.
    [Fact]
    public async Task RestoreGraph_NameTaken_CanRetry()
    {
        GraphRestoreCheck check = await Checked();

        RestoreReport report = await data.Actions!.RestoreGraph(check, "default", Yes);

        Assert.Equal((ActionKind.Refused, GraphRegistry.ReservedNameText, true), (report.Result.Kind, report.Result.Text, report.CanRetry));
        Assert.Empty(Directory.GetFileSystemEntries(Target));
        Assert.Equal(ActionKind.Done, (await data.Actions.RestoreGraph(check, "back", Yes)).Result.Kind);
    }

    // AC-13: while another change runs nothing is tried, and the dialog may stay open for another try.
    [Fact]
    public async Task RestoreGraph_WhileAnotherChangeRuns_CanRetry()
    {
        GraphRestoreCheck check = await Checked();
        using ManualResetEventSlim entered = new ManualResetEventSlim();
        using ManualResetEventSlim release = new ManualResetEventSlim();
        data.Actions!.BeforeWrite = () =>
        {
            entered.Set();
            release.Wait(TimeSpan.FromSeconds(10));
        };

        Task<ActionResult> other = data.Actions.CaptureText("first");
        Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));
        RestoreReport report = await data.Actions.RestoreGraph(check, "back", Yes);
        release.Set();
        Assert.Equal(ActionKind.Done, (await other).Kind);

        Assert.Equal((ActionReason.Busy, DesktopActions.BusyText, true), (report.Result.Reason, report.Result.Text, report.CanRetry));
        Assert.Empty(Directory.GetFileSystemEntries(Target));
        Assert.Equal(ActionKind.Done, (await data.Actions.RestoreGraph(check, "back", Yes)).Result.Kind);
    }

    // AC-12: when only the registration fails the files stay, and the text says to add the folder.
    [Fact]
    public async Task RestoreGraph_NotRegistered_KeepsTheFiles()
    {
        GraphRestoreCheck check = await Checked(("Plan.md", "old plan"), ("../x.md", "bad"));
        data.Actions!.RestoreOptions = new GraphRestoreOptions
        {
            BeforeWrite = _ => File.WriteAllText(Path.Combine(data.Root, GraphRegistry.FileName), "broken"),
        };
        Directory.CreateDirectory(data.Root);

        RestoreReport report = await data.Actions.RestoreGraph(check, "back", Yes);

        Assert.Equal(
            (ActionKind.Failed,
                "Restored 1 file, but graph back was not added: Can't read graphs.json. Add the folder under Graphs. 1 file was left out.",
                false),
            (report.Result.Kind, report.Result.Text, report.CanRetry));
        Assert.Equal("old plan", File.ReadAllText(Path.Combine(Target, "Plan.md")));
    }

    // AC-10, AC-15: a failed write says so without the error's own text, leaves the folder empty and registers nothing.
    [Fact]
    public async Task RestoreGraph_WriteFails_FixedText()
    {
        GraphRestoreCheck check = await Checked();
        data.Actions!.RestoreOptions = new GraphRestoreOptions { BeforeWrite = _ => throw new IOException("MARKER") };

        RestoreReport report = await data.Actions.RestoreGraph(check, "back", Yes);

        Assert.Equal((ActionKind.Failed, DesktopActions.RestoreNotWrittenText), (report.Result.Kind, report.Result.Text));
        Assert.Empty(Directory.GetFileSystemEntries(Target));
        Assert.Null(data.Graphs!.Read().Find("back"));
    }

    // AC-10: a ZIP that changed after the question.
    [Fact]
    public async Task RestoreGraph_ZipChanged_FixedText()
    {
        GraphRestoreCheck check = await Checked();
        File.Delete(check.Zip);
        data.WriteZip("backup.zip", ("Other.md", "other"));

        RestoreReport report = await data.Actions!.RestoreGraph(check, "back", Yes);

        Assert.Equal((ActionKind.Refused, DesktopActions.RestoreChangedText), (report.Result.Kind, report.Result.Text));
        Assert.Empty(Directory.GetFileSystemEntries(Target));
    }

    // AC-2, AC-4, AC-9: each refusal of the check has its own text and gives no check to confirm.
    [Fact]
    public async Task CheckBackup_Refusals_FixedTexts()
    {
        string zip = data.WriteZip("backup.zip", ("Plan.md", "old plan"));
        string bad = data.WriteZip("bad.zip", ("../x.md", "bad"));
        string text = data.Outside("text.zip");
        File.WriteAllText(text, "no zip");
        Directory.CreateDirectory(Target);
        data.CreateState();

        async Task Refused(string expected, string from, string to, GraphRestoreOptions? options = null)
        {
            data.Actions!.RestoreOptions = options;
            RestorePreview preview = await data.Actions.CheckBackup(from, to);
            Assert.NotEqual(ActionKind.Done, preview.Result.Kind);
            Assert.Equal(expected, preview.Result.Text);
            Assert.Null(preview.Check);
        }

        await Refused(DesktopActions.RestoreNotZipText, text, Target);
        await Refused(DesktopActions.RestoreNothingText, bad, Target);
        await Refused(GraphRegistry.MissingText, zip, data.Outside("gone"));
        await Refused(DesktopActions.RestoreTooLargeText, zip, Target, new GraphRestoreOptions { MaxBytes = 7 });
        await Refused(DesktopActions.RestoreNoRoomText, zip, Target, new GraphRestoreOptions { FreeSpace = _ => 7 });
        await Refused(
            DesktopActions.RestoreCheckFailedText, zip, Target,
            new GraphRestoreOptions { FreeSpace = _ => throw new InvalidOperationException("MARKER") });
        Assert.Contains("10 GB", DesktopActions.RestoreTooLargeText, StringComparison.Ordinal);
        Assert.Contains("room", DesktopActions.RestoreNoRoomText, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFileSystemEntries(Target));
        File.WriteAllText(Path.Combine(Target, ".hidden"), "x");
        await Refused(DesktopActions.RestoreNotEmptyText, zip, Target);
    }

    // AC-13: the suggested name comes from a backup's file name; anything else gives restored.
    [Theory]
    [InlineData("Context-work-2026-12-28-0905.zip", "work-restored")]
    [InlineData("Context-work-2026-12-28-0905-2.zip", "work-restored")]
    [InlineData("Context-work-2026-12-28-0905-13.zip", "work-restored")]
    [InlineData("Context-my-work_1-2026-12-28-0905.zip", "my-work_1-restored")]
    [InlineData("Context-abcdefghijklmnopqrstuvwxyz012345-2026-12-28-0905.zip", "abcdefghijklmnopqrstuvw-restored")]
    [InlineData("Context-abcdefghijklmnopqrstuvwxyz0123456-2026-12-28-0905.zip", "restored")]
    [InlineData("Context-work-2026-12-28-0905-1.zip", "restored")]
    [InlineData("Context-a b-2026-12-28-0905.zip", "restored")]
    [InlineData("Context-work-2026-12-28-0905 (1).zip", "restored")]
    [InlineData("Context-work-2026-12-28-0905.zip\n", "restored")]
    [InlineData("holiday.zip", "restored")]
    public void RestoredGraphName_FromTheFileName(string file, string name)
    {
        Assert.Equal(name, DesktopActions.RestoredGraphName(Path.Combine(data.Root, file), data.Graphs!.Read()));
        Assert.True(GraphRegistry.IsValidName(name));
    }

    // AC-13: a taken name, ignoring case, gets the next number, and the whole name still fits.
    [Fact]
    public void RestoredGraphName_Taken_GetsANumber()
    {
        const string Long = "Context-abcdefghijklmnopqrstuvwxyz012345-2026-12-28-0905.zip";
        foreach (string taken in new[] { "Work-Restored", "work-restored-2", "restored", "abcdefghijklmnopqrstuvw-restored" })
        {
            string folder = data.Outside(taken);
            PrivateFile.CreateFolder(folder);
            Assert.Equal(GraphChangeKind.Done, data.Graphs!.Register(taken, folder).Kind);
        }

        GraphFile graphs = data.Graphs!.Read();
        Assert.Equal("work-restored-3", DesktopActions.RestoredGraphName("Context-work-2026-12-28-0905.zip", graphs));
        Assert.Equal("restored-2", DesktopActions.RestoredGraphName("x.zip", graphs));
        Assert.Equal("abcdefghijklmnopqrstu-restored-2", DesktopActions.RestoredGraphName(Long, graphs));
    }

    // AC-13: the counts line.
    [Theory]
    [InlineData(1, 1, "1 file, 1 byte unpacked")]
    [InlineData(2, 1023, "2 files, 1023 bytes unpacked")]
    [InlineData(2, 1536, "2 files, 1.5 KB unpacked")]
    [InlineData(1200, 3565158, "1200 files, 3.4 MB unpacked")]
    [InlineData(3, 10737418240, "3 files, 10.0 GB unpacked")]
    public void RestoreCountsText_ReadableSize(int files, long bytes, string text) =>
        Assert.Equal(text, DesktopActions.RestoreCountsText(files, bytes));

    // AC-3: every kind of problem has its reason; an entry without a name is still named.
    [Fact]
    public void RestoreProblemText_NameAndReason()
    {
        string[] lines = [.. Enum.GetValues<RestoreProblemKind>().Select(k => DesktopActions.RestoreProblemText(new RestoreProblem(k, "a.md")))];

        Assert.All(lines, l => Assert.StartsWith("a.md: ", l, StringComparison.Ordinal));
        Assert.Equal(lines.Length, lines.Distinct().Count());
        Assert.Equal(
            "(no name): the name is not allowed", DesktopActions.RestoreProblemText(new RestoreProblem(RestoreProblemKind.Name, "")));
    }
}
