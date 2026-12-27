namespace Context.Tests;

// 1062: the changelog notes in Core (versions AC-5, sections AC-6, ensure AC-1, AC-3 and AC-8).
public sealed class ChangelogNotesTests : IDisposable
{
    private readonly string parent;
    private readonly string root;

    public ChangelogNotesTests()
    {
        parent = Path.Combine(Path.GetTempPath(), "context-changelog-" + Guid.NewGuid().ToString("N"));
        root = Path.Combine(parent, "Context");
    }

    public void Dispose()
    {
        if (Directory.Exists(parent))
        {
            Directory.Delete(parent, recursive: true);
        }
    }

    private string PagePath => Path.Combine(root, "Changelog", "Changelog 0.6.0.md");

    private static ChangelogSection Section(string text = "- New.") => new(new Version(0, 6, 0), text);

    private static string[] Unseen(string changelog, string? lastSeen, string running) =>
        [.. ChangelogNotes.Unseen(changelog, ChangelogNotes.ParseVersion(lastSeen), Version.Parse(running))
            .Select(section => section.Version + "=" + section.Text)];

    // AC-4, AC-5: only a plain X.Y.Z is a version.
    [Theory]
    [InlineData("0.6.0", true)]
    [InlineData("10.20.30", true)]
    [InlineData("0.6.0-develop.3", false)]
    [InlineData("0.6.0+abc", false)]
    [InlineData("0.06.0", false)]
    [InlineData("0.6", false)]
    [InlineData("0.6.0.1", false)]
    [InlineData("v0.6.0", false)]
    [InlineData(" 0.6.0", false)]
    [InlineData("0.6.0\n", false)]
    [InlineData("0.6.٣", false)]
    [InlineData("0.6.99999999999999999999", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void ParseVersion_OnlyPlainVersions(string? text, bool valid)
    {
        Assert.Equal(valid ? text : null, ChangelogNotes.ParseVersion(text)?.ToString());
    }

    // AC-5: above the last seen version and at most the running one, by number, oldest first.
    [Fact]
    public void Unseen_ComparesByNumber()
    {
        const string Text = "# Changelog\n\n## 0.11.0\n\nk\n\n## 0.10.0\n\nj\n\n## 0.9.0\n\ni\n\n## 0.8.0\n\nh\n";

        Assert.Equal(["0.9.0=i", "0.10.0=j"], Unseen(Text, "0.8.0", "0.10.0"));
        Assert.Equal(["0.10.0=j"], Unseen(Text, "0.9.0", "0.10.0"));
        Assert.Empty(Unseen(Text, "0.10.0", "0.10.0"));
        Assert.Empty(Unseen(Text, "0.10.0", "0.9.0"));
    }

    // AC-2: with no last seen version only the running one counts, and nothing when it has no section.
    [Fact]
    public void Unseen_FirstRun_OnlyRunning()
    {
        const string Text = "## 0.9.0\ni\n## 0.8.0\nh\n";

        Assert.Equal(["0.8.0=h"], Unseen(Text, null, "0.8.0"));
        Assert.Empty(Unseen(Text, null, "0.10.0"));
    }

    // AC-6: a section ends at the next level 1 or 2 heading, keeps deeper headings and inner blank lines, loses its
    // outer blank lines and gets \n line ends; an empty one and one of a prerelease are left out.
    [Fact]
    public void Unseen_SectionText()
    {
        const string Text = "# Changelog\r\n\r\nIntro.\r\n\r\n## 0.4.0  \r\n\r\n  \r\n### Fixes\r\n\r\n- One.\r\n\r\n- Two.\r\n\r\n"
            + "## Later\r\n\r\nNot part.\r\n## 0.3.0\r\n\r\n# Other\r\nx\r\n## 0.2.0-develop.1\r\ny\r\n## 0.2.0\r\n#tag";

        Assert.Equal(["0.2.0=#tag", "0.4.0=### Fixes\n\n- One.\n\n- Two."], Unseen(Text, "0.0.1", "1.0.0"));
        Assert.Empty(Unseen(string.Empty, "0.0.1", "1.0.0"));
    }

    // AC-1, AC-6: the page is "# Changelog X.Y.Z", a blank line and the section, below an ordinary Changelog note.
    [Fact]
    public void Ensure_Missing_CreatesFolderNoteAndPage()
    {
        NoteStore notes = new NoteStore(root);

        ChangelogNoteResult result = ChangelogNotes.Ensure(notes, Section("- One.\n- Two."));

        Assert.Equal((ChangelogNoteKind.Created, "Changelog/Changelog 0.6.0"), (result.Kind, result.Name));
        Assert.Equal(ChangelogNotes.NameFor(new Version(0, 6, 0)), result.Name);
        Assert.Equal("# Changelog 0.6.0\n\n- One.\n- Two.\n", File.ReadAllText(PagePath));
        Assert.True(File.Exists(Path.Combine(root, "Changelog.md")));
    }

    // AC-3: an existing page is never changed.
    [Fact]
    public void Ensure_Existing_Unchanged()
    {
        NoteStore notes = new NoteStore(root);
        ChangelogNotes.Ensure(notes, Section());
        File.WriteAllText(PagePath, "# mine\n");

        ChangelogNoteResult result = ChangelogNotes.Ensure(notes, Section());

        Assert.Equal((ChangelogNoteKind.Existing, "Changelog/Changelog 0.6.0"), (result.Kind, result.Name));
        Assert.Equal("# mine\n", File.ReadAllText(PagePath));
    }

    // AC-8: a sensitive Changelog note gets no pages.
    [Fact]
    public void Ensure_Sensitive_WritesNothing()
    {
        string path = Path.Combine(root, "Changelog.ctxs");
        Directory.CreateDirectory(root);
        File.WriteAllText(path, "{\"v\":1,\"text\":\"c2VhbGVk\"}");

        ChangelogNoteResult result = ChangelogNotes.Ensure(new NoteStore(root), Section());

        Assert.Equal(ChangelogNoteKind.Sensitive, result.Kind);
        Assert.False(File.Exists(PagePath));
        Assert.Equal("{\"v\":1,\"text\":\"c2VhbGVk\"}", File.ReadAllText(path));
    }
}
