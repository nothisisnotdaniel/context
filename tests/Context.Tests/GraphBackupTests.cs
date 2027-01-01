using System.IO.Compression;
using System.Text;

namespace Context.Tests;

// 1079: GraphBackup, the ZIP of a graph's data folder, against real files in the test's own temp folder and a fixed
// clock. Files change mid-run only through the two seams, so nothing here waits on time.
public sealed class GraphBackupTests : IDisposable
{
    private const string FirstName = "Context-default-2026-12-28-0905.zip";
    private const string SecondName = "Context-default-2026-12-28-0905-2.zip";

    private static readonly DateTime Now = new(2026, 12, 28, 9, 5, 30, DateTimeKind.Local);

    private readonly string parent;
    private readonly string root;
    private readonly string target;

    public GraphBackupTests()
    {
        parent = Path.Combine(Path.GetTempPath(), "context-backup-" + Guid.NewGuid().ToString("N"));
        root = Path.Combine(parent, "Context");
        target = Path.Combine(parent, "Backups");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(target);
    }

    public void Dispose()
    {
        if (Directory.Exists(parent))
        {
            Directory.Delete(parent, recursive: true);
        }
    }

    // Every kind of file a graph holds that goes into the ZIP (1182: habits.json too).
    private static readonly string[] Included =
    [
        "Plan.md",
        "Plan/Sub page.md",
        "Plan/Sub page/Deep.md",
        "Grüße 日本.md",
        "Secret.ctxs",
        "inbox.md",
        "todos.md",
        "todos.archive.md",
        "done.md",
        "settings.json",
        "decision-folder.json",
        "pinned.json",
        "recent.json",
        "habits.json",
        "ai-costs.jsonl",
        "data.xyz",
        "x.tmp",
        "calendar/team.ics",
        "calendar/calendar-link.txt",
        "notes/context.db",
        ".attachments/image.png",
        ".history/Plan/20261227T080000000Z.md",
        ".history/Secret/20261227T080000000Z.ctxs",
        ".templates/Meeting.md",
        ".themes/mine.json",
        ".migrations/todo-logseq",
        ".hidden",
    ];

    // One of every kind that stays out.
    private static readonly string[] Excluded =
    [
        "calendar-link.txt",
        "calendar-link.ics",
        ".calendar-link.txt.0123.tmp",
        ".calendar-link.ics.0123.tmp",
        "context.db",
        "context.db-wal",
        "context.db-shm",
        "graphs.json",
        "decision-numbers.json",
        ".todos.lock",
        ".ai-costs.lock",
        ".desktop/lock",
        ".logs/update.log",
        ".tmp/shot.png",
        ".migrations/todo-logseq-backup/Plan.md",
        ".Plan.md.0123.tmp",
        "Plan/.Sub.0123.tmp.md",
        "Plan/.Sub.reserved",
        "Plan/.recovery-0123.md",
        ".recovery-0456",
    ];

    private NoteStore Notes => new NoteStore(root);

