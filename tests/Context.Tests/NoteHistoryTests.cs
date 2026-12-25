namespace Context.Tests;

public sealed class NoteHistoryTests : IDisposable
{
    private static readonly DateTime Start = new DateTime(2026, 10, 29, 9, 0, 0, DateTimeKind.Utc);

    private readonly string parent;
    private readonly string root;
    private readonly NoteStore store;
    private DateTime now = Start;

    public NoteHistoryTests()
    {
        parent = Path.Combine(Path.GetTempPath(), "context-history-" + Guid.NewGuid().ToString("N"));
        root = Path.Combine(parent, "Context");
        Directory.CreateDirectory(root);
        store = new NoteStore(root);
    }

    public void Dispose()
    {
        if (Directory.Exists(parent))
        {
            Directory.Delete(parent, recursive: true);
        }
    }

    // AC-1: a top-level note keeps its versions in <root>/.history/<Title>/, byte for byte.
    [Fact]
    public void Keep_TopLevel_WritesTheBytesUnchanged()
    {
        NoteInfo note = store.Create("Plan");
        byte[] bytes = [0xEF, 0xBB, 0xBF, (byte)'#', (byte)'\r', (byte)'\n'];

        string? id = History().Keep(note.Path, bytes);

        Assert.Equal("20261029T090000000Z", id);
        Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(root, ".history", "Plan", id + ".md")));
    }

    // AC-1: a subpage's versions sit next to it, in <its folder>/.history/<Title>/.
    [Fact]
    public void Keep_Subpage_WritesNextToTheNote()
    {
        store.Create("Work");
        store.CreateChild("Work", "Projects");
        NoteInfo note = store.CreateChild("Work/Projects", "N");

        string? id = History().Keep(note.Path, "old\n"u8.ToArray());

        Assert.True(File.Exists(Path.Combine(root, "Work", "Projects", ".history", "N", id + ".md")));
    }

    // AC-1: the same bytes as the newest version write nothing.
    [Fact]
    public void Keep_SameAsNewest_WritesNothing()
    {
        NoteInfo note = store.Create("Plan");
        NoteHistory history = History();
        history.Keep(note.Path, "a\n"u8.ToArray());
        now = now.AddSeconds(1);

        Assert.Null(history.Keep(note.Path, "a\n"u8.ToArray()));
        Assert.Single(history.Versions(note));
    }

    // AC-2: two versions in the same millisecond get -1, -2; nothing is overwritten.
    [Fact]
    public void Keep_SameMillisecond_CountsUp()
    {
        NoteInfo note = store.Create("Plan");
        NoteHistory history = History();

        string? first = history.Keep(note.Path, "a"u8.ToArray());
        string? second = history.Keep(note.Path, "b"u8.ToArray());
        string? third = history.Keep(note.Path, "c"u8.ToArray());

        Assert.Equal("20261029T090000000Z", first);
        Assert.Equal("20261029T090000000Z-1", second);
        Assert.Equal("20261029T090000000Z-2", third);
        Assert.Equal(["20261029T090000000Z-2", "20261029T090000000Z-1", "20261029T090000000Z"], history.Versions(note).Select(v => v.Id));
        Assert.Equal("a"u8.ToArray(), File.ReadAllBytes(Path.Combine(root, ".history", "Plan", first + ".md")));
    }

    // AC-2: a version file only the owner can read and write.
    [Fact]
    public void Keep_File_IsPrivate()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        NoteInfo note = store.Create("Plan");
        string? id = History().Keep(note.Path, "a"u8.ToArray());

        Assert.Equal(
            UnixFileMode.UserRead | UnixFileMode.UserWrite,
            File.GetUnixFileMode(Path.Combine(root, ".history", "Plan", id + ".md")));
    }

    // AC-3: at most 50 versions; the oldest go first.
    [Fact]
    public void Keep_OverFifty_RemovesTheOldest()
    {
        NoteInfo note = store.Create("Plan");
        NoteHistory history = History();
        for (int i = 0; i < 52; i++)
        {
            history.Keep(note.Path, System.Text.Encoding.UTF8.GetBytes("v" + i));
            now = now.AddSeconds(1);
        }

        IReadOnlyList<NoteVersion> versions = history.Versions(note);
        Assert.Equal(NoteHistory.MaxVersionsPerNote, versions.Count);
        Assert.Equal(Start.AddSeconds(51), versions[0].SavedUtc);
        Assert.Equal(Start.AddSeconds(2), versions[^1].SavedUtc);
    }

    // AC-3: at most 25 MB in total; the version just written is never removed, even when it alone is large.
    [Fact]
    public void Keep_OverTheByteCap_RemovesTheOldest_NeverTheNewOne()
    {
        NoteInfo note = store.Create("Plan");
        NoteHistory history = History();
        byte[] big = new byte[5 * 1024 * 1024];
        for (int i = 0; i < 6; i++)
        {
            big[0] = (byte)i;
            history.Keep(note.Path, big);
            now = now.AddSeconds(1);
        }

        IReadOnlyList<NoteVersion> versions = history.Versions(note);
        Assert.Equal(5, versions.Count);
        Assert.Equal(Start.AddSeconds(5), versions[0].SavedUtc);
        Assert.True(versions.Sum(v => v.Length) <= NoteHistory.MaxBytesPerNote);
    }

    // AC-4: a file named .history blocks the version, so nothing is written.
    [Fact]
    public void Keep_HistoryIsAFile_Throws()
    {
        NoteInfo note = store.Create("Plan");
        File.WriteAllText(Path.Combine(root, ".history"), "x");

        Assert.Throws<NoteHistoryException>(() => History().Keep(note.Path, "a"u8.ToArray()));
        Assert.Equal("x", File.ReadAllText(Path.Combine(root, ".history")));
    }

    // AC-4: a .history that is a link is never followed.
    [Fact]
    public void Keep_HistoryIsALink_Throws_AndWritesNothing()
    {
        NoteInfo note = store.Create("Plan");
        string elsewhere = Path.Combine(parent, "elsewhere");
        Directory.CreateDirectory(Path.Combine(elsewhere, "Plan"));
        Directory.CreateSymbolicLink(Path.Combine(root, ".history"), elsewhere);

        Assert.Throws<NoteHistoryException>(() => History().Keep(note.Path, "a"u8.ToArray()));
        Assert.Empty(Directory.EnumerateFiles(elsewhere, "*", SearchOption.AllDirectories));
        Assert.Throws<NoteHistoryException>(() => History().Versions(note));
        Assert.False(History().TryRead(note, "20261029T090000000Z", out _));
    }

    // AC-4: Versions lists only regular files with a valid name; a link to a file is left out.
    [Fact]
    public void Versions_OnlyValidRegularFiles()
    {
        NoteInfo note = store.Create("Plan");
        string folder = Path.Combine(root, ".history", "Plan");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "20261029T090000000Z.md"), "ok");
        File.WriteAllText(Path.Combine(folder, "notes.md"), "x");
        File.WriteAllText(Path.Combine(folder, "20261329T090000000Z.md"), "x");
        File.WriteAllText(Path.Combine(folder, "20261029T090000000Z-0.md"), "x");
        File.WriteAllText(Path.Combine(parent, "target.md"), "x");
        File.CreateSymbolicLink(Path.Combine(folder, "20261029T100000000Z.md"), Path.Combine(parent, "target.md"));
        Directory.CreateDirectory(Path.Combine(folder, "20261029T110000000Z.md"));

        Assert.Equal(["20261029T090000000Z"], History().Versions(note).Select(v => v.Id));
        Assert.False(History().TryRead(note, "20261029T100000000Z", out _));
    }

    // AC-4: a sealed version needs a title that passes ValidateTitle; a plain note lists no sealed versions.
    [Fact]
    public void Versions_Sealed_NeedAValidTitle()
    {
        File.WriteAllBytes(Path.Combine(root, "Plan.ctxs"), [1]);
        NoteInfo note = new NoteInfo("Plan", DateTime.Now, Path.Combine(root, "Plan.ctxs"));
        string folder = Path.Combine(root, ".history", "Plan");
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "20261029T090000000Z~Old.ctxs"), [2]);
        File.WriteAllBytes(Path.Combine(folder, "20261029T100000000Z~.bad.ctxs"), [3]);
        File.WriteAllBytes(Path.Combine(folder, "20261029T110000000Z.md"), [4]);

        IReadOnlyList<NoteVersion> versions = History().Versions(note);

        NoteVersion only = Assert.Single(versions);
        Assert.Equal("Old", only.SealedTitle);
        Assert.True(History().TryRead(note, only.Id, out byte[]? bytes));
        Assert.Equal([2], bytes);
    }

    // AC-4: Keep refuses an invalid sealed title and writes nothing.
    [Fact]
    public void Keep_InvalidSealedTitle_Throws_AndWritesNothing()
    {
        File.WriteAllBytes(Path.Combine(root, "Plan.ctxs"), [1]);

        Assert.Throws<ArgumentException>(() => History().Keep(Path.Combine(root, "Plan.ctxs"), [1], "a/b"));
        Assert.False(Directory.Exists(Path.Combine(root, ".history")));
    }

    // AC-7: a sealed version keeps the bytes under <id>~<title>.ctxs.
    [Fact]
    public void Keep_Sealed_WritesIdAndTitle()
    {
        string path = Path.Combine(root, "Plan.ctxs");
        File.WriteAllBytes(path, [1]);

        string? id = History().Keep(path, [9, 8], "Plan");

        Assert.Equal([9, 8], File.ReadAllBytes(Path.Combine(root, ".history", "Plan", id + "~Plan.ctxs")));
    }

    // AC-6: RemoveHistory removes one kind, then the folders it emptied.
    [Fact]
    public void RemoveHistory_OneKind_ThenEmptyFolders()
    {
        NoteInfo note = store.Create("Plan");
        NoteHistory history = History();
        history.Keep(note.Path, "a"u8.ToArray());
        history.KeepSealedCopy(note.Path, "20261029T080000000Z", "Plan", [1]);

        history.RemoveHistory(note.Path, ".md");
        Assert.Equal(["20261029T080000000Z~Plan.ctxs"], Directory.GetFiles(Path.Combine(root, ".history", "Plan")).Select(Path.GetFileName));

        history.RemoveHistory(note.Path, ".ctxs");
        Assert.False(Directory.Exists(Path.Combine(root, ".history")));
    }

    // AC-6: an unknown file in the history folder keeps it.
    [Fact]
    public void RemoveHistory_OtherFile_KeepsTheFolder()
    {
        NoteInfo note = store.Create("Plan");
        History().Keep(note.Path, "a"u8.ToArray());
        File.WriteAllText(Path.Combine(root, ".history", "Plan", "readme.txt"), "mine");

        History().RemoveHistory(note.Path);

        Assert.Equal(["readme.txt"], Directory.GetFiles(Path.Combine(root, ".history", "Plan")).Select(Path.GetFileName));
    }

    // AC-9: a sealed copy keeps the id it is given and never overwrites.
    [Fact]
    public void KeepSealedCopy_KeepsTheId_NeverOverwrites()
    {
        NoteInfo note = store.Create("Plan");

        string path = History().KeepSealedCopy(note.Path, "20261028T070000000Z-3", "Plan", [5]);

        Assert.Equal(Path.Combine(root, ".history", "Plan", "20261028T070000000Z-3~Plan.ctxs"), path);
        Assert.Throws<NoteHistoryException>(() => History().KeepSealedCopy(note.Path, "20261028T070000000Z-3", "Plan", [6]));
        Assert.Equal([5], File.ReadAllBytes(path));
        Assert.Throws<ArgumentException>(() => History().KeepSealedCopy(note.Path, "yesterday", "Plan", [6]));
    }

    // 972 AC-6: on macOS a note path in the other Unicode form from the root passes the inside guard and writes a
    // version, as the root's own spelling does.
    [Theory]
    [InlineData("Caf\u00e9", "Cafe\u0301")]
    [InlineData("Cafe\u0301", "Caf\u00e9")]
    public void Keep_OtherUnicodeForm_OnMacOS_WritesAVersion(string rootName, string otherName)
    {
        if (!OperatingSystem.IsMacOS())
        {
            return;
        }

        string accented = Path.Combine(parent, rootName);
        NoteStore notes = new NoteStore(accented);
        NoteInfo note = notes.Create("Plan");
        NoteHistory history = new NoteHistory(notes, () => now);

        string? own = history.Keep(note.Path, "a"u8.ToArray());
        now = now.AddMinutes(1);
        string? other = history.Keep(Path.Combine(parent, otherName, "Plan.md"), "b"u8.ToArray());

        Assert.NotNull(own);
        Assert.NotNull(other);
        Assert.Equal("b"u8.ToArray(), File.ReadAllBytes(Path.Combine(accented, ".history", "Plan", other + ".md")));
    }

    // 972 AC-6: with IgnoresNormalization false the other form is outside, so the inside guard refuses it, on every OS.
    [Theory]
    [InlineData("Caf\u00e9", "Cafe\u0301")]
    [InlineData("Cafe\u0301", "Caf\u00e9")]
    public void Keep_OtherUnicodeForm_KeepsNormalization_Throws(string rootName, string otherName)
    {
        string accented = Path.Combine(parent, rootName);
        NoteStore notes = new NoteStore(accented) { IgnoresNormalization = () => false, IgnoresCase = _ => false };
        notes.Create("Plan");
        NoteHistory history = new NoteHistory(notes, () => now);

        Assert.Throws<NoteHistoryException>(() => history.Keep(Path.Combine(parent, otherName, "Plan.md"), "a"u8.ToArray()));
        Assert.False(Directory.Exists(Path.Combine(accented, ".history")));
    }

    // AC-1: a path outside the data folder is refused.
    [Fact]
    public void Keep_OutsideTheDataFolder_Throws()
    {
        string outside = Path.Combine(parent, "Other.md");
        File.WriteAllText(outside, "x");

        Assert.Throws<NoteHistoryException>(() => History().Keep(outside, "a"u8.ToArray()));
        Assert.False(Directory.Exists(Path.Combine(parent, ".history")));
    }

    // 203 AC-10: KeptWithin is true only while the newest version of the note's own kind is younger than the gap.
    [Fact]
    public void KeptWithin_NewestVersionAgainstTheGap()
    {
        NoteInfo note = store.Create("Plan");
        NoteHistory history = History();
        TimeSpan gap = TimeSpan.FromMinutes(5);
        Assert.False(history.KeptWithin(note.Path, gap));

        history.Keep(note.Path, "a\n"u8.ToArray());
        now = Start.AddMinutes(4).AddSeconds(59);
        Assert.True(history.KeptWithin(note.Path, gap));
        now = Start.AddMinutes(5);
        Assert.False(history.KeptWithin(note.Path, gap));
        now = Start.AddMinutes(-1);
        Assert.False(history.KeptWithin(note.Path, gap));
    }

    // 203 AC-10: a broken .history is a NoteHistoryException, as for Versions.
    [Fact]
    public void KeptWithin_BrokenHistory_Throws()
    {
        NoteInfo note = store.Create("Plan");
        File.WriteAllText(Path.Combine(root, ".history"), "in the way");

        Assert.Throws<NoteHistoryException>(() => History().KeptWithin(note.Path, TimeSpan.FromMinutes(5)));
    }

    private NoteHistory History() => new NoteHistory(store, () => now);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SameStem_PrunesAndDeletesOnlyTheSelectedKind(bool deleteSealed)
    {
        NoteInfo plain = store.Create("Plan");
        string sealedPath = Path.ChangeExtension(plain.Path, NoteStore.SensitiveExtension);
        File.WriteAllBytes(sealedPath, [7]);
        NoteInfo sensitive = Assert.Single(store.ListSensitive());
        NoteHistory history = History();
        string sealedId = Assert.IsType<string>(history.Keep(sealedPath, [8], plain.Name));
        for (int i = 0; i <= NoteHistory.MaxVersionsPerNote; i++)
        {
            now = now.AddSeconds(1);
            history.Keep(plain.Path, [(byte)i]);
        }
        Assert.Equal(NoteHistory.MaxVersionsPerNote, history.Versions(plain).Count);
        Assert.True(history.TryRead(sensitive, sealedId, out byte[]? version));
        Assert.Equal(new byte[] { 8 }, version);
        Assert.Throws<IOException>(() => store.Rename(plain.Reference, "Other"));
        if (deleteSealed)
        {
            Assert.True(store.DeleteSensitive(sensitive.Reference, removeHistory: true));
            Assert.Equal(NoteHistory.MaxVersionsPerNote, history.Versions(plain).Count);
            Assert.Empty(history.Versions(sensitive));
        }
        else
        {
            Assert.True(store.Delete(plain.Reference, removeHistory: true));
            Assert.Empty(history.Versions(plain));
            Assert.True(history.TryRead(sensitive, sealedId, out version));
            Assert.Equal(new byte[] { 8 }, version);
        }
    }

    // PR #7 review: where the file system ignores case, plan.md and Plan.ctxs share .history/Plan, so a stem that
    // differs only in case still owns its kind of versions and deleting the other note keeps them. Where case
    // matters, each spelling has its own folder and the same outcome holds.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CaseVariantStem_OwnsItsVersions(bool deleteSealed)
    {
        NoteInfo plain = store.Create("plan");
        string sealedPath = Path.Combine(root, "Plan" + NoteStore.SensitiveExtension);
        File.WriteAllBytes(sealedPath, [7]);
        NoteInfo sensitive = Assert.Single(store.ListSensitive());
        NoteHistory history = History();
        string sealedId = Assert.IsType<string>(history.Keep(sealedPath, [8], "Plan"));
        now = now.AddSeconds(1);
        Assert.IsType<string>(history.Keep(plain.Path, [9]));
        // Where case is ignored both spellings share one history folder; elsewhere each has its own. Either way
        // each note owns only its kind of versions.
        Assert.Equal(NoteStore.NameIgnoresCase(root, "plan.md") ? 1 : 2,
            Directory.GetDirectories(Path.Combine(root, NoteHistory.FolderName)).Length);

        if (deleteSealed)
        {
            Assert.True(store.DeleteSensitive(sensitive.Reference, removeHistory: true, out IReadOnlyList<string> left));
            Assert.Empty(left);
            Assert.Single(history.Versions(plain));
        }
        else
        {
            Assert.True(store.Delete(plain.Reference, removeHistory: true));
            Assert.True(history.TryRead(sensitive, sealedId, out byte[]? version));
            Assert.Equal(new byte[] { 8 }, version);
        }
    }

    // PR #7 review: a sensitive note deleted with its history also loses the plain versions it kept before it was
    // sealed, when no plain note with that stem owns them.
    [Fact]
    public void DeleteSensitive_RemoveHistory_RemovesFormerPlainVersions()
    {
        string sealedPath = Path.Combine(root, "Plan" + NoteStore.SensitiveExtension);
        File.WriteAllBytes(sealedPath, [7]);
        NoteInfo sensitive = Assert.Single(store.ListSensitive());
        Assert.IsType<string>(History().Keep(sealedPath, [8], "Plan"));
        string plainVersion = WritePlainVersion("Plan", "20261028T090000000Z");

        Assert.True(store.DeleteSensitive(sensitive.Reference, removeHistory: true, out IReadOnlyList<string> left));

        Assert.Empty(left);
        Assert.False(File.Exists(plainVersion));
        Assert.False(File.Exists(sealedPath));
        Assert.False(Directory.Exists(Path.Combine(root, NoteHistory.FolderName)));
    }

    // PR #7 review: a former plain version that can't be removed is reported, so the delete is not a plain Done.
    [Fact]
    public void DeleteSensitive_PlainVersionCantGo_ReportsIt()
    {
        if (!FileHold.Blocks)
        {
            // Running as root: a read-only folder doesn't stop the delete, so this can't be set up here.
            return;
        }

        string sealedPath = Path.Combine(root, "Plan" + NoteStore.SensitiveExtension);
        File.WriteAllBytes(sealedPath, [7]);
        NoteInfo sensitive = Assert.Single(store.ListSensitive());
        string plainVersion = WritePlainVersion("Plan", "20261028T090000000Z");

        IReadOnlyList<string> left;
        using (FileHold.HoldOpen(plainVersion))
        {
            Assert.True(store.DeleteSensitive(sensitive.Reference, removeHistory: true, out left));
        }

        Assert.Equal([plainVersion], left);
        Assert.True(File.Exists(plainVersion));
        Assert.False(File.Exists(sealedPath));
    }

    // PR #7 review: a plain note deleted with its history also loses the sealed versions it kept as a former sensitive
    // note, when no sensitive note with that stem owns them.
    [Fact]
    public void Delete_RemoveHistory_RemovesFormerSealedVersions()
    {
        NoteInfo plain = store.Create("Plan");
        string sealedVersion = Path.Combine(NoteHistory.FolderFor(plain.Path), NoteHistory.FileName("20261028T090000000Z", "Plan"));
        Directory.CreateDirectory(Path.GetDirectoryName(sealedVersion)!);
        File.WriteAllBytes(sealedVersion, [8]);
        string plainVersion = WritePlainVersion("Plan", "20261028T100000000Z");

        Assert.True(store.Delete(plain.Reference, removeHistory: true));

        Assert.False(File.Exists(sealedVersion));
        Assert.False(File.Exists(plainVersion));
        Assert.False(Directory.Exists(Path.Combine(root, NoteHistory.FolderName)));
    }

    // 876 AC-1 / AC-5: a notes folder whose case rule differs from its parent's (faked through the probe hook) decides
    // by its own rule whether a name differing only in case owns the history folder, and the probe gets that folder and
    // the case-variant name in it.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CaseVariantName_OwnerFollowsTheNotesFolderRule(bool notesIgnoresCase)
    {
        string notes = Path.Combine(root, "notes");
        Directory.CreateDirectory(notes);
        File.WriteAllBytes(Path.Combine(notes, "plan.md"), [1]);
        File.WriteAllBytes(Path.Combine(notes, "Plan" + NoteStore.SensitiveExtension), [2]);
        List<(string Folder, string Name)> asked = [];
        using IDisposable probe = NoteHistory.UseCaseProbe((folder, name) =>
        {
            asked.Add((folder, name));
            return folder == notes ? notesIgnoresCase : !notesIgnoresCase;
        });

        Assert.Equal(notesIgnoresCase, NoteHistory.HasSameStemNote(Path.Combine(notes, "plan.md"), NoteStore.SensitiveExtension));
        Assert.Equal([(notes, "Plan" + NoteStore.SensitiveExtension)], asked);

        asked.Clear();
        string sealedPath = Path.Combine(notes, "Plan" + NoteStore.SensitiveExtension);
        if (notesIgnoresCase)
        {
            Assert.Throws<NoteHistoryException>(() => NoteHistory.RequirePlainOwner(sealedPath, null));
        }
        else
        {
            NoteHistory.RequirePlainOwner(sealedPath, null);
        }

        Assert.Equal([(notes, "plan.md")], asked);
    }

    // 876 AC-2: on Windows a real notes folder made case-sensitive with fsutil, under a parent that ignores case, is
    // judged by its own rule. Elsewhere such a folder can't be made without root, so the test returns early.
    [Fact]
    public void CaseSensitiveNotesFolder_OnWindows_FollowsItsOwnRule()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        string notes = Path.Combine(root, "notes");
        Directory.CreateDirectory(notes);
        System.Diagnostics.ProcessStartInfo start = new System.Diagnostics.ProcessStartInfo("fsutil")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add("file");
        start.ArgumentList.Add("setCaseSensitiveInfo");
        start.ArgumentList.Add(notes);
        start.ArgumentList.Add("enable");
        using (System.Diagnostics.Process fsutil = System.Diagnostics.Process.Start(start)!)
        {
            string output = fsutil.StandardOutput.ReadToEnd() + fsutil.StandardError.ReadToEnd();
            fsutil.WaitForExit();
            Assert.True(fsutil.ExitCode == 0, "fsutil failed (" + fsutil.ExitCode + "): " + output);
        }

        File.WriteAllBytes(Path.Combine(notes, "plan.md"), [1]);
        File.WriteAllBytes(Path.Combine(notes, "Plan" + NoteStore.SensitiveExtension), [2]);

        Assert.True(NoteStore.FolderIgnoresCase(notes));
        Assert.False(NoteStore.NameIgnoresCase(notes, "Plan" + NoteStore.SensitiveExtension));
        Assert.False(NoteHistory.HasSameStemNote(Path.Combine(notes, "plan.md"), NoteStore.SensitiveExtension));
    }

    // 876 AC-3: RequirePlainOwner probes once for three case variants, whatever the answer.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RequirePlainOwner_ProbesAtMostOncePerCall(bool ignoresCase)
    {
        string notes = Path.Combine(root, "notes");
        int calls = 0;
        using IDisposable probe = NoteHistory.UseCaseProbe((_, _) =>
        {
            calls++;
            return ignoresCase;
        });
        using ListingEdit edit = new ListingEdit(notes, ["Plan.md", "PLAN.md", "pLan.md"]);
        string notePath = Path.Combine(notes, "plan" + NoteStore.SensitiveExtension);

        if (ignoresCase)
        {
            Assert.Throws<NoteHistoryException>(() => NoteHistory.RequirePlainOwner(notePath, edit));
        }
        else
        {
            NoteHistory.RequirePlainOwner(notePath, edit);
        }

        Assert.Equal(1, calls);
    }

    // 876 AC-3 / AC-5: on disk HasSameStemNote probes at most once for the case variants the file system allows, and
    // not at all when no name differs from the stem only in case.
    [Fact]
    public void HasSameStemNote_ProbesAtMostOncePerCall()
    {
        string notes = Path.Combine(root, "notes");
        Directory.CreateDirectory(notes);
        File.WriteAllBytes(Path.Combine(notes, "Plan" + NoteStore.SensitiveExtension), [1]);
        int created = 0;
        foreach (string variant in new[] { "plan.md", "PLAN.md", "pLan.md" })
        {
            try
            {
                using FileStream stream = new FileStream(Path.Combine(notes, variant), FileMode.CreateNew);
                created++;
            }
            catch (IOException)
            {
                // The file system ignores case here, so this variant is the one already made.
            }
        }

        int calls = 0;
        using IDisposable probe = NoteHistory.UseCaseProbe((_, _) =>
        {
            calls++;
            return false;
        });

        Assert.False(NoteHistory.HasSameStemNote(Path.Combine(notes, "Plan" + NoteStore.SensitiveExtension), ".md"));
        Assert.True(created > 0);
        Assert.Equal(1, calls);
    }

    // 876 AC-3 / AC-5: with no case variant of the stem in the folder the probe is never asked.
    [Fact]
    public void HasSameStemNote_NoCaseVariant_NeverProbes()
    {
        string notes = Path.Combine(root, "notes");
        Directory.CreateDirectory(notes);
        File.WriteAllBytes(Path.Combine(notes, "Plan" + NoteStore.SensitiveExtension), [1]);
        File.WriteAllBytes(Path.Combine(notes, "Other.md"), [2]);
        File.WriteAllBytes(Path.Combine(notes, "plan.txt"), [3]);
        int calls = 0;
        using IDisposable probe = NoteHistory.UseCaseProbe((_, _) =>
        {
            calls++;
            return true;
        });

        Assert.False(NoteHistory.HasSameStemNote(Path.Combine(notes, "Plan" + NoteStore.SensitiveExtension), ".md"));
        NoteHistory.RequirePlainOwner(Path.Combine(notes, "Other.md"), null);
        Assert.Equal(0, calls);
    }

    // 876 AC-3: an edit that lists fixed file names in one folder; every other member throws.
    private sealed class ListingEdit : NoteFileEdit
    {
        private readonly string listed;
        private readonly string[] names;

        public ListingEdit(string listed, string[] names)
        {
            this.listed = listed;
            this.names = names;
        }

        public override IReadOnlyList<NoteFileEntry> List(string folder) =>
            folder == listed ? names.Select(name => new NoteFileEntry(name, false, 1)).ToList() : throw new NotSupportedException();
        public override void Expect(string path, bool directory = false) => throw new NotSupportedException();
        public override byte[] Read(string path, long limit) => throw new NotSupportedException();
        public override byte[] ReadOriginal(string path, long limit, string? ownerPath = null) => throw new NotSupportedException();
        public override void RequireResolvedHistory(string folder) => throw new NotSupportedException();
        public override void EnsureFolder(string path) => throw new NotSupportedException();
        public override void WriteNew(string path, byte[] bytes) => throw new NotSupportedException();
        public override void Reserve(string path) => throw new NotSupportedException();
        public override void PublishNote(string from, string to, byte[]? rewritten) => throw new NotSupportedException();
        public override void Relocate(string from, string to, bool directory = false) => throw new NotSupportedException();
        public override void Discard(string path) => throw new NotSupportedException();
        public override void Verify() => throw new NotSupportedException();
        public override void Commit() => throw new NotSupportedException();
        public override void RemoveEmpty(string folder) => throw new NotSupportedException();
        public override void Dispose()
        {
        }
    }

    private string WritePlainVersion(string stem, string id)
    {
        string path = Path.Combine(root, NoteHistory.FolderName, stem, NoteHistory.FileName(id, null));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, [9]);
        return path;
    }

    // Job 895 AC-2, AC-6: a note with a Windows device name lists no version, even with a valid version file.
    [Fact]
    public void Versions_DeviceNamedNote_ListsNone()
    {
        string device = Path.Combine(root, "con.md");
        try
        {
            DeviceFile.Write(device, "# con\n");
            string folder = Directory.CreateDirectory(Path.Combine(root, NoteHistory.FolderName, "con")).FullName;
            File.WriteAllText(Path.Combine(folder, "20261029T090000000Z.md"), "earlier");

            Assert.Empty(store.List());
            Assert.Empty(History().Versions(new NoteInfo("con", Start, device)));
        }
        finally
        {
            DeviceFile.Delete(device);
        }
    }
}
