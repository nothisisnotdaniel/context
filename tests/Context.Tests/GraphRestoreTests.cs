using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace Context.Tests;

// 1088: GraphRestore, a backup ZIP into a new folder, against real files in the test's own temp folder. Crafted ZIPs are
// built here; limits, free space, the platform's name rules and changes in between come through the options' seams.
public sealed class GraphRestoreTests : IDisposable
{
    private const string Name = "back";

    private static readonly DateTime Now = new(2026, 12, 28, 9, 5, 30, DateTimeKind.Local);

    private readonly string parent;
    private readonly string app;
    private readonly string target;
    private readonly string zip;
    private readonly GraphRegistry registry;

    public GraphRestoreTests()
    {
        parent = Path.Combine(Path.GetTempPath(), "context-restore-" + Guid.NewGuid().ToString("N"));
        app = Path.Combine(parent, "Context");
        target = Path.Combine(parent, "New");
        zip = Path.Combine(parent, "backup.zip");
        PrivateFile.CreateFolder(app);
        PrivateFile.CreateFolder(target);
        registry = new GraphRegistry(app);
    }

    public void Dispose()
    {
        if (Directory.Exists(parent))
        {
            Directory.Delete(parent, recursive: true);
        }
    }

    // One entry of a ZIP a test builds.
    private sealed record Packed(string Name, string Text = "text", int Attributes = 0, bool Stored = false);

    private void WriteZip(params Packed[] entries)
    {
        using FileStream file = new FileStream(zip, FileMode.Create);
        using ZipArchive archive = new ZipArchive(file, ZipArchiveMode.Create);
        foreach (Packed packed in entries)
        {
            ZipArchiveEntry entry = archive.CreateEntry(
                packed.Name, packed.Stored ? CompressionLevel.NoCompression : CompressionLevel.Optimal);
            entry.ExternalAttributes = packed.Attributes;
            if (!packed.Name.EndsWith('/'))
            {
                using Stream stream = entry.Open();
                stream.Write(Encoding.UTF8.GetBytes(packed.Text));
            }
        }
    }

    // Changes a field of the named entry in its local header and in the ZIP's directory; the offsets are those of the
    // local header, and the directory has two more bytes in front of them.
    private void Patch(string name, int offset, Func<uint, uint> change, int size = 4)
    {
        byte[] bytes = File.ReadAllBytes(zip);
        byte[] wanted = Encoding.UTF8.GetBytes(name);
        int patched = 0;
        for (int i = 0; i + 30 <= bytes.Length; i++)
        {
            uint signature = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(i));
            bool local = signature == 0x04034B50;
            if (!local && signature != 0x02014B50)
            {
                continue;
            }

            int nameAt = i + (local ? 30 : 46);
            int length = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(i + (local ? 26 : 28)));
            if (nameAt + length > bytes.Length || !bytes.AsSpan(nameAt, length).SequenceEqual(wanted))
            {
                continue;
            }

