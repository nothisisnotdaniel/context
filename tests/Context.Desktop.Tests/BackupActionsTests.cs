using System.IO.Compression;
using System.Text.Json.Nodes;

namespace Context.Tests;

// 1079 AC-4, AC-7, AC-9 to AC-11, AC-14 to AC-16: DesktopActions.SetBackupFolder and BackUpNow with their texts and the
// stored setting, against real files, the fixture's fixed clock and the fake key store.
public sealed class BackupActionsTests : IDisposable
{
    private const string ZipName = "Context-default-2026-10-29-1005.zip";
    private const string InsideText = "Choose a folder outside the Context folder.";
    private const string GoneText = "The backup folder is gone. Choose another folder.";
    private const string SealedText =
        "Your sensitive notes stay sealed: to open them on another computer you need your recovery file (.pfx) and its password.";

    private readonly DesktopFixture data = new();

    public void Dispose() => data.Dispose();

    private string Target => data.Outside("backups");

    private string SettingsPath => Path.Combine(data.Root, SettingsStore.FileName);

    private BackupSetting? Stored() => new SettingsStore(data.Root).ReadBackup();

    // A graph with one note whose backup folder is set. No RefreshAsync: a refresh writes the index.
    private async Task Ready()
    {
        data.WriteNote("Plan", "# Plan\n");
        Directory.CreateDirectory(Target);
        data.CreateState();
        ActionResult saved = await data.Actions!.SetBackupFolder(Target);
        Assert.Equal((ActionKind.Done, "Backup folder saved."), (saved.Kind, saved.Text));
    }

    private void AssertNoBackup()
    {
        Assert.Empty(Directory.GetFileSystemEntries(Target));
        Assert.Null(Stored()!.LastUtc);
    }

    // AC-14, AC-16: the plain success text, and the time of the last backup in UTC. The ZIP holds Plan.md and
    // settings.json.
    [Fact]
    public async Task BackUpNow_Done_SaysFilesAndName_StoresTheTime()
    {
        await Ready();

        ActionResult result = await data.Actions!.BackUpNow();

        Assert.Equal(ActionKind.Done, result.Kind);
        Assert.Equal($"Backed up 2 files to {ZipName}.", result.Text);
        Assert.Equal([Path.Combine(Target, ZipName)], Directory.GetFileSystemEntries(Target));
        Assert.Equal(new BackupSetting(Target, data.LocalNow.ToUniversalTime()), Stored());
    }

    // AC-9, AC-14: a sealed note is copied as it is without asking the key store, the text says what a restore needs,
    // and only backup in settings.json changes in the data folder.
    [Fact]
    public async Task BackUpNow_SealedNote_CopiedClosed_OnlyTheSettingChanges()
    {
        data.Keys = FakeKeyStore.Ready();
        data.WriteFile(SettingsStore.FileName, "{\"theme\":\"dark\"}");
        await Ready();
        data.WriteSensitive("Secret", "plain words");
        SortedDictionary<string, string> before = FileSnapshot.Take(data.Root, SettingsStore.FileName);

        ActionResult result = await data.Actions!.BackUpNow();

        Assert.Equal($"Backed up 3 files to {ZipName}. {SealedText}", result.Text);
        Assert.Equal(0, data.Keys.Agrees);
        Assert.Equal(before, FileSnapshot.Take(data.Root, SettingsStore.FileName));
        JsonObject settings = JsonNode.Parse(File.ReadAllText(SettingsPath))!.AsObject();
        Assert.Equal(["backup", "theme"], settings.Select(p => p.Key).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal("dark", (string?)settings["theme"]);
        using ZipArchive zip = ZipFile.OpenRead(Path.Combine(Target, ZipName));
        using MemoryStream copy = new MemoryStream();
        using (Stream entry = zip.GetEntry("Secret" + NoteStore.SensitiveExtension)!.Open())
        {
            entry.CopyTo(copy);
        }

        Assert.Equal(File.ReadAllBytes(Path.Combine(data.Root, "Secret" + NoteStore.SensitiveExtension)), copy.ToArray());
    }

    // AC-8, AC-14, AC-15: the parts of the text, in the plural and for one.
    [Fact]
    public void BackedUpText_NamesWhatWasLeftOut()
    {
        Assert.Equal(
            "Backed up 5 files to a.zip. 2 links were left out. "
                + "3 recovery files were left out: they can hold the plain text of a sensitive note. "
                + SealedText + " Can't save settings.json.",
            DesktopActions.BackedUpText(
                new GraphBackupResult(GraphBackupKind.Done)
                {
                    FileName = "a.zip", Files = 5, Links = 2, RecoveryFiles = 3, HasSealed = true,
                },
                timeSaved: false));
        Assert.Equal(
            "Backed up 1 file to a.zip. 1 link was left out. "
                + "1 recovery file was left out: it can hold the plain text of a sensitive note.",
            DesktopActions.BackedUpText(
                new GraphBackupResult(GraphBackupKind.Done) { FileName = "a.zip", Files = 1, Links = 1, RecoveryFiles = 1 },
                timeSaved: true));
    }

    // AC-15: a recovery file in the graph stays out and is counted.
    [Fact]
    public async Task BackUpNow_RecoveryFiles_Counted()
    {
        await Ready();
        data.WriteFile(".recovery-1", "a");
        data.WriteFile(".recovery-2", "b");

        ActionResult result = await data.Actions!.BackUpNow();

        Assert.Equal(
            $"Backed up 2 files to {ZipName}. 2 recovery files were left out: they can hold the plain text of a sensitive note.",
            result.Text);
    }

    // AC-4, AC-11: a folder inside the data folder or a missing one is refused when picked, and nothing is stored.
    [Fact]
    public async Task SetBackupFolder_InsideOrGone_Refused()
    {
        data.WriteFile(Path.Combine("Plan", "Page.md"), "# Page\n");
        data.CreateState();

        ActionResult self = await data.Actions!.SetBackupFolder(data.Root);
        ActionResult inside = await data.Actions.SetBackupFolder(Path.Combine(data.Root, "Plan"));
        ActionResult gone = await data.Actions.SetBackupFolder(Target);
        ActionResult relative = await data.Actions.SetBackupFolder("backups");

        Assert.Equal((ActionKind.Refused, InsideText), (self.Kind, self.Text));
        Assert.Equal((ActionKind.Refused, InsideText), (inside.Kind, inside.Text));
        Assert.Equal((ActionKind.Refused, GoneText), (gone.Kind, gone.Text));
        Assert.Equal((ActionKind.Refused, "Can't use that folder. Choose another folder."), (relative.Kind, relative.Text));
        Assert.False(File.Exists(SettingsPath));
    }

    // AC-4, AC-11: at a backup the folder is checked again; it stays remembered, so it works once it is back.
    [Fact]
    public async Task BackUpNow_FolderGone_Refused_WorksWhenItIsBack()
    {
        await Ready();
        Directory.Delete(Target);

        ActionResult gone = await data.Actions!.BackUpNow();

        Assert.Equal((ActionKind.Refused, GoneText), (gone.Kind, gone.Text));
        Assert.False(Directory.Exists(Target));
        Assert.Equal(new BackupSetting(Target, null), Stored());

        Directory.CreateDirectory(Target);
        Assert.Equal(ActionKind.Done, (await data.Actions.BackUpNow()).Kind);
    }

    // AC-11: the remembered folder was swapped for a link into the data folder.
    [Fact]
    public async Task BackUpNow_FolderNowLeadsInside_Refused()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        await Ready();
        Directory.Delete(Target);
        Directory.CreateSymbolicLink(Target, data.Root);

        ActionResult result = await data.Actions!.BackUpNow();

        Assert.Equal((ActionKind.Refused, InsideText), (result.Kind, result.Text));
        Assert.Empty(Directory.GetFiles(data.Root, "*.zip"));
    }

