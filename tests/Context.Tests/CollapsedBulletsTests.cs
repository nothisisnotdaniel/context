namespace Context.Tests;

// Job 587 AC-8: collapsed-bullets.json holds note names and index paths only; a broken, foreign-shaped or oversized
// file reads as empty and is never overwritten; the file is 0600 off Windows.
public sealed class CollapsedBulletsTests : IDisposable
{
    private readonly string parent;
    private readonly string root;

    public CollapsedBulletsTests()
    {
        parent = Path.Combine(Path.GetTempPath(), "context-collapsed-" + Guid.NewGuid().ToString("N"));
        root = Path.Combine(parent, "Context");
        Directory.CreateDirectory(root);
    }

    public void Dispose()
    {
        if (Directory.Exists(parent))
        {
            Directory.Delete(parent, recursive: true);
        }
    }

    private string FilePath => Path.Combine(root, CollapsedBulletsStore.FileName);

    // Every note name the job 587 tests use, as the notes that exist (job 926: Set prunes every other name).
    private static IReadOnlySet<string> Names => new HashSet<string>(["Zeta", "A/Sub", "Plan"], StringComparer.Ordinal);

    private static IReadOnlySet<string> Exist(params string[] names) => new HashSet<string>(names, StringComparer.Ordinal);

    [Theory]
    [InlineData("0", true)]
    [InlineData("0.1.1.0", true)]
    [InlineData("12.345", true)]
    [InlineData("", false)]
    [InlineData(".0", false)]
    [InlineData("0.", false)]
    [InlineData("0..1", false)]
    [InlineData("0.a", false)]
    [InlineData("-1", false)]
    [InlineData("0 .1", false)]
    [InlineData("١", false)]
    public void IsValidPath(string path, bool valid)
    {
        Assert.Equal(valid, CollapsedBullets.IsValidPath(path));
    }

    [Fact]
    public void IsValidPath_Length_AtMost64()
    {
        Assert.True(CollapsedBullets.IsValidPath(new string('1', 64)));
        Assert.False(CollapsedBullets.IsValidPath(new string('1', 65)));
        Assert.False(CollapsedBullets.IsValidPath(null));
    }

    [Fact]
    public void Normalize_SortsDistinct_RefusesTooManyOrBad()
    {
        Assert.Equal(["0.0", "0.10", "0.9"], CollapsedBullets.Normalize(["0.9", "0.10", "0.0", "0.9"]));
        Assert.Null(CollapsedBullets.Normalize(["0.1", "x"]));
        Assert.Null(CollapsedBullets.Normalize([null]));
        Assert.Null(CollapsedBullets.Normalize(null));
        Assert.Equal(1000, CollapsedBullets.Normalize(Enumerable.Range(0, 1000).Select(i => "0." + i))!.Count);
        Assert.Null(CollapsedBullets.Normalize(Enumerable.Range(0, 1001).Select(i => "0." + i)));
    }