    private string PathOf(string relative) => Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));

    private void Write(string relative, string? text = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(PathOf(relative))!);
        File.WriteAllBytes(PathOf(relative), Encoding.UTF8.GetBytes(text ?? "content of " + relative + "\r\n"));
    }

    private GraphBackupResult Backup(Action<string>? beforeOpen = null, Action? beforeMove = null) =>
        GraphBackup.WriteBackup(Notes, target, "default", Now, JournalDirectory.RealPaths, beforeOpen, beforeMove);

    private string[] TargetNames() =>
        Directory.GetFileSystemEntries(target).Select(p => Path.GetFileName(p)).Order(StringComparer.Ordinal).ToArray();

    private SortedDictionary<string, byte[]> ReadZip(string name)
    {
        SortedDictionary<string, byte[]> entries = new(StringComparer.Ordinal);
        using ZipArchive zip = ZipFile.OpenRead(Path.Combine(target, name));
        foreach (ZipArchiveEntry entry in zip.Entries)
        {
            using Stream stream = entry.Open();
            using MemoryStream copy = new MemoryStream();
            stream.CopyTo(copy);
            entries.Add(entry.FullName.Normalize(), copy.ToArray());
        }

        return entries;
    }

    // AC-1, AC-2, AC-6, AC-9: exactly the files that belong to the graph are in the ZIP, byte for byte, under relative
    // paths with /; and the data folder is the same afterwards.
    [Fact]
    public void WriteBackup_FullGraph_HoldsEachFileUnchanged_AndNoExcludedOne()
    {
        foreach (string file in Included.Concat(Excluded))
        {
            Write(file);
        }

        SortedDictionary<string, string> before = FileSnapshot.Take(root);

        GraphBackupResult result = Backup();

        Assert.Equal(GraphBackupKind.Done, result.Kind);
        Assert.Equal(FirstName, result.FileName);
        Assert.Equal(Included.Length, result.Files);
        Assert.Equal(2, result.RecoveryFiles);
        Assert.Equal(0, result.Links);
        Assert.True(result.HasSealed);
        SortedDictionary<string, byte[]> entries = ReadZip(FirstName);
        Assert.Equal(Included.Order(StringComparer.Ordinal).ToArray(), entries.Keys.ToArray());
        Assert.All(Included, f => Assert.Equal(File.ReadAllBytes(PathOf(f)), entries[f]));
        Assert.Equal(before, FileSnapshot.Take(root));
        Assert.Equal([FirstName], TargetNames());
    }

    // 1094 AC-18: a backup works while an AI request holds its lock, and has the cost log as it is then.
    [Fact]
    public void WriteBackup_WhileAnAiRequestRuns_HoldsTheCostLog()
    {
        AiCostEntry entry = new AiCostEntry(Now.ToUniversalTime(), "Test request", "claude-sonnet-5-6", 1, 1, 0.000012m, false);
        File.WriteAllBytes(PathOf(AiCosts.FileName), entry.ToLine());
        Assert.Null(new AiCosts(root).Begin(Now.ToUniversalTime(), out AiCosts.Run? run));
        using (run)
        {
            Assert.Null(run!.Keep(entry));

            Assert.Equal(GraphBackupKind.Done, Backup().Kind);
        }

        KeyValuePair<string, byte[]> only = Assert.Single(ReadZip(FirstName));
        Assert.Equal(AiCosts.FileName, only.Key);
        Assert.Equal(entry.ToLine(), only.Value);
    }

    // AC-2, AC-6: the exclusions ignore case, and hold only where they are meant to.
    [Theory]
    [InlineData("Calendar-Link.TXT", false, true)]
    [InlineData("CONTEXT.DB-journal", false, true)]
    [InlineData("Plan/Graphs.json", false, false)]
    [InlineData(".LOGS", true, true)]
    [InlineData("Plan/.logs", true, false)]
    [InlineData(".logs", false, false)]
    [InlineData(".Migrations/Todo-LogSeq-Backup", true, true)]
    [InlineData(".migrations", true, false)]
    [InlineData("Plan/.RECOVERY-1", false, true)]
    [InlineData("Plan/.a.TMP", false, true)]
    [InlineData("Plan/a.tmp", false, false)]
    [InlineData("Plan/a.reserved", false, false)]
    [InlineData("context.database", false, false)]
    public void IsExcluded_IgnoresCase_AndChecksThePlace(string path, bool isFolder, bool excluded) =>
        Assert.Equal(excluded, GraphBackup.IsExcluded(path, isFolder));

    // AC-14: without a .ctxs the result says so; a kept version alone counts too.
    [Theory]
    [InlineData("Plan.md", false)]
    [InlineData(".history/Secret/20261227T080000000Z.ctxs", true)]
    public void HasSealed_OnlyWithASealedFile(string file, bool isSealed)
    {
        Write(file);

        Assert.Equal(isSealed, Backup().HasSealed);
    }

    // AC-3, AC-7: until the ZIP is complete only the temporary name exists; then only the final one, 0600 off Windows.
    [Fact]
    public void WriteBackup_FinalNameOnlyWhenComplete()
    {
        Write("Plan.md");
        List<string[]> seen = [];

        GraphBackupResult result = Backup(_ => seen.Add(TargetNames()), () => seen.Add(TargetNames()));

        Assert.Equal(2, seen.Count);
        Assert.All(seen, names => Assert.Matches(@"^\.context-backup-[0-9a-f]{32}\.tmp$", Assert.Single(names)));
        Assert.Equal(GraphBackupKind.Done, result.Kind);
        Assert.Equal([FirstName], TargetNames());
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(
                UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(target, FirstName)));
        }
    }

    // AC-3, AC-7: a taken name gets -2, -3; the earlier ZIPs stay byte for byte. A name taken just before the move is
    // not overwritten either.
    [Fact]
    public void WriteBackup_SameMinute_OverwritesNothing()
    {
        Write("Plan.md");
        Backup();
        byte[] first = File.ReadAllBytes(Path.Combine(target, FirstName));
        Write("Plan.md", "changed");

        GraphBackupResult second = Backup();
        GraphBackupResult third = Backup();

        Assert.Equal(SecondName, second.FileName);
        Assert.Equal("Context-default-2026-12-28-0905-3.zip", third.FileName);
        Assert.Equal(first, File.ReadAllBytes(Path.Combine(target, FirstName)));
        Assert.Equal("changed"u8.ToArray(), ReadZip(SecondName)["Plan.md"]);
    }

    [Fact]
    public void WriteBackup_NameTakenBeforeTheMove_GetsTheNextNumber()
    {
        Write("Plan.md");

        GraphBackupResult result = Backup(beforeMove: () => File.WriteAllText(Path.Combine(target, FirstName), "other"));

        Assert.Equal(SecondName, result.FileName);
        Assert.Equal("other", File.ReadAllText(Path.Combine(target, FirstName)));
        Assert.Equal([SecondName, FirstName], TargetNames());
    }

    // AC-7: a failure before the move leaves no file.
    [Fact]
    public void WriteBackup_FailsBeforeTheMove_LeavesNothing()
    {
        Write("Plan.md");

        GraphBackupResult result = Backup(beforeMove: () => throw new IOException("disk full"));

        Assert.Equal(GraphBackupKind.WriteFailed, result.Kind);
        Assert.Empty(TargetNames());
    }

    // AC-8: links to a file, to a folder and to nowhere are left out and counted.
    [Fact]
    public void WriteBackup_Links_LeftOutAndCounted()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        Write("Plan.md");
        string outside = Path.Combine(parent, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "Leak.md"), "leak");
        File.CreateSymbolicLink(PathOf("Leak.md"), Path.Combine(outside, "Leak.md"));
        Directory.CreateSymbolicLink(PathOf("Folder"), outside);
        File.CreateSymbolicLink(PathOf("Nowhere.md"), Path.Combine(outside, "missing.md"));

        GraphBackupResult result = Backup();

        Assert.Equal(GraphBackupKind.Done, result.Kind);
        Assert.Equal(3, result.Links);
        Assert.Equal(["Plan.md"], ReadZip(FirstName).Keys.ToArray());
    }

    // AC-8: a folder swapped for a link after the listing: the file outside is not copied, and the next attempt leaves
    // the link out.
    [Fact]
    public void WriteBackup_FolderSwappedForALink_NothingFromOutside()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        Write("Folder/Same.md", "inside");
        Write("Plan.md");
        string outside = Path.Combine(parent, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "Same.md"), "leak");
        bool swapped = false;

        GraphBackupResult result = Backup(path =>
        {
            if (path == "Folder/Same.md" && !swapped)
            {
                swapped = true;
                Directory.Move(PathOf("Folder"), Path.Combine(parent, "moved"));
                Directory.CreateSymbolicLink(PathOf("Folder"), outside);
            }
        });

        Assert.True(swapped);
        Assert.Equal(GraphBackupKind.Done, result.Kind);
        Assert.Equal(1, result.Links);
        Assert.Equal(["Plan.md"], ReadZip(FirstName).Keys.ToArray());
        Assert.Equal([FirstName], TargetNames());
    }

    // AC-10: one change during the run (added, removed or changed) starts over, and the ZIP holds the new state.
    [Theory]
    [InlineData("add")]
    [InlineData("remove")]
    [InlineData("change")]
    [InlineData("touch")]
    public void WriteBackup_ChangedOnce_StartsOver(string change)
    {
        Write("A.md", "old");
        Write("B.md", "old");
        int runs = 0;

        GraphBackupResult result = Backup(path =>
        {
            if (path == "A.md" && ++runs == 1)
            {
                switch (change)
                {
                    case "add":
                        Write("C.md", "new");
                        break;
                    case "remove":
                        File.Delete(PathOf("B.md"));
                        break;
                    case "change":
                        Write("B.md", "newer");
                        break;
                    default:
                        File.SetLastWriteTimeUtc(PathOf("B.md"), new DateTime(2020, 1, 2, 3, 4, 6, DateTimeKind.Utc));
                        break;
                }
            }
        });

        Assert.Equal(GraphBackupKind.Done, result.Kind);
        Assert.Equal(2, runs);
        string[] expected = change switch
        {
            "add" => ["A.md", "B.md", "C.md"],
            "remove" => ["A.md"],
            _ => ["A.md", "B.md"],
        };
        SortedDictionary<string, byte[]> entries = ReadZip(FirstName);
        Assert.Equal(expected, entries.Keys.ToArray());
        Assert.All(expected, f => Assert.Equal(File.ReadAllBytes(PathOf(f)), entries[f]));
        Assert.Equal([FirstName], TargetNames());
    }

    // AC-10: a change in every attempt gives up after the third, with nothing left behind.
    [Fact]
    public void WriteBackup_ChangedEveryTime_GivesUpAfterThree()
    {
        Write("A.md", string.Empty);
        int runs = 0;

        GraphBackupResult result = Backup(_ => Write("A.md", new string('x', ++runs)));

        Assert.Equal(GraphBackupKind.KeptChanging, result.Kind);
        Assert.Equal(GraphBackup.MaxAttempts, runs);
        Assert.Equal(3, runs);
        Assert.Empty(TargetNames());
    }

    // AC-10: a left-out file that changes meanwhile (the index, a log) does not start the backup over.
    [Fact]
    public void WriteBackup_LeftOutFileChanges_DoesNotStartOver()
    {
        Write("A.md");
        Write("context.db");
        int runs = 0;

        GraphBackupResult result = Backup(_ =>
        {
            runs++;
            Write("context.db", "changed");
            Write(".logs/update.log", "new");
        });

        Assert.Equal(GraphBackupKind.Done, result.Kind);
        Assert.Equal(1, runs);
    }

    // AC-10: a file that can't be read is named, and no ZIP is made without it.
    [Fact]
    public void WriteBackup_UnreadableFile_IsNamed_NoZip()
    {
        if (OperatingSystem.IsWindows() || !FileHold.Blocks)
        {
            return;
        }

        Write("A.md");
        Write("Plan/Locked.md");
        File.SetUnixFileMode(PathOf("Plan/Locked.md"), UnixFileMode.None);

        GraphBackupResult result = Backup();

        Assert.Equal(GraphBackupKind.Unreadable, result.Kind);
        Assert.Equal("Plan/Locked.md", result.Unreadable);
        Assert.Empty(TargetNames());
    }

    // AC-10: the same for a folder that can't be listed.
    [Fact]
    public void WriteBackup_UnreadableFolder_IsNamed_NoZip()
    {
        if (OperatingSystem.IsWindows() || !FileHold.Blocks)
        {
            return;
        }

        Write("Plan/Page.md");
        File.SetUnixFileMode(PathOf("Plan"), UnixFileMode.None);
        try
        {
            GraphBackupResult result = Backup();

            Assert.Equal(GraphBackupKind.Unreadable, result.Kind);
            Assert.Equal("Plan", result.Unreadable);
            Assert.Empty(TargetNames());
        }
        finally
        {
            File.SetUnixFileMode(PathOf("Plan"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    // AC-4, AC-11: the data folder, a folder inside it and a missing folder are refused, and nothing is written.
    [Fact]
    public void CheckFolder_InsideOrGone_IsRefused()
    {
        Write("Plan/Page.md");

        Assert.Equal(GraphBackupKind.FolderInside, GraphBackup.CheckFolder(Notes, root));
        Assert.Equal(GraphBackupKind.FolderInside, GraphBackup.CheckFolder(Notes, PathOf("Plan")));
        Assert.Equal(GraphBackupKind.FolderGone, GraphBackup.CheckFolder(Notes, Path.Combine(parent, "missing")));
        Assert.Equal(GraphBackupKind.FolderGone, GraphBackup.CheckFolder(Notes, PathOf("Plan/Page.md")));
        Assert.Equal(GraphBackupKind.Done, GraphBackup.CheckFolder(Notes, target));

        GraphBackupResult result = GraphBackup.WriteBackup(Notes, PathOf("Plan"), "default", Now, JournalDirectory.RealPaths);

        Assert.Equal(GraphBackupKind.FolderInside, result.Kind);
        Assert.Equal([PathOf("Plan/Page.md")], Directory.GetFiles(root, "*", SearchOption.AllDirectories));
    }

    // AC-11: a link outside that leads into the data folder is inside it.
    [Fact]
    public void CheckFolder_LinkIntoTheDataFolder_IsRefused()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        Write("Plan/Page.md");
        string link = Path.Combine(parent, "link");
        Directory.CreateSymbolicLink(link, PathOf("Plan"));

        Assert.Equal(GraphBackupKind.FolderInside, GraphBackup.CheckFolder(Notes, link));
    }

    [Fact]
    public void Result_ToString_IsOnlyTheTypeName() =>
        Assert.Equal(nameof(GraphBackupResult), new GraphBackupResult(GraphBackupKind.Done) { FileName = "x" }.ToString());
}