    // AC-7, AC-10: files that change in every attempt: the red text, no file and no time.
    [Fact]
    public async Task BackUpNow_KeepsChanging_Fails_NothingLeft()
    {
        await Ready();
        int changes = 0;
        data.Actions!.BeforeBackupRead = _ => data.WriteFile("Plan.md", new string('x', 100 + ++changes));

        ActionResult result = await data.Actions.BackUpNow();

        Assert.Equal(
            (ActionKind.Failed, "Files kept changing during the backup. No backup was made."), (result.Kind, result.Text));
        AssertNoBackup();
    }

    // AC-10: the unreadable file is named.
    [Fact]
    public async Task BackUpNow_UnreadableFile_Fails_NamesIt()
    {
        if (OperatingSystem.IsWindows() || !FileHold.Blocks)
        {
            return;
        }

        await Ready();
        data.WriteFile(Path.Combine("Plan", "Locked.md"), "x");
        File.SetUnixFileMode(Path.Combine(data.Root, "Plan", "Locked.md"), UnixFileMode.None);

        ActionResult result = await data.Actions!.BackUpNow();

        Assert.Equal((ActionKind.Failed, "Can't read Plan/Locked.md. No backup was made."), (result.Kind, result.Text));
        AssertNoBackup();
    }

    // AC-7: the backup folder can't be written.
    [Fact]
    public async Task BackUpNow_WriteFails_NothingLeft()
    {
        await Ready();
        data.Actions!.BeforeBackupMove = () => throw new IOException("full");

        ActionResult result = await data.Actions.BackUpNow();

        Assert.Equal(
            (ActionKind.Failed, "Can't write to the backup folder. No backup was made."), (result.Kind, result.Text));
        AssertNoBackup();
    }

    // AC-16: settings.json breaks after the ZIP is complete: the ZIP stays and the text says so.
    [Fact]
    public async Task BackUpNow_TimeNotSaved_KeepsTheZip()
    {
        await Ready();
        data.Actions!.BeforeBackupMove = () => File.WriteAllText(SettingsPath, "broken");

        ActionResult result = await data.Actions.BackUpNow();

        Assert.Equal(ActionKind.Done, result.Kind);
        Assert.Equal($"Backed up 2 files to {ZipName}. Can't save settings.json.", result.Text);
        Assert.Equal([Path.Combine(Target, ZipName)], Directory.GetFileSystemEntries(Target));
        Assert.Equal("broken", File.ReadAllText(SettingsPath));
    }

    // Without a folder, or with a broken setting, no backup is made.
    [Fact]
    public async Task BackUpNow_NoFolderOrBrokenSetting_NoBackup()
    {
        data.WriteNote("Plan", "# Plan\n");
        data.CreateState();

        ActionResult none = await data.Actions!.BackUpNow();
        data.WriteFile(SettingsStore.FileName, "{\"backup\":5}");
        ActionResult broken = await data.Actions.BackUpNow();
        BackupView view = await data.State!.BackupSetting();

        Assert.Equal((ActionKind.Refused, "Choose a backup folder first."), (none.Kind, none.Text));
        Assert.Equal((ActionKind.Failed, "Can't read settings.json. No backup was made."), (broken.Kind, broken.Text));
        Assert.True(view.Unreadable);
        Assert.Equal(nameof(BackupView), view.ToString());
    }
}