    // A missing file reads as empty; Set writes one entry per note, sorted, and reads back the same.
    [Fact]
    public void Set_RoundTrip_SortedNames()
    {
        CollapsedBulletsStore store = new CollapsedBulletsStore(root);
        Assert.Empty(store.Read());
        Assert.NotNull(store.TryRead());

        Assert.True(store.Set("Zeta", ["0.1"], Names));
        Assert.True(store.Set("A/Sub", ["0.2", "0.0"], Names));
        Assert.False(store.Set("A/Sub", ["0.0", "0.2"], Names));

        Assert.Equal("{\"notes\":{\"A/Sub\":[\"0.0\",\"0.2\"],\"Zeta\":[\"0.1\"]}}\n", File.ReadAllText(FilePath));
        IReadOnlyDictionary<string, IReadOnlyList<string>> read = new CollapsedBulletsStore(root).Read();
        Assert.Equal(["A/Sub", "Zeta"], read.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(["0.0", "0.2"], read["A/Sub"]);
        Assert.Empty(Directory.GetFiles(root, ".collapsed-bullets.json.*"));
    }

    // An empty list removes the entry; removing an entry that isn't there writes nothing.
    [Fact]
    public void Set_EmptyList_RemovesEntry()
    {
        CollapsedBulletsStore store = new CollapsedBulletsStore(root);
        Assert.False(store.Set("Plan", [], Names));
        Assert.False(File.Exists(FilePath));

        Assert.True(store.Set("Plan", ["0.0"], Names));
        Assert.True(store.Set("Plan", [], Names));

        Assert.Equal("{\"notes\":{}}\n", File.ReadAllText(FilePath));
        Assert.Empty(store.Read());
    }

    [Fact]
    public void Set_InvalidNameOrPaths_Throws_WritesNothing()
    {
        CollapsedBulletsStore store = new CollapsedBulletsStore(root);

        Assert.Throws<ArgumentException>(() => store.Set("../x", ["0.0"], Names));
        Assert.Throws<ArgumentException>(() => store.Set("Plan", ["0..1"], Names));
        Assert.Throws<ArgumentException>(() => store.Set("Plan", Enumerable.Range(0, 1001).Select(i => "0." + i).ToList(), Names));
        Assert.False(File.Exists(FilePath));
    }

    // Broken JSON, another shape, a bad name, a bad or duplicate path, too many paths, or a file over 1 MiB: read as
    // empty, and a Set refuses without touching the bytes.
    [Theory]
    [InlineData("{ broken")]
    [InlineData("[]")]
    [InlineData("{\"notes\":[]}")]
    [InlineData("{\"notes\":{},\"other\":1}")]
    [InlineData("{\"outline\":{}}")]
    [InlineData("{\"notes\":{\"../x\":[\"0\"]}}")]
    [InlineData("{\"notes\":{\"Plan\":\"0\"}}")]
    [InlineData("{\"notes\":{\"Plan\":[0]}}")]
    [InlineData("{\"notes\":{\"Plan\":[\"0..1\"]}}")]
    [InlineData("{\"notes\":{\"Plan\":[\"0\",\"0\"]}}")]
    [InlineData("big")]
    [InlineData("many")]
    public void BrokenFile_ReadsEmpty_SetRefusesAndKeepsBytes(string content)
    {
        string text = content switch
        {
            "big" => "{\"notes\":{\"Plan\":[\"0\"]}}" + new string(' ', (int)CollapsedBulletsStore.MaxBytes),
            "many" => "{\"notes\":{\"Plan\":[" + string.Join(",", Enumerable.Range(0, 1001).Select(i => "\"0." + i + "\"")) + "]}}",
            _ => content,
        };
        File.WriteAllText(FilePath, text);
        CollapsedBulletsStore store = new CollapsedBulletsStore(root);

        Assert.Empty(store.Read());
        Assert.Null(store.TryRead());
        Assert.Throws<IOException>(() => store.Set("Plan", ["0.1"], Names));
        Assert.Equal(text, File.ReadAllText(FilePath));
        // Job 926 AC-6: Renamed and Removed refuse the same file and leave its bytes.
        Assert.Throws<IOException>(() => store.Renamed("Plan", "Other"));
        Assert.Throws<IOException>(() => store.Removed("Plan"));
        Assert.Equal(text, File.ReadAllText(FilePath));
        Assert.Empty(Directory.GetFiles(root, ".collapsed-bullets.json.*"));
    }

    // Job 926 AC-1, AC-5: Set drops the entries of notes that no longer exist, keeps the others and sets its own.
    [Fact]
    public void Set_PrunesMissingNotes()
    {
        File.WriteAllText(FilePath, "{\"notes\":{\"Gone\":[\"0.1\"],\"Keep\":[\"0.2\"],\"Plan/Old\":[\"0.3\"]}}\n");
        CollapsedBulletsStore store = new CollapsedBulletsStore(root);

        Assert.True(store.Set("Plan", ["0.0"], Exist("Plan", "Keep")));

        Assert.Equal("{\"notes\":{\"Keep\":[\"0.2\"],\"Plan\":[\"0.0\"]}}\n", File.ReadAllText(FilePath));
        Assert.Empty(Directory.GetFiles(root, ".collapsed-bullets.json.*"));
    }

    // Job 926 AC-5: the note's own entry is kept or set even when existing lacks its name.
    [Fact]
    public void Set_OwnEntry_KeptWhenNotInExisting()
    {
        CollapsedBulletsStore store = new CollapsedBulletsStore(root);
        Assert.True(store.Set("Plan", ["0.0"], Exist()));
        Assert.Equal("{\"notes\":{\"Plan\":[\"0.0\"]}}\n", File.ReadAllText(FilePath));

        Assert.False(store.Set("Plan", ["0.0"], Exist()));
        Assert.True(store.Set("Plan", ["0.0", "0.1"], Exist("Other")));
        Assert.Equal("{\"notes\":{\"Plan\":[\"0.0\",\"0.1\"]}}\n", File.ReadAllText(FilePath));
    }

    // Job 926 AC-5: a Set with the same paths that only prunes writes and returns true; with nothing to prune it
    // writes nothing and returns false.
    [Fact]
    public void Set_PruneOnly_WritesAndReturnsTrue()
    {
        string before = "{\"notes\":{\"Gone\":[\"0.1\"],\"Plan\":[\"0.0\"]}}\n";
        File.WriteAllText(FilePath, before);
        CollapsedBulletsStore store = new CollapsedBulletsStore(root);

        Assert.True(store.Set("Plan", ["0.0"], Exist("Plan")));
        string after = "{\"notes\":{\"Plan\":[\"0.0\"]}}\n";
        Assert.Equal(after, File.ReadAllText(FilePath));

        // Nothing written: a text with other spacing stays as it is.
        string spaced = "{ \"notes\": { \"Plan\": [\"0.0\"] } }";
        File.WriteAllText(FilePath, spaced);
        Assert.False(store.Set("Plan", ["0.0"], Exist("Plan")));
        Assert.Equal(spaced, File.ReadAllText(FilePath));
    }

    // Job 926 AC-1, AC-6: a rename or move carries the note's entry and its subpages' entries with their paths.
    [Fact]
    public void Renamed_CarriesNoteAndSubpages()
    {
        File.WriteAllText(FilePath, "{\"notes\":{\"A\":[\"0.1\"],\"A/Sub\":[\"0.2\",\"1\"],\"AB\":[\"0.3\"]}}\n");
        CollapsedBulletsStore store = new CollapsedBulletsStore(root);

        IReadOnlyDictionary<string, IReadOnlyList<string>> entries = store.Renamed("A", "D");

        Assert.Equal("{\"notes\":{\"AB\":[\"0.3\"],\"D\":[\"0.1\"],\"D/Sub\":[\"0.2\",\"1\"]}}\n", File.ReadAllText(FilePath));
        Assert.Equal(["AB", "D", "D/Sub"], entries.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(["0.2", "1"], entries["D/Sub"]);

        store.Renamed("D", "C/D");
        Assert.Equal("{\"notes\":{\"AB\":[\"0.3\"],\"C/D\":[\"0.1\"],\"C/D/Sub\":[\"0.2\",\"1\"]}}\n", File.ReadAllText(FilePath));
        Assert.Empty(Directory.GetFiles(root, ".collapsed-bullets.json.*"));
    }

    // Job 926 AC-1, AC-6: a delete or merge drops the note's entry and its subpages' entries, never a sibling's.
    [Fact]
    public void Removed_DropsNoteAndSubpages()
    {
        File.WriteAllText(FilePath, "{\"notes\":{\"A\":[\"0.1\"],\"A/Sub\":[\"0.2\"],\"AB\":[\"0.3\"]}}\n");
        CollapsedBulletsStore store = new CollapsedBulletsStore(root);

        IReadOnlyDictionary<string, IReadOnlyList<string>> entries = store.Removed("A");

        Assert.Equal("{\"notes\":{\"AB\":[\"0.3\"]}}\n", File.ReadAllText(FilePath));
        Assert.Equal(["AB"], entries.Keys);
    }

    // Job 926 AC-6: when nothing changes, neither method writes (a missing file stays missing, other text stays).
    [Fact]
    public void Renamed_Removed_NoChange_WritesNothing()
    {
        CollapsedBulletsStore store = new CollapsedBulletsStore(root);
        Assert.Empty(store.Renamed("A", "D"));
        Assert.Empty(store.Removed("A"));
        Assert.False(File.Exists(FilePath));

        string spaced = "{ \"notes\": { \"AB\": [\"0.3\"] } }";
        File.WriteAllText(FilePath, spaced);
        Assert.Equal(["AB"], store.Renamed("A", "D").Keys);
        Assert.Equal(["AB"], store.Removed("A").Keys);
        Assert.Equal(spaced, File.ReadAllText(FilePath));
    }

    [Fact]
    public void Set_File_IsOwnerOnly()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        new CollapsedBulletsStore(root).Set("Plan", ["0.0"], Names);

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(FilePath));
    }
}
