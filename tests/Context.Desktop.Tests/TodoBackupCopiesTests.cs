using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Context.Tests;

// #602 AC-1, AC-5, AC-7, AC-8, AC-9: the Logseq-notation backup copies of a note are removed when the note is deleted
// and move with it on a rename or move, through the desktop's real-path reader; never through a link.
public sealed class TodoBackupCopiesTests : IDisposable
{
    private readonly string top = Path.Combine(Path.GetTempPath(), "context-backupcopies-" + Guid.NewGuid().ToString("N"));
    private readonly string root;
    private readonly string outside;
    private readonly string backup;
    private readonly NoteStore store;

    public TodoBackupCopiesTests()
    {
        root = Path.Combine(top, "data");
        outside = Path.Combine(top, "outside");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(outside);
        backup = TodoNotationMigration.BackupPath(root);
        store = new NoteStore(root) { BackupPaths = JournalDirectory.RealPaths };
    }

    public void Dispose()
    {
        if (Directory.Exists(top))
        {
            Directory.Delete(top, recursive: true);
        }
    }

    private static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);

    private void Note(string relative, string text = "note\n")
    {
        string path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, Utf8(text));
    }

    // A copy like the migration's: private folders and file below the backup folder.
    private string Copy(string relative, string text)
    {
        string path = Path.Combine(backup, relative);
        PrivateFile.CreateFolder(Path.GetDirectoryName(path)!);
        PrivateFile.Write(path, Utf8(text));
        return path;
    }

    private string Record()
    {
        string path = TodoNotationMigration.RecordPath(root);
        PrivateFile.CreateFolder(Path.GetDirectoryName(path)!);
        PrivateFile.Write(path, Utf8("todo-logseq\n"));
        return path;
    }

    private string Backup(params string[] parts) => Path.Combine([backup, .. parts]);

    // Every file below the outside folder, with its bytes.
    private SortedDictionary<string, string> OutsideFiles() => new(
        Directory.GetFiles(outside, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(outside, f), File.ReadAllText),
        StringComparer.Ordinal);

    // AC-1, AC-5: deleting B removes the copies of B and its sub page and the emptied backup/B/; the backup folder, the
    // record and every other copy stay byte for byte.
    [Fact]
    public void Delete_WithSubpage_RemovesCopiesAndEmptyFolder_OthersStay()
    {
        Note("B.md");
        Note(Path.Combine("B", "Sub.md"));
        Note("A.md");
        Copy("B.md", "- [ ] b\n");
        Copy(Path.Combine("B", "Sub.md"), "- [ ] sub\n");
        string other = Copy("A.md", "- [ ] a\n");
        string record = Record();

        Assert.True(store.Delete("B", removeHistory: true, removeAttachments: true));

        Assert.False(File.Exists(Backup("B.md")));
        Assert.False(Directory.Exists(Backup("B")));
        Assert.True(Directory.Exists(backup));
        Assert.Equal(Utf8("- [ ] a\n"), File.ReadAllBytes(other));
        Assert.Equal(Utf8("todo-logseq\n"), File.ReadAllBytes(record));
        Assert.False(File.Exists(Path.Combine(root, "B.md")));
    }

    // AC-5: the internal overload the desktop uses reports no copy left when every copy went.
    [Fact]
    public void Delete_InternalOverload_ReportsNoneLeft()
    {
        Note("B.md");
        Copy("B.md", "- [ ] b\n");

        Assert.True(store.Delete("B", true, true, null, null, null, out bool left));

        Assert.False(left);
        Assert.False(File.Exists(Backup("B.md")));
    }

    // AC-5: deleting a sensitive note removes its copy <stem>.md from before it was sealed.
    [Fact]
    public void DeleteSensitive_RemovesItsCopy()
    {
        File.WriteAllBytes(Path.Combine(root, "S" + NoteStore.SensitiveExtension), [1, 2, 3]);
        Copy("S.md", "- [ ] s\n");
        string other = Copy("A.md", "- [ ] a\n");

        Assert.True(store.DeleteSensitive("S", true, out IReadOnlyList<string> plainLeft, out bool left));

        Assert.Empty(plainLeft);
        Assert.False(left);
        Assert.False(File.Exists(Backup("S.md")));
        Assert.Equal(Utf8("- [ ] a\n"), File.ReadAllBytes(other));
    }

    // AC-5: a plain note with the same stem owns the copy, so deleting the sensitive note leaves it.
    [Fact]
    public void DeleteSensitive_PlainNoteWithSameStem_CopyStays()
    {
        File.WriteAllBytes(Path.Combine(root, "S" + NoteStore.SensitiveExtension), [1, 2, 3]);
        Note("S.md");
        string copy = Copy("S.md", "- [ ] s\n");

        Assert.True(store.DeleteSensitive("S", true, out _, out bool left));

        Assert.False(left);
        Assert.Equal(Utf8("- [ ] s\n"), File.ReadAllBytes(copy));
    }

    // AC-1, AC-7: renaming B to C moves both copies (bytes unchanged, 0600 off Windows) and removes the empty backup/B/.
    [Fact]
    public void Rename_MovesCopiesWithSubpages()
    {
        Note("B.md");
        Note(Path.Combine("B", "Sub.md"));
        Copy("B.md", "- [ ] b\n");
        Copy(Path.Combine("B", "Sub.md"), "- [ ] sub\n");

        Assert.NotNull(store.Rename("B", "C"));

        Assert.Equal(Utf8("- [ ] b\n"), File.ReadAllBytes(Backup("C.md")));
        Assert.Equal(Utf8("- [ ] sub\n"), File.ReadAllBytes(Backup("C", "Sub.md")));
        Assert.False(File.Exists(Backup("B.md")));
        Assert.False(Directory.Exists(Backup("B")));
        if (!OperatingSystem.IsWindows())
        {
            UnixFileMode owner = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            Assert.Equal(owner, File.GetUnixFileMode(Backup("C.md")));
            Assert.Equal(owner, File.GetUnixFileMode(Backup("C", "Sub.md")));
        }
    }

    // AC-1, AC-7: moving B under P moves its copies to backup/P/B.md and backup/P/B/Sub.md.
    [Fact]
    public void Move_UnderParent_MovesCopies()
    {
        Note("B.md");
        Note(Path.Combine("B", "Sub.md"));
        Note("P.md");
        Copy("B.md", "- [ ] b\n");
        Copy(Path.Combine("B", "Sub.md"), "- [ ] sub\n");

        Assert.NotNull(store.Move("B", "P"));

        Assert.Equal(Utf8("- [ ] b\n"), File.ReadAllBytes(Backup("P", "B.md")));
        Assert.Equal(Utf8("- [ ] sub\n"), File.ReadAllBytes(Backup("P", "B", "Sub.md")));
        Assert.False(File.Exists(Backup("B.md")));
        Assert.False(Directory.Exists(Backup("B")));
    }

    // AC-7: a move through NoteAttachments.MoveWithNote (the desktop's move) moves the copies too.
    [Fact]
    public void MoveWithNote_UnderParent_MovesCopies()
    {
        Note("B.md");
        Note("P.md");
        Copy("B.md", "- [ ] b\n");

        Assert.NotNull(new NoteAttachments(store).MoveWithNote("B", "P"));

        Assert.Equal(Utf8("- [ ] b\n"), File.ReadAllBytes(Backup("P", "B.md")));
        Assert.False(File.Exists(Backup("B.md")));
    }

    // AC-7: a copy already at the target is never overwritten; the copy stays at its old path and the rename is done.
    [Fact]
    public void Rename_CopyAtTarget_NotOverwritten_RenameDone()
    {
        Note("B.md");
        Copy("B.md", "- [ ] b\n");
        Copy("C.md", "- [ ] stale c\n");

        Assert.NotNull(store.Rename("B", "C"));

        Assert.True(File.Exists(Path.Combine(root, "C.md")));
        Assert.Equal(Utf8("- [ ] stale c\n"), File.ReadAllBytes(Backup("C.md")));
        Assert.Equal(Utf8("- [ ] b\n"), File.ReadAllBytes(Backup("B.md")));
    }

    // AC-7: a copy move that fails (the source can't be removed) never fails the rename, and leaves the copy at its old
    // path with no second copy.
    [Fact]
    public void Rename_SourceRemovalFails_CopyStays_RenameDone()
    {
        store.BackupPaths = new RealPathReader(
            JournalDirectory.RealPaths.Folder, JournalDirectory.RealPaths.File, FailOldCopy);
        Note("B.md");
        Copy("B.md", "- [ ] b\n");

        Assert.NotNull(store.Rename("B", "C"));

        Assert.True(File.Exists(Path.Combine(root, "C.md")));
        Assert.Equal(Utf8("- [ ] b\n"), File.ReadAllBytes(Backup("B.md")));
        Assert.False(File.Exists(Backup("C.md")));

        static void FailOldCopy(SafeFileHandle handle, string path)
        {
            if (Path.GetFileName(path) == "B.md")
            {
                throw new IOException("busy");
            }

            JournalDirectory.RealPaths.RemoveCreated(handle, path);
        }
    }

    // AC-6, AC-8: a removal that throws leaves the copy and reports it; the delete is still done.
    [Fact]
    public void Delete_RemovalThrows_CopyLeftReported()
    {
        store.BackupPaths = new RealPathReader(
            JournalDirectory.RealPaths.Folder, JournalDirectory.RealPaths.File, (_, _) => throw new IOException("busy"));
        Note("B.md");
        string copy = Copy("B.md", "- [ ] b\n");

        Assert.True(store.Delete("B", true, true, null, null, null, out bool left));

        Assert.True(left);
        Assert.False(File.Exists(Path.Combine(root, "B.md")));
        Assert.Equal(Utf8("- [ ] b\n"), File.ReadAllBytes(copy));
    }

    // AC-8: a copy whose handle's real path differs is neither removed nor moved.
    [Fact]
    public void RealPathMismatch_CopyLeftAlone()
    {
        string elsewhere = Path.Combine(outside, "B.md");
        store.BackupPaths = new RealPathReader(
            JournalDirectory.RealPaths.Folder, _ => elsewhere, JournalDirectory.RealPaths.RemoveCreated);
        Note("B.md");
        Note("D.md");
        string copyB = Copy("B.md", "- [ ] b\n");
        string copyD = Copy("D.md", "- [ ] d\n");

        Assert.NotNull(store.Rename("B", "C"));
        Assert.True(store.Delete("D", true, true, null, null, null, out bool left));

        Assert.True(left);
        Assert.Equal(Utf8("- [ ] b\n"), File.ReadAllBytes(copyB));
        Assert.False(File.Exists(Backup("C.md")));
        Assert.Equal(Utf8("- [ ] d\n"), File.ReadAllBytes(copyD));
        Assert.Empty(OutsideFiles());
    }

    // AC-1, AC-8: with backup/B/ a link to an outside folder, the sub page's copy there is neither removed nor moved,
    // nothing outside changes, and the delete reports the copy left. The note's own copy outside the link still goes.
    [Theory]
    [InlineData("delete")]
    [InlineData("rename")]
    [InlineData("move")]
    public void SubpageFolderIsLink_LeftAlone(string action)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        Note("B.md");
        Note(Path.Combine("B", "Sub.md"));
        Note("P.md");
        Copy("B.md", "- [ ] b\n");
        PrivateFile.CreateFolder(backup);
        File.WriteAllText(Path.Combine(outside, "Sub.md"), "victim\n");
        Directory.CreateSymbolicLink(Backup("B"), outside);

        bool left = false;
        switch (action)
        {
            case "delete":
                Assert.True(store.Delete("B", true, true, null, null, null, out left));
                Assert.False(File.Exists(Backup("B.md")));
                break;
            case "rename":
                Assert.NotNull(store.Rename("B", "C"));
                Assert.False(Directory.Exists(Backup("C")));
                break;
            default:
                Assert.NotNull(store.Move("B", "P"));
                Assert.False(Directory.Exists(Backup("P", "B")));
                break;
        }

        Assert.Equal(action == "delete", left);
        Assert.NotNull(new FileInfo(Backup("B")).LinkTarget);
        Assert.Equal(new SortedDictionary<string, string>(StringComparer.Ordinal) { ["Sub.md"] = "victim\n" }, OutsideFiles());
    }

    // AC-8: with .migrations itself a link to an outside folder, no copy there is removed or moved.
    [Theory]
    [InlineData("delete")]
    [InlineData("rename")]
    public void MigrationsFolderIsLink_LeftAlone(string action)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string target = Path.Combine(outside, TodoNotationMigration.BackupName);
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, "B.md"), "victim\n");
        Directory.CreateSymbolicLink(Path.Combine(root, TodoMarkerConversion.FolderName), outside);
        Note("B.md");

        bool left = false;
        if (action == "delete")
        {
            Assert.True(store.Delete("B", true, true, null, null, null, out left));
        }
        else
        {
            Assert.NotNull(store.Rename("B", "C"));
        }

        Assert.Equal(action == "delete", left);
        Assert.Equal(
            new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                [Path.Combine(TodoNotationMigration.BackupName, "B.md")] = "victim\n",
            },
            OutsideFiles());
    }

    // AC-8: a copy that is itself a link is not removed; its target stays.
    [Fact]
    public void CopyIsLink_LeftAlone()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string victim = Path.Combine(outside, "victim.md");
        File.WriteAllText(victim, "victim\n");
        PrivateFile.CreateFolder(backup);
        File.CreateSymbolicLink(Backup("B.md"), victim);
        Note("B.md");

        Assert.True(store.Delete("B", true, true, null, null, null, out bool left));

        Assert.True(left);
        Assert.NotNull(new FileInfo(Backup("B.md")).LinkTarget);
        Assert.Equal("victim\n", File.ReadAllText(victim));
    }

    // AC-9: with no backup folder, delete, rename and move give today's results and create nothing under .migrations.
    [Fact]
    public void NoBackupFolder_NothingCreated()
    {
        Note("B.md");
        Note(Path.Combine("B", "Sub.md"));
        Note("P.md");
        Note("D.md");

        Assert.Equal("C", store.Rename("B", "C")!.Name);
        Assert.Equal("P/C", store.Move("C", "P")!.Name);
        Assert.True(store.Delete("D", true, true, null, null, null, out bool left));
        File.WriteAllBytes(Path.Combine(root, "S" + NoteStore.SensitiveExtension), [1]);
        Assert.True(store.DeleteSensitive("S", true, out _, out bool sealedLeft));

        Assert.False(left);
        Assert.False(sealedLeft);
        Assert.False(Directory.Exists(Path.Combine(root, TodoMarkerConversion.FolderName)));
    }

    // AC-9: with a backup folder but no copy for the note, nothing changes there.
    [Fact]
    public void NoCopyForNote_BackupUnchanged()
    {
        Note("B.md");
        Note("P.md");
        string other = Copy("A.md", "- [ ] a\n");

        Assert.NotNull(store.Move("B", "P"));
        Assert.True(store.Delete("P", true, true, null, null, null, out bool left));

        Assert.False(left);
        Assert.Equal([other], Directory.GetFiles(backup, "*", SearchOption.AllDirectories));
        Assert.Empty(Directory.GetDirectories(backup));
    }

    // AC-9: with BackupPaths null (command line, MCP, Core-only stores) no copy is touched.
    [Fact]
    public void NoReader_CopiesUntouched()
    {
        NoteStore plain = new NoteStore(root);
        Note("B.md");
        Note("D.md");
        string copyB = Copy("B.md", "- [ ] b\n");
        string copyD = Copy("D.md", "- [ ] d\n");

        Assert.NotNull(plain.Rename("B", "C"));
        Assert.True(plain.Delete("D"));

        Assert.Equal(Utf8("- [ ] b\n"), File.ReadAllBytes(copyB));
        Assert.Equal(Utf8("- [ ] d\n"), File.ReadAllBytes(copyD));
        Assert.False(File.Exists(Backup("C.md")));
    }
}
