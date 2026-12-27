namespace Context.Tests;

// 584: the outline notes' pure steps and outline-notes.json (AC-1, AC-2), each test in its own temp folder.
public sealed class OutlineNotesTests : IDisposable
{
    private readonly string parent;
    private readonly string root;

    public OutlineNotesTests()
    {
        parent = Path.Combine(Path.GetTempPath(), "context-outline-" + Guid.NewGuid().ToString("N"));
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

    private string FilePath => Path.Combine(root, OutlineNotesStore.FileName);

    // AC-2: a new name goes at the end, a listed one leaves the list as it is; Remove drops only that name.
    [Fact]
    public void AddAndRemove()
    {
        Assert.Equal(["A"], OutlineNotes.Add([], "A"));
        Assert.Equal(["A", "B"], OutlineNotes.Add(["A"], "B"));
        Assert.Equal(["A", "B"], OutlineNotes.Add(["A", "B"], "A"));
        Assert.Equal(["Plan", "plan"], OutlineNotes.Add(["Plan"], "plan"));
        Assert.Equal(["A/b", "C"], OutlineNotes.Remove(["A", "A/b", "C"], "A"));
    }

    // AC-2: a rename or move carries the flag of the note and of its subpages; a later duplicate is dropped.
    [Fact]
    public void Renamed_CarriesSubpages()
    {
        Assert.Equal(
            ["New", "New/b", "Other", "Aa"],
            OutlineNotes.Renamed(["A", "A/b", "Other", "Aa"], "A", "New"));
        Assert.Equal(["New"], OutlineNotes.Renamed(["New", "A"], "A", "New"));
    }

    // AC-2: delete, merge and seal drop the name and every name below it.
    [Fact]
    public void Removed_DropsSubpages()
    {
        Assert.Equal(["Aa", "B"], OutlineNotes.Removed(["A", "A/b", "A/b/c", "Aa", "B"], "A"));
    }

    // AC-13: only a body with nothing after the title line may become an outline note.
    [Theory]
    [InlineData("# Plan\n", true)]
    [InlineData("# Plan", true)]
    [InlineData("# Plan\n\n\n", true)]
    [InlineData("# Plan\r\n\r\n", true)]
    [InlineData("", true)]
    [InlineData("# Plan\ntext\n", false)]
    [InlineData("# Plan\n- \n", false)]
    [InlineData("# Other\n", false)]
    [InlineData("# plan \n", true)]
    [InlineData("#Plan\n", false)]
    public void IsBodyEmpty(string text, bool empty)
    {
        Assert.Equal(empty, OutlineNotes.IsBodyEmpty(text, "Plan"));
    }

    // AC-13: the title line may name the note by its last part, as the editor's hidden title does.
    [Theory]
    [InlineData("# Ideas\n", true)]
    [InlineData("# Plan/Ideas\n", true)]
    [InlineData("# Plan\n", false)]
    public void IsBodyEmpty_Subpage(string text, bool empty)
    {
        Assert.Equal(empty, OutlineNotes.IsBodyEmpty(text, "Plan/Ideas"));
    }

    // AC-1: a list round-trips; a missing file reads as empty.
    [Fact]
    public void Store_RoundTrip_MissingIsEmpty()
    {
        OutlineNotesStore store = new OutlineNotesStore(root);
        Assert.Empty(store.Read());

        store.Write(["2026-11-14", "Plan/Ideas", "Über"]);

        Assert.Equal(["2026-11-14", "Plan/Ideas", "Über"], store.Read());
        Assert.Equal("{\"outline\":[\"2026-11-14\",\"Plan/Ideas\",\"Über\"]}\n", File.ReadAllText(FilePath));
        Assert.Empty(Directory.GetFiles(root, "*.tmp"));
    }

    // AC-1: a broken, foreign-shaped or oversized file reads as empty, and a write (and a change) leaves its bytes as
    // they are.
    [Theory]
    [InlineData("{ broken")]
    [InlineData("{\"pinned\":[\"A\"]}")]
    [InlineData("{\"outline\":[\"A\",\"A\"]}")]
    [InlineData("{\"outline\":[\"../x\"]}")]
    [InlineData("")]
    public void Store_Broken_ReadsEmpty_NeverOverwritten(string content)
    {
        File.WriteAllText(FilePath, content);
        OutlineNotesStore store = new OutlineNotesStore(root);

        Assert.Empty(store.Read());
        Assert.Throws<IOException>(() => store.Write(["A"]));
        Assert.Throws<IOException>(() => store.Change(list => OutlineNotes.Add(list, "A")));

        Assert.Equal(content, File.ReadAllText(FilePath));
        Assert.Empty(Directory.GetFiles(root, "*.tmp"));
    }

    // AC-1: a file over 1 MiB is not read and never overwritten.
    [Fact]
    public void Store_Oversized_ReadsEmpty_NeverOverwritten()
    {
        string content = "{\"outline\":[\"" + new string('a', (int)OutlineNotesStore.MaxBytes) + "\"]}";
        File.WriteAllText(FilePath, content);
        OutlineNotesStore store = new OutlineNotesStore(root);

        Assert.Empty(store.Read());
        Assert.Throws<IOException>(() => store.Write(["A"]));
        Assert.Equal(content, File.ReadAllText(FilePath));
    }

    // AC-1: the file is 0600 off Windows, also when a more open file is replaced.
    [Fact]
    public void Store_FileIsPrivate()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        OutlineNotesStore store = new OutlineNotesStore(root);
        store.Write(["A"]);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(FilePath));

        File.SetUnixFileMode(FilePath, (UnixFileMode)0b110_100_100);
        store.Write(["A", "B"]);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(FilePath));
    }

    // AC-1: Change writes only when the step changes the list and returns what is stored.
    [Fact]
    public void Store_Change_WritesOnlyAChange()
    {
        OutlineNotesStore store = new OutlineNotesStore(root);

        Assert.Empty(store.Change(list => list));
        Assert.False(File.Exists(FilePath));

        Assert.Equal(["A"], store.Change(list => OutlineNotes.Add(list, "A")));
        Assert.Equal(["A"], store.Read());
    }

    // Job 1065 AC-7: a meeting note with nothing but its title line, new or old, is empty.
    [Theory]
    [InlineData("# Weekly 2026-11-15\n", true)]
    [InlineData("# 2026-11-15\n\n", true)]
    [InlineData("# Planning 2026-11-15\n", false)]
    [InlineData("# Weekly 2026-11-15\n\nText\n", false)]
    public void IsBodyEmpty_MeetingNote(string text, bool empty)
    {
        Assert.Equal(empty, OutlineNotes.IsBodyEmpty(text, "Meetings/Weekly/2026-11-15"));
    }
}