            Span<byte> field = bytes.AsSpan(i + offset + (local ? 0 : 2), size);
            if (size == 2)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(field, (ushort)change(BinaryPrimitives.ReadUInt16LittleEndian(field)));
            }
            else
            {
                BinaryPrimitives.WriteUInt32LittleEndian(field, change(BinaryPrimitives.ReadUInt32LittleEndian(field)));
            }

            patched++;
        }

        Assert.Equal(2, patched);
        File.WriteAllBytes(zip, bytes);
    }

    private void PatchFlags(string name, uint bits) => Patch(name, 6, flags => flags | bits, size: 2);

    private void PatchCrc(string name) => Patch(name, 14, crc => crc ^ 1);

    private void PatchLength(string name, int by) => Patch(name, 22, length => (uint)(length + by));

    private GraphRestoreCheck Check(GraphRestoreOptions? options = null) => GraphRestore.Check(zip, target, registry, options);

    private GraphRestoreResult Restore(GraphRestoreCheck seen, GraphRestoreOptions? options = null) =>
        GraphRestore.RestoreBackup(seen, Name, registry, options);

    private static string[] Listing(string folder) =>
        [.. Directory.EnumerateFileSystemEntries(folder, "*", SearchOption.AllDirectories)
            .Select(p => Path.GetRelativePath(folder, p).Replace('\\', '/')).Order(StringComparer.Ordinal)];

    private static (RestoreProblemKind, string)[] Problems(GraphRestoreCheck check) =>
        [.. check.Problems.Select(p => (p.Kind, p.Name))];

    private void AssertNothingRestored()
    {
        Assert.Empty(Listing(target));
        Assert.Equal(GraphFileKind.Missing, registry.Read().Kind);
    }

    private static UnixFileMode Mode(string path) =>
        OperatingSystem.IsWindows() ? throw new PlatformNotSupportedException() : File.GetUnixFileMode(path);

    // 1173 AC-9: on a test start's registry a restore is refused before it writes, also with a check that passed on a
    // normal registry.
    [Fact]
    public void TestStart_RefusesTheRestore_WritesNothing()
    {
        WriteZip(new Packed("Plan.md"));
        string other = Path.Combine(parent, "Other");
        PrivateFile.CreateFolder(other);
        Assert.Equal(GraphChangeKind.Done, registry.Register("other", other).Kind);
        byte[] saved = File.ReadAllBytes(registry.FilePath);
        string[] before = Listing(parent);
        GraphRegistry onlyDefault = new GraphRegistry(app) { OnlyDefault = true };

        GraphRestoreCheck refused = GraphRestore.Check(zip, target, onlyDefault, null);
        GraphRestoreCheck passed = Check();
        GraphRestoreResult result = GraphRestore.RestoreBackup(passed, Name, onlyDefault, null);

        Assert.Equal((GraphRestoreKind.FolderRefused, GraphRegistry.OnlyDefaultText), (refused.Kind, refused.Refusal));
        Assert.Equal(GraphRestoreKind.Done, passed.Kind);
        Assert.Equal((GraphRestoreKind.NameRefused, GraphRegistry.OnlyDefaultText), (result.Kind, result.Refusal));
        Assert.Equal(before, Listing(parent));
        Assert.Equal(saved, File.ReadAllBytes(registry.FilePath));
    }

    // AC-1, AC-6: a backup of a graph comes back with the same paths, bytes and modified times (2 seconds, the ZIP's
    // precision), files of unknown name or type and sealed ones included.
    [Fact]
    public void Restore_ABackup_GivesTheSameFiles()
    {
        string root = Path.Combine(parent, "Old");
        string[] files =
        [
            "Plan.md", "Plan/Sub page/Deep.md", "Grüße 日本.md", "Secret.ctxs", "todos.md", "settings.json", "new.json",
            "data.xyz", ".attachments/image.png", ".history/Plan/20261227T080000000Z.md", ".history/Plan/20261227T080000000Z!.md",
            ".history/Secret/20261227T080000000Z.ctxs", ".migrations/todo-logseq", ".hidden", "calendar/calendar-link.txt",
            "empty.md", "ai-costs.jsonl",
        ];
        DateTime modified = new(2026, 3, 4, 5, 6, 8, DateTimeKind.Utc);
        foreach (string file in files)
        {
            string path = Path.Combine(root, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, file == "empty.md" ? "" : file == "settings.json" ? "{\"theme\":\"dark\"}" : "content of " + file + "\r\n\0");
            File.SetLastWriteTimeUtc(path, modified);
        }

        string backups = Path.Combine(parent, "Backups");
        Directory.CreateDirectory(backups);
        GraphBackupResult backup = GraphBackup.WriteBackup(new NoteStore(root), backups, "default", Now, JournalDirectory.RealPaths);
        Assert.Equal(GraphBackupKind.Done, backup.Kind);
        string made = Path.Combine(backups, backup.FileName);

        GraphRestoreCheck check = GraphRestore.Check(made, target, registry);
        Assert.Equal((GraphRestoreKind.Done, files.Length), (check.Kind, check.Files));
        Assert.Equal(files.Sum(f => new FileInfo(Path.Combine(root, f)).Length), check.Bytes);
        Assert.Empty(check.Problems);
        Assert.Empty(Listing(target));

        GraphRestoreResult result = Restore(check);

        Assert.Equal(
            (GraphRestoreKind.Done, files.Length, 0, true, RestoredPaths.None),
            (result.Kind, result.Files, result.LeftOut, result.HasSealed, result.Paths));
        Assert.Equal(Listing(root), Listing(target));
        foreach (string file in files)
        {
            string restored = Path.Combine(target, file);
            Assert.Equal(File.ReadAllBytes(Path.Combine(root, file)), File.ReadAllBytes(restored));
            Assert.InRange((File.GetLastWriteTimeUtc(restored) - modified).TotalSeconds, -2, 2);
        }

        Assert.Equal(GraphFileKind.Missing, registry.Read().Kind);
    }

    // 1110 AC-7, AC-10, AC-19: numbered, backed up, numbered again, restored: the restored folder takes a new prefix, so a
    // number in each of them gives two references; its own markers in another graph's note stay its own.
    [Fact]
    public void Restore_NumbersFromANewSeries()
    {
        const string Theirs = "decision-folder:: 99999999-8888-7777-6666-555555555555";
        Guid own = new("11111111-2222-3333-4444-555555555555");
        string root = Path.Combine(parent, "Source");
        PrivateFile.CreateFolder(root);
        new DecisionFolder("ab12", own, true).Write(root);
        new DecisionNumberFile("ab12", 0, [], new Dictionary<string, IReadOnlyCollection<int>>()).Write(root);
        NumberNote(root, "Plan", "# Plan\n!d one\n");
        File.WriteAllText(Path.Combine(root, "Shared.md"), $"{Theirs}\ntext\n");
        NumberNote(root, "Shared", $"{Theirs}\n?d shared\n");
        string backups = Path.Combine(parent, "Backups");
        Directory.CreateDirectory(backups);
        GraphBackupResult backup = GraphBackup.WriteBackup(new NoteStore(root), backups, "default", Now, JournalDirectory.RealPaths);
        string after = NumberNote(root, "Later", "!d later\n");

        GraphRestoreCheck check = GraphRestore.Check(Path.Combine(backups, backup.FileName), target, registry);
        Assert.Equal(GraphRestoreKind.Done, Restore(check).Kind);

        Assert.False(File.Exists(DecisionNumberFile.PathIn(target)));
        byte[] plan = File.ReadAllBytes(Path.Combine(target, "Plan.md"));
        string restored = NumberNote(target, "Later", "!d later\n");
        Assert.Contains("!d ab12-3 later", after, StringComparison.Ordinal);
        Assert.Contains("!d cd34-3 later", restored, StringComparison.Ordinal);
        DecisionFolder folder = DecisionFolder.Read(target)!;
        Assert.Equal(("cd34", own, "ab12"), (folder.Prefix, folder.Guid, Assert.Single(folder.Earlier)));
        Assert.Equal(plan, File.ReadAllBytes(Path.Combine(target, "Plan.md")));
        TagIndex index = new(target);
        index.Sync(new NoteStore(target));
        Assert.Equal("Shared", index.DecisionByKey("ab12", 2)!.Note);
        Assert.Empty(index.DecisionFolderAliases());
    }

    // Numbers text as the note's new text and writes it, drawing the prefixes ab12 (taken) and cd34; the note's text.
    private static string NumberNote(string root, string name, string text)
    {
        Queue<int> draws = new("ab12cd34".Select(c => DecisionFolder.Alphabet.IndexOf(c, StringComparison.Ordinal)));
        NoteStore store = new(root);
        TagIndex index = new(root);
        DecisionEdits edits = DecisionNumbering.Number(
            index, store, DecisionFolder.Read(root)!, name, text, _ => draws.Dequeue())!;
        File.WriteAllText(Path.Combine(root, name + ".md"), edits.Text);
        return edits.Text;
    }

    // AC-2: a folder that holds something, a hidden file included, is refused in the check and again in the restore.
    [Theory]
    [InlineData("Plan.md")]
    [InlineData(".DS_Store")]
    public void Folder_NotEmpty_Refused(string file)
    {
        WriteZip(new Packed("Plan.md", "new"));
        GraphRestoreCheck seen = Check();
        File.WriteAllText(Path.Combine(target, file), "old");

        Assert.Equal(GraphRestoreKind.FolderNotEmpty, Check().Kind);
        Assert.Equal(GraphRestoreKind.FolderNotEmpty, Restore(seen).Kind);
        Assert.Equal([file], Listing(target));
        Assert.Equal("old", File.ReadAllText(Path.Combine(target, file)));
    }

    // AC-2, AC-12: the folder of a graph, one inside or around it, a missing one, a file and a relative path are
    // refused with the registry's texts before anything is read or written.
    [Fact]
    public void Folder_OfAGraph_Refused()
    {
        WriteZip(new Packed("Plan.md"));
        string used = Path.Combine(parent, "around", "used");
        string inside = Path.Combine(used, "inside");
        PrivateFile.CreateFolder(Path.Combine(parent, "around"));
        PrivateFile.CreateFolder(used);
        Assert.Equal(GraphChangeKind.Done, registry.Register("used", used).Kind);
        PrivateFile.CreateFolder(inside);
        PrivateFile.CreateFolder(Path.Combine(app, "sub"));

        foreach ((string folder, string text) in new[]
        {
            (app, GraphRegistry.OverlapText),
            (Path.Combine(app, "sub"), GraphRegistry.OverlapText),
            (parent, GraphRegistry.OverlapText),
            (used, GraphRegistry.OverlapText),
            (inside, GraphRegistry.OverlapText),
            (Path.Combine(parent, "around"), GraphRegistry.OverlapText),
            (Path.Combine(parent, "gone"), GraphRegistry.MissingText),
            (zip, GraphRegistry.NotFolderText),
            ("New", GraphRegistry.RelativeText),
        })
        {
            GraphRestoreCheck check = GraphRestore.Check(zip, folder, registry);
            Assert.Equal((GraphRestoreKind.FolderRefused, text), (check.Kind, check.Refusal));
        }

        Assert.Empty(Listing(inside));
    }

    // AC-2: a link to an empty folder is refused.
    [Fact]
    public void Folder_Link_Refused()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        WriteZip(new Packed("Plan.md"));
        string link = Path.Combine(parent, "link");
        Directory.CreateSymbolicLink(link, target);

        GraphRestoreCheck check = GraphRestore.Check(zip, link, registry);

        Assert.Equal((GraphRestoreKind.FolderRefused, GraphRegistry.LinkText), (check.Kind, check.Refusal));
        Assert.Empty(Listing(target));
    }

    // AC-3: a damaged entry, an absolute path, a .. path and a link are each named, the rest is restored, and nothing
    // lands outside the folder.
    [Fact]
    public void BadEntries_AreNamed_NothingOutside()
    {
        WriteZip(
            new Packed("Plan.md", "plan"),
            new Packed("Broken.md", "broken"),
            new Packed("/abs.md"),
            new Packed("../out.md"),
            new Packed("a/../../out2.md"),
            new Packed("link.md", "../Context", Attributes: unchecked((int)0xA1FF0000)),
            new Packed("Sub/Page.md", "page"));
        PatchCrc("Broken.md");
        string[] before = Listing(parent);

        GraphRestoreCheck check = Check();

        Assert.Equal(GraphRestoreKind.Done, check.Kind);
        Assert.Equal(
            [
                (RestoreProblemKind.Damaged, "Broken.md"), (RestoreProblemKind.Name, "/abs.md"),
                (RestoreProblemKind.Name, "../out.md"), (RestoreProblemKind.Name, "a/../../out2.md"),
                (RestoreProblemKind.Special, "link.md"),
            ],
            Problems(check));
        Assert.Equal(before, Listing(parent));

        GraphRestoreResult result = Restore(check);

        Assert.Equal((GraphRestoreKind.Done, 2, 5), (result.Kind, result.Files, result.LeftOut));
        Assert.Equal(["Plan.md", "Sub", "Sub/Page.md"], Listing(target));
        Assert.Equal(
            before.Concat(["New/Plan.md", "New/Sub", "New/Sub/Page.md"]).Order(StringComparer.Ordinal), Listing(parent));
    }

    // AC-7: what is not allowed on any system, on both rule sets.
    [Theory]
    [InlineData("")]
    [InlineData("/")]
    [InlineData("/abs.md")]
    [InlineData("\\abs.md")]
    [InlineData("\\\\server\\share\\a.md")]
    [InlineData("C:/a.md")]
    [InlineData("C:\\a.md")]
    [InlineData("..")]
    [InlineData("../a.md")]
    [InlineData("..\\a.md")]
    [InlineData("a/../b.md")]
    [InlineData("a\\..\\b.md")]
    [InlineData("a/./b.md")]
    [InlineData("a//b.md")]
    [InlineData("a/")]
    [InlineData("a\nb.md")]
    [InlineData("a\0b.md")]
    [InlineData("a\u0085b.md")]
    public void Names_NeverAllowed(string path)
    {
        Assert.False(GraphRestore.IsAllowedName(path, windows: false));
        Assert.False(GraphRestore.IsAllowedName(path, windows: true));
    }

    // AC-7: ordinary characters elsewhere, not allowed on Windows.
    [Theory]
    [InlineData("a\\b.md")]
    [InlineData("a<b.md")]
    [InlineData("a>b.md")]
    [InlineData("a:b.md")]
    [InlineData("a\"b.md")]
    [InlineData("a|b.md")]
    [InlineData("a?b.md")]
    [InlineData("a*b.md")]
    [InlineData("a./b.md")]
    [InlineData("b.md ")]
    [InlineData("a /b.md")]
    [InlineData("CON")]
    [InlineData("sub/nul.md")]
    [InlineData("Com1.txt")]
    public void Names_NotAllowedOnWindowsOnly(string path)
    {
        Assert.True(GraphRestore.IsAllowedName(path, windows: false));
        Assert.False(GraphRestore.IsAllowedName(path, windows: true));
    }

    [Theory]
    [InlineData("Plan.md")]
    [InlineData(".history/Plan/20261227T080000000Z!.md")]
    [InlineData("a..b/...c.md")]
    [InlineData("Console/null.md")]
    public void Names_AllowedEverywhere(string path)
    {
        Assert.True(GraphRestore.IsAllowedName(path, windows: false));
        Assert.True(GraphRestore.IsAllowedName(path, windows: true));
    }

    // AC-7: the longest name a ZIP can hold, one folder in the other, is refused before it is taken apart. Only the name
    // rule runs here: the whole check would need gigabytes for it if that rule were missing.
    [Fact]
    public void Names_LongerThanAFileSystemTakes_NeverAllowed()
    {
        string deepest = string.Concat(Enumerable.Repeat("a/", 32767)) + "b";
        Assert.Equal(65535, deepest.Length);
        string longest = string.Concat(Enumerable.Repeat("a/", GraphRestore.MaxNameLength / 2 - 1)) + "bb";
        Assert.Equal(GraphRestore.MaxNameLength, longest.Length);
        string part = new string('p', GraphRestore.MaxPartLength);

        foreach (bool windows in new[] { false, true })
        {
            Assert.False(GraphRestore.IsAllowedName(deepest, windows));
            Assert.False(GraphRestore.IsAllowedName(longest + "b", windows));
            Assert.True(GraphRestore.IsAllowedName(longest, windows));
            Assert.False(GraphRestore.IsAllowedName("a/" + part + "p/b.md", windows));
            Assert.True(GraphRestore.IsAllowedName("a/" + part + "/b.md", windows));
        }
    }

    // AC-7: the check and the restore name such entries and go on with the rest. The deep name is just over the limit and
    // the 65,535 bytes are one part, so the test stays small even without the rule.
    [Fact]
    public void LongNames_AreNamed_TheRestIsRestored()
    {
        string deep = string.Concat(Enumerable.Repeat("a/", GraphRestore.MaxNameLength / 2)) + "b";
        string wide = "d/" + new string('w', 65533);
        WriteZip(new Packed(deep), new Packed(wide), new Packed("Plan.md"));

        GraphRestoreCheck check = Check();

        Assert.Equal([(RestoreProblemKind.Name, deep), (RestoreProblemKind.Name, wide)], Problems(check));
        Assert.Equal(GraphRestoreKind.Done, Restore(check).Kind);
        Assert.Equal(["Plan.md"], Listing(target));
    }

    // AC-7: the options' rule set is the one the check uses.
    [Fact]
    public void Check_UsesTheGivenNameRules()
    {
        WriteZip(new Packed("a?b.md"), new Packed("Plan.md"));

        Assert.Empty(Check(new GraphRestoreOptions { WindowsNames = false }).Problems);
        Assert.Equal([(RestoreProblemKind.Name, "a?b.md")], Problems(Check(new GraphRestoreOptions { WindowsNames = true })));
    }

    // AC-7: links and other special files by their Unix type; no type and a regular file pass.
    [Theory]
    [InlineData(0x0000, false)]
    [InlineData(0x81A4, false)]
    [InlineData(0x01A4, false)]
    [InlineData(0xA1FF, true)]
    [InlineData(0x1180, true)]
    [InlineData(0x2180, true)]
    [InlineData(0x6180, true)]
    [InlineData(0xC180, true)]
    [InlineData(0x41C0, true)]
    public void SpecialFiles_AreNamed(int mode, bool special)
    {
        WriteZip(new Packed("x.md", Attributes: mode << 16), new Packed("Plan.md"));

        Assert.Equal(special ? [(RestoreProblemKind.Special, "x.md")] : [], Problems(Check()));
    }

    // AC-7: what a backup leaves out is never restored, whoever made the ZIP; the same name in a subfolder is a file
    // like any other.
    [Fact]
    public void ExcludedFiles_AreNamed()
    {
        string[] excluded =
        [
            "calendar-link.txt", "Calendar-Link.TXT", "calendar-link.ics", "graphs.json", "context.db", "context.db-wal",
            ".todos.lock", ".ai-costs.lock", ".desktop/lock", ".logs/a/b.log", ".tmp/x.png", ".migrations/todo-logseq-backup/Plan.md",
            ".Plan.md.1.tmp", "Plan/.recovery-1.md", "calendar\u200B-link.txt",
        ];
        WriteZip([.. excluded.Select(e => new Packed(e)), new Packed("sub/calendar-link.txt")]);

        GraphRestoreCheck check = Check(new GraphRestoreOptions { IgnoresCase = _ => false });

        Assert.Equal(excluded.Select(e => (RestoreProblemKind.Excluded, e)), Problems(check));
        Assert.Equal(1, check.Files);
        Restore(check, new GraphRestoreOptions { IgnoresCase = _ => false });
        Assert.Equal(["sub", "sub/calendar-link.txt"], Listing(target));
    }

    // AC-7, AC-8: an allowed folder entry is skipped silently and makes no folder; others are named.
    [Fact]
    public void FolderEntries_AllowedSkipped_OthersNamed()
    {
        WriteZip(
            new Packed("a/"), new Packed("a/"), new Packed("b/", Attributes: 0x41C0 << 16), new Packed("../"), new Packed("/"),
            new Packed("a//"), new Packed("Plan.md"));

        GraphRestoreCheck check = Check();

        Assert.Equal(
            [(RestoreProblemKind.Name, "../"), (RestoreProblemKind.Name, "/"), (RestoreProblemKind.Name, "a//")], Problems(check));
        Restore(check);
        Assert.Equal(["Plan.md"], Listing(target));
    }

    // AC-8: the first of two entries for one file is kept; a file that is another's folder is named, either way round.
    [Fact]
    public void Duplicates_FirstIsKept()
    {
        WriteZip(
            new Packed("Plan.md", "first"), new Packed("Plan.md", "second"), new Packed("a", "file"), new Packed("a/b.md"),
            new Packed("c/d.md", "deep"), new Packed("c", "file"));

        GraphRestoreCheck check = Check();

        Assert.Equal(
            [(RestoreProblemKind.Duplicate, "Plan.md"), (RestoreProblemKind.Duplicate, "a/b.md"), (RestoreProblemKind.Duplicate, "c")],
            Problems(check));
        Assert.Equal(GraphRestoreKind.Done, Restore(check).Kind);
        Assert.Equal(["Plan.md", "a", "c", "c/d.md"], Listing(target));
        Assert.Equal("first", File.ReadAllText(Path.Combine(target, "Plan.md")));
    }

    // AC-8: names differing in case, or only in their Unicode form, are one file where the folder treats them so.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Duplicates_FollowTheFolder(bool one)
    {
        WriteZip(new Packed("Plan.md"), new Packed("PLAN.md"), new Packed("\u00FC.md"), new Packed("u\u0308.md"));

        GraphRestoreCheck check = Check(new GraphRestoreOptions { IgnoresCase = _ => one, ComposesNames = one });

        Assert.Equal(
            one ? [(RestoreProblemKind.Duplicate, "PLAN.md"), (RestoreProblemKind.Duplicate, "u\u0308.md")] : [], Problems(check));
    }

    // AC-9: encrypted, wrong CRC-32, unpackable data and declared sizes that don't fit are each named and not written.
    [Fact]
    public void DamagedEntries_AreNamed()
    {
        string text = string.Concat(Enumerable.Repeat("some words that pack well. ", 50));
        WriteZip(
            new Packed("good.md", text), new Packed("encrypted.md", text), new Packed("crc.md", text),
            new Packed("stored-longer.md", text, Stored: true), new Packed("deflate-longer.md", text),
            new Packed("deflate-shorter.md", text), new Packed("stored-shorter.md", text, Stored: true),
            new Packed("method.md", text));
        PatchFlags("encrypted.md", 1);
        PatchCrc("crc.md");
        PatchLength("stored-longer.md", -10);
        PatchLength("deflate-longer.md", -10);
        PatchLength("deflate-shorter.md", 10);
        PatchLength("stored-shorter.md", 10);
        Patch("method.md", 8, _ => 99, size: 2);

        GraphRestoreCheck check = Check();

        Assert.Equal(
            new[]
            {
                "encrypted.md", "crc.md", "stored-longer.md", "deflate-longer.md", "deflate-shorter.md", "stored-shorter.md",
                "method.md",
            }.Select(n => (RestoreProblemKind.Damaged, n)),
            Problems(check));
        Assert.Equal(1, Restore(check).Files);
        Assert.Equal(["good.md"], Listing(target));
    }

    // AC-9: a file that is no ZIP, one with an unreadable directory, a missing one and a folder are refused.
    [Fact]
    public void NoZip_Refused()
    {
        Assert.Equal(GraphRestoreKind.NotZip, Check().Kind);
        File.WriteAllText(zip, "not a zip");
        Assert.Equal(GraphRestoreKind.NotZip, Check().Kind);
        File.WriteAllBytes(zip, []);
        Assert.Equal(GraphRestoreKind.NotZip, Check().Kind);
        Assert.Equal(GraphRestoreKind.NotZip, GraphRestore.Check(app, target, registry).Kind);

        WriteZip(new Packed("Plan.md"));
        byte[] bytes = File.ReadAllBytes(zip);
        int directory = bytes.AsSpan().LastIndexOf(new byte[] { 0x50, 0x4B, 1, 2 });
        bytes[directory] = 0;
        File.WriteAllBytes(zip, bytes);
        Assert.Equal(GraphRestoreKind.NotZip, Check().Kind);
        AssertNothingRestored();
    }

    // AC-9: with no file left there is nothing to ask.
    [Fact]
    public void NothingLeft_Refused()
    {
        WriteZip();
        Assert.Equal(GraphRestoreKind.NothingToRestore, Check().Kind);
        WriteZip(new Packed("a/"), new Packed("../x.md"), new Packed("Plan.md"));
        PatchCrc("Plan.md");

        GraphRestoreCheck check = Check();

        Assert.Equal(GraphRestoreKind.NothingToRestore, check.Kind);
        Assert.Equal(GraphRestoreKind.NothingToRestore, Restore(check).Kind);
        AssertNothingRestored();
    }

    // AC-4: the limit is 10 GB unpacked, and bytes of damaged entries count too.
    [Fact]
    public void TooLarge_StopsTheCheckAndTheRestore()
    {
        Assert.Equal(10L * 1024 * 1024 * 1024, GraphRestore.DefaultMaxBytes);
        Assert.Equal(GraphRestore.DefaultMaxBytes, new GraphRestoreOptions().MaxBytes);
        WriteZip(new Packed("a.md", "12345"), new Packed("b.md", "67890"));
        GraphRestoreCheck seen = Check(new GraphRestoreOptions { MaxBytes = 10 });
        Assert.Equal((GraphRestoreKind.Done, 10L), (seen.Kind, seen.Bytes));

        GraphRestoreOptions smaller = new GraphRestoreOptions { MaxBytes = 9 };
        Assert.Equal(GraphRestoreKind.TooLarge, Check(smaller).Kind);
        Assert.Equal(GraphRestoreKind.TooLarge, Restore(seen, smaller).Kind);
        PatchCrc("a.md");
        Assert.Equal(GraphRestoreKind.TooLarge, Check(smaller).Kind);
        AssertNothingRestored();
    }

    // AC-4: too little room stops the check and the restore, also when the disk fills up in between or in the middle.
    [Fact]
    public void NoRoom_StopsTheCheckAndTheRestore()
    {
        WriteZip(new Packed("a.md", "12345"), new Packed("sub/b.md", "67890"));
        GraphRestoreCheck seen = Check(new GraphRestoreOptions { FreeSpace = _ => 10 });
        Assert.Equal(GraphRestoreKind.Done, seen.Kind);
        Assert.Equal(GraphRestoreKind.Done, Check(new GraphRestoreOptions { FreeSpace = _ => null }).Kind);

        GraphRestoreOptions full = new GraphRestoreOptions { FreeSpace = _ => 9 };
        Assert.Equal(GraphRestoreKind.NoRoom, Check(full).Kind);
        Assert.Equal(GraphRestoreKind.NoRoom, Restore(seen, full).Kind);

        long free = 10;
        GraphRestoreOptions filling = new GraphRestoreOptions
        {
            FreeSpace = _ => free,
            BeforeEntry = name => free = name == "sub/b.md" ? 4 : free,
        };
        GraphRestoreResult result = Restore(seen, filling);
        Assert.Equal((GraphRestoreKind.NoRoom, false), (result.Kind, result.Remains));
        AssertNothingRestored();
    }

    // The app's own free-space reader answers for a real folder.
    [Fact]
    public void ReadFreeSpace_RealFolder() => Assert.True(GraphRestore.ReadFreeSpace(target) > 0);

    // AC-10: a ZIP that changed since the check restores nothing, whether its list or only an entry's data changed.
    [Fact]
    public void ZipChanged_RestoresNothing()
    {
        WriteZip(new Packed("a.md", "first"), new Packed("sub/b.md", "bytes", Stored: true));
        GraphRestoreCheck seen = Check();

        WriteZip(new Packed("a.md", "other"), new Packed("sub/b.md", "bytes", Stored: true));
        Assert.Equal(GraphRestoreKind.Changed, Restore(seen).Kind);
        File.WriteAllText(zip, "no zip");
        Assert.Equal(GraphRestoreKind.Changed, Restore(seen).Kind);
        File.Delete(zip);
        Assert.Equal(GraphRestoreKind.Changed, Restore(seen).Kind);

        // The same list, but the last entry's data is damaged now: the files before it are deleted again.
        WriteZip(new Packed("a.md", "first"), new Packed("sub/b.md", "bytes", Stored: true));
        byte[] bytes = File.ReadAllBytes(zip);
        bytes[bytes.AsSpan().IndexOf("bytes"u8)] ^= 1;
        File.WriteAllBytes(zip, bytes);
        GraphRestoreResult result = Restore(seen);
        Assert.Equal((GraphRestoreKind.Changed, false), (result.Kind, result.Remains));
        AssertNothingRestored();
    }

    // AC-10: an entry that was damaged in the check and is fine now is a change too.
    [Fact]
    public void ZipRepaired_RestoresNothing()
    {
        WriteZip(new Packed("a.md", "first"), new Packed("b.md", "bytes", Stored: true));
        byte[] good = File.ReadAllBytes(zip);
        byte[] bad = [.. good];
        bad[bad.AsSpan().IndexOf("bytes"u8)] ^= 1;
        File.WriteAllBytes(zip, bad);
        GraphRestoreCheck seen = Check();
        Assert.Single(seen.Problems);
        File.WriteAllBytes(zip, good);

        Assert.Equal(GraphRestoreKind.Changed, Restore(seen).Kind);
        AssertNothingRestored();
    }

    // AC-10: a failed write deletes what the restore created and nothing else.
    [Fact]
    public void WriteFails_DeletesOnlyItsOwn()
    {
        WriteZip(new Packed("a.md"), new Packed("sub/deep/b.md"), new Packed("c.md"));
        GraphRestoreCheck seen = Check();
        string foreign = Path.Combine(target, "sub", "foreign.md");

        GraphRestoreResult failed = Restore(seen, new GraphRestoreOptions
        {
            BeforeWrite = name =>
            {
                if (name == "c.md")
                {
                    throw new IOException("MARKER");
                }
            },
        });
        Assert.Equal((GraphRestoreKind.WriteFailed, false), (failed.Kind, failed.Remains));
        AssertNothingRestored();

        failed = Restore(seen, new GraphRestoreOptions
        {
            BeforeWrite = name =>
            {
                if (name == "c.md")
                {
                    File.WriteAllText(foreign, "not the restore's");
                    throw new UnauthorizedAccessException("MARKER");
                }
            },
        });
        Assert.Equal((GraphRestoreKind.WriteFailed, true), (failed.Kind, failed.Remains));
        Assert.Equal(["sub", "sub/foreign.md"], Listing(target));
        Assert.Equal("not the restore's", File.ReadAllText(foreign));
    }

    // AC-10: a file that appears in the folder meanwhile is never overwritten.
    [Fact]
    public void FileAppears_IsNotOverwritten()
    {
        WriteZip(new Packed("a.md"), new Packed("b.md", "restored"));
        GraphRestoreCheck seen = Check();

        GraphRestoreResult result = Restore(seen, new GraphRestoreOptions
        {
            BeforeEntry = name =>
            {
                if (name == "b.md")
                {
                    File.WriteAllText(Path.Combine(target, "b.md"), "someone else's");
                }
            },
        });

        Assert.Equal(GraphRestoreKind.WriteFailed, result.Kind);
        Assert.Equal(["b.md"], Listing(target));
        Assert.Equal("someone else's", File.ReadAllText(Path.Combine(target, "b.md")));
    }

    // The Rules, AC-10: a link that someone puts into the still open folder after it was found empty is not followed. The
    // free space is asked for between that look and the closing of the folder.
    [Fact]
    public void LinkBeforeTheFolderIsClosed_NothingOutside()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        WriteZip(new Packed("pages/x.md"));
        GraphRestoreCheck seen = Check();
        string outside = Path.Combine(parent, "outside");
        string link = Path.Combine(target, "pages");
        PrivateFile.CreateFolder(outside);

        GraphRestoreResult result = Restore(seen, new GraphRestoreOptions
        {
            FreeSpace = _ =>
            {
                if (!Path.Exists(link))
                {
                    Directory.CreateSymbolicLink(link, outside);
                }

                return null;
            },
        });

        Assert.Equal((GraphRestoreKind.FolderNotEmpty, false), (result.Kind, result.Remains));
        Assert.Empty(Listing(outside));
        Assert.NotNull(new DirectoryInfo(link).LinkTarget);
        Assert.Equal(GraphFileKind.Missing, registry.Read().Kind);
    }

    // The Rules, AC-10: a folder that appears while files are written, a link or a real one, is not written into; what
    // the restore made is deleted and the other's stays.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ForeignFolderWhileWriting_NothingWrittenIntoIt(bool link)
    {
        if (link && OperatingSystem.IsWindows())
        {
            return;
        }

        WriteZip(new Packed("own/a.md"), new Packed("own/b.md"), new Packed("pages/deep/x.md"));
        GraphRestoreCheck seen = Check();
        string outside = Path.Combine(parent, "outside");
        string foreign = Path.Combine(target, "pages");
        PrivateFile.CreateFolder(outside);

        GraphRestoreResult result = Restore(seen, new GraphRestoreOptions
        {
            BeforeEntry = name =>
            {
                if (name != "pages/deep/x.md")
                {
                    return;
                }

                if (link)
                {
                    Directory.CreateSymbolicLink(foreign, outside);
                }
                else
                {
                    Directory.CreateDirectory(foreign);
                }
            },
        });

        Assert.Equal((GraphRestoreKind.WriteFailed, false), (result.Kind, result.Remains));
        Assert.Empty(Listing(outside));
        Assert.Equal(["pages"], Listing(target));
    }

    // AC-8: folders that differ in case only are one folder where the target ignores case.
    [Fact]
    public void Folders_DifferingInCase_AreRestored()
    {
        WriteZip(new Packed("Sub/a.md"), new Packed("sub/b.md"), new Packed("SUB/deep/c.md"));

        GraphRestoreResult result = Restore(Check());

        Assert.Equal((GraphRestoreKind.Done, 3), (result.Kind, result.Files));
        Assert.True(File.Exists(Path.Combine(target, "Sub", "a.md")));
        Assert.True(File.Exists(Path.Combine(target, "sub", "b.md")));
        Assert.True(File.Exists(Path.Combine(target, "SUB", "deep", "c.md")));
    }

    // AC-11: a compact file that is too large with indentation loses the paths too, and Context can still read it.
    [Fact]
    public void Settings_TooLargeIndented_OldPathsAreEmptied()
    {
        WriteZip(new Packed(
            "settings.json",
            "{\"repositories\":[\"/old\"],\"screenshots\":{\"folder\":\"/s\"},\"backup\":{\"folder\":\"/b\"},\"x\":["
                + string.Join(',', Enumerable.Repeat("0", 32000)) + "]}"));

        GraphRestoreResult result = Restore(Check());

        Assert.Equal((GraphRestoreKind.Done, RestoredPaths.Emptied), (result.Kind, result.Paths));
        string path = Path.Combine(target, "settings.json");
        Assert.InRange(new FileInfo(path).Length, 60000, SettingsStore.MaxBytes);
        System.Text.Json.Nodes.JsonObject restored = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        Assert.Equal(["x"], restored.Select(p => p.Key));
        Assert.Equal(32000, restored["x"]!.AsArray().Count);
        SettingsStore settings = new SettingsStore(target);
        Assert.Empty(settings.ReadRepositories());
        Assert.Null(settings.ReadBackup());
    }

    // AC-11: when the file is too large even without indentation, the old paths can't go, so nothing is restored.
    [Fact]
    public void Settings_TooLargeCompact_RestoresNothing()
    {
        // Four bytes each in the ZIP, twelve when written again as \uXXXX\uXXXX.
        string wide = string.Concat(Enumerable.Repeat("\U0001F600", 6000));
        WriteZip(new Packed("a.md", "a"), new Packed("settings.json", "{\"repositories\":[\"/old\"],\"x\":\"" + wide + "\"}"));

        GraphRestoreResult result = Restore(Check());

        Assert.Equal(GraphRestoreKind.WriteFailed, result.Kind);
        Assert.Empty(Directory.GetFileSystemEntries(target));
    }

    // AC-11: the old computer's folder paths go, everything else stays; without one the file keeps its bytes, and an
    // unreadable file is restored as it is.
    [Theory]
    [InlineData(
        "{\"theme\":\"dark\",\"repositories\":[\"/old\"],\"screenshots\":{\"folder\":\"/s\"},\"backup\":{\"folder\":\"/b\"}}",
        "{\"theme\":\"dark\"}", "Emptied")]
    [InlineData("{ \"theme\": \"dark\" }", null, "None")]
    [InlineData("{ broken", null, "Unreadable")]
    public void Settings_OldPathsAreEmptied(string before, string? after, string paths)
    {
        WriteZip(new Packed("settings.json", before), new Packed("sub/settings.json", before));

        GraphRestoreResult result = Restore(Check());

        Assert.Equal((GraphRestoreKind.Done, 2, paths), (result.Kind, result.Files, result.Paths.ToString()));
        string restored = File.ReadAllText(Path.Combine(target, "settings.json"));
        if (after is null)
        {
            Assert.Equal(before, restored);
        }
        else
        {
            Assert.Equal(after, System.Text.Json.Nodes.JsonNode.Parse(restored)!.ToJsonString());
        }

        Assert.Equal(before, File.ReadAllText(Path.Combine(target, "sub", "settings.json")));
        Assert.Equal(["settings.json", "sub", "sub/settings.json"], Listing(target));
    }

    // AC-12: a refused name and the 20-graph limit write nothing.
    [Fact]
    public void Name_Refused_WritesNothing()
    {
        WriteZip(new Packed("Plan.md"));
        GraphRestoreCheck seen = Check();
        string used = Path.Combine(parent, "used");
        PrivateFile.CreateFolder(used);
        registry.Register("Used", used);

        foreach ((string name, string text) in new[]
        {
            ("", GraphRegistry.InvalidNameText), ("a b", GraphRegistry.InvalidNameText),
            ("default", GraphRegistry.ReservedNameText), ("used", GraphRegistry.DuplicateNameText),
        })
        {
            GraphRestoreResult refused = GraphRestore.RestoreBackup(seen, name, registry);
            Assert.Equal((GraphRestoreKind.NameRefused, text), (refused.Kind, refused.Refusal));
        }

        for (int i = 1; i < GraphRegistry.MaxGraphs; i++)
        {
            string folder = Path.Combine(parent, "g" + i);
            PrivateFile.CreateFolder(folder);
            Assert.Equal(GraphChangeKind.Done, registry.Register("g" + i, folder).Kind);
        }

        GraphRestoreCheck full = Check();
        Assert.Equal((GraphRestoreKind.FolderRefused, GraphRegistry.FullText), (full.Kind, full.Refusal));
        Assert.Equal(GraphRegistry.FullText, Restore(seen).Refusal);
        Assert.Empty(Listing(target));
    }

    // AC-12: off Windows the check leaves the picked folder's mode, the restore makes it 0700, folders 0700, files 0600.
    [Fact]
    public void Modes_OwnerOnlyAfterTheRestore()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        const UnixFileMode Open = (UnixFileMode)0b111_101_101;
        const UnixFileMode Closed = (UnixFileMode)0b111_000_000;
        const UnixFileMode File600 = (UnixFileMode)0b110_000_000;
        File.SetUnixFileMode(target, Open);
        WriteZip(new Packed("sub/Plan.md", Attributes: unchecked((int)0x81FF0000)), new Packed("settings.json", "{\"backup\":1}"));

        GraphRestoreCheck seen = Check();
        Assert.Equal(GraphRestoreKind.Done, seen.Kind);
        Assert.Equal(GraphRestoreKind.NameRefused, GraphRestore.RestoreBackup(seen, "a b", registry).Kind);
        Assert.Equal(Open, Mode(target));

        Assert.Equal(GraphRestoreKind.Done, Restore(seen).Kind);

        Assert.Equal(Closed, Mode(target));
        Assert.Equal(Closed, Mode(Path.Combine(target, "sub")));
        Assert.Equal(File600, Mode(Path.Combine(target, "sub", "Plan.md")));
        Assert.Equal(File600, Mode(Path.Combine(target, "settings.json")));
        Assert.Equal(GraphChangeKind.Done, registry.Register(Name, target).Kind);
    }

    [Fact]
    public void Records_ToString_OnlyTheTypeName()
    {
        Assert.Equal("RestoreProblem", new RestoreProblem(RestoreProblemKind.Name, "MARKER").ToString());
        Assert.Equal("RestoreEntry", new RestoreEntry(0, "MARKER", 1, 1, null).ToString());
        Assert.Equal("GraphRestoreCheck", new GraphRestoreCheck(GraphRestoreKind.Done, "MARKER", "MARKER").ToString());
        Assert.Equal("GraphRestoreResult", new GraphRestoreResult(GraphRestoreKind.Done).ToString());
    }

    // The CRC-32 of the ZIP format: its check value, in one piece and in two.
    [Fact]
    public void Crc32_CheckValue()
    {
        Assert.Equal(0xCBF43926u, Crc32.Of("123456789"u8));
        Crc32 parts = default;
        parts.Append("1234"u8);
        parts.Append("56789"u8);
        Assert.Equal(0xCBF43926u, parts.Value);
        Assert.Equal(0u, default(Crc32).Value);
    }
}
