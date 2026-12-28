using System.Text;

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
        history.KeepSealedCopy(note.Path, Plain("20261029T080000000Z"), "Plan", [1]);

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

        string path = History().KeepSealedCopy(note.Path, Plain("20261028T070000000Z-3"), "Plan", [5]);

        Assert.Equal(Path.Combine(root, ".history", "Plan", "20261028T070000000Z-3~Plan.ctxs"), path);
        Assert.Throws<NoteHistoryException>(() => History().KeepSealedCopy(note.Path, Plain("20261028T070000000Z-3"), "Plan", [6]));
        Assert.Equal([5], File.ReadAllBytes(path));
        Assert.Throws<ArgumentException>(() => History().KeepSealedCopy(note.Path, Plain("yesterday"), "Plan", [6]));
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

    // 1085 AC-1: a protected version stays when more than 50 newer versions are kept.
    [Fact]
    public void Protect_SurvivesMoreThan50NewerVersions()
    {
        NoteInfo note = store.Create("Plan");
        NoteHistory history = History();
        string id = history.Keep(note.Path, "first"u8.ToArray())!;
        Assert.Equal(VersionChange.Done, history.ProtectVersion(note, id, "Start", out _));

        KeepMany(history, note, 55);

        NoteVersion first = Assert.Single(history.Versions(note), v => v.Protected);
        Assert.Equal((id, "Start"), (first.Id, first.Name));
        Assert.True(history.TryRead(note, first.Id, out byte[]? bytes));
        Assert.Equal("first"u8.ToArray(), bytes);
        Assert.Equal(50, history.Versions(note).Count(v => !v.Protected));
    }

    // 1085 AC-2: protected versions don't count against the 50 versions.
    [Fact]
    public void Protect_DoesNotCountAgainstTheVersionLimit()
    {
        NoteInfo note = store.Create("Plan");
        NoteHistory history = History();
        KeepMany(history, note, 50);
        foreach (NoteVersion version in history.Versions(note))
        {
            Assert.Equal(VersionChange.Done, history.ProtectVersion(note, version.Id, null, out _));
        }

        KeepMany(history, note, 50);

        Assert.Equal((50, 50), Counts(history, note));
    }

    // 1085 AC-2: protected versions don't count against the 25 MB either; unprotected ones still do.
    [Fact]
    public void Protect_DoesNotCountAgainstTheByteLimit()
    {
        NoteInfo note = store.Create("Plan");
        for (int i = 0; i < 4; i++)
        {
            WriteLarge($"2026102{i}T080000000Z!.md");
        }
        for (int i = 4; i < 7; i++)
        {
            WriteLarge($"2026102{i}T080000000Z.md");
        }

        History().Keep(note.Path, "small"u8.ToArray());
        Assert.Equal((4, 4), Counts(History(), note));

        now = now.AddMinutes(1);
        History().Keep(note.Path, new byte[2 * 1024 * 1024]);
        Assert.Equal((4, 4), Counts(History(), note));
        Assert.DoesNotContain(History().Versions(note), v => v.Id == "20261024T080000000Z");
    }

    // 1085 AC-3: the 51st protection is refused and changes no file; after one protection is removed it works.
    [Fact]
    public void Protect_The51st_IsRefusedUntilOneIsRemoved()
    {
        NoteInfo note = store.Create("Plan");
        NoteHistory history = History();
        WriteProtected(50);
        string id = history.Keep(note.Path, "one more"u8.ToArray())!;
        string[] before = VersionNames();

        Assert.Equal(VersionChange.LimitReached, history.ProtectVersion(note, id, null, out NoteVersion? changed));
        Assert.Null(changed);
        Assert.Equal(before, VersionNames());

        Assert.Equal(VersionChange.Done, history.UnprotectVersion(note, "20260101T000000000Z", out changed));
        Assert.False(changed!.Protected);
        Assert.Equal(VersionChange.Done, history.ProtectVersion(note, id, null, out changed));
        Assert.True(changed!.Protected);
        Assert.Equal((50, 1), Counts(history, note));
    }

    // 1085 AC-7: removing a protection deletes nothing, even with 50 others; the next kept version applies the limit.
    [Fact]
    public void Unprotect_DeletesNothing_TheNextKeepPrunes()
    {
        NoteInfo note = store.Create("Plan");
        NoteHistory history = History();
        string old = history.Keep(note.Path, "old"u8.ToArray())!;
        history.ProtectVersion(note, old, "Old", out _);
        KeepMany(history, note, 50);

        Assert.Equal(VersionChange.Done, history.UnprotectVersion(note, old, out _));
        Assert.Equal((0, 51), Counts(history, note));
        Assert.Contains(old + ".md", VersionNames());
        Assert.Equal(51, NoteHistory.BoundedPlainVersions(note.Path, null).Count);

        KeepMany(history, note, 1);
        Assert.Equal((0, 50), Counts(history, note));
        Assert.DoesNotContain(old + ".md", VersionNames());
    }

    // 1085 AC-8: a name comes back exactly, is encoded in the file name, and is trimmed; an empty one is none.
    [Theory]
    [InlineData("Before review? 50% <a/b>~", "Before review? 50% <a/b>~", "Before review%3F 50%25 %3Ca%2Fb%3E%7E")]
    [InlineData("  Draft!  ", "Draft!", "Draft!")]
    [InlineData("\\ : * \" |", "\\ : * \" |", "%5C %3A %2A %22 %7C")]
    [InlineData("\U0001F600 Z\u00fcrich", "\U0001F600 Z\u00fcrich", "\U0001F600 Z\u00fcrich")]
    [InlineData("../../x", "../../x", "..%2F..%2Fx")]
    [InlineData("   ", null, "")]
    [InlineData("", null, "")]
    [InlineData(null, null, "")]
    public void Protect_Name_ComesBackExactly(string? typed, string? kept, string encoded)
    {
        NoteInfo note = store.Create("Plan");
        NoteHistory history = History();
        string id = history.Keep(note.Path, "a"u8.ToArray())!;

        Assert.Equal(VersionChange.Done, history.ProtectVersion(note, id, typed, out NoteVersion? changed));

        Assert.Equal(changed, Assert.Single(history.Versions(note)));
        Assert.Equal((true, kept), (changed!.Protected, changed.Name));
        Assert.Equal([id + "!" + encoded + ".md"], VersionNames());
    }

    // 1085 AC-8: 60 characters are kept; 61, a line break, a control and an invisible character are refused, and
    // nothing changes.
    [Fact]
    public void Protect_BadName_IsRefusedAndChangesNothing()
    {
        NoteInfo note = store.Create("Plan");
        NoteHistory history = History();
        string id = history.Keep(note.Path, "a"u8.ToArray())!;

        foreach (string bad in new[] { new string('x', 61), "a\nb", "a\rb", "a\tb", "a\0b", "a\u200Bb", "a\u202Eb", "a\u2028b", "a\uD83Db" })
        {
            Assert.Equal(VersionChange.InvalidName, history.ProtectVersion(note, id, bad, out NoteVersion? changed));
            Assert.Null(changed);
            Assert.Equal([id + ".md"], VersionNames());
        }

        Assert.Equal(VersionChange.Done, history.ProtectVersion(note, id, new string('%', 60), out NoteVersion? longest));
        Assert.Equal(longest, Assert.Single(history.Versions(note)));
    }

    // 1085 AC-8: a sealed version takes no name; protecting it needs none.
    [Fact]
    public void Protect_SealedVersion_TakesNoName()
    {
        File.WriteAllBytes(Path.Combine(root, "Plan.ctxs"), [1]);
        NoteInfo note = Assert.Single(store.ListSensitive());
        NoteHistory history = History();
        string id = history.Keep(note.Path, [2], "Plan")!;

        Assert.Equal(VersionChange.InvalidName, history.ProtectVersion(note, id, "Secret", out _));
        Assert.Equal([id + "~Plan.ctxs"], VersionNames());

        Assert.Equal(VersionChange.Done, history.ProtectVersion(note, id, " ", out NoteVersion? changed));
        Assert.Equal([id + "!~Plan.ctxs"], VersionNames());
        Assert.Equal(changed, Assert.Single(history.Versions(note)));
        Assert.Equal(VersionChange.Done, history.UnprotectVersion(note, id, out _));
        Assert.Equal([id + "~Plan.ctxs"], VersionNames());
    }

    // 1085 AC-6: a version that is gone, or already is what is asked for, changes nothing.
    [Fact]
    public void Protect_MissingOrUnchanged_ChangesNothing()
    {
        NoteInfo note = store.Create("Plan");
        NoteHistory history = History();
        string id = history.Keep(note.Path, "a"u8.ToArray())!;

        Assert.Equal(VersionChange.Missing, history.ProtectVersion(note, "20200101T000000000Z", null, out _));
        Assert.Equal(VersionChange.Missing, history.UnprotectVersion(note, id, out _));
        Assert.Equal([id + ".md"], VersionNames());
        history.ProtectVersion(note, id, "One", out _);
        Assert.Equal(VersionChange.Missing, history.ProtectVersion(note, id, "Two", out _));
        Assert.Equal([id + "!One.md"], VersionNames());
    }

    // 1085 AC-11: versions of an older Context are listed as unprotected, readable, and keep their file names.
    [Fact]
    public void Versions_OfAnOlderContext_StayAsTheyAre()
    {
        NoteInfo note = store.Create("Plan");
        WriteFile("20261028T080000000Z.md", [1]);
        WriteFile("20261028T090000000Z~Old title.ctxs", [2]);

        NoteVersion plain = Assert.Single(History().Versions(note));
        NoteVersion sealedVersion = Assert.Single(NoteHistory.ListVersions(note.Path, null, ".ctxs"));

        Assert.Equal((false, null), (plain.Protected, plain.Name));
        Assert.Equal((false, "Old title"), (sealedVersion.Protected, sealedVersion.SealedTitle));
        Assert.True(History().TryRead(note, plain.Id, out byte[]? bytes));
        Assert.Equal([1], bytes);
        now = now.AddMinutes(1);
        History().Keep(note.Path, [3]);
        Assert.Contains("20261028T080000000Z.md", VersionNames());
        Assert.Contains("20261028T090000000Z~Old title.ctxs", VersionNames());
    }

    // 1085: a file name that doesn't decode to a valid name and encode back to itself is no version.
    [Theory]
    [InlineData("20261028T080000000Z!%3f.md")]
    [InlineData("20261028T080000000Z!%41.md")]
    [InlineData("20261028T080000000Z!%.md")]
    [InlineData("20261028T080000000Z!a%2.md")]
    [InlineData("20261028T080000000Z!%0A.md")]
    [InlineData("20261028T080000000Z! a.md")]
    [InlineData("20261028T080000000Z!a~b.md")]
    [InlineData("20261028T080000000Z!a\u200Bb.md")]
    [InlineData("20261028T080000000Z!!~Plan.ctxs")]
    [InlineData("20261028T080000000Z!Name~Plan.ctxs")]
    [InlineData("!.md")]
    [InlineData("!~Plan.ctxs")]
    [InlineData("~Plan.ctxs")]
    public void VersionOf_MalformedName_IsNoVersion(string name) => Assert.Null(NoteHistory.VersionOf(name));

    // 1085: of two files with one id the protected one is listed, then the first by name; the other is left alone.
    [Fact]
    public void Versions_DuplicateId_ListsTheProtectedOne()
    {
        NoteInfo note = store.Create("Plan");
        WriteFile("20261028T080000000Z.md", [1]);
        WriteFile("20261028T080000000Z!B.md", [2]);
        WriteFile("20261028T080000000Z!A.md", [3]);

        NoteVersion listed = Assert.Single(History().Versions(note));
        Assert.Equal("A", listed.Name);
        Assert.True(History().TryRead(note, listed.Id, out byte[]? bytes));
        Assert.Equal([3], bytes);

        // The rename never replaces the other file.
        Assert.Throws<NoteHistoryException>(() => History().UnprotectVersion(note, listed.Id, out _));
        Assert.Equal(3, VersionNames().Length);
        Assert.Equal([1], File.ReadAllBytes(Path.Combine(HistoryFolder, "20261028T080000000Z.md")));
    }

    private string HistoryFolder => Path.Combine(root, NoteHistory.FolderName, "Plan");

    private string[] VersionNames() =>
        Directory.GetFiles(HistoryFolder).Select(p => Path.GetFileName(p)).Order(StringComparer.Ordinal).ToArray();

    private static (int Protected, int Others) Counts(NoteHistory history, NoteInfo note)
    {
        IReadOnlyList<NoteVersion> versions = history.Versions(note);
        return (versions.Count(v => v.Protected), versions.Count(v => !v.Protected));
    }

    private void KeepMany(NoteHistory history, NoteInfo note, int count)
    {
        for (int i = 0; i < count; i++)
        {
            now = now.AddMinutes(1);
            Assert.NotNull(history.Keep(note.Path, BitConverter.GetBytes(now.Ticks)));
        }
    }

    private void WriteFile(string name, byte[] bytes)
    {
        Directory.CreateDirectory(HistoryFolder);
        File.WriteAllBytes(Path.Combine(HistoryFolder, name), bytes);
    }

    private void WriteProtected(int count)
    {
        for (int i = 0; i < count; i++)
        {
            WriteFile($"20260101T0000{i:00}000Z!.md", [(byte)i]);
        }
    }

    // The largest version that is read (8 MB), without writing its bytes one by one.
    private void WriteLarge(string name)
    {
        Directory.CreateDirectory(HistoryFolder);
        using FileStream file = new FileStream(Path.Combine(HistoryFolder, name), FileMode.CreateNew);
        file.SetLength(NoteHistory.MaxVersionBytes);
    }

    private static NoteVersion Plain(string id) => new NoteVersion(id, default, 0, null);

    private NoteHistory History() => new NoteHistory(store, () => now);

    private const string Morning = "T070000000Z";
    private const string Noon = "T080000000Z";

    private static string Day(DateOnly day) => day.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture);

    // Writes the versions and thins the note Plan by age at now; returns the ids left, oldest first.
    private string[] Thin(IEnumerable<string> ids, bool large = false, TimeZoneInfo? zone = null)
    {
        NoteInfo note = store.Create("Plan");
        foreach (string id in ids)
        {
            if (large)
            {
                WriteLarge(id + ".md");
            }
            else
            {
                WriteFile(id + ".md", Encoding.UTF8.GetBytes(id));
            }
        }

        NoteHistory history = new NoteHistory(store, () => now, () => true, zone);
        int before = VersionNames().Length;
        int counted = history.Thinnable().Notes.Sum(n => n.Count);
        Assert.True(history.ThinByAge(note, now, out int removed));
        Assert.Equal(counted, removed);
        Assert.Equal(before - counted, VersionNames().Length);

        // AC-6: a second time at the same moment removes nothing.
        Assert.True(history.ThinByAge(note, now, out removed));
        Assert.Equal(0, removed);
        return Ids();
    }

    private string[] Ids() => VersionNames().Select(n => n[..^3]).Order(StringComparer.Ordinal).ToArray();

    // 1092 AC-1: over a year, all of the last 7 days stay, the newest of each day for 3 months and of each week before.
    [Fact]
    public void ThinByAge_OverAYear_AllThenDailyThenWeekly()
    {
        string[] stay =
        [
            "20251031" + Noon, // Friday; the day before is in its week
            "20260308" + Noon, // Sunday; Monday 2 March is in its week
            "20260726" + Noon, // Sunday, the week before the next one
            "20260728" + Noon,
            "20260729" + Noon, // three months ago: the first daily one
            "20261020" + Noon,
            "20261021" + Noon,
            "20261022" + Morning, // seven days ago: everything stays
            "20261022" + Noon,
            "20261025" + Morning,
            "20261025" + Noon,
            "20261029" + Morning,
            "20261029" + Noon,
        ];
        string[] go =
        [
            "20251030" + Noon, "20260302" + Noon, "20260727" + Noon, "20260728" + Morning, "20260729" + Morning,
            "20261021" + Morning,
        ];

        Assert.Equal(stay, Thin(stay.Concat(go)));
    }

    // 1092 AC-2, step 1: over 50 versions the last 7 days lose the oldest ones that aren't their day's newest, and it
    // stops at 50.
    [Fact]
    public void ThinByAge_Over50_FirstTheLast7DaysBecomeDaily()
    {
        string[] week = ["20261022T070000000Z", "20261022T070100000Z", "20261022T070200000Z", "20261022T070300000Z"];
        string[] today = Enumerable.Range(0, 51).Select(i => $"20261029T07{i:00}00000Z").ToArray();

        Assert.Equal([week[3], .. today[2..]], Thin([.. week, .. today]));
    }

    // 1092 AC-2, step 2: with one version per day left, the oldest daily ones become weekly, only until 50 are left.
    [Fact]
    public void ThinByAge_Over50_ThenTheOldestDailyBecomeWeekly()
    {
        DateOnly first = new DateOnly(2026, 8, 29); // a Saturday
        string[] daily = Enumerable.Range(0, 54).Select(i => Day(first.AddDays(i)) + Noon).ToArray();
        string[] today = ["20261029" + Morning, "20261029" + Noon];

        // Sunday 30 August is its week's newest; Monday 31 August to Thursday 3 September go.
        Assert.Equal([daily[1], .. daily[6..], today[1]], Thin([.. daily, .. today]));
    }

    // 1092 AC-2, step 3: only when the last week is daily and the rest weekly do the oldest go.
    [Fact]
    public void ThinByAge_Over50_OnlyThenTheOldestGo()
    {
        DateOnly first = new DateOnly(2026, 7, 22).AddDays(-51 * 7);
        string[] weekly = Enumerable.Range(0, 52).Select(i => Day(first.AddDays(i * 7)) + Noon).ToArray();
        string[] daily = ["20261019" + Noon, "20261020" + Noon];
        string[] today = ["20261029" + Morning, "20261029" + Noon];

        Assert.Equal([.. weekly[4..], daily[1], today[1]], Thin([.. weekly, .. daily, .. today]));
    }

    // 1092 AC-3: the same three steps above 25 MB, with 8 MB versions, each stopping as soon as the rest fits.
    [Theory]
    [InlineData(
        new[] { "20261022T070000000Z", "20261022T080000000Z", "20261029T060000000Z", "20261029T070000000Z", "20261029T080000000Z" },
        new[] { "20261022T080000000Z", "20261029T070000000Z", "20261029T080000000Z" })]
    [InlineData(
        new[] { "20260914T080000000Z", "20260915T080000000Z", "20260916T080000000Z", "20261029T070000000Z", "20261029T080000000Z" },
        new[] { "20260915T080000000Z", "20260916T080000000Z", "20261029T080000000Z" })]
    [InlineData(
        new[]
        {
            "20250101T080000000Z", "20250201T080000000Z", "20250301T080000000Z", "20260914T080000000Z", "20260915T080000000Z",
            "20261029T070000000Z", "20261029T080000000Z",
        },
        new[] { "20250301T080000000Z", "20260915T080000000Z", "20261029T080000000Z" })]
    public void ThinByAge_Over25Mb_SameOrder(string[] versions, string[] left) =>
        Assert.Equal(left, Thin(versions, large: true));

    // 1092 AC-4: the same files, kept with and without the user's agreement.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Keep_ThinsByAge_OnlyOnceAgreed(bool agreed)
    {
        NoteInfo note = store.Create("Plan");
        WriteFile("20260910" + Morning + ".md", [1]);
        WriteFile("20260910" + Noon + ".md", [2]);
        bool answer = false;
        NoteHistory history = new NoteHistory(store, () => now, () => answer);

        history.Keep(note.Path, [3]);
        Assert.Equal(["20260910" + Morning, "20260910" + Noon, "20261029T090000000Z"], Ids());

        // The answer is read again at each prune.
        answer = agreed;
        now = now.AddMinutes(1);
        history.Keep(note.Path, [4]);
        Assert.Equal(agreed ? 3 : 4, Ids().Length);
        Assert.Equal(!agreed, Ids().Contains("20260910" + Morning));
        Assert.Contains("20260910" + Noon, Ids());
    }

    // 1092 AC-5, AC-6: protected versions always stay and don't count as their day's or week's version; the newest
    // unprotected one stays too, however old it is.
    [Fact]
    public void ThinByAge_ProtectedAndNewest_Stay()
    {
        string[] stay =
        [
            "20250101" + Morning + "!", "20250101" + Noon + "!Name", "20260910" + Morning, "20260910" + Noon + "!",
            "20260911" + Noon,
        ];

        Assert.Equal(stay, Thin([.. stay, "20260911" + Morning]));
    }

    // 1092 AC-5: a version kept by Keep stays, even when the clock went back and it is the oldest of its day.
    [Fact]
    public void Keep_Agreed_NeverRemovesTheOneJustKept()
    {
        NoteInfo note = store.Create("Plan");
        WriteFile("20261231" + Noon + ".md", [1]);
        for (int i = 0; i < 50; i++)
        {
            WriteFile($"20261029T10{i:00}00000Z.md", [(byte)i]);
        }

        string id = new NoteHistory(store, () => now, () => true).Keep(note.Path, [9])!;

        Assert.Equal(NoteHistory.MaxVersionsPerNote, Ids().Length);
        Assert.Contains(id, Ids());
        Assert.Contains("20261231" + Noon, Ids());
    }

    // 1092 AC-6: protected versions count neither against the 50 nor against the 25 MB.
    [Fact]
    public void ThinByAge_ProtectedDontCountAgainstTheLimits()
    {
        NoteInfo note = store.Create("Plan");
        WriteProtected(50);
        for (int i = 0; i < 4; i++)
        {
            WriteLarge($"2026010{i + 2}T080000000Z!.md");
        }

        for (int i = 0; i < 50; i++)
        {
            WriteFile($"20261029T07{i:00}00000Z.md", [(byte)i]);
        }

        Assert.Empty(History().Thinnable().Notes);
        Assert.True(History().ThinByAge(note, now, out int removed));
        Assert.Equal(0, removed);
    }

    // 1092 AC-6: a day is the given zone's, not the UTC one: near midnight two versions of one UTC day are of two days.
    [Fact]
    public void ThinByAge_Days_FollowTheZone()
    {
        string[] ids = ["20260910T213000000Z", "20260910T233000000Z", "20261029" + Noon];

        Assert.Equal(ids, Thin(ids, zone: TimeZoneInfo.CreateCustomTimeZone("Plus1", TimeSpan.FromHours(1), "Plus1", "Plus1")));
    }

    [Fact]
    public void ThinByAge_Days_WithoutAZone_AreUtc() =>
        Assert.Equal(
            ["20260910T233000000Z", "20261029" + Noon],
            Thin(["20260910T213000000Z", "20260910T233000000Z", "20261029" + Noon]));

    // 1092 AC-6: three months before 31 May end on 28 February: that day is still daily, the days before are weekly.
    [Fact]
    public void ThinByAge_MonthEnd()
    {
        now = new DateTime(2026, 5, 31, 9, 0, 0, DateTimeKind.Utc);

        Assert.Equal(
            ["20260227" + Noon, "20260228" + Noon, "20260531" + Noon],
            Thin(["20260226" + Noon, "20260227" + Noon, "20260228" + Morning, "20260228" + Noon, "20260531" + Noon]));
    }

    // 1092 AC-7: sealed versions go by the date in their name; their content (no valid sealed file here) is never read
    // and the bytes of those that stay are unchanged.
    [Fact]
    public void ThinByAge_Sealed_ByTheFileName()
    {
        File.WriteAllBytes(Path.Combine(root, "Plan" + NoteStore.SensitiveExtension), [7]);
        NoteInfo note = Assert.Single(store.ListSensitive());
        WriteFile("20260910" + Morning + "~Plan.ctxs", [1]);
        WriteFile("20260910" + Noon + "~Plan.ctxs", [2]);
        WriteFile("20261029" + Noon + "~Plan.ctxs", [3]);

        ThinnableNote counted = Assert.Single(History().Thinnable().Notes);
        Assert.Equal(("Plan", true, 1), (counted.Note.Name, counted.Sensitive, counted.Count));
        Assert.True(History().ThinByAge(note, now, out int removed));

        Assert.Equal(1, removed);
        Assert.Equal(["20260910" + Noon + "~Plan.ctxs", "20261029" + Noon + "~Plan.ctxs"], VersionNames().Order(StringComparer.Ordinal));
        Assert.Equal([2], File.ReadAllBytes(Path.Combine(HistoryFolder, "20260910" + Noon + "~Plan.ctxs")));
        Assert.Equal([3], File.ReadAllBytes(Path.Combine(HistoryFolder, "20261029" + Noon + "~Plan.ctxs")));
    }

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
        string sealedVersion = Path.Combine(NoteHistory.FolderFor(plain.Path), NoteHistory.FileName(new NoteVersion("20261028T090000000Z", default, 0, "Plan")));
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
        string path = Path.Combine(root, NoteHistory.FolderName, stem, NoteHistory.FileName(Plain(id)));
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
