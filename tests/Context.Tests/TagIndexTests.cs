using System.Text;
using Microsoft.Data.Sqlite;

namespace Context.Tests;

public sealed class TagIndexTests : IDisposable
{
    private readonly string parent;
    private readonly string root;
    private readonly NoteStore store;
    private readonly TagIndex index;

    public TagIndexTests()
    {
        parent = Path.Combine(Path.GetTempPath(), "context-tagindex-" + Guid.NewGuid().ToString("N"));
        root = Path.Combine(parent, "Context");
        Directory.CreateDirectory(parent);
        store = new NoteStore(root);
        index = new TagIndex(root);
    }

    public void Dispose()
    {
        if (Directory.Exists(parent))
        {
            foreach (string file in Directory.GetFiles(parent, "*", SearchOption.AllDirectories))
            {
                if (!OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                }
            }

            Directory.Delete(parent, recursive: true);
        }
    }

    private string DbPath => Path.Combine(root, TagIndex.FileName);

    // 132 AC-6: the index is always the file <root>/context.db, and there is no in-memory mode to switch to.
    [Fact]
    public void Sync_AlwaysCreatesAndUsesContextDb_AndThereIsNoInMemoryMember()
    {
        WriteNote("Plan", "#work");
        Assert.False(File.Exists(DbPath));

        index.Sync(store);

        Assert.True(File.Exists(DbPath));
        Assert.Equal(DbPath, index.FilePath);
        // Another instance sees what the first one stored without syncing: the data is in the file.
        Assert.Equal(["Plan"], new TagIndex(root).NotesWithTag("work"));
        System.Reflection.BindingFlags all = System.Reflection.BindingFlags.Instance
            | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public
            | System.Reflection.BindingFlags.NonPublic;
        Assert.DoesNotContain(typeof(TagIndex).GetMembers(all), m => m.Name.Contains("Memory", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(
            typeof(TagIndex).GetFields(all), f => f.FieldType == typeof(Microsoft.Data.Sqlite.SqliteConnection));
        Assert.False(typeof(IDisposable).IsAssignableFrom(typeof(TagIndex)));
    }

    private void WriteNote(string name, string text)
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, name + ".md"), text);
    }

    // 160 AC-5: NoteTags gives every (note, tag) row in one read, sorted by note then tag.
    [Fact]
    public void NoteTags_EveryRow_OneRead()
    {
        WriteNote("beta", "#work #[Big Plan]");
        WriteNote("Alpha", "#work");
        WriteNote("gamma", "no tags");
        index.Sync(store);
        int before = index.Reads;

        IReadOnlyList<(string Note, string Tag)> rows = index.NoteTags();

        Assert.Equal(before + 1, index.Reads);
        Assert.Equal([("Alpha", "work"), ("beta", "big plan"), ("beta", "work")], rows);
    }

    // 160 AC-5: an empty index has no rows; a bad file throws TagIndexException and stays as it was.
    [Fact]
    public void NoteTags_EmptyAndBadFile()
    {
        index.Sync(store);
        Assert.Empty(index.NoteTags());

        File.Delete(DbPath);
        byte[] garbage = new byte[2048];
        new Random(4).NextBytes(garbage);
        File.WriteAllBytes(DbPath, garbage);

        Assert.Throws<TagIndexException>(() => index.NoteTags());
        Assert.Equal(garbage, File.ReadAllBytes(DbPath));
    }

    /// <summary>Every (note, target) row of <c>note_links</c>, read directly.</summary>
    private List<(string Note, string Target)> LinkRows()
    {
        using SqliteConnection connection = Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT note, target FROM note_links ORDER BY note, target";
        using SqliteDataReader reader = command.ExecuteReader();
        List<(string, string)> rows = [];
        while (reader.Read())
        {
            rows.Add((reader.GetString(0), reader.GetString(1)));
        }

        return rows;
    }

    /// <summary>Rewrites a note and moves its last-write time forward, so the next sync re-parses it.</summary>
    private void EditNote(string name, string text)
    {
        string path = Path.Combine(root, name + ".md");
        DateTime before = File.GetLastWriteTimeUtc(path);
        File.WriteAllText(path, text);
        File.SetLastWriteTimeUtc(path, before.AddSeconds(5));
    }

    private static string Describe(NoteLink link) =>
        $"{link.Note}|{link.Direction}|{link.Missing}|{string.Join(",", link.SharedTags)}";

    /// <summary>Every (note, tag) row in the database, read directly.</summary>
    private List<(string Note, string Tag)> Rows()
    {
        string connectionString = new SqliteConnectionStringBuilder { DataSource = DbPath, Pooling = false }.ToString();
        using SqliteConnection connection = new SqliteConnection(connectionString);
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT note, tag FROM note_tags ORDER BY note, tag";
        using SqliteDataReader reader = command.ExecuteReader();
        List<(string, string)> rows = [];
        while (reader.Read())
        {
            rows.Add((reader.GetString(0), reader.GetString(1)));
        }

        return rows;
    }

    private SqliteConnection Open()
    {
        string connectionString = new SqliteConnectionStringBuilder { DataSource = DbPath, Pooling = false }.ToString();
        SqliteConnection connection = new SqliteConnection(connectionString);
        connection.Open();
        return connection;
    }

    private long UserVersion()
    {
        using SqliteConnection connection = Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version";
        return (long)command.ExecuteScalar()!;
    }

    // AC-3
    [Fact]
    public void Sync_CreatesFolderAndDatabase()
    {
        index.Sync(store);

        Assert.True(File.Exists(DbPath));
        Assert.Empty(Rows());
        Assert.Empty(index.Tags());
    }

    // AC-3
    [Fact]
    public void Sync_StoresExactlyTheCurrentPairs()
    {
        WriteNote("A", "# A\n#work #home");
        WriteNote("B", "#Work");
        File.WriteAllText(Path.Combine(root, "C.txt"), "#ignored");

        index.Sync(store);

        Assert.Equal([("A", "home"), ("A", "work"), ("B", "work")], Rows());
        Assert.Equal(
            [new TagCount("home", 1), new TagCount("work", 2)],
            index.Tags());
        Assert.Equal(["A", "B"], index.NotesWithTag("work"));
        Assert.Equal(["A", "B"], index.NotesWithTag("#WORK"));
        Assert.Empty(index.NotesWithTag("missing"));
    }

    // AC-3
    [Fact]
    public void Sync_RemovesDeletedNotesAndRemovedTags()
    {
        WriteNote("A", "#work #home");
        WriteNote("B", "#work");
        index.Sync(store);

        File.Delete(Path.Combine(root, "B.md"));
        string a = Path.Combine(root, "A.md");
        DateTime before = File.GetLastWriteTimeUtc(a);
        File.WriteAllText(a, "#home");
        File.SetLastWriteTimeUtc(a, before.AddSeconds(5));
        index.Sync(store);

        Assert.Equal([("A", "home")], Rows());
        Assert.Null(index.FindNote("B"));
    }

    // AC-3
    [Fact]
    public void Sync_UnchangedTime_DoesNotReparse()
    {
        WriteNote("A", "#old");
        string a = Path.Combine(root, "A.md");
        DateTime time = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(a, time);
        index.Sync(store);

        File.WriteAllText(a, "#new");
        File.SetLastWriteTimeUtc(a, time);
        index.Sync(store);
        Assert.Equal([("A", "old")], Rows());

        File.SetLastWriteTimeUtc(a, time.AddSeconds(1));
        index.Sync(store);
        Assert.Equal([("A", "new")], Rows());
    }

    // AC-4
    [Fact]
    public void Sync_UnreadableNote_IsSkipped_OthersSync()
    {
        WriteNote("A", "#work");
        WriteNote("B", "#work");
        index.Sync(store);
        string b = Path.Combine(root, "B.md");
        File.WriteAllText(b, "#work #secret");
        File.SetLastWriteTimeUtc(b, DateTime.UtcNow.AddMinutes(1));
        WriteNote("C", "#work");

        if (OperatingSystem.IsWindows())
        {
            using FileStream locked = new FileStream(b, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            index.Sync(store);
        }
        else
        {
            File.SetUnixFileMode(b, UnixFileMode.None);
            if (CanRead(b))
            {
                // Running as root: permissions don't stop reads, so there is nothing to test.
                return;
            }

            index.Sync(store);
        }

        Assert.Equal([("A", "work"), ("C", "work")], Rows());
        Assert.Equal("B", index.FindNote("B"));
        Assert.Empty(index.Links("B"));

        // Once readable again (same last-write time), the note is parsed on the next sync.
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(b, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        index.Sync(store);
        Assert.Equal([("A", "work"), ("B", "secret"), ("B", "work"), ("C", "work")], Rows());
    }

    private static bool CanRead(string path)
    {
        try
        {
            File.ReadAllText(path);
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    // AC-5
    [Fact]
    public void Links_SharedTags_SortedByName_NeverSelf()
    {
        WriteNote("A", "#work #home #solo");
        WriteNote("beta", "#home #work");
        WriteNote("Charlie", "#work");
        WriteNote("delta", "#other");
        index.Sync(store);

        IReadOnlyList<NoteLink> links = index.Links("a");

        Assert.Equal(["beta", "Charlie"], links.Select(l => l.Note));
        Assert.Equal(["home", "work"], links[0].SharedTags);
        Assert.Equal(["work"], links[1].SharedTags);
        Assert.DoesNotContain(links, l => l.Note == "A");
        Assert.Empty(index.Links("delta"));
        Assert.Empty(index.Links("missing"));
        Assert.Equal("A", index.FindNote("a"));
    }

    // AC-9, 024 AC-6
    [Fact]
    public void Garbage_Database_Throws_BytesUnchanged()
    {
        WriteNote("A", "#work");
        byte[] garbage = new byte[4096];
        new Random(22).NextBytes(garbage);
        File.WriteAllBytes(DbPath, garbage);

        Assert.Throws<TagIndexException>(() => index.Sync(store));
        Assert.Throws<TagIndexException>(() => index.Tags());
        Assert.Throws<TagIndexException>(() => index.Links("A"));
        Assert.Throws<TagIndexException>(() => index.NotesWithTag("work"));

        Assert.Equal(garbage, File.ReadAllBytes(DbPath));
        Assert.Equal(
            [Path.Combine(root, "A.md"), DbPath],
            Directory.GetFiles(root).Order(StringComparer.Ordinal));
    }

    // AC-9
    [Fact]
    public void TagIndexException_IsIOException()
    {
        Assert.IsAssignableFrom<IOException>(new TagIndexException("x"));
    }

    // Security: names and tags go in as parameters, so quotes and SQL text are stored literally.
    [Fact]
    public void Sync_NameWithQuotes_StoredLiterally()
    {
        WriteNote("x'); DROP TABLE notes; --", "#work");
        WriteNote("y", "#work");
        index.Sync(store);

        Assert.Equal(["x'); DROP TABLE notes; --", "y"], index.NotesWithTag("work"));
        Assert.Equal(["y"], index.Links("x'); DROP TABLE notes; --").Select(l => l.Note));
    }

    // 024 AC-4
    [Theory]
    [InlineData("#[Project Alpha]", "project alpha")]
    [InlineData("[project alpha]", "project alpha")]
    [InlineData("project   alpha", "project alpha")]
    [InlineData(" Project Alpha ", "project alpha")]
    [InlineData("#[ Project \t Alpha ]", "project alpha")]
    [InlineData("#work", "work")]
    [InlineData("#WORK", "work")]
    [InlineData("#[work]", "work")]
    [InlineData("", "")]
    [InlineData("#", "")]
    [InlineData("#[]", "")]
    public void NormalizeTag_AcceptsBothForms(string tag, string normalized)
    {
        Assert.Equal(normalized, TagIndex.NormalizeTag(tag));
    }

    // 024 AC-5
    [Fact]
    public void Links_BracketAndPlainForms_AreOneTag()
    {
        WriteNote("A", "#[project alpha]");
        WriteNote("B", "#[Project  Alpha]");
        WriteNote("C", "#work");
        WriteNote("D", "#[work]");
        index.Sync(store);

        Assert.Equal(["B"], index.Links("A").Select(l => l.Note));
        Assert.Equal(["project alpha"], index.Links("A")[0].SharedTags);
        Assert.Equal(["D"], index.Links("C").Select(l => l.Note));
        Assert.Equal(["work"], index.Links("C")[0].SharedTags);
        Assert.Equal(
            [new TagCount("project alpha", 2), new TagCount("work", 2)],
            index.Tags());
        Assert.Equal(["A", "B"], index.NotesWithTag("#[Project Alpha]"));
    }

    // 024 AC-6
    [Fact]
    public void Sync_SetsUserVersion_OnNewDatabase()
    {
        index.Sync(store);

        Assert.Equal(TagIndex.ParserVersion, UserVersion());
        Assert.Equal(29, TagIndex.ParserVersion);
    }

    // 024 AC-6
    [Fact]
    public void Sync_VersionZeroDatabase_ReparsesOnce()
    {
        WriteNote("A", "#old");
        WriteNote("B", "#keep");
        string a = Path.Combine(root, "A.md");
        DateTime time = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(a, time);
        index.Sync(store);

        // Make it look like an index written by the 022 parser: version 0, and A's file has a bracket
        // tag that the old parser did not see.
        using (SqliteConnection connection = Open())
        {
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "PRAGMA user_version = 0; DELETE FROM note_tags WHERE note = 'A';";
            command.ExecuteNonQuery();
        }

        File.WriteAllText(a, "#[a b]");
        File.SetLastWriteTimeUtc(a, time);
        Assert.Equal(0, UserVersion());

        index.Sync(store);

        Assert.Equal([("A", "a b"), ("B", "keep")], Rows());
        Assert.Equal(TagIndex.ParserVersion, UserVersion());

        // Upgraded once: unchanged times are not re-parsed again.
        File.WriteAllText(a, "#[c d]");
        File.SetLastWriteTimeUtc(a, time);
        index.Sync(store);

        Assert.Equal([("A", "a b"), ("B", "keep")], Rows());
        Assert.Equal(TagIndex.ParserVersion, UserVersion());
    }

    // 024 AC-6: a newer version is left alone, not lowered.
    [Fact]
    public void Sync_NewerVersion_IsKept()
    {
        index.Sync(store);
        using (SqliteConnection connection = Open())
        {
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "PRAGMA user_version = 30";
            command.ExecuteNonQuery();
        }

        index.Sync(store);

        Assert.Equal(30, UserVersion());
    }

    // 943 AC-1: nothing inside a ~~~ block is indexed: no tag, person or link row; a ``` line inside does not close it,
    // and the text after the closing ~~~ counts.
    [Fact]
    public void Sync_TildeFence_IndexesNothingInside()
    {
        WriteNote("A", "~~~\n#t @[Ann] [[B]]\n```\n#t2 @[Bo] [[C]]\n~~~\n#after");
        WriteNote("B", "b");
        WriteNote("C", "c");
        index.Sync(store);

        Assert.Equal([("A", "after")], Rows());
        Assert.Empty(PeopleRows());
        Assert.Empty(LinkRows());
    }

    // 943 AC-4: mentions that differ only in casing, U+0130 too, are one note_people key with the first spelling.
    [Fact]
    public void Sync_MentionCasing_OneKey()
    {
        WriteNote("A", "@[\u0130X] @[\u0130x] @[ann] @[ANN]");
        index.Sync(store);

        Assert.Equal([("A", "ann", "ann"), ("A", "\u0130x", "\u0130X")], PeopleRows());
    }

    // 943 AC-6: the parser version is 29 (1122), and an index at 25 holding rows from a ~~~ block and an "@[a `b] c`" mention
    // re-parses the unchanged note on the next Sync, which drops them.
    [Fact]
    public void Sync_Version25Database_ReparsesFencesAndSpans()
    {
        Assert.Equal(29, TagIndex.ParserVersion);
        WriteNoteAt("A", "~~~\n#inside\n~~~\n@[a `b] c` #after\n", Day1);
        index.Sync(store);
        Assert.Equal([("A", "after")], Rows());
        Assert.Empty(PeopleRows());
        using (SqliteConnection connection = Open())
        {
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "INSERT INTO note_tags(note, tag) VALUES('A', 'inside'); "
                + "INSERT INTO note_people(note, person, spelling) VALUES('A', 'a `b', 'a `b'); "
                + "PRAGMA user_version = 25;";
            command.ExecuteNonQuery();
        }

        Assert.Equal(25, UserVersion());

        index.Sync(store);

        Assert.Equal(29, UserVersion());
        Assert.Equal([("A", "after")], Rows());
        Assert.Empty(PeopleRows());
    }

    // 048 AC-4: the old constructor means a tag link only.
    [Fact]
    public void NoteLink_OldConstructor_IsTagOnly()
    {
        NoteLink link = new NoteLink("A", ["work"]);

        Assert.Equal(NoteLinkDirection.None, link.Direction);
        Assert.False(link.Missing);
    }

    // 048 AC-3
    [Theory]
    [InlineData("Beta")]
    [InlineData("beta")]
    [InlineData("beta.MD")]
    [InlineData("BETA.md")]
    public void Links_TargetResolvesLikeOpen(string target)
    {
        WriteNote("A", $"[[{target}]]");
        WriteNote("Beta", "plain");
        index.Sync(store);

        Assert.Equal(["Beta|To|False|"], index.Links("A").Select(Describe));
        Assert.Equal(["A|From|False|"], index.Links("Beta").Select(Describe));
    }

    // 048 AC-3: exact before ignoring case, and the name as written before stripping .md.
    [Fact]
    public void Links_Resolve_ExactFirst_ThenWithoutMd()
    {
        WriteNote("A", "[[x.md]] [[Y]]");
        WriteNote("x.md", "plain");
        WriteNote("x", "plain");
        WriteNote("y", "plain");
        index.Sync(store);

        Assert.Equal(["x.md|To|False|", "y|To|False|"], index.Links("A").Select(Describe));

        NameLookup names = new NameLookup(["Beta", "beta", "c"]);
        Assert.Equal("beta", names.Resolve("beta"));
        Assert.Equal("Beta", names.Resolve("Beta.md"));
        Assert.Equal("c", names.Resolve("C.MD"));
        Assert.Null(names.Resolve(".md"));
        Assert.Null(names.Resolve("d"));
    }

    // 048 AC-4
    [Fact]
    public void Links_Directions_SharedTags_OnceEach_NeverSelf_Sorted()
    {
        WriteNote("A", "#work [[Beta]] [[A]] [[a.md]] [[charlie]] [[Beta.md]]");
        WriteNote("Beta", "#work #home [[A]]");
        WriteNote("charlie", "#home");
        WriteNote("Delta", "[[a]]");
        WriteNote("echo", "#work");
        index.Sync(store);

        Assert.Equal(
            ["Beta|Both|False|work", "charlie|To|False|", "Delta|From|False|", "echo|None|False|work"],
            index.Links("A").Select(Describe));
        Assert.Equal(
            ["A|Both|False|work", "charlie|None|False|home", "echo|None|False|work"],
            index.Links("Beta").Select(Describe));
        Assert.Equal(["A|To|False|"], index.Links("Delta").Select(Describe));
    }

    // 048 AC-4: a note that only links to itself has no links.
    [Fact]
    public void Links_SelfLinkOnly_IsNoLink()
    {
        WriteNote("A", "[[A]] [[a.md]]");
        index.Sync(store);

        Assert.Empty(index.Links("A"));
    }

    // 048 AC-5
    // 957 AC-4: a link written in the escaped form is a backlink of "Plan [draft]" and no missing-note row; the
    // unescaped "[[Plan [draft]]]" is no link at all.
    [Fact]
    public void Links_EscapedLink_FindsBracketNote()
    {
        WriteNote("Plan [draft]", "plan");
        WriteNote("Linker", @"see [[Plan \[draft\]#Next]] and [[plan \[DRAFT\]]]");
        WriteNote("Broken", "see [[Plan [draft]]]");
        index.Sync(store);

        Assert.Equal(["Linker|From|False|"], index.Links("Plan [draft]").Select(Describe));
        Assert.Equal(["Plan [draft]|To|False|"], index.Links("Linker").Select(Describe));
        Assert.Empty(index.Links("Broken"));
    }

    [Fact]
    public void Links_MissingTarget_ResolvesOnceTheNoteExists_WithoutReparsing()
    {
        WriteNote("A", "[[Gamma]] [[gamma.md]]");
        string a = Path.Combine(root, "A.md");
        DateTime time = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(a, time);
        index.Sync(store);

        NoteLink missing = Assert.Single(index.Links("A"));
        Assert.Equal("Gamma", missing.Note);
        Assert.Equal(NoteLinkDirection.To, missing.Direction);
        Assert.True(missing.Missing);
        Assert.Empty(missing.SharedTags);

        // A changes on disk but keeps its time, so it must not be read again: the old link stays.
        File.WriteAllText(a, "[[Other]]");
        File.SetLastWriteTimeUtc(a, time);
        WriteNote("Gamma", "plain");
        index.Sync(store);

        Assert.Equal(["Gamma|To|False|"], index.Links("A").Select(Describe));
        Assert.Equal(["A|From|False|"], index.Links("Gamma").Select(Describe));
        Assert.Equal([("A", "Gamma"), ("A", "gamma.md")], LinkRows());
    }

    // 048 AC-6
    [Fact]
    public void Sync_KeepsNoteLinksUpToDate()
    {
        WriteNote("A", "[[Beta]] [[Gamma]]");
        WriteNote("Beta", "[[A]]");
        index.Sync(store);
        Assert.Equal([("A", "Beta"), ("A", "Gamma"), ("Beta", "A")], LinkRows());

        EditNote("A", "[[Gamma]]");
        index.Sync(store);
        Assert.Equal([("A", "Gamma"), ("Beta", "A")], LinkRows());
        Assert.Equal(["Beta|From|False|", "Gamma|To|True|"], index.Links("A").Select(Describe));

        File.Delete(Path.Combine(root, "A.md"));
        index.Sync(store);
        Assert.Equal([("Beta", "A")], LinkRows());
        Assert.Equal(["A|To|True|"], index.Links("Beta").Select(Describe));
    }

    // 048 AC-6: orphaned link rows (no note row) are removed.
    [Fact]
    public void Sync_RemovesOrphanedLinkRows()
    {
        WriteNote("A", "plain");
        index.Sync(store);
        using (SqliteConnection connection = Open())
        {
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "INSERT INTO note_links(note, target) VALUES('Ghost', 'A')";
            command.ExecuteNonQuery();
        }

        index.Sync(store);

        Assert.Empty(LinkRows());
        Assert.Empty(index.Links("A"));
    }

    // 048 AC-6: an unreadable note has no link rows and is retried.
    [Fact]
    public void Sync_UnreadableNote_HasNoLinks_AndIsRetried()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        WriteNote("A", "plain");
        WriteNote("B", "[[A]]");
        index.Sync(store);
        string b = Path.Combine(root, "B.md");
        File.WriteAllText(b, "[[A]] [[C]]");
        File.SetLastWriteTimeUtc(b, DateTime.UtcNow.AddMinutes(1));
        File.SetUnixFileMode(b, UnixFileMode.None);
        if (CanRead(b))
        {
            return;
        }

        index.Sync(store);
        Assert.Empty(LinkRows());
        Assert.Empty(index.Links("A"));

        File.SetUnixFileMode(b, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        index.Sync(store);
        Assert.Equal([("B", "A"), ("B", "C")], LinkRows());
    }

    // 048 AC-6: a version 1 database gets the links of unchanged notes after one sync.
    [Fact]
    public void Sync_VersionOneDatabase_ParsesLinksOnce()
    {
        WriteNote("A", "#work [[Beta]]");
        WriteNote("Beta", "plain");
        string a = Path.Combine(root, "A.md");
        DateTime time = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(a, time);
        index.Sync(store);

        // Make it look like an index from before note links: version 1 and no link rows.
        using (SqliteConnection connection = Open())
        {
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "PRAGMA user_version = 1; DELETE FROM note_links WHERE note = 'A';";
            command.ExecuteNonQuery();
        }

        Assert.Empty(LinkRows());
        Assert.Equal(1, UserVersion());

        index.Sync(store);

        Assert.Equal([("A", "Beta")], LinkRows());
        Assert.Equal([("A", "work")], Rows());
        Assert.Equal(TagIndex.ParserVersion, UserVersion());
        Assert.Equal(["Beta|To|False|"], index.Links("A").Select(Describe));
    }

    // 048 AC-6: a database that isn't valid still throws and is left as it was.
    [Fact]
    public void Garbage_Database_LinksThrow_BytesUnchanged()
    {
        WriteNote("A", "[[B]]");
        byte[] garbage = new byte[4096];
        new Random(48).NextBytes(garbage);
        File.WriteAllBytes(DbPath, garbage);

        Assert.Throws<TagIndexException>(() => index.Sync(store));
        Assert.Throws<TagIndexException>(() => index.Links("A"));
        Assert.Equal(garbage, File.ReadAllBytes(DbPath));
    }

    // Security: link targets go in as parameters and are stored literally.
    [Fact]
    public void Sync_TargetWithQuotes_StoredLiterally()
    {
        WriteNote("A", "[[x'); DROP TABLE notes; --]]");
        index.Sync(store);

        Assert.Equal([("A", "x'); DROP TABLE notes; --")], LinkRows());
        Assert.Equal(["x'); DROP TABLE notes; --|To|True|"], index.Links("A").Select(Describe));
    }

    // Job 123, AC-14 ----------------------------------------------------------------------------

    [Fact]
    public void BusyTimeout_IsFiveSeconds()
    {
        Assert.Equal(TimeSpan.FromSeconds(5), TagIndex.BusyTimeout);
    }

    // AC-14: another connection holds a write lock for 1 s; Sync waits for it and succeeds.
    [Fact]
    public async Task Sync_WhileLockedForOneSecond_WaitsAndSucceeds()
    {
        WriteNote("A", "#work");
        index.Sync(store);
        WriteNote("B", "#work");

        using SqliteConnection other = OpenWithoutTimeout();
        Execute(other, "BEGIN EXCLUSIVE");
        Task release = Task.Run(() =>
        {
            Thread.Sleep(1000);
            Execute(other, "COMMIT");
        });

        index.Sync(store);
        await release;

        Assert.Equal(["A", "B"], index.NotesWithTag("work"));
    }

    // AC-14: a lock held past the timeout makes Sync throw, and the database is unchanged.
    [Fact]
    public void Sync_LockedPastTimeout_ThrowsAndLeavesDatabaseUnchanged()
    {
        WriteNote("A", "#work");
        index.Sync(store);
        WriteNote("B", "#work");
        TagIndex shortWait = new TagIndex(root, TimeSpan.FromMilliseconds(200));
        byte[] before = File.ReadAllBytes(DbPath);

        using (SqliteConnection other = OpenWithoutTimeout())
        {
            // The other connection only locks; it changes nothing and rolls back.
            Execute(other, "BEGIN EXCLUSIVE");
            Assert.Throws<TagIndexException>(() => shortWait.Sync(store));
            Execute(other, "ROLLBACK");
        }

        Assert.Equal(before, File.ReadAllBytes(DbPath));
        Assert.Equal(["A"], index.NotesWithTag("work"));
    }

    private SqliteConnection OpenWithoutTimeout()
    {
        SqliteConnection connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = DbPath,
            Pooling = false,
        }.ToString());
        connection.Open();
        return connection;
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    // 136 AC-3: a sensitive note has no row in any table; a link to it counts as missing.
    [Fact]
    public void Sync_SensitiveNote_HasNoRows()
    {
        WriteNote("Plan", "#secret [[Other]]");
        WriteNote("Other", "#kept [[Plan]]");
        index.Sync(store);
        Assert.Contains(("Plan", "secret"), Rows());

        File.Delete(Path.Combine(root, "Plan.md"));
        File.WriteAllText(Path.Combine(root, "Plan.ctxs"), "#secret [[Other]]");
        index.Sync(store);

        Assert.Equal([("Other", "kept")], Rows());
        Assert.Equal([("Other", "Plan")], LinkRows());
        Assert.Null(index.FindNote("Plan"));
        NoteLink link = Assert.Single(index.Links("Other"));
        Assert.True(link.Missing);
    }

    // Writes a note below the root, creating the folders of its parents.
    private void WriteNested(string name, string text)
    {
        string path = Path.Combine([root, .. name.Split('/')]) + ".md";
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private List<string> NoteRows()
    {
        using SqliteConnection connection = Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM notes ORDER BY name";
        using SqliteDataReader reader = command.ExecuteReader();
        List<string> rows = [];
        while (reader.Read())
        {
            rows.Add(reader.GetString(0));
        }

        return rows;
    }

    // 152 AC-9: subpages are stored by full name and [[Parent/Title]] resolves ignoring case.
    [Fact]
    public void Sync_Subpages_ByFullName_AndLinksResolve()
    {
        WriteNested("Meetings", "#work");
        WriteNested("Meetings/Meeting 1", "#work #call");
        WriteNested("Plan", "see [[meetings/MEETING 1]]");
        WriteNested("Orphan/Child", "#work");

        index.Sync(store);

        Assert.Equal(["Meetings", "Meetings/Meeting 1", "Plan"], NoteRows());
        Assert.Equal([("Meetings", "work"), ("Meetings/Meeting 1", "call"), ("Meetings/Meeting 1", "work")], Rows());
        Assert.Equal(["Meetings", "Meetings/Meeting 1"], index.NotesWithTag("work"));
        Assert.Equal("Meetings/Meeting 1", index.FindNote("meetings/meeting 1"));
        Assert.Equal(["Meetings/Meeting 1|To|False|"], index.Links("Plan").Select(Describe));
        Assert.Equal("Meetings/Meeting 1", new NameLookup(store.List().Select(n => n.Name)).Resolve("MEETINGS/meeting 1"));
    }

    // 152 AC-9: after a rename or move, the old names are gone from notes, note_tags and note_links.
    [Fact]
    public void Sync_AfterRenameAndMove_OldNamesGone()
    {
        WriteNested("Meetings", "#work");
        WriteNested("Meetings/Meeting 1", "#call [[Plan]]");
        WriteNested("Archive", "plain");
        WriteNested("Plan", "plain");
        index.Sync(store);

        store.Rename("Meetings", "Calls");
        index.Sync(store);

        Assert.Equal(["Archive", "Calls", "Calls/Meeting 1", "Plan"], NoteRows());
        Assert.Equal([("Calls", "work"), ("Calls/Meeting 1", "call")], Rows());
        Assert.Equal([("Calls/Meeting 1", "Plan")], LinkRows());

        store.Move("Calls/Meeting 1", "Archive");
        index.Sync(store);

        Assert.Equal(["Archive", "Archive/Meeting 1", "Calls", "Plan"], NoteRows());
        Assert.Equal([("Archive/Meeting 1", "call"), ("Calls", "work")], Rows());
        Assert.Equal([("Archive/Meeting 1", "Plan")], LinkRows());
    }

    // 152 AC-2 / AC-9: a version 2 database is re-parsed once and keeps every top-level note's tags and links.
    [Fact]
    public void Sync_VersionTwoDatabase_ReparsesOnce_KeepsTopLevel()
    {
        WriteNote("A", "#work [[Beta]]");
        WriteNote("Beta", "#home");
        index.Sync(store);
        using (SqliteConnection connection = Open())
        {
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "PRAGMA user_version = 2;";
            command.ExecuteNonQuery();
        }

        index.Sync(store);

        Assert.Equal(29, TagIndex.ParserVersion);
        Assert.Equal(TagIndex.ParserVersion, UserVersion());
        Assert.Equal(["A", "Beta"], NoteRows());
        Assert.Equal([("A", "work"), ("Beta", "home")], Rows());
        Assert.Equal([("A", "Beta")], LinkRows());
    }

    /// <summary>Every (note, person, spelling) row of <c>note_people</c>, read directly.</summary>
    private List<(string Note, string Person, string Spelling)> PeopleRows()
    {
        using SqliteConnection connection = Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT note, person, spelling FROM note_people ORDER BY note, person";
        using SqliteDataReader reader = command.ExecuteReader();
        List<(string, string, string)> rows = [];
        while (reader.Read())
        {
            rows.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2)));
        }

        return rows;
    }

    private static string Describe(PersonCount person) => $"{person.Person}|{person.Count}";

    // 156 AC-3: Sync stores each note's mentions by key with the spelling, and drops them with the note.
    [Fact]
    public void Sync_StoresMentions_ByKey_AndDropsThemWithTheNote()
    {
        WriteNote("Plan", "Call @[Anna  Schmidt] and @[ANNA schmidt], then @[Bob].");
        WriteNote("Other", "`@[Anna]` @[a/b] a@[Bob]");
        index.Sync(store);

        Assert.Equal([("Plan", "anna schmidt", "Anna Schmidt"), ("Plan", "bob", "Bob")], PeopleRows());

        EditNote("Plan", "Only @[Bob] now");
        index.Sync(store);
        Assert.Equal([("Plan", "bob", "Bob")], PeopleRows());

        File.Delete(Path.Combine(root, "Plan.md"));
        index.Sync(store);
        Assert.Empty(PeopleRows());
    }

    // 156 AC-3: a person is found ignoring case and whitespace runs, and never in their own page.
    [Fact]
    public void NotesMentioning_IgnoresCaseAndSpaces_NeverTheOwnPage()
    {
        WriteNote("people", "# people");
        WriteNested("people/Anna Schmidt", "I am @[Anna Schmidt]");
        WriteNote("b plan", "@[ANNA  schmidt]");
        WriteNote("A plan", "@[anna schmidt]");
        WriteNote("Other", "@[Bob]");
        index.Sync(store);

        Assert.Equal(["A plan", "b plan"], index.NotesMentioning("anna schmidt"));
        Assert.Equal(["A plan", "b plan"], index.NotesMentioning("  Anna   SCHMIDT "));
        Assert.Empty(index.NotesMentioning("Carl"));
    }

    // 156 AC-4: each person once, sorted ignoring case, with counts; the page title wins, else the ordinal-first spelling.
    [Fact]
    public void People_OncePerPerson_SortedWithCounts_PageTitleOrFirstSpelling()
    {
        WriteNote("people", "# people");
        WriteNested("people/Anna Schmidt", "@[anna schmidt] is me");
        WriteNote("A", "@[anna schmidt] @[bob] @[Carl]");
        WriteNote("B", "@[ANNA SCHMIDT] @[Bob]");
        WriteNote("C", "@[BOB]");
        index.Sync(store);

        Assert.Equal(["Anna Schmidt|2", "BOB|3", "Carl|1"], index.People().Select(Describe));
        Assert.Equal("Anna Schmidt", index.PersonName("ANNA schmidt"));
        Assert.Equal("BOB", index.PersonName("bob"));
        Assert.Null(index.PersonName("nobody"));
        Assert.Equal(nameof(PersonCount), new PersonCount("x", 1).ToString());
    }

    // 609 AC-4, AC-8: @[Schmidt, Anna] and @[Anna Schmidt] are one person, found by either spelling.
    [Fact]
    public void People_SurnameComma_SamePerson()
    {
        WriteNote("A", "met @[Schmidt, Anna]");
        WriteNote("B", "met @[Anna Schmidt]");
        index.Sync(store);

        Assert.Equal(["A", "B"], index.NotesMentioning("Anna Schmidt"));
        Assert.Equal(["A", "B"], index.NotesMentioning("Schmidt, Anna"));
        Assert.Equal(["Anna Schmidt|2"], index.People().Select(Describe));
        Assert.Equal("Anna Schmidt", index.PersonName("Schmidt, Anna"));
        Assert.Equal([("A", "anna schmidt", "Anna Schmidt"), ("B", "anna schmidt", "Anna Schmidt")], PeopleRows());
    }

    // 609 AC-8: with a person page, a typed Surname, Firstname gives the page's title.
    [Fact]
    public void PersonName_SurnameComma_PageTitle()
    {
        WriteNote("people", "# people");
        WriteNested("people/Anna Schmidt", "# Anna Schmidt");
        WriteNote("A", "met @[Schmidt, Anna]");
        index.Sync(store);

        Assert.Equal("Anna Schmidt", index.PersonName("Schmidt, Anna"));
        Assert.Equal(["A"], index.NotesMentioning("schmidt,anna"));
    }

    // 609 AC-4: an index at version 21 holding the old "schmidt, anna" row re-parses the unchanged note on the next
    // Sync, which stores the swapped name.
    [Fact]
    public void People_Version21Database_ReparsesSurnameComma()
    {
        WriteNoteAt("A", "met @[Schmidt, Anna]", Day1);
        WriteNoteAt("B", "met @[Anna Schmidt]", Day1);
        index.Sync(store);
        using (SqliteConnection connection = Open())
        {
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "DELETE FROM note_people WHERE note = 'A'; "
                + "INSERT INTO note_people(note, person, spelling) VALUES('A', 'schmidt, anna', 'Schmidt, Anna'); "
                + "PRAGMA user_version = 21;";
            command.ExecuteNonQuery();
        }

        index.Sync(store);

        Assert.Equal(29, UserVersion());
        Assert.Equal([("A", "anna schmidt", "Anna Schmidt"), ("B", "anna schmidt", "Anna Schmidt")], PeopleRows());
        Assert.Equal(["A", "B"], index.NotesMentioning("Schmidt, Anna"));
        Assert.Equal(["Anna Schmidt|2"], index.People().Select(Describe));
    }

    // 156 AC-4: a person mentioned only on their own page is not listed.
    [Fact]
    public void People_OnlyOnTheirOwnPage_IsNotListed()
    {
        WriteNote("People", "# People");
        WriteNested("People/Anna", "@[Anna]");
        index.Sync(store);

        Assert.Empty(index.People());
        Assert.Empty(index.NotesMentioning("anna"));
    }

    // 156 AC-3: a version 3 database is re-parsed once, so mentions written before the upgrade are found.
    [Fact]
    public void Sync_VersionThreeDatabase_ReparsesOnce()
    {
        WriteNote("A", "@[Anna] #work");
        string a = Path.Combine(root, "A.md");
        DateTime time = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(a, time);
        index.Sync(store);
        using (SqliteConnection connection = Open())
        {
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "DROP TABLE note_people; PRAGMA user_version = 3;";
            command.ExecuteNonQuery();
        }

        Assert.Equal(3, UserVersion());

        index.Sync(store);

        Assert.Equal(TagIndex.ParserVersion, UserVersion());
        Assert.Equal([("A", "anna", "Anna")], PeopleRows());
        Assert.Equal([("A", "work")], Rows());

        // Upgraded once: an unchanged time is not re-parsed again.
        File.WriteAllText(a, "@[Bob]");
        File.SetLastWriteTimeUtc(a, time);
        index.Sync(store);

        Assert.Equal([("A", "anna", "Anna")], PeopleRows());
    }

    /// <summary>Every (note, key, value_key, value) row of <c>note_attributes</c>, read directly.</summary>
    private List<(string Note, string Key, string ValueKey, string Value)> AttributeRows()
    {
        using SqliteConnection connection = Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT note, key, value_key, value FROM note_attributes ORDER BY note, key, value_key";
        using SqliteDataReader reader = command.ExecuteReader();
        List<(string, string, string, string)> rows = [];
        while (reader.Read())
        {
            rows.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3)));
        }

        return rows;
    }

    // 291 AC-1: AttributeValues gives exactly the key's rows as stored, by note (ordinal), then line order; an unused key
    // gives nothing. The key is a parameter, so a quote in it is plain text.
    [Fact]
    public void AttributeValues_KeyRows_ByNoteThenLine()
    {
        WriteNote("bob", "role:: Zed\nrole:: [[Lead]]\naffiliation:: ACME\nrole:: alpha\n");
        WriteNote("Zoe", "role:: Chef\n");
        WriteNote("anna", "Role::   Team  lead \nrole:: team lead\n");
        index.Sync(store);

        Assert.Equal(
            [("Zoe", "Chef"), ("anna", "Team lead"), ("bob", "Zed"), ("bob", "[[Lead]]"), ("bob", "alpha")],
            index.AttributeValues("role"));
        Assert.Equal([("bob", "ACME")], index.AttributeValues("affiliation"));
        Assert.Empty(index.AttributeValues("aliases"));
        Assert.Empty(index.AttributeValues("role' OR 1=1 --"));
    }

    // 332 AC-2 / AC-8: an affiliation list is stored as one row per part; another key with a comma stays one row.
    [Fact]
    public void Sync_AffiliationList_OneRowPerPart()
    {
        WriteNote("Anna", "# Anna\naffiliation:: [[ACME]], Beta GmbH\nrole:: Lead, Sales\n");
        index.Sync(store);

        Assert.Equal([("Anna", "[[ACME]]"), ("Anna", "Beta GmbH")], index.AttributeValues("affiliation"));
        Assert.Equal([("Anna", "Lead, Sales")], index.AttributeValues("role"));
        Assert.Equal(
            [
                ("Anna", "affiliation", "acme", "[[ACME]]"),
                ("Anna", "affiliation", "beta gmbh", "Beta GmbH"),
                ("Anna", "role", "lead, sales", "Lead, Sales"),
            ],
            AttributeRows());
    }

    // 332 AC-4: a single value still works, and repeated lines store each distinct affiliation once per note, the
    // first spelling kept.
    [Fact]
    public void Sync_AffiliationLines_EachPartOncePerNote()
    {
        WriteNote("Anna", "affiliation:: [[ACME]]\n");
        WriteNote("Bob", "affiliation:: ACME\naffiliation:: Beta, acme\naffiliation:: , \n");
        index.Sync(store);

        Assert.Equal([("Anna", "[[ACME]]")], index.AttributeValues("affiliation").Where(r => r.Note == "Anna"));
        Assert.Equal([("Bob", "ACME"), ("Bob", "Beta")], index.AttributeValues("affiliation").Where(r => r.Note == "Bob"));
        Assert.Equal(["Anna", "Bob"], index.NotesWithAttribute("affiliation", "acme"));
        Assert.Equal(["Bob"], index.NotesWithAttribute("affiliation", "BETA"));
    }

    // 332 AC-9: a version 15 database with the old whole-line affiliation row is re-parsed on the next Sync and then
    // holds the part rows.
    [Fact]
    public void Sync_Version15Database_SplitsAffiliations()
    {
        WriteNote("Anna", "affiliation:: [[ACME]], Beta GmbH\n");
        File.SetLastWriteTimeUtc(Path.Combine(root, "Anna.md"), new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc));
        index.Sync(store);
        using (SqliteConnection connection = Open())
        {
            // As the version 15 parser left it: the whole line was one value.
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "PRAGMA user_version = 15; DELETE FROM note_attributes; "
                + "INSERT INTO note_attributes(note, key, value_key, value) "
                + "VALUES('Anna', 'affiliation', '[[acme]], beta gmbh', '[[ACME]], Beta GmbH');";
            command.ExecuteNonQuery();
        }

        index.Sync(store);

        Assert.Equal(29, UserVersion());
        Assert.Equal([("Anna", "[[ACME]]"), ("Anna", "Beta GmbH")], index.AttributeValues("affiliation"));
    }

    // 157 AC-3: Sync stores each note's attributes with the value key, keeps them up to date and drops them with the note.
    [Fact]
    public void Sync_StoresAttributes_AndDropsThemWithTheNote()
    {
        WriteNote("Anna", "# Anna\nRole:: Bereichsleiter\naffiliation:: [[ACME]]\nrole::\n");
        WriteNote("Bob", "role:: x'); DROP TABLE notes; --");
        index.Sync(store);

        Assert.Equal(
            [
                ("Anna", "affiliation", "acme", "[[ACME]]"),
                ("Anna", "role", "bereichsleiter", "Bereichsleiter"),
                ("Bob", "role", "x'); drop table notes; --", "x'); DROP TABLE notes; --"),
            ],
            AttributeRows());

        EditNote("Anna", "role:: Chef");
        index.Sync(store);
        Assert.Equal(["Anna"], index.NotesWithAttribute("role", "chef"));
        Assert.Empty(index.NotesWithAttribute("role", "Bereichsleiter"));

        File.Delete(Path.Combine(root, "Anna.md"));
        index.Sync(store);
        Assert.Equal([("Bob", "role", "x'); drop table notes; --", "x'); DROP TABLE notes; --")], AttributeRows());
    }

    // 157 AC-2 / AC-3: a value matches by its value key (a [[link]] by its target, ignoring case), each note once, sorted.
    [Fact]
    public void NotesWithAttribute_MatchesLinkAndPlainValues_Sorted()
    {
        WriteNote("b", "affiliation:: [[ACME]]");
        WriteNote("A", "affiliation:: ACME");
        WriteNote("C", "affiliation:: acme\naffiliation:: [[ ACME ]]");
        WriteNote("D", "employer:: ACME");
        index.Sync(store);

        Assert.Equal(["A", "b", "C"], index.NotesWithAttribute("affiliation", "[[acme]]"));
        Assert.Equal(["A", "b", "C"], index.NotesWithAttribute("affiliation", "ACME"));
        Assert.Empty(index.NotesWithAttribute("affiliation", "ACM"));
        Assert.Equal(["A", "b", "C"], index.NotesWithoutAttribute("employer"));
    }

    // 157 AC-3: only re-parsed notes change: an attribute added to a file whose time didn't change is not seen.
    [Fact]
    public void Sync_Attributes_OnlyReparsedNotesChange()
    {
        WriteNote("A", "role:: one");
        string a = Path.Combine(root, "A.md");
        DateTime time = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(a, time);
        index.Sync(store);

        File.WriteAllText(a, "role:: two");
        File.SetLastWriteTimeUtc(a, time);
        index.Sync(store);

        Assert.Equal([("A", "role", "one", "one")], AttributeRows());
    }

    // 157 AC-3: a sensitive note has no attribute rows.
    [Fact]
    public void Sync_SensitiveNote_HasNoAttributeRows()
    {
        WriteNote("Plan", "role:: secret");
        index.Sync(store);
        Assert.Single(AttributeRows());

        File.Delete(Path.Combine(root, "Plan.md"));
        File.WriteAllText(Path.Combine(root, "Plan.ctxs"), "role:: secret");
        index.Sync(store);

        Assert.Empty(AttributeRows());
        Assert.Empty(index.NotesWithAttribute("role", "secret"));
    }

    // 157 AC-3: a version 4 database is re-parsed once and set to 5, so attributes written before the upgrade are found.
    [Fact]
    public void Sync_VersionFourDatabase_ReparsesOnce()
    {
        WriteNote("A", "role:: Chef #work");
        string a = Path.Combine(root, "A.md");
        DateTime time = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(a, time);
        index.Sync(store);
        using (SqliteConnection connection = Open())
        {
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "DROP TABLE note_attributes; PRAGMA user_version = 4;";
            command.ExecuteNonQuery();
        }

        index.Sync(store);

        Assert.Equal(TagIndex.ParserVersion, UserVersion());
        Assert.Equal([("A", "role", "chef #work", "Chef #work")], AttributeRows());

        File.WriteAllText(a, "role:: Other");
        File.SetLastWriteTimeUtc(a, time);
        index.Sync(store);

        Assert.Equal([("A", "role", "chef #work", "Chef #work")], AttributeRows());
    }

    // 163 AC-7: a version 5 database is re-parsed once and set to 6, so a link the old parser found in a target that runs
    // into a code span is gone.
    [Fact]
    public void Sync_VersionFiveDatabase_DropsLinkIntoCodeSpan()
    {
        WriteNote("A", "[[a `b]] c`");
        string a = Path.Combine(root, "A.md");
        File.SetLastWriteTimeUtc(a, new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc));
        index.Sync(store);
        Assert.Empty(LinkRows());

        // Make it look like an index from the old parser: version 5 and the link it stored.
        using (SqliteConnection connection = Open())
        {
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "INSERT INTO note_links(note, target) VALUES ('A', 'a `b'); PRAGMA user_version = 5;";
            command.ExecuteNonQuery();
        }

        Assert.Equal([("A", "a `b")], LinkRows());

        index.Sync(store);

        Assert.Empty(LinkRows());
        Assert.Equal(TagIndex.ParserVersion, UserVersion());
    }

    private void EditNested(string name, string text)
    {
        string path = Path.Combine([root, .. name.Split('/')]) + ".md";
        DateTime before = File.GetLastWriteTimeUtc(path);
        File.WriteAllText(path, text);
        File.SetLastWriteTimeUtc(path, before.AddSeconds(5));
    }

    // 158 AC-4: a note with the alias and the full name counts once under the title; an ambiguous alias is its own
    // entry; the person's own page never counts, alias mentions included.
    [Fact]
    public void People_Aliases_CountOnceUnderTheTitle_AmbiguousStaysOwnEntry()
    {
        WriteNote("people", "# people");
        WriteNested("people/Anna Schmidt", "# Anna Schmidt\naliases:: Anna, AS\nI am @[AS] and @[Anna Schmidt]");
        WriteNested("people/Bob", "# Bob\naliases:: Bobby");
        WriteNote("A", "@[Anna] @[Anna Schmidt] @[as]");
        WriteNote("B", "@[AS]");
        WriteNote("C", "@[bobby] @[Carl]");
        index.Sync(store);

        Assert.Equal(["Anna Schmidt|2", "Bob|1", "Carl|1"], index.People().Select(Describe));
        Assert.Equal(["A", "B"], index.NotesMentioning("Anna"));
        Assert.Equal(["A", "B"], index.NotesMentioning("anna schmidt"));
        Assert.Equal(["C"], index.NotesMentioning("Bob"));
        Assert.Equal("Anna Schmidt", index.PersonName("as"));

        // A second page with the alias Anna: @[Anna] links to no one and is listed as itself.
        WriteNested("people/Anna Berg", "# Anna Berg\naliases:: anna");
        index.Sync(store);

        Assert.Equal(["Anna|1", "Anna Schmidt|2", "Bob|1", "Carl|1"], index.People().Select(Describe));
        Assert.Equal(["A"], index.NotesMentioning("Anna"));
        Assert.Equal(["A", "B"], index.NotesMentioning("AS"));
        Assert.Equal("Anna", index.PersonName("anna"));
    }

    // 158 AC-4 / AC-2: an alias on a note that is no person page, or on a person page's subpage, has no effect.
    [Fact]
    public void People_AliasesOnOtherNotes_NoEffect()
    {
        WriteNote("people", "# people");
        WriteNested("people/Anna", "# Anna");
        WriteNested("people/Anna/Notes", "aliases:: AS");
        WriteNote("Other", "aliases:: A2\n@[AS] @[A2]");
        index.Sync(store);

        Assert.Equal(["A2|1", "AS|1"], index.People().Select(Describe));
        Assert.Empty(index.NotesMentioning("Anna"));
    }

    // 158 AC-7: adding, changing and removing an aliases:: line re-links on the next Sync, re-parsing only that page.
    [Fact]
    public void Sync_AliasChange_RelinksWithoutRescan()
    {
        WriteNote("people", "# people");
        WriteNested("people/Anna Schmidt", "# Anna Schmidt");
        WriteNote("A", "@[AS]");
        WriteNote("B", "@[Anna]");
        index.Sync(store);
        Assert.Equal(["Anna|1", "AS|1"], index.People().Select(Describe));

        // A note changed behind the index's back with the same time: only a rescan would see it.
        string b = Path.Combine(root, "B.md");
        DateTime time = File.GetLastWriteTimeUtc(b);
        File.WriteAllText(b, "@[Carl]");
        File.SetLastWriteTimeUtc(b, time);

        EditNested("people/Anna Schmidt", "# Anna Schmidt\naliases:: AS");
        index.Sync(store);
        Assert.Equal(["Anna|1", "Anna Schmidt|1"], index.People().Select(Describe));
        Assert.Equal(["A"], index.NotesMentioning("Anna Schmidt"));

        EditNested("people/Anna Schmidt", "# Anna Schmidt\naliases:: Anna");
        index.Sync(store);
        Assert.Equal(["Anna Schmidt|1", "AS|1"], index.People().Select(Describe));
        Assert.Equal(["B"], index.NotesMentioning("Anna Schmidt"));

        EditNested("people/Anna Schmidt", "# Anna Schmidt");
        index.Sync(store);
        Assert.Equal(["Anna|1", "AS|1"], index.People().Select(Describe));
        Assert.Empty(index.NotesMentioning("Anna Schmidt"));
        Assert.Equal(TagIndex.ParserVersion, UserVersion());
        Assert.Equal(29, TagIndex.ParserVersion);
    }

    // 170 ----------------------------------------------------------------------------------------

    private List<(string Note, string Body)> TextRows()
    {
        using SqliteConnection connection = Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT note, body FROM note_text ORDER BY note";
        using SqliteDataReader reader = command.ExecuteReader();
        List<(string Note, string Body)> rows = [];
        while (reader.Read())
        {
            rows.Add((reader.GetString(0), reader.GetString(1)));
        }

        return rows;
    }

    // The stored last-write ticks of a note, or null when there is none (a note that couldn't be read).
    private long? StoredModified(string note)
    {
        using SqliteConnection connection = Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT modified FROM notes WHERE name = $note";
        command.Parameters.AddWithValue("$note", note);
        object? value = command.ExecuteScalar();
        return value is long ticks ? ticks : null;
    }

    // 170 AC-1: Sync writes one note_text row per note with its whole text; Search finds rows ignoring case.
    [Fact]
    public void Sync_WritesNoteText_SearchMatchesIgnoringCase()
    {
        WriteNote("Plan", "# Plan\nBudget 2027");
        WriteNote("Other", "nothing");
        Directory.CreateDirectory(Path.Combine(root, "Plan"));
        File.WriteAllText(Path.Combine(root, "Plan", "Child.md"), "child budget");

        index.Sync(store);

        Assert.Equal([("Other", "nothing"), ("Plan", "# Plan\nBudget 2027"), ("Plan/Child", "child budget")], TextRows());
        Assert.Equal(
            ["Plan", "Plan/Child"],
            index.Search("BUDGET", (note, _) => note).Order(StringComparer.Ordinal));
        Assert.Equal("# Plan\nBudget 2027", Assert.Single(index.Search("et 20", (_, body) => body)));
    }

    // 268 AC-3: NoteTexts gives every note_text row (plain notes only), sorted by note, and reads through one query.
    [Fact]
    public void NoteTexts_AllPlainRows_SortedByNote()
    {
        WriteNote("b", "second");
        WriteNote("A", "first");
        Directory.CreateDirectory(Path.Combine(root, "A"));
        File.WriteAllText(Path.Combine(root, "A", "Child.md"), "child");
        File.WriteAllText(Path.Combine(root, "Secret.ctxs"), "sealed");
        index.Sync(store);
        int before = index.Reads;

        IReadOnlyList<(string Note, string Body)> rows = index.NoteTexts();

        Assert.Equal([("A", "first"), ("A/Child", "child"), ("b", "second")], rows);
        Assert.Equal(before + 1, index.Reads);
    }

    // 170 AC-2: the query is one quoted phrase passed as a parameter: quotes and FTS operators are text.
    [Theory]
    [InlineData("a\" OR \"b")]
    [InlineData("NEAR(x y)")]
    [InlineData("x*y")]
    [InlineData("^abc")]
    [InlineData("\"\"\"")]
    public void Search_FtsSyntax_IsLiteral(string query)
    {
        WriteNote("Literal", "[" + query + "]");
        WriteNote("Words", "a b x y abc OR NEAR");
        index.Sync(store);

        Assert.Equal(["Literal"], index.Search(query, (note, _) => note));
    }

    // 170 AC-4: an edited, renamed or deleted note's row is replaced or removed; an orphan row is removed.
    [Fact]
    public void Sync_NoteText_FollowsEditsAndRemovesOrphans()
    {
        WriteNote("A", "one");
        WriteNote("B", "two");
        index.Sync(store);
        using (SqliteConnection connection = Open())
        using (SqliteCommand command = connection.CreateCommand())
        {
            // 295: an orphan text row with no note_text_rows entry, and one whose entry names no note.
            command.CommandText = "INSERT INTO note_text(note, body) VALUES('Ghost', 'boo'); "
                + "INSERT INTO note_text(note, body) VALUES('Ghost2', 'boo'); "
                + "INSERT INTO note_text_rows(note, row) VALUES('Ghost2', last_insert_rowid())";
            command.ExecuteNonQuery();
        }

        WriteNote("A", "uno");
        File.SetLastWriteTimeUtc(Path.Combine(root, "A.md"), DateTime.UtcNow.AddMinutes(1));
        File.Move(Path.Combine(root, "B.md"), Path.Combine(root, "C.md"));
        index.Sync(store);

        Assert.Equal([("A", "uno"), ("C", "two")], TextRows());
    }

    // 170, 275: a note that can't be read, or is over MaxNoteBytes, has no note_text row and no tags.
    [Fact]
    public void Sync_UnreadableOrTooBigNote_HasNoTextRow()
    {
        WriteNote("Small", "small");
        string big = Path.Combine(root, "Big.md");
        using (FileStream stream = new FileStream(big, FileMode.Create))
        {
            byte[] start = Encoding.UTF8.GetBytes("#work\n[[Small]]\n");
            stream.Write(start);
            stream.SetLength(NoteStore.MaxNoteBytes + 1);
        }

        index.Sync(store);

        Assert.Equal([("Small", "small")], TextRows());
        Assert.Empty(index.NotesWithTag("work"));
        Assert.Empty(index.Links("Small"));
        Assert.Null(StoredModified("Big"));
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string small = Path.Combine(root, "Small.md");
        File.WriteAllText(small, "changed");
        File.SetLastWriteTimeUtc(small, DateTime.UtcNow.AddMinutes(1));
        File.SetUnixFileMode(small, UnixFileMode.None);
        if (CanRead(small))
        {
            return;
        }

        index.Sync(store);

        Assert.Empty(TextRows());
    }

    // 275: a note just under MaxNoteBytes is fully indexed: its tags and its text row.
    [Fact]
    public void Sync_NoteJustUnderLimit_IsFullyIndexed()
    {
        string start = "#work\n";
        WriteNote("Big", start + new string(' ', (int)NoteStore.MaxNoteBytes - 1 - start.Length));

        index.Sync(store);

        Assert.Equal(["Big"], index.NotesWithTag("work"));
        Assert.Equal(["Big"], TextRows().Select(r => r.Note));
        Assert.NotNull(StoredModified("Big"));
    }

    // 170: FTS5 secure-delete is on for note_text, and a sync with nothing to do leaves the file's bytes alone.
    [Fact]
    public void Sync_SecureDeleteOn_NoOpSyncWritesNothing()
    {
        WriteNote("A", "text");
        index.Sync(store);
        using (SqliteConnection connection = Open())
        using (SqliteCommand command = connection.CreateCommand())
        {
            command.CommandText = "SELECT v FROM note_text_config WHERE k = 'secure-delete'";
            Assert.Equal(1L, command.ExecuteScalar());
        }

        byte[] before = File.ReadAllBytes(DbPath);
        index.Sync(store);

        Assert.Equal(before, File.ReadAllBytes(DbPath));
    }

    // 174 AC-14: a top-level dot-file and a version under .history are not indexed.
    [Fact]
    public void Sync_LeavesOutDotFilesAndHistory()
    {
        WriteNote("Plan", "#work");
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, ".x.md"), "#work");
        Directory.CreateDirectory(Path.Combine(root, ".history", "Plan"));
        File.WriteAllText(Path.Combine(root, ".history", "Plan", "20261029T090000000Z.md"), "#work #old");

        index.Sync(store);

        Assert.Equal(["Plan"], index.NotesWithTag("work"));
        Assert.Empty(index.NotesWithTag("old"));
    }

    // 343, 349 -----------------------------------------------------------------------------------

    private static readonly Guid OwnFolder = new("11111111-2222-3333-4444-555555555555");

    private static readonly Guid ForeignFolder = new("99999999-8888-7777-6666-555555555555");

    private void WriteDecisionFolder(string prefix = "ab12")
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(
            Path.Combine(root, DecisionFolder.FileName),
            "{\"prefix\":\"" + prefix + "\",\"guid\":\"" + OwnFolder.ToString("D") + "\",\"migrated\":true}");
        File.WriteAllText(
            Path.Combine(root, DecisionNumberFile.FileName),
            "{\"prefix\":\"" + prefix + "\",\"high\":0,\"used\":[],\"decided\":{}}");
    }

    private IReadOnlyDictionary<int, string> Owners(string prefix)
    {
        using SqliteConnection connection = Open();
        return TagIndex.DecisionOwners(connection, null, prefix);
    }

    private IReadOnlyDictionary<int, string> OwnedTexts(string prefix)
    {
        using SqliteConnection connection = Open();
        return TagIndex.OwnedDecisionTexts(connection, null, prefix);
    }

    private List<(string Note, long Line, string? Prefix, long? Number, string Text)> DecisionRows()
    {
        using SqliteConnection connection = Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT note, line, prefix, number, text FROM note_decisions ORDER BY note, line";
        using SqliteDataReader reader = command.ExecuteReader();
        List<(string Note, long Line, string? Prefix, long? Number, string Text)> rows = [];
        while (reader.Read())
        {
            rows.Add((
                reader.GetString(0),
                reader.GetInt64(1),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetInt64(3),
                reader.GetString(4)));
        }

        return rows;
    }

    private void WriteNoteAt(string name, string text, DateTime time)
    {
        WriteNote(name, text);
        File.SetLastWriteTimeUtc(Path.Combine(root, name + ".md"), time);
    }

    private static readonly DateTime Day1 = new DateTime(2026, 1, 1, 9, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Day2 = new DateTime(2026, 1, 2, 9, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Day3 = new DateTime(2026, 1, 3, 9, 0, 0, DateTimeKind.Utc);

    // 349 AC-1: one note_decisions row per !d paragraph (note, marker line, key prefix and number, text); a bare or
    // plain marker has neither; a removed paragraph or note loses its rows on the next Sync; Decision: lines give none.
    [Fact]
    public void Sync_Decisions_WrittenAndPruned()
    {
        WriteDecisionFolder();
        WriteNoteAt("Plan", "# Plan\n!d ab12-12 ship it\nin March\n\n- !d wait\n\n!d 5 plain\n\n!d ZZ99-3 other\n\nDecision: old\n", Day1);
        WriteNoteAt("Other", "!d other", Day1);

        index.Sync(store);

        Assert.Equal(
            [
                ("Other", 1L, null, null, "other"), ("Plan", 2L, "ab12", 12L, "ship it\nin March"), ("Plan", 5L, null, null, "wait"),
                ("Plan", 7L, null, null, "plain"), ("Plan", 9L, "zz99", 3L, "other"),
            ],
            DecisionRows());

        WriteNoteAt("Plan", "# Plan\n!d ab12-12 ship it\n", Day2);
        File.Delete(Path.Combine(root, "Other.md"));
        index.Sync(store);

        Assert.Equal([("Plan", 2L, "ab12", 12L, "ship it")], DecisionRows());
    }

    // 349 AC-10: ParserVersion is 18; a version-17 database (note_decisions without prefix, decision_owners keyed by
    // number) gets the column and new owners and is re-read, so the decisions carry their prefix.
    [Fact]
    public void Sync_Version17Database_AddsPrefix_Reparses()
    {
        Assert.Equal(29, TagIndex.ParserVersion);
        WriteDecisionFolder();
        WriteNoteAt("Plan", "!d ab12-5 new", Day1);
        index.Sync(store);
        using (SqliteConnection connection = Open())
        {
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText =
                "DROP TABLE note_decisions; DROP TABLE decision_owners; " +
                "CREATE TABLE note_decisions(note TEXT NOT NULL, line INTEGER NOT NULL, text TEXT NOT NULL, number INTEGER, PRIMARY KEY(note, line)); " +
                "CREATE TABLE decision_owners(number INTEGER PRIMARY KEY, note TEXT NOT NULL); " +
                "INSERT INTO note_decisions(note, line, text, number) VALUES('Plan', 1, 'old', 5); " +
                "INSERT INTO decision_owners(number, note) VALUES(5, 'Plan'); " +
                "PRAGMA user_version = 17;";
            command.ExecuteNonQuery();
        }

        index.Sync(store);

        Assert.Equal([("Plan", 1L, "ab12", 5L, "new")], DecisionRows());
        Assert.Equal(TagIndex.ParserVersion, UserVersion());
        IndexedDecision decision = Assert.Single(index.Decisions(null));
        Assert.Equal(("ab12", (int?)5), (decision.Prefix, decision.Number));
        Assert.Equal(new Dictionary<int, string> { [5] = "Plan" }, Owners("ab12"));
    }

    // 349 AC-11: a sensitive .ctxs note never adds decision rows and owns nothing.
    [Fact]
    public void Sync_SensitiveNote_HasNoDecisionRows()
    {
        WriteDecisionFolder();
        WriteNoteAt("Other", "!d ab12-1 kept", Day1);
        File.WriteAllText(Path.Combine(root, "Plan.ctxs"), "!d ab12-2 secret");

        index.Sync(store);

        Assert.Equal([("Other", 1L, "ab12", 1L, "kept")], DecisionRows());
        Assert.DoesNotContain(index.Decisions(null), r => r.Note == "Plan");
        Assert.Equal(new Dictionary<int, string> { [1] = "Other" }, Owners("ab12"));
    }

    // 343 AC-3: Decisions(tag) gives the stored time and key and filters by the note's tag, as a parameter.
    [Fact]
    public void Decisions_TagFilter_AndModified()
    {
        WriteDecisionFolder();
        WriteNoteAt("Plan", "#work\n\n!d ab12-3 ship it", Day1);
        WriteNoteAt("Home", "#home\n\n!d paint", Day1);
        index.Sync(store);

        IndexedDecision row = Assert.Single(index.Decisions("#Work"));
        Assert.Equal(("Plan", 3, "ab12", (int?)3, "ship it", Day1), (row.Note, row.Line, row.Prefix, row.Number, row.Text, row.Modified));
        Assert.Equal(DateTimeKind.Utc, row.Modified.Kind);
        Assert.Equal(2, index.Decisions(null).Count);
        Assert.Equal(2, index.Decisions(" ").Count);
        Assert.Empty(index.Decisions("x' OR '1'='1"));
        Assert.Equal(nameof(IndexedDecision), row.ToString());
    }

    // 349 AC-3: reserved numbers come above the counter, step over every own-prefix number in the index or in taken
    // (another prefix's never count), are never reused after a decision is deleted, and a typed number never moves the
    // counter.
    [Fact]
    public void ReserveDecisionNumbers_AboveCounter_StepsOverUsed_NeverReused()
    {
        WriteDecisionFolder();
        WriteNoteAt("Plan", "!d ab12-2 x\n\n!d ab12-900000000 typed\n\n!d zz99-3 other", Day1);
        index.Sync(store);

        Assert.Equal(3, index.ReserveDecisionNumbers("ab12", 3));
        Assert.Equal(6, index.ReserveDecisionNumbers("ab12", 1));

        File.Delete(Path.Combine(root, "Plan.md"));
        index.Sync(store);
        Assert.Empty(DecisionRows());

        Assert.Equal(7, index.ReserveDecisionNumbers("ab12", 1));
        Assert.Equal(10, index.ReserveDecisionNumbers("ab12", 2, [8, 9, 13]));
        Assert.Equal(12, index.ReserveDecisionNumbers("ab12", 1));
        Assert.Equal(14, index.ReserveDecisionNumbers("ab12", 1, [13]));
    }

    // 343 AC-4: a fresh database starts at 1; a huge typed number is stepped over, not a new floor; past the highest
    // number it gives null and leaves the counter as it was.
    [Fact]
    public void ReserveDecisionNumbers_FreshHugeTypedAndExhausted()
    {
        WriteDecisionFolder();
        WriteNoteAt("Typed", "!d ab12-999999999 huge", Day1);
        index.Sync(store);

        Assert.Equal(1, index.ReserveDecisionNumbers("ab12", 1));
        Assert.Equal(2, index.ReserveDecisionNumbers("ab12", DecisionParser.MaxNumber - 3));
        Assert.Null(index.ReserveDecisionNumbers("ab12", 2));
        Assert.Equal(DecisionParser.MaxNumber - 1, index.ReserveDecisionNumbers("ab12", 1));
        Assert.Null(index.ReserveDecisionNumbers("ab12", 1));
    }

    // 349 AC-5: each owned number maps to the text of its owner's first row; an owner without a row has none.
    [Fact]
    public void OwnedDecisionTexts_OwnersFirstRow()
    {
        WriteDecisionFolder();
        WriteNoteAt("Owner", "!d ab12-4 first\n\n!d ab12-4 second", Day1);
        WriteNoteAt("Copy", "!d ab12-4 other", Day1.AddDays(1));
        index.Sync(store);

        Assert.Equal(new Dictionary<int, string> { [4] = "first" }, OwnedTexts("ab12"));
        Assert.Empty(OwnedTexts("zz99"));
    }

    // 349 AC-5: an unowned key goes to the holder with the oldest last-write time; non-owners with another text are left
    // out of the log and the lookups; the owner keeps it until it no longer holds it.
    [Fact]
    public void Sync_Ownership_OldestWins_UntilGone()
    {
        WriteDecisionFolder();
        WriteNoteAt("Copy", "!d ab12-7 copy text", Day2);
        WriteNoteAt("Original", "!d ab12-7 original text", Day1);
        index.Sync(store);

        Assert.Equal("Original", Owners("ab12")[7]);
        IndexedDecision owned = Assert.Single(index.Decisions(null), d => d.Number == 7);
        Assert.Equal("Original", owned.Note);
        Assert.Empty(owned.Places);
        Assert.Equal("Original", index.DecisionByKey("ab12", 7)?.Note);
        Assert.Null(index.DecisionByKey("zz99", 7));
        Assert.Equal(
            new Dictionary<(string, int), string> { [("ab12", 7)] = "original text" },
            index.DecisionHeadlines([("ab12", 7), ("ab12", 8), ("zz99", 7)]));

        // A newer copy doesn't take the number over while the owner holds it.
        WriteNoteAt("Original", "!d ab12-7 original text\nmore", Day3);
        index.Sync(store);
        Assert.Equal("Original", Owners("ab12")[7]);

        // The owner drops it: the copy becomes the owner on the next Sync.
        WriteNoteAt("Original", "no decision", Day3.AddHours(1));
        index.Sync(store);
        Assert.Equal("Copy", Owners("ab12")[7]);
        Assert.Equal("copy text", index.DecisionByKey("ab12", 7)?.Text);
    }

    // 349 AC-5: the same key with the same text in several notes (and twice in one) is one decision: one log row for
    // the owner, the other places listed in note and line order.
    [Fact]
    public void Decisions_Copies_ListedAsPlaces()
    {
        WriteDecisionFolder();
        WriteNoteAt("Owner", "!d ab12-4 same\n\n!d ab12-4 same", Day1);
        WriteNoteAt("b copy", "x\n\n!d ab12-4 same", Day2);
        WriteNoteAt("A copy", "!d ab12-4 same", Day2);
        WriteNoteAt("Changed", "!d ab12-4 other", Day2);
        index.Sync(store);

        IndexedDecision decision = Assert.Single(index.Decisions(null));
        Assert.Equal("Owner", decision.Note);
        Assert.Equal([("A copy", 1), ("b copy", 3), ("Owner", 3)], decision.Places);
        Assert.Equal(decision.Places, index.DecisionByKey("ab12", 4)?.Places);
    }

    // 343 AC-5: same last-write time: the lower name ignoring case wins (ordinal order alone would pick "Zed").
    [Theory]
    [InlineData("beta", "Alpha", "Alpha")]
    [InlineData("Zed", "apple", "apple")]
    public void Sync_Ownership_Ties(string first, string second, string winner)
    {
        WriteDecisionFolder();
        WriteNoteAt(first, "!d ab12-9 x", Day1);
        WriteNoteAt(second, "!d ab12-9 y", Day1);
        index.Sync(store);

        Assert.Equal(winner, Owners("ab12")[9]);
    }

    // 343 AC-5: an unreadable (oversized) owner keeps the number.
    [Fact]
    public void Sync_Ownership_OversizedOwnerKeepsNumber()
    {
        WriteDecisionFolder();
        WriteNoteAt("Owner", "!d ab12-3 x", Day1);
        WriteNoteAt("Copy", "!d ab12-3 y", Day2);
        index.Sync(store);
        Assert.Equal("Owner", Owners("ab12")[3]);

        WriteNoteAt("Owner", "!d ab12-3 x\n" + new string('a', (int)NoteStore.MaxNoteBytes), Day3);
        index.Sync(store);

        Assert.Equal("Owner", Owners("ab12")[3]);
        Assert.Null(index.DecisionByKey("ab12", 3));
    }

    // 343 AC-5: the owner rows move with a rename or move, subpages included, ordinally (no LIKE).
    [Fact]
    public void MoveDecisionOwners_NoteAndSubpages()
    {
        WriteDecisionFolder();
        WriteNoteAt("A", "!d ab12-1 a", Day1);
        Directory.CreateDirectory(Path.Combine(root, "A"));
        WriteNoteAt("A/Sub", "!d ab12-2 sub", Day1);
        WriteNoteAt("AB", "!d ab12-3 ab", Day1);
        WriteNoteAt("A_x", "!d ab12-4 like", Day1);
        index.Sync(store);

        index.MoveDecisionOwners("A", "Z");

        Assert.Equal(
            new Dictionary<int, string> { [1] = "Z", [2] = "Z/Sub", [3] = "AB", [4] = "A_x" },
            Owners("ab12"));

        // The files moved too: the next Sync keeps the moved owners.
        File.Move(Path.Combine(root, "A.md"), Path.Combine(root, "Z.md"));
        Directory.Move(Path.Combine(root, "A"), Path.Combine(root, "Z"));
        index.Sync(store);
        Assert.Equal("Z", Owners("ab12")[1]);
        Assert.Equal("Z/Sub", Owners("ab12")[2]);
    }

    // 349 AC-6: a foreign note that uses the own prefix gets one random alias (unlike the own prefix and every stored
    // prefix), stored once; its decisions are keyed by the alias; its file is not changed; warned starts false.
    [Fact]
    public void Sync_PrefixClash_GivesAliasOnce()
    {
        WriteDecisionFolder();
        string foreign = $"# F\ndecision-folder:: {ForeignFolder:D}\n!d ab12-3 theirs\n\n!d zz99-1 more";
        WriteNoteAt("Foreign", foreign, Day1);
        WriteNoteAt("Alpha", "!d ab12-3 mine\n\n!d cd34-1 x", Day1);
        // "ab12" (own) and "cd34" (stored) are drawn first and skipped; "ef56" is taken.
        Queue<int> draws = new([
            .. "ab12".Select(c => DecisionFolder.Alphabet.IndexOf(c)),
            .. "cd34".Select(c => DecisionFolder.Alphabet.IndexOf(c)),
            .. "ef56".Select(c => DecisionFolder.Alphabet.IndexOf(c)),
        ]);
        index.AliasRandom = _ => draws.Dequeue();

        index.Sync(store);

        DecisionFolderAlias alias = Assert.Single(index.DecisionFolderAliases());
        Assert.Equal((ForeignFolder.ToString("D"), "ab12", "ef56", false), (alias.Guid, alias.Prefix, alias.Alias, alias.Warned));
        Assert.Contains(("Foreign", 3L, "ef56", 3L, "theirs"), DecisionRows());
        Assert.Contains(("Foreign", 5L, "zz99", 1L, "more"), DecisionRows());
        Assert.Equal("mine", index.DecisionByKey("ab12", 3)?.Text);
        Assert.Equal("theirs", index.DecisionByKey("ef56", 3)?.Text);
        Assert.Equal(foreign, File.ReadAllText(Path.Combine(root, "Foreign.md")));

        // A later Sync keeps the alias and draws nothing.
        index.AliasRandom = _ => throw new InvalidOperationException("no new alias");
        WriteNoteAt("Foreign", foreign + "\n", Day2);
        index.Sync(store);
        Assert.Equal("ef56", Assert.Single(index.DecisionFolderAliases()).Alias);

        index.MarkDecisionFolderWarned(ForeignFolder.ToString("D"));
        Assert.True(Assert.Single(index.DecisionFolderAliases()).Warned);
    }

    // 349 AC-6: a foreign note with other prefixes only, or without a folder file, gets no alias.
    [Fact]
    public void Sync_ForeignWithoutClash_NoAlias()
    {
        WriteNoteAt("Foreign", $"decision-folder:: {ForeignFolder:D}\n!d ab12-3 theirs", Day1);
        index.Sync(store);
        Assert.Empty(index.DecisionFolderAliases());

        WriteDecisionFolder("cd34");
        WriteNoteAt("Foreign", $"decision-folder:: {ForeignFolder:D}\n!d ab12-3 theirs\n", Day2);
        index.Sync(store);
        Assert.Empty(index.DecisionFolderAliases());
        Assert.Equal("cd34", index.OwnPrefix);
    }

    // 349 AC-6: HasUnwarnedDecisionFolders follows the index without a query of its own: false before a sync, true
    // after a sync that stores a clash (also for another instance that only syncs), false once it is marked warned.
    [Fact]
    public void HasUnwarnedDecisionFolders_FollowsSyncAndWarned()
    {
        WriteDecisionFolder();
        WriteNoteAt("Foreign", $"# F\ndecision-folder:: {ForeignFolder:D}\n!d ab12-3 theirs", Day1);
        Assert.False(index.HasUnwarnedDecisionFolders);

        index.Sync(store);
        Assert.True(index.HasUnwarnedDecisionFolders);

        TagIndex other = new TagIndex(root);
        Assert.False(other.HasUnwarnedDecisionFolders);
        other.Sync(store);
        Assert.True(other.HasUnwarnedDecisionFolders);

        index.MarkDecisionFolderWarned(ForeignFolder.ToString("D"));
        Assert.False(index.HasUnwarnedDecisionFolders);
        other.Sync(store);
        Assert.False(other.HasUnwarnedDecisionFolders);
    }

    // 349 AC-6: with no clash a sync leaves the flag false.
    [Fact]
    public void HasUnwarnedDecisionFolders_NoClash_False()
    {
        WriteDecisionFolder();
        WriteNoteAt("Alpha", "!d ab12-3 mine", Day1);
        index.Sync(store);
        Assert.False(index.HasUnwarnedDecisionFolders);
    }

    private static string Describe(NoteTodo todo) =>
        $"{todo.Note}|{todo.Line}|{todo.Due?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) ?? "-"}|{todo.Text}|{todo.Raw}";

    // 201 AC-3: Sync stores each plain note's open todos; NoteTodos returns them with line, due, text and raw line.
    [Fact]
    public void Sync_StoresNoteTodos()
    {
        WriteNote("Meeting", "# Notes\r\n- GLATER call Anna due:2026-11-20\r\n- GDONE done already\r\n  * GLATER send deck\r\n");
        WriteNote("Other", "nothing here");

        index.Sync(store);

        Assert.Equal(
            ["Meeting|2|2026-11-20|call Anna|- GLATER call Anna due:2026-11-20", "Meeting|4|-|send deck|  * GLATER send deck"],
            index.NoteTodos().Select(Describe));
    }

    // 201 AC-3: ticking a line, deleting the note and renaming it update the rows on the next Sync.
    [Fact]
    public void Sync_NoteTodos_FollowEditDeleteAndRename()
    {
        WriteNote("Meeting", "- GLATER one\n- GLATER two\n");
        WriteNote("Gone", "- GLATER three\n");
        index.Sync(store);
        Assert.Equal(3, index.NoteTodos().Count);

        EditNote("Meeting", "- GDONE one\n- GLATER two\n");
        File.Delete(Path.Combine(root, "Gone.md"));
        index.Sync(store);
        Assert.Equal(["Meeting|2|-|two|- GLATER two"], index.NoteTodos().Select(Describe));

        store.Rename("Meeting", "Call");
        index.Sync(store);
        Assert.Equal(["Call|2|-|two|- GLATER two"], index.NoteTodos().Select(Describe));
    }

    // 201 AC-3: a database at user_version 8 is re-parsed once (todos appear for unchanged notes) and ends at 9.
    [Fact]
    public void Sync_Version8Database_ReparsedForNoteTodos()
    {
        WriteNote("Plan", "- GLATER ship it");
        File.SetLastWriteTimeUtc(Path.Combine(root, "Plan.md"), new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc));
        index.Sync(store);
        using (SqliteConnection connection = Open())
        {
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "PRAGMA user_version = 8; DROP TABLE note_todos;";
            command.ExecuteNonQuery();
        }

        index.Sync(store);

        Assert.Equal(["Plan|1|-|ship it|- GLATER ship it"], index.NoteTodos().Select(Describe));
        Assert.Equal(TagIndex.ParserVersion, UserVersion());
    }

    // 201 AC-3: a sensitive .ctxs note never has note todo rows.
    [Fact]
    public void Sync_SensitiveNote_HasNoNoteTodos()
    {
        WriteNote("Other", "- GLATER kept");
        File.WriteAllText(Path.Combine(root, "Plan.ctxs"), "- GLATER secret");

        index.Sync(store);

        Assert.Equal(["Other|1|-|kept|- GLATER kept"], index.NoteTodos().Select(Describe));
        using SqliteConnection connection = Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM note_todos WHERE note = 'Plan'";
        Assert.Equal(0L, (long)command.ExecuteScalar()!);
    }

    // 201 AC-3: a bad context.db throws TagIndexException from NoteTodos.
    [Fact]
    public void NoteTodos_BadFile_Throws()
    {
        Directory.CreateDirectory(root);
        byte[] garbage = new byte[2048];
        new Random(5).NextBytes(garbage);
        File.WriteAllBytes(DbPath, garbage);

        Assert.Throws<TagIndexException>(() => index.NoteTodos());
    }

    private static string Describe(NoteTopic topic) => $"{topic.Note}|{topic.Line}|{topic.Person}|{topic.Text}|{topic.Raw}";

    private static IEnumerable<string> TopicRows(TagIndex index) =>
        index.Topics().Select(Describe).Order(StringComparer.Ordinal);

    // 253 AC-3: Sync stores one row per topic line of each plain note; no topic line is a note todo.
    [Fact]
    public void Sync_StoresTopics()
    {
        WriteNote("Plan", "# Plan\r\nnext: @[Ann Lee] budget\r\n- LATER NEXT: @[Ann  Lee] hiring\r\n- DONE next: @[Ann Lee] old\r\n");
        WriteNote("Other", "- next:@[Bob] travel\n");

        index.Sync(store);

        Assert.Equal(
            [
                "Other|1|Bob|travel|- next:@[Bob] travel",
                "Plan|2|Ann Lee|budget|next: @[Ann Lee] budget",
                "Plan|3|Ann Lee|hiring|- LATER NEXT: @[Ann  Lee] hiring",
            ],
            TopicRows(index));
        Assert.Empty(index.NoteTodos());
    }

    // 253 AC-3: editing or deleting the note updates or removes its rows on the next Sync.
    [Fact]
    public void Sync_Topics_FollowEditAndDelete()
    {
        WriteNote("Plan", "next: @[Ann Lee] budget\nnext: @[Ann Lee] hiring\n");
        WriteNote("Gone", "next: @[Bob] travel\n");
        index.Sync(store);
        Assert.Equal(3, index.Topics().Count);

        EditNote("Plan", "- DONE next: @[Ann Lee] budget\nnext: @[Ann Lee] hiring now\n");
        File.Delete(Path.Combine(root, "Gone.md"));
        index.Sync(store);

        Assert.Equal(["Plan|2|Ann Lee|hiring now|next: @[Ann Lee] hiring now"], TopicRows(index));
    }

    // 253 AC-3: a database at user_version 10 is re-parsed fully (topics appear for unchanged notes) and ends at 11.
    [Fact]
    public void Sync_Version10Database_ReparsedForTopics()
    {
        WriteNote("Plan", "- LATER next: @[Ann Lee] budget");
        File.SetLastWriteTimeUtc(Path.Combine(root, "Plan.md"), new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc));
        index.Sync(store);
        using (SqliteConnection connection = Open())
        {
            // As the version 10 parser left it: the line was a note todo and there was no topics table.
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "PRAGMA user_version = 10; DROP TABLE note_topics; "
                + "INSERT INTO note_todos(note, line, due, text, raw) VALUES('Plan', 1, NULL, 'next: @[Ann Lee] budget', '- LATER next: @[Ann Lee] budget');";
            command.ExecuteNonQuery();
        }

        index.Sync(store);

        Assert.Equal(["Plan|1|Ann Lee|budget|- LATER next: @[Ann Lee] budget"], TopicRows(index));
        Assert.Empty(index.NoteTodos());
        Assert.Equal(TagIndex.ParserVersion, UserVersion());
    }

    // 329 AC-2: a database written by version 14 (where "- LATER a" was a note todo) is re-parsed once: the stale row
    // goes, the "- GLATER" todo stays, and the index ends at version 17.
    [Fact]
    public void Sync_Version14Database_ReparsedForBraceTodos()
    {
        WriteNote("Plan", "- LATER a\n- GLATER b\n");
        File.SetLastWriteTimeUtc(Path.Combine(root, "Plan.md"), new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc));
        index.Sync(store);
        using (SqliteConnection connection = Open())
        {
            // As the version 14 parser left it: the checkbox line was a note todo.
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "PRAGMA user_version = 14; DELETE FROM note_todos; "
                + "INSERT INTO note_todos(note, line, due, text, raw) VALUES('Plan', 1, NULL, 'a', '- LATER a');";
            command.ExecuteNonQuery();
        }

        index.Sync(store);

        Assert.Equal(["Plan|2|-|b|- GLATER b"], index.NoteTodos().Select(Describe));
        Assert.Equal(29, UserVersion());
    }

    // 253 AC-3: a sensitive .ctxs note never has topic rows.
    [Fact]
    public void Sync_SensitiveNote_HasNoTopics()
    {
        WriteNote("Other", "next: @[Ann Lee] kept");
        File.WriteAllText(Path.Combine(root, "Plan.ctxs"), "next: @[Ann Lee] secret");

        index.Sync(store);

        Assert.Equal(["Other|1|Ann Lee|kept|next: @[Ann Lee] kept"], TopicRows(index));
        using SqliteConnection connection = Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM note_topics WHERE note = 'Plan'";
        Assert.Equal(0L, (long)command.ExecuteScalar()!);
    }

    private static IEnumerable<string> ReviewRows(TagIndex index) =>
        index.Reviews()
            .Select(r => $"{r.Note}|{r.Line}|{r.Due:yyyy-MM-dd}|{r.Raw}")
            .Order(StringComparer.Ordinal);

    // 256 AC-2: Sync stores the first review line of each plain note.
    [Fact]
    public void Sync_StoresReviews()
    {
        WriteNote("Plan", "# Plan\r\n  - Review: 2026-12-01  \r\nreview:2027-01-01\r\n");
        WriteNote("Other", "```\nreview:2026-01-01\n```\n* REVIEW:\t2026-11-19");
        WriteNote("None", "review:2026-02-30\n");

        index.Sync(store);

        Assert.Equal(
            ["Other|4|2026-11-19|* REVIEW:\t2026-11-19", "Plan|2|2026-12-01|  - Review: 2026-12-01  "],
            ReviewRows(index));
    }

    // 256 AC-2: editing or deleting the line, or the note, updates or prunes the row on the next Sync.
    [Fact]
    public void Sync_Reviews_FollowEditAndDelete()
    {
        WriteNote("Plan", "review:2026-12-01\n");
        WriteNote("Dropped", "x\nreview:2026-12-02\n");
        WriteNote("Gone", "review:2026-12-03\n");
        index.Sync(store);
        Assert.Equal(3, index.Reviews().Count);

        EditNote("Plan", "x\n\nreview: 2027-02-01\n");
        EditNote("Dropped", "x\n");
        File.Delete(Path.Combine(root, "Gone.md"));
        index.Sync(store);

        Assert.Equal(["Plan|3|2027-02-01|review: 2027-02-01"], ReviewRows(index));
    }

    // 256 AC-2: a database at user_version 11 is re-parsed fully (review rows appear for unchanged notes).
    [Fact]
    public void Sync_Version11Database_ReparsedForReviews()
    {
        WriteNote("Plan", "review:2026-12-01");
        File.SetLastWriteTimeUtc(Path.Combine(root, "Plan.md"), new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc));
        index.Sync(store);
        using (SqliteConnection connection = Open())
        {
            // As the version 11 parser left it: no review table.
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "PRAGMA user_version = 11; DROP TABLE note_reviews;";
            command.ExecuteNonQuery();
        }

        index.Sync(store);

        Assert.Equal(["Plan|1|2026-12-01|review:2026-12-01"], ReviewRows(index));
        Assert.Equal(29, UserVersion());
    }

    // 256 AC-2, AC-9: a sensitive .ctxs note never has a review row.
    [Fact]
    public void Sync_SensitiveNote_HasNoReview()
    {
        WriteNote("Other", "review:2026-12-01");
        File.WriteAllText(Path.Combine(root, "Plan.ctxs"), "review:2026-01-01");

        index.Sync(store);

        Assert.Equal(["Other|1|2026-12-01|review:2026-12-01"], ReviewRows(index));
        using SqliteConnection connection = Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM note_reviews WHERE note = 'Plan'";
        Assert.Equal(0L, (long)command.ExecuteScalar()!);
    }

    /// <summary>Every (note, target, heading) row of <c>note_links</c>, read directly.</summary>
    private List<(string Note, string Target, string? Heading)> HeadingRows()
    {
        using SqliteConnection connection = Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT note, target, heading FROM note_links ORDER BY note, target";
        using SqliteDataReader reader = command.ExecuteReader();
        List<(string, string, string?)> rows = [];
        while (reader.Read())
        {
            rows.Add((reader.GetString(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2)));
        }

        return rows;
    }

    // 205 AC-2: the target is stored as written, the heading after the first # (NULL without one).
    [Fact]
    public void Sync_StoresLinkHeading()
    {
        WriteNote("Plan", "## Goals");
        WriteNote("A", "[[Plan#Goals]] [[Plan]] [[Plan# ]]");

        index.Sync(store);

        Assert.Equal(
            [("A", "Plan", null), ("A", "Plan#", null), ("A", "Plan#Goals", "Goals")],
            HeadingRows());
    }

    // 205 AC-3: a version-9 database (note_links without heading) opens, gains the column and is re-parsed.
    [Fact]
    public void Sync_VersionNineDatabase_AddsHeading_ReparsesEveryNote()
    {
        WriteNote("Plan", "## Goals");
        WriteNote("A", "[[Plan#Goals]]");
        DateTime time = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(Path.Combine(root, "Plan.md"), time);
        File.SetLastWriteTimeUtc(Path.Combine(root, "A.md"), time);
        index.Sync(store);

        // Rebuild note_links the way ParserVersion 9 had it, with A's row but no heading.
        using (SqliteConnection connection = Open())
        {
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText =
                "DROP TABLE note_links; " +
                "CREATE TABLE note_links(note TEXT NOT NULL, target TEXT NOT NULL, PRIMARY KEY(note, target)); " +
                "INSERT INTO note_links(note, target) VALUES('A', 'Old'); " +
                "PRAGMA user_version = 9;";
            command.ExecuteNonQuery();
        }

        Assert.Equal(9, UserVersion());

        index.Sync(store);

        Assert.Equal([("A", "Plan#Goals", "Goals")], HeadingRows());
        Assert.Equal(TagIndex.ParserVersion, UserVersion());
        Assert.Equal(["Plan|To|False|"], index.Links("A").Select(Describe));
    }

    // 205 AC-3: opening for a read alone adds the column, without a Sync.
    [Fact]
    public void Links_VersionNineDatabase_OpensWithoutError()
    {
        WriteNote("A", "[[B]]");
        index.Sync(store);
        using (SqliteConnection connection = Open())
        {
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText =
                "DROP TABLE note_links; " +
                "CREATE TABLE note_links(note TEXT NOT NULL, target TEXT NOT NULL, PRIMARY KEY(note, target)); " +
                "INSERT INTO note_links(note, target) VALUES('A', 'B'); " +
                "PRAGMA user_version = 9;";
            command.ExecuteNonQuery();
        }

        Assert.Equal(["B|To|True|"], index.Links("A").Select(Describe));
        Assert.Equal([("A", "B", null)], HeadingRows());
    }

    // 205 AC-4: a heading link counts as a link to the note, both ways, matched like any target.
    [Fact]
    public void Links_HeadingLink_ResolvesToTheNote()
    {
        WriteNote("Plan", "## Goals");
        WriteNote("A", "[[plan#goals]]");

        index.Sync(store);

        Assert.Equal(["A|From|False|"], index.Links("Plan").Select(Describe));
        Assert.Equal(["Plan|To|False|"], index.Links("A").Select(Describe));
    }

    // 205 AC-4: a note whose name has a # is found by the whole target first, with no heading.
    [Fact]
    public void Links_NameWithHash_WholeTargetFirst()
    {
        WriteNote("C# notes", "plain");
        WriteNote("C", "plain");
        WriteNote("A", "[[C# notes]]");

        index.Sync(store);

        Assert.Equal(["C# notes|To|False|"], index.Links("A").Select(Describe));
        Assert.Empty(index.Links("C"));
    }

    // 205 AC-4
    [Fact]
    public void ResolveLink_WholeTarget_ThenNotePart()
    {
        NameLookup names = new NameLookup(["C# notes", "Plan", "C"]);

        NoteLinkTarget? hash = names.ResolveLink("c# NOTES");
        NoteLinkTarget? plan = names.ResolveLink("plan.md#Goals");
        NoteLinkTarget? c = names.ResolveLink("C# other");

        Assert.Equal("C# notes", hash?.Note);
        Assert.Null(hash?.Heading);
        Assert.Equal("Plan", plan?.Note);
        Assert.Equal("Goals", plan?.Heading);
        Assert.Equal("C", c?.Note);
        Assert.Equal("other", c?.Heading);
        Assert.Null(names.ResolveLink("#Plan"));
        Assert.Null(names.ResolveLink("Nope#Plan"));
    }

    // 205 AC-5: one missing row per note part, shown as stored first; a link to a heading only gives no row.
    [Fact]
    public void Links_MissingHeadingLinks_OneRowByNotePart_NoRowForHeadingOnly()
    {
        WriteNote("A", "[[gamma]] [[Gamma#A]] [[#Intro]]");

        index.Sync(store);

        Assert.Equal(["Gamma|To|True|"], index.Links("A").Select(Describe));
    }

    // 295: writes a note of exactly `size` bytes: `start`, then `a` padding.
    private string WriteSized(string name, byte[] start, long size)
    {
        Directory.CreateDirectory(root);
        string path = Path.Combine(root, name + ".md");
        byte[] bytes = new byte[size];
        Array.Fill(bytes, (byte)'a');
        start.CopyTo(bytes, 0);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    // 295: writes a note over the cap without filling memory (a sparse file after its first line).
    private string WriteTooBig(string name)
    {
        Directory.CreateDirectory(root);
        string path = Path.Combine(root, name + ".md");
        using FileStream stream = new FileStream(path, FileMode.Create);
        stream.Write(Encoding.UTF8.GetBytes("#big\n[[Other]]\n"));
        stream.SetLength(NoteStore.MaxNoteBytes + 1);
        return path;
    }

    private long Count(string sql)
    {
        using SqliteConnection connection = Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        return (long)command.ExecuteScalar()!;
    }

    // The (rowid, note) of every note_text row and the (row, note) of every note_text_rows row.
    private (List<(long Row, string Note)> Text, List<(long Row, string Note)> Map) TextRowIds()
    {
        using SqliteConnection connection = Open();
        List<(long, string)> Read(string sql)
        {
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = sql;
            using SqliteDataReader reader = command.ExecuteReader();
            List<(long, string)> rows = [];
            while (reader.Read())
            {
                rows.Add((reader.GetInt64(0), reader.GetString(1)));
            }

            return rows;
        }

        return (
            Read("SELECT rowid, note FROM note_text ORDER BY rowid"),
            Read("SELECT row, note FROM note_text_rows ORDER BY row"));
    }

    // 295 AC-1: the cap counts the bytes read: exactly MaxNoteBytes with a BOM is indexed (BOM not in the body), one
    // byte more is not.
    [Fact]
    public void Sync_ExactlyCapBytesWithBom_Indexed_OneMoreNot()
    {
        byte[] start = [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("#fits\n")];
        WriteSized("Fits", start, NoteStore.MaxNoteBytes);
        WriteSized("Over", [.. Encoding.UTF8.GetBytes("#over\n")], NoteStore.MaxNoteBytes + 1);

        index.Sync(store);

        Assert.Equal([("Fits", "fits")], Rows());
        (string note, string body) = Assert.Single(TextRows());
        Assert.Equal("Fits", note);
        Assert.StartsWith("#fits\n", body, StringComparison.Ordinal);
        Assert.Equal(NoteStore.MaxNoteBytes - 3, Encoding.UTF8.GetByteCount(body));
        Assert.NotNull(StoredModified("Fits"));
        Assert.Null(StoredModified("Over"));
        Assert.Equal(["Over"], index.Skipped());
    }

    // 295 AC-1: invalid UTF-8 bytes count as read: a note of exactly MaxNoteBytes holding them is indexed (as U+FFFD),
    // although its decoded text is more than MaxNoteBytes UTF-8 bytes.
    [Fact]
    public void Sync_ExactlyCapBytesWithInvalidUtf8_Indexed()
    {
        byte[] invalid = new byte[100_000];
        Array.Fill(invalid, (byte)0xFF);
        WriteSized("Bad", [.. Encoding.UTF8.GetBytes("#bad\n"), .. invalid], NoteStore.MaxNoteBytes);

        index.Sync(store);

        Assert.Equal([("Bad", "bad")], Rows());
        (string _, string body) = Assert.Single(TextRows());
        Assert.Contains('�', body);
        Assert.True(Encoding.UTF8.GetByteCount(body) > NoteStore.MaxNoteBytes);
        Assert.Empty(index.Skipped());
    }

    // 295 AC-2: a note over the cap has a note_skipped row and nothing else; Skipped() is sorted ignoring case, then
    // ordinal; the row goes when the note shrinks, becomes unreadable for another reason, or is deleted.
    [Fact]
    public void Sync_SkippedRows_FollowTheNote()
    {
        WriteNote("Other", "[[zed]] #big");
        string zed = WriteTooBig("zed");
        string alpha = WriteTooBig("Alpha");
        string beta = WriteTooBig("beta");

        index.Sync(store);

        Assert.Equal(["Alpha", "beta", "zed"], index.Skipped());
        Assert.Equal([("Other", "big")], Rows());
        Assert.Equal([("Other", "zed")], LinkRows());
        Assert.Equal(["Other"], TextRows().Select(r => r.Note));
        Assert.Null(StoredModified("zed"));
        Assert.Equal(0, Count("SELECT COUNT(*) FROM note_links WHERE note = 'zed'"));

        File.WriteAllText(zed, "small now #zed");
        File.SetLastWriteTimeUtc(zed, DateTime.UtcNow.AddMinutes(1));
        File.Delete(beta);
        index.Sync(store);

        Assert.Equal(["Alpha"], index.Skipped());
        Assert.Equal(["Other", "zed"], TextRows().Select(r => r.Note).Order(StringComparer.Ordinal));
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        File.WriteAllText(alpha, "small");
        File.SetUnixFileMode(alpha, UnixFileMode.None);
        if (CanRead(alpha))
        {
            return; // Running as root: the file can't be made unreadable.
        }

        index.Sync(store);

        Assert.Empty(index.Skipped());
        Assert.Null(StoredModified("Alpha"));
    }

    // 295 AC-2: an orphan note_skipped row (its note row gone by hand) is pruned.
    [Fact]
    public void Sync_OrphanSkippedRow_Pruned()
    {
        WriteNote("A", "a");
        index.Sync(store);
        using (SqliteConnection connection = Open())
        using (SqliteCommand command = connection.CreateCommand())
        {
            command.CommandText = "INSERT INTO note_skipped(note) VALUES('Ghost')";
            command.ExecuteNonQuery();
        }

        index.Sync(store);

        Assert.Empty(index.Skipped());
    }

    // 295 AC-4: the Links statement reads note_links only through its indexes, never by a scan.
    [Fact]
    public void LinksSql_QueryPlan_HasNoScan()
    {
        WriteNote("A", "[[B]]");
        WriteNote("B", "[[a.md]] [[A#Head]]");
        WriteNote("Filler", string.Join(' ', Enumerable.Range(0, 50).Select(i => $"[[x{i}]]")));
        index.Sync(store);

        using SqliteConnection connection = Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "EXPLAIN QUERY PLAN " + TagIndex.LinksSql;
        command.Parameters.AddWithValue("$note", "A");
        command.Parameters.AddWithValue("$k", "A");
        command.Parameters.AddWithValue("$kmd", "A.MD");
        List<string> plan = [];
        using (SqliteDataReader reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                plan.Add(reader.GetString(3));
            }
        }

        Assert.NotEmpty(plan);
        Assert.DoesNotContain(plan, d => d.Contains("SCAN note_links", StringComparison.Ordinal));
        Assert.Contains(plan, d => d.Contains("note_links_whole_key", StringComparison.Ordinal));
        Assert.Contains(plan, d => d.Contains("note_links_part_key", StringComparison.Ordinal));
    }

    // 295 AC-4: the stored keys are the upper-invariant target and note part, NULL when empty.
    [Fact]
    public void Sync_LinkKeys_UpperInvariant_NullWhenEmpty()
    {
        WriteNote("A", "[[Gamma#A]] [[#Intro]] [[c# Notes]]");
        index.Sync(store);

        using SqliteConnection connection = Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT target, whole_key, part_key FROM note_links ORDER BY target COLLATE BINARY";
        using SqliteDataReader reader = command.ExecuteReader();
        List<string> rows = [];
        while (reader.Read())
        {
            rows.Add($"{reader.GetString(0)}|{reader.GetString(1)}|{(reader.IsDBNull(2) ? "NULL" : reader.GetString(2))}");
        }

        Assert.Equal(["#Intro|#INTRO|NULL", "Gamma#A|GAMMA#A|GAMMA", "c# Notes|C# NOTES|C"], rows);
    }

    // 295 AC-4: 500 link rows that don't concern the note leave the result as it was.
    [Fact]
    public void Links_ManyUnrelatedRows_SameResult()
    {
        WriteNote("A", "[[B]] [[Missing#X]] [[missing]] [[A]] #t");
        WriteNote("B", "[[A]]");
        WriteNote("C", "[[a.md]]");
        WriteNote("C# notes", "[[A#Head]]");
        WriteNote("D", "#t");
        for (int i = 0; i < 5; i++)
        {
            WriteNote($"Filler{i}", string.Join(' ', Enumerable.Range(0, 100).Select(j => $"[[x{i}-{j}]] [[B]]")));
        }

        index.Sync(store);

        Assert.Equal(505 + 7, Count("SELECT COUNT(*) FROM note_links"));
        Assert.Equal(
            ["B|Both|False|", "C|From|False|", "C# notes|From|False|", "D|None|False|t", "Missing|To|True|"],
            index.Links("A").Select(Describe));
    }

    // 295 AC-7: every note_text row is mapped by rowid; editing one note replaces only its row.
    [Fact]
    public void Sync_EditOneOfThree_TextRowsMatchByRowid()
    {
        WriteNote("A", "alpha text");
        WriteNote("B", "oldword here");
        WriteNote("C", "gamma text");
        index.Sync(store);
        (List<(long Row, string Note)> text, List<(long Row, string Note)> map) = TextRowIds();
        Assert.Equal(text, map);
        Dictionary<string, long> before = map.ToDictionary(r => r.Note, r => r.Row);

        EditNote("B", "newword here");
        index.Sync(store);

        (text, map) = TextRowIds();
        Assert.Equal(3, text.Count);
        Assert.Equal(text, map);
        Dictionary<string, long> after = map.ToDictionary(r => r.Note, r => r.Row);
        Assert.Equal(before["A"], after["A"]);
        Assert.Equal(before["C"], after["C"]);
        Assert.NotEqual(before["B"], after["B"]);
        Assert.Equal(["B"], index.Search("newword", (note, _) => note));
        Assert.Empty(index.Search("oldword", (note, _) => note));
    }

    // 295 AC-7: deleting a note removes its text row and mapping; no statement deletes note_text by note any more.
    [Fact]
    public void Sync_DeletedNote_TextRowGoneByRowid_NoDeleteByNote()
    {
        WriteNote("A", "alpha");
        WriteNote("B", "beta");
        index.Sync(store);
        File.Delete(Path.Combine(root, "B.md"));

        index.Sync(store);

        (List<(long Row, string Note)> text, List<(long Row, string Note)> map) = TextRowIds();
        Assert.Equal(["A"], text.Select(r => r.Note));
        Assert.Equal(text, map);
        string source = File.ReadAllText(Path.Combine(RepoRoot(), "src", "Context.Core", "TagIndex.cs"));
        Assert.DoesNotContain("DELETE FROM note_text WHERE note", source, StringComparison.Ordinal);
    }

    // 295 (security review): text rows an older version left (no mapping, or a mapping to a row that is gone or names
    // another note) are dropped on the next sync; a deleted note's plain text is not found any more, a note still there
    // is re-parsed and has exactly one mapped row.
    [Fact]
    public void Sync_UnmappedAndStaleTextRows_RepairedAndNotFound()
    {
        WriteNote("Plan", "plan current");
        WriteNote("Other", "otherword text");
        WriteNote("Keep", "keepword text");
        WriteNote("Stay", "stayword text");
        index.Sync(store);
        using (SqliteConnection connection = Open())
        using (SqliteCommand command = connection.CreateCommand())
        {
            // Plan: an extra row with no mapping. Other: its mapping points at Keep's row. Stay: an extra unmapped row
            // with old text and a mapping to a rowid that doesn't exist.
            command.CommandText = """
                INSERT INTO note_text(note, body) VALUES('Plan', 'secretword plan');
                UPDATE note_text_rows SET row = (SELECT row FROM note_text_rows WHERE note = 'Keep') WHERE note = 'Other';
                INSERT INTO note_text(note, body) VALUES('Stay', 'oldword text');
                UPDATE note_text_rows SET row = 999999 WHERE note = 'Stay';
                """;
            command.ExecuteNonQuery();
        }

        File.Delete(Path.Combine(root, "Plan.md"));
        File.Delete(Path.Combine(root, "Other.md"));
        index.Sync(store);

        Assert.Empty(index.Search("secretword", (note, _) => note));
        Assert.Empty(index.Search("plan current", (note, _) => note));
        Assert.Empty(index.Search("otherword", (note, _) => note));
        Assert.Empty(index.Search("oldword", (note, _) => note));
        Assert.Equal(["Keep"], index.Search("keepword", (note, _) => note));
        Assert.Equal(["Stay"], index.Search("stayword", (note, _) => note));
        (List<(long Row, string Note)> text, List<(long Row, string Note)> map) = TextRowIds();
        Assert.Equal(["Keep", "Stay"], text.Select(r => r.Note).Order(StringComparer.Ordinal));
        Assert.Equal(text, map);
    }

    // 295 (security review): an unmapped row of a note that is not edited is dropped and the note re-parsed in the same
    // sync, so search finds only its current text, once.
    [Fact]
    public void Sync_UnmappedRowOfUnchangedNote_ReparsedOnce()
    {
        WriteNote("Stay", "stayword text");
        index.Sync(store);
        using (SqliteConnection connection = Open())
        using (SqliteCommand command = connection.CreateCommand())
        {
            command.CommandText = "DELETE FROM note_text_rows; INSERT INTO note_text(note, body) VALUES('Stay', 'stayword old')";
            command.ExecuteNonQuery();
        }

        index.Sync(store);

        Assert.Equal(["Stay"], index.Search("stayword", (note, _) => note));
        Assert.Equal([("Stay", "stayword text")], TextRows());
        (List<(long Row, string Note)> text, List<(long Row, string Note)> map) = TextRowIds();
        Assert.Equal(text, map);
        Assert.Single(text);
    }

    // 295 AC-8: a database at user_version 13 (old note_links, no note_text_rows or note_skipped) is upgraded by the
    // next Sync: note_text emptied and rewritten once, the new tables and columns filled, user_version 17.
    [Fact]
    public void Sync_Version13Database_Upgraded()
    {
        WriteNote("A", "alpha #t");
        WriteNote("B", "[[a]] beta");
        WriteTooBig("Big");
        Directory.CreateDirectory(root);
        long ticksA = File.GetLastWriteTimeUtc(Path.Combine(root, "A.md")).Ticks;
        long ticksB = File.GetLastWriteTimeUtc(Path.Combine(root, "B.md")).Ticks;
        using (SqliteConnection connection = Open())
        using (SqliteCommand command = connection.CreateCommand())
        {
            // The version 13 schema of the tables this job changes, with rows as a version 13 sync left them.
            command.CommandText = """
                CREATE TABLE notes(name TEXT NOT NULL PRIMARY KEY, modified INTEGER);
                CREATE TABLE note_tags(note TEXT NOT NULL, tag TEXT NOT NULL, PRIMARY KEY(note, tag));
                CREATE TABLE note_links(note TEXT NOT NULL, target TEXT NOT NULL, heading TEXT, PRIMARY KEY(note, target));
                CREATE VIRTUAL TABLE note_text USING fts5(note UNINDEXED, body, tokenize='trigram');
                INSERT INTO notes(name, modified) VALUES('A', $a), ('B', $b), ('Big', NULL);
                INSERT INTO note_tags(note, tag) VALUES('A', 't');
                INSERT INTO note_links(note, target, heading) VALUES('B', 'a', NULL);
                INSERT INTO note_text(note, body) VALUES('A', 'alpha #t'), ('B', '[[a]] beta'), ('A', 'stale copy');
                PRAGMA user_version = 13;
                """;
            command.Parameters.AddWithValue("$a", ticksA);
            command.Parameters.AddWithValue("$b", ticksB);
            command.ExecuteNonQuery();
        }

        index.Sync(store);

        Assert.Equal(29, UserVersion());
        (List<(long Row, string Note)> text, List<(long Row, string Note)> map) = TextRowIds();
        Assert.Equal(["A", "B"], text.Select(r => r.Note).Order(StringComparer.Ordinal));
        Assert.Equal(text, map);
        Assert.Empty(index.Search("stale", (note, _) => note));
        Assert.Equal(["A"], index.Search("alpha", (note, _) => note));
        Assert.Equal(["Big"], index.Skipped());
        Assert.Equal(0, Count("SELECT COUNT(*) FROM note_links WHERE whole_key IS NULL"));
        Assert.Equal(["B|From|False|"], index.Links("A").Select(Describe));
    }

    private static string GlossaryRow(IndexedGlossaryLine row) => $"{row.Note}|{row.Line}|{row.Term}|{row.TermKey}|{row.Meaning}";

    private List<string> GlossaryRows() =>
        index.Glossary().Select(GlossaryRow).Order(StringComparer.Ordinal).ToList();

    // 380 AC-2: after Sync, Glossary() has one row per glossary line of every plain note (0-based line, the term, its
    // upper-invariant key and the meaning); attributes and other lines give none.
    [Fact]
    public void Glossary_OneRowPerLine_OfEveryPlainNote()
    {
        WriteNote("A", "# A\nAPI:: Application programming interface\ntype:: person\n");
        WriteNote("b", "Zed::  last   letter\n\nKpi:: key figure\n");

        index.Sync(store);

        Assert.Equal(
            ["A|1|API|API|Application programming interface", "b|0|Zed|ZED|last letter", "b|2|Kpi|KPI|key figure"],
            GlossaryRows());
    }

    // 380 AC-2: editing a note replaces its rows; deleting it removes them; a sensitive .ctxs gives none.
    [Fact]
    public void Glossary_EditReplaces_DeleteRemoves_SensitiveGivesNone()
    {
        WriteNoteAt("A", "API:: first\n", Day1);
        WriteNoteAt("B", "Bus:: stays\n", Day1);
        File.WriteAllText(Path.Combine(root, "Secret.ctxs"), "Hidden:: never\n");
        index.Sync(store);
        Assert.Equal(["A|0|API|API|first", "B|0|Bus|BUS|stays"], GlossaryRows());

        WriteNoteAt("A", "x\nCli:: second\n", Day2);
        index.Sync(store);
        Assert.Equal(["A|1|Cli|CLI|second", "B|0|Bus|BUS|stays"], GlossaryRows());

        File.Delete(Path.Combine(root, "A.md"));
        index.Sync(store);
        Assert.Equal(["B|0|Bus|BUS|stays"], GlossaryRows());
        Assert.Equal(0, Count("SELECT COUNT(*) FROM note_glossary WHERE note IN ('A', 'Secret')"));
    }

    // 380 AC-2: an index at version 18 (no note_glossary rows yet) re-parses every unchanged note once and ends at the current version (29 since job 1122).
    [Fact]
    public void Glossary_Version18Database_ReparsesOnce_EndsAtCurrentVersion()
    {
        Assert.Equal(29, TagIndex.ParserVersion);
        WriteNoteAt("A", "API:: first\n", Day1);
        index.Sync(store);
        using (SqliteConnection connection = Open())
        {
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "DROP TABLE note_glossary; PRAGMA user_version = 18;";
            command.ExecuteNonQuery();
        }

        index.Sync(store);

        Assert.Equal(29, UserVersion());
        Assert.Equal(["A|0|API|API|first"], GlossaryRows());
        using (SqliteConnection connection = Open())
        {
            using SqliteCommand command = connection.CreateCommand();
            // A hand edit after the upgrade stays: the next sync does not re-parse the unchanged note.
            command.CommandText = "UPDATE note_glossary SET meaning = 'kept' WHERE note = 'A'";
            command.ExecuteNonQuery();
        }

        index.Sync(store);
        Assert.Equal(["A|0|API|API|kept"], GlossaryRows());
    }

    private List<string> DoneTodoRows()
    {
        using SqliteConnection connection = Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT note, line, text FROM note_done_todos ORDER BY note, line";
        using SqliteDataReader reader = command.ExecuteReader();
        List<string> rows = [];
        while (reader.Read())
        {
            rows.Add(reader.GetString(0) + "|" + reader.GetInt64(1) + "|" + reader.GetString(2));
        }

        return rows;
    }

    // 578 AC-9: a version-20 index (no note_done_todos rows yet) re-parses every unchanged note once and ends at the current version;
    // a done line's row goes when the line is unticked or its note is deleted.
    [Fact]
    public void DoneTodos_Version20Database_ReparsesOnce_RowsFollowTheNote()
    {
        Assert.Equal(29, TagIndex.ParserVersion);
        WriteNoteAt("A", "- GDONE sent due:2026-12-01\n- GLATER open\n", Day1);
        WriteNoteAt("B", "- GDONE other\n", Day1);
        index.Sync(store);
        using (SqliteConnection connection = Open())
        {
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "DROP TABLE note_done_todos; PRAGMA user_version = 20;";
            command.ExecuteNonQuery();
        }

        index.Sync(store);

        Assert.Equal(29, UserVersion());
        Assert.Equal(["A|1|sent", "B|1|other"], DoneTodoRows());

        WriteNoteAt("A", "- GLATER sent due:2026-12-01\n- GLATER open\n", Day2);
        index.Sync(store);
        Assert.Equal(["B|1|other"], DoneTodoRows());

        File.Delete(Path.Combine(root, "B.md"));
        index.Sync(store);
        Assert.Empty(DoneTodoRows());
    }

    // 675: each note todo as "note:line:text" with its children as "depth=text", in note and line order.
    private List<string> TodosWithChildren() =>
        index.NoteTodos()
            .OrderBy(t => t.Note, StringComparer.Ordinal)
            .ThenBy(t => t.Line)
            .Select(t => t.Note + ":" + t.Line + ":" + t.Text
                + string.Concat(t.Children.Select(c => "|" + c.Depth + "=" + c.Text)))
            .ToList();

    // 675 AC-5: NoteTodos() returns the children in order; an edit that removes a child drops it on the next Sync, and a
    // deleted note loses its note_todo_children rows.
    [Fact]
    public void NoteTodoChildren_FollowTheNote()
    {
        WriteNoteAt("A", "- GLATER a\n  - b\n    - c\n  - d\n- GNOW e\n", Day1);
        WriteNoteAt("B", "- GLATER f\n  - g\n", Day1);
        index.Sync(store);

        Assert.Equal(["A:1:a|1=b|2=c|1=d", "A:5:e", "B:1:f|1=g"], TodosWithChildren());
        Assert.Equal(4, Count("SELECT COUNT(*) FROM note_todo_children"));

        WriteNoteAt("A", "- GLATER a\n  - b\n  - d\n- GNOW e\n", Day2);
        index.Sync(store);
        Assert.Equal(["A:1:a|1=b|1=d", "A:4:e", "B:1:f|1=g"], TodosWithChildren());

        File.Delete(Path.Combine(root, "B.md"));
        index.Sync(store);
        Assert.Equal(["A:1:a|1=b|1=d", "A:4:e"], TodosWithChildren());
        Assert.Equal(0, Count("SELECT COUNT(*) FROM note_todo_children WHERE note = 'B'"));
    }

    // 675 AC-5: a child row edited by hand to a depth outside 1..6 is skipped; the others stay in seq order.
    [Fact]
    public void NoteTodoChildren_BadDepthRow_Skipped()
    {
        WriteNoteAt("A", "- GLATER a\n  - b\n  - c\n", Day1);
        index.Sync(store);
        using (SqliteConnection connection = Open())
        {
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "UPDATE note_todo_children SET depth = 7 WHERE seq = 0";
            command.ExecuteNonQuery();
        }

        Assert.Equal(["A:1:a|1=c"], TodosWithChildren());
    }

    // 675 AC-5: the parser version is 29 (since job 1122), and an index at 23 (made before children) is re-parsed
    // once, so an unchanged note's todo gains its children.
    [Fact]
    public void NoteTodoChildren_Version23Database_ReparsesOnce()
    {
        Assert.Equal(29, TagIndex.ParserVersion);
        WriteNoteAt("A", "- GLATER a\n  - b\n", Day1);
        index.Sync(store);
        using (SqliteConnection connection = Open())
        {
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "DROP TABLE note_todo_children; PRAGMA user_version = 23;";
            command.ExecuteNonQuery();
        }

        index.Sync(store);

        Assert.Equal(29, UserVersion());
        Assert.Equal(["A:1:a|1=b"], TodosWithChildren());
    }

    private static string RepoRoot()
    {
        DirectoryInfo? dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Context.slnx")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        Assert.Fail("No folder containing Context.slnx found above " + AppContext.BaseDirectory);
        return string.Empty;
    }

    // 1122 AC-10: an index at version 28, which lost the tag after an escaped backtick, re-parses the unchanged note on
    // the next Sync.
    [Fact]
    public void Sync_Version28Database_ReparsesEscapedBackticks()
    {
        WriteNoteAt("A", "\\` #tag `x`\n", Day1);
        index.Sync(store);
        using (SqliteConnection connection = Open())
        {
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "DELETE FROM note_tags; PRAGMA user_version = 28;";
            command.ExecuteNonQuery();
        }

        Assert.Empty(Rows());

        index.Sync(store);

        Assert.Equal(TagIndex.ParserVersion, UserVersion());
        Assert.Equal([("A", "tag")], Rows());
    }
}
