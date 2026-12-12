using System.Text;

namespace Context.Tests;

// Job 602, PR #33 nit (pr-nits review-security 1): with the desktop's real-path reader, a backup copy is written only
// when the open copy really lies in the data folder's backup folder, checked from its handle.
public sealed class TodoNotationBackupRealPathTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 12, 11, 9, 0, 0, DateTimeKind.Utc);

    private readonly string top = Path.Combine(Path.GetTempPath(), "context-backuppath-" + Guid.NewGuid().ToString("N"));
    private readonly string root;
    private readonly NoteStore store;

    public TodoNotationBackupRealPathTests()
    {
        root = Path.Combine(top, "data");
        Directory.CreateDirectory(root);
        store = new NoteStore(root);
    }

    public void Dispose()
    {
        if (Directory.Exists(top))
        {
            Directory.Delete(top, recursive: true);
        }
    }

    private static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);

    private string Write(string relative, string text)
    {
        string path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, Utf8(text));
        return path;
    }

    private TodoMarkerConversionResult Run(
        NoteStore notes, Action<string>? beforeOpen = null, Action<string>? afterOpen = null) =>
        TodoMarkerConversion.Run(notes, new NoteHistory(notes, () => Now), () => Now, null,
            TodoNotationMigration.RecordName, TodoNotation.Convert, TodoNotationMigration.BackupName,
            JournalDirectory.RealPaths, beforeOpen, afterOpen);

    [Fact]
    public void Run_PlainFolders_CopiesAndConverts()
    {
        string note = Write("A.md", "- [ ] one\n");
        Write("B.md", "parent\n");
        Write(Path.Combine("B", "Sub.md"), "- { } two\n");

        TodoMarkerConversionResult result = Run(store);

        Assert.False(result.BackupFailed);
        string backup = TodoNotationMigration.BackupPath(root);
        Assert.Equal(Utf8("- [ ] one\n"), File.ReadAllBytes(Path.Combine(backup, "A.md")));
        Assert.Equal(Utf8("- { } two\n"), File.ReadAllBytes(Path.Combine(backup, "B", "Sub.md")));
        Assert.Equal(Utf8("- LATER one\n"), File.ReadAllBytes(note));
    }

    // A data folder that is itself a link still backs up (its real path is read once, from its target).
    [Fact]
    public void Run_DataFolderIsLink_CopiesAndConverts()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string note = Write("A.md", "- [ ] one\n");
        string linked = Path.Combine(top, "linked");
        Directory.CreateSymbolicLink(linked, root);

        TodoMarkerConversionResult result = Run(new NoteStore(linked));

        Assert.False(result.BackupFailed);
        Assert.Equal(Utf8("- [ ] one\n"), File.ReadAllBytes(Path.Combine(TodoNotationMigration.BackupPath(root), "A.md")));
        Assert.Equal(Utf8("- LATER one\n"), File.ReadAllBytes(note));
    }

    // The backup folder swapped for a link just before the open and back just after it: the copy's handle points
    // outside, so the backup fails, no note byte is written there and the empty file is removed.
    [Fact]
    public void Run_BackupFolderSwappedAndBackAroundOpen_NothingLeftOutside()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string outside = Path.Combine(top, "outside");
        Directory.CreateDirectory(outside);
        string note = Write("A.md", "- [ ] one\n");
        string backup = TodoNotationMigration.BackupPath(root);
        string aside = backup + "-aside";

        TodoMarkerConversionResult result = Run(
            store,
            _ =>
            {
                Directory.Move(backup, aside);
                Directory.CreateSymbolicLink(backup, outside);
            },
            _ =>
            {
                File.Delete(backup);
                Directory.Move(aside, backup);
            });

        Assert.True(result.BackupFailed);
        Assert.Empty(Directory.GetFileSystemEntries(outside));
        Assert.Equal(Utf8("- [ ] one\n"), File.ReadAllBytes(note));
        Assert.False(File.Exists(TodoNotationMigration.RecordPath(root)));
    }

    // PR #33 nit (pr-nits review-security 1): the stray copy is unlinked through its folder's handle while open.
    [Fact]
    public void RemoveCreatedFile_OpenFile_Removed()
    {
        string path = Path.Combine(top, "stray.md");
        using FileStream created = PrivateFile.OpenNew(path, FileShare.Delete);

        JournalDirectory.RemoveCreatedFile(created.SafeFileHandle, path);

        Assert.False(File.Exists(path));
    }

    // An entry that is no longer the open file (replaced in between) is never deleted.
    [Fact]
    public void RemoveCreatedFile_EntryReplaced_KeptAndThrows()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string path = Path.Combine(top, "stray.md");
        using FileStream created = PrivateFile.OpenNew(path, FileShare.Delete);
        File.Delete(path);
        File.WriteAllBytes(path, []);

        Assert.ThrowsAny<IOException>(() => JournalDirectory.RemoveCreatedFile(created.SafeFileHandle, path));
        Assert.True(File.Exists(path));
    }
}
