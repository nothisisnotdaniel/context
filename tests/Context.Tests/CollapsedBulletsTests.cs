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

        Assert.True(store.Set("Zeta", ["0.1"]));
        Assert.True(store.Set("A/Sub", ["0.2", "0.0"]));
        Assert.False(store.Set("A/Sub", ["0.0", "0.2"]));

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
        Assert.False(store.Set("Plan", []));
        Assert.False(File.Exists(FilePath));

        Assert.True(store.Set("Plan", ["0.0"]));
        Assert.True(store.Set("Plan", []));

        Assert.Equal("{\"notes\":{}}\n", File.ReadAllText(FilePath));
        Assert.Empty(store.Read());
    }

    [Fact]
    public void Set_InvalidNameOrPaths_Throws_WritesNothing()
    {
        CollapsedBulletsStore store = new CollapsedBulletsStore(root);

        Assert.Throws<ArgumentException>(() => store.Set("../x", ["0.0"]));
        Assert.Throws<ArgumentException>(() => store.Set("Plan", ["0..1"]));
        Assert.Throws<ArgumentException>(() => store.Set("Plan", Enumerable.Range(0, 1001).Select(i => "0." + i).ToList()));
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
        Assert.Throws<IOException>(() => store.Set("Plan", ["0.1"]));
        Assert.Equal(text, File.ReadAllText(FilePath));
    }

    [Fact]
    public void Set_File_IsOwnerOnly()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        new CollapsedBulletsStore(root).Set("Plan", ["0.0"]);

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(FilePath));
    }
}
