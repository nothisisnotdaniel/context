using System.Text;
using Microsoft.Data.Sqlite;

namespace Context.Tests;

// 170: the data of search <text>: the notes whose text contains the query, with the first matching line.
public sealed class SearchViewTests : IDisposable
{
    private readonly string parent;
    private readonly string root;
    private readonly TagIndex index;
    private readonly NoteStore store;

    // 379: a fixed zone one hour east of UTC, so a note's date in the zone differs from its UTC date near midnight.
    private static readonly TimeZoneInfo Zone =
        TimeZoneInfo.CreateCustomTimeZone("Test+01", TimeSpan.FromHours(1), "Test+01", "Test+01");

    public SearchViewTests()
    {
        parent = Path.Combine(Path.GetTempPath(), "context-searchview-" + Guid.NewGuid().ToString("N"));
        root = Path.Combine(parent, "Context");
        Directory.CreateDirectory(parent);
        index = new TagIndex(root);
        store = new NoteStore(root);
    }

    public void Dispose()
    {
        if (Directory.Exists(parent))
        {
            Directory.Delete(parent, recursive: true);
        }
    }

    private string DbPath => Path.Combine(root, TagIndex.FileName);

    private string Write(string name, string text)
    {
        string path = Path.Combine([root, .. name.Split('/')]) + ".md";
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private SearchView Build(string text) => SearchView.Build(index, store, text);

    private string[] Notes(string text) => Build(text).Hits.Select(h => h.Note).ToArray();

    // The bytes of context.db as Latin-1 text (one char per byte), read after every connection is closed (Pooling=False).
    private string DbBytes() => Encoding.Latin1.GetString(File.ReadAllBytes(DbPath));

    private static string Marker() => "MRK" + Guid.NewGuid().ToString("N");

    // AC-1: a note with "Budget 2027" is found by "budget" with that line and its 1-based number; others are not.
    [Fact]
    public void Build_FindsLineIgnoringCase_WithLineNumber()
    {
        Write("Plan", "# Plan\r\n\r\nBudget 2027 draft\r\nmore");
        Write("Other", "# Other\nnothing to see");

        SearchView view = Build("budget");

        Assert.Equal(SearchViewKind.Found, view.Kind);
        Assert.Equal("budget", view.Query);
        SearchHit hit = Assert.Single(view.Hits);
        Assert.Equal("Plan", hit.Note);
        Assert.Equal(3, hit.LineNumber);
        Assert.Equal("Budget 2027 draft", hit.Line);
        Assert.Equal(nameof(SearchView), view.ToString());
        Assert.Equal(nameof(SearchHit), hit.ToString());
    }

    // AC-1: no note containing the text is its own kind with no hits; the query is trimmed.
    [Fact]
    public void Build_NoMatches_QueryTrimmed()
    {
        Write("Plan", "Budget");

        SearchView view = Build("  forecast  ");

        Assert.Equal(SearchViewKind.NoMatches, view.Kind);
        Assert.Equal("forecast", view.Query);
        Assert.Empty(view.Hits);
    }

    // AC-2: substring inside a word; a query with spaces matches only that exact run.
    [Fact]
    public void Build_Substring_AndExactRunWithSpaces()
    {
        Write("A", "Budget");
        Write("B", "plan 2027");
        Write("C", "plan  2027");
        Write("D", "2027 plan");

        Assert.Equal(["A"], Notes("udge"));
        Assert.Equal(["B"], Notes("plan 20"));
        Assert.Equal(["C"], Notes("plan  20"));
    }

    // AC-2: FTS syntax in the query is literal text: it never throws and matches only notes holding that text.
    [Theory]
    [InlineData("a\" OR \"b")]
    [InlineData("NEAR(x y)")]
    [InlineData("ab*")]
    [InlineData("-abc")]
    [InlineData("x - y")]
    [InlineData("\"\"\"")]
    [InlineData("abc OR xyz")]
    [InlineData("abc AND NOT")]
    [InlineData("body: abc")]
    [InlineData("'); DROP TABLE notes; --")]
    public void Build_FtsSyntax_IsLiteral(string query)
    {
        Write("Literal", "before " + query + " after");
        Write("A", "a OR b, x y, abc xyz, abcdef, abc, body, notes, b");
        Write("B", "NEAR x y abc and maybe not");

        SearchView view = Build(query);

        Assert.Equal(SearchViewKind.Found, view.Kind);
        SearchHit hit = Assert.Single(view.Hits);
        Assert.Equal("Literal", hit.Note);
        Assert.Equal("before " + query + " after", hit.Line);
    }

    // AC-3: only the first matching line per note, each note once; sorted ignoring case, then ordinal; subpages by full name.
    [Fact]
    public void Build_FirstLineOnly_SortedOnce_SubpagesByFullName()
    {
        Write("by", "x\nsecond Alpha\nthird alpha");
        Write("Bx", "alpha");
        Write("a", "ALPHA");
        Write("projects", "# projects");
        Write("projects/Plan", "# Plan\nthe alpha plan");

        SearchView view = Build("alpha");

        Assert.Equal(["a", "Bx", "by", "projects/Plan"], view.Hits.Select(h => h.Note));
        SearchHit b = view.Hits[2];
        Assert.Equal(2, b.LineNumber);
        Assert.Equal("second Alpha", b.Line);
        Assert.Equal((2, "the alpha plan"), (view.Hits[3].LineNumber, view.Hits[3].Line));
    }

    // AC-3: a row whose text matches only across lines is dropped (FTS is only the pre-filter).
    [Fact]
    public void Build_MatchAcrossLines_IsDropped()
    {
        Write("A", "plan\n2027");

        Assert.Equal(SearchViewKind.NoMatches, Build("plan\n2027").Kind);
        Assert.Empty(Notes("an\n20"));
    }

    // AC-4: editing, deleting and renaming a note update the results on the next Sync.
    [Fact]
    public void Build_EditDeleteRename_UpdateOnNextSync()
    {
        string plan = Write("Plan", "the budget");
        Write("Keep", "budget kept");
        Assert.Equal(["Keep", "Plan"], Notes("budget"));

        File.WriteAllText(plan, "the forecast");
        File.SetLastWriteTimeUtc(plan, DateTime.UtcNow.AddMinutes(1));
        Assert.Equal(["Keep"], Notes("budget"));
        Assert.Equal(["Plan"], Notes("forecast"));

        File.Move(plan, Path.Combine(root, "Renamed.md"));
        Assert.Equal(["Renamed"], Notes("forecast"));

        File.Delete(Path.Combine(root, "Renamed.md"));
        Assert.Equal(SearchViewKind.NoMatches, Build("forecast").Kind);
        Assert.Equal(["Keep"], Notes("budget"));
    }

    // AC-4: an unchanged note is not re-read: new bytes with the old last-write time keep the old row.
    [Fact]
    public void Build_SameLastWriteTime_KeepsOldText()
    {
        string path = Write("Plan", "the oldword here");
        DateTime time = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(path, time);
        Assert.Equal(["Plan"], Notes("oldword"));

        File.WriteAllText(path, "the newword here");
        File.SetLastWriteTimeUtc(path, time);

        Assert.Equal(["Plan"], Notes("oldword"));
        Assert.Empty(Notes("newword"));
        // The line comes from the stored text too.
        Assert.Equal("the oldword here", Build("oldword").Hits[0].Line);
    }

    // AC-6: a sensitive note's bytes are never indexed, never a hit, never in context.db.
    [Fact]
    public void Build_SensitiveNote_NeverIndexed()
    {
        string marker = Marker();
        Write("Plain", "plain text");
        File.WriteAllText(Path.Combine(root, "Secret" + NoteStore.SensitiveExtension), "sealed " + marker);

        SearchView view = Build(marker);

        Assert.Equal(SearchViewKind.NoMatches, view.Kind);
        Assert.Equal(SearchViewKind.NoMatches, Build("sealed").Kind);
        Assert.Empty(index.Search(marker, (note, _) => note));
        Assert.DoesNotContain(marker, DbBytes(), StringComparison.Ordinal);
        Assert.DoesNotContain(marker.ToLowerInvariant(), DbBytes(), StringComparison.Ordinal);
    }

    // AC-6: a plain note holding a marker, then deleted as MarkSensitive does (sealed file written, .md deleted),
    // leaves no copy of the marker in context.db after Sync.
    [Fact]
    public void Build_PlainNoteMarkedSensitive_MarkerGoneFromDb()
    {
        string marker = Marker();
        Write("Other", "other text\n" + string.Join('\n', Enumerable.Range(0, 200).Select(i => $"line {i} of filler text")));
        string path = Write("Diary", "# Diary\n" + string.Join('\n', Enumerable.Range(0, 50).Select(i => $"{i} {marker} entry")));
        Assert.Equal(["Diary"], Notes(marker));
        Assert.Contains(marker, DbBytes(), StringComparison.Ordinal);

        File.WriteAllText(Path.Combine(root, "Diary" + NoteStore.SensitiveExtension), "{\"v\":1}");
        File.Delete(path);

        Assert.Equal(SearchViewKind.NoMatches, Build(marker).Kind);
        Assert.Equal(["Other"], Notes("filler"));
        Assert.DoesNotContain(marker, DbBytes(), StringComparison.Ordinal);
        Assert.DoesNotContain(marker.ToLowerInvariant(), DbBytes(), StringComparison.Ordinal);
    }

    // AC-7: blank or under 3 chars after trim is TooShort, over 200 is TooLong; neither creates or opens context.db.
    [Theory]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData(" ab ", false)]
    [InlineData("\tx\n", false)]
    [InlineData(null, true)]
    public void Build_TooShortOrTooLong_NothingOpened(string? text, bool tooLong)
    {
        Write("A", "ab abc");
        string query = text ?? " " + new string('a', SearchView.MaxQueryLength + 1) + " ";

        SearchView view = Build(query);

        Assert.Equal(tooLong ? SearchViewKind.TooLong : SearchViewKind.TooShort, view.Kind);
        Assert.Empty(view.Hits);
        Assert.Equal(0, index.Reads);
        Assert.False(File.Exists(DbPath));
    }

    // AC-7: exactly 3 and exactly 200 characters after trim are searched.
    [Fact]
    public void Build_Bounds_AreSearched()
    {
        string longest = new string('b', SearchView.MaxQueryLength);
        Write("A", "abc " + longest);

        Assert.Equal(["A"], Notes(" abc "));
        Assert.Equal(["A"], Notes(longest));
        Assert.Equal(3, SearchView.MinQueryLength);
        Assert.Equal(200, SearchView.MaxQueryLength);
    }

    // AC-7: an invalid context.db gives IndexUnreadable, never throws, and the file is unchanged.
    [Fact]
    public void Build_BadIndex_IndexUnreadable_FileUnchanged()
    {
        Write("A", "abc");
        File.WriteAllText(DbPath, "this is not a database, just some text that fills the header....");
        byte[] before = File.ReadAllBytes(DbPath);

        SearchView view = Build("abc");

        Assert.Equal(SearchViewKind.IndexUnreadable, view.Kind);
        Assert.Equal("abc", view.Query);
        Assert.Empty(view.Hits);
        Assert.Equal(before, File.ReadAllBytes(DbPath));
    }

    // AC-5: a version-6 database with rows gets note_text filled for every note on its first Sync, then the current version.
    [Fact]
    public void Build_Version6Database_FillsNoteTextOnce()
    {
        Write("A", "alpha #work");
        Write("B", "beta");
        index.Sync(store);
        using (SqliteConnection connection = Open())
        using (SqliteCommand command = connection.CreateCommand())
        {
            // A database as version 6 left it: rows in notes and note_tags, no note text.
            command.CommandText = "DROP TABLE note_text; PRAGMA user_version = 6;";
            command.ExecuteNonQuery();
        }

        Assert.Equal(["A"], Notes("alpha"));
        Assert.Equal(["B"], Notes("beta"));
        Assert.Equal(["A"], index.NotesWithTag("work"));
        using SqliteConnection check = Open();
        using SqliteCommand version = check.CreateCommand();
        version.CommandText = "PRAGMA user_version";
        Assert.Equal((long)TagIndex.ParserVersion, (long)version.ExecuteScalar()!);
    }

    // 285 AC-1: each hit has where the match starts in its line (ignoring case), the note's types and its file's
    // last-write time in UTC.
    [Fact]
    public void Build_Hits_HaveMatchStartTypesAndModified()
    {
        string plan = Write("Plan", "# Plan\ntype:: Project\nthe BuDGet line\n");
        Write("people", "# people\n");
        string ann = Write("people/Ann", "# Ann\nann budget talk\n");
        string plain = Write("Plain", "Budget first\n");
        DateTime planTime = new DateTime(2026, 3, 4, 5, 6, 7, DateTimeKind.Utc);
        DateTime annTime = new DateTime(2025, 12, 31, 23, 30, 0, DateTimeKind.Utc);
        DateTime plainTime = new DateTime(2024, 1, 2, 0, 15, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(plan, planTime);
        File.SetLastWriteTimeUtc(ann, annTime);
        File.SetLastWriteTimeUtc(plain, plainTime);

        SearchView view = Build("budget");

        Assert.Equal(SearchViewKind.Found, view.Kind);
        Assert.Equal(["people/Ann", "Plain", "Plan"], view.Hits.Select(h => h.Note).ToArray());
        SearchHit annHit = view.Hits[0];
        Assert.Equal("ann budget talk", annHit.Line);
        Assert.Equal(4, annHit.MatchStart);
        Assert.Equal(["person"], annHit.Types);
        Assert.Equal(annTime, annHit.Modified);
        Assert.Equal(DateTimeKind.Utc, annHit.Modified!.Value.Kind);
        SearchHit plainHit = view.Hits[1];
        Assert.Equal(0, plainHit.MatchStart);
        Assert.Empty(plainHit.Types);
        Assert.Equal(plainTime, plainHit.Modified);
        SearchHit planHit = view.Hits[2];
        Assert.Equal("the BuDGet line", planHit.Line);
        Assert.Equal(4, planHit.MatchStart);
        Assert.Equal("BuDGet", planHit.Line.Substring(planHit.MatchStart, "budget".Length));
        Assert.Equal(["project"], planHit.Types);
        Assert.Equal(planTime, planHit.Modified);
        Assert.Equal(DateTimeKind.Utc, planHit.Modified!.Value.Kind);
    }

    private SqliteConnection Open()
    {
        SqliteConnection connection = new SqliteConnection(
            new SqliteConnectionStringBuilder { DataSource = DbPath, Pooling = false }.ToString());
        connection.Open();
        return connection;
    }

    // 295 AC-5, AC-6: 250 matching notes give 250 hits, one per note, sorted ignoring case, then ordinal, each with its
    // line; a row the trigram index matches but whose lines don't contain the query (the Kelvin sign folds to k in
    // FTS5, not in an ordinal comparison) is dropped by the selector.
    [Fact]
    public void Build_250Matches_AllHitsInOrder_TrigramOnlyDropped()
    {
        for (int i = 0; i < 250; i++)
        {
            Write((i % 2 == 0 ? "N" : "n") + i.ToString("D3", System.Globalization.CultureInfo.InvariantCulture), $"# t\nthe shared key {i}\nshared key again");
        }

        Write("Kelvin", "the shared Key");

        SearchView view = Build("shared key");

        Assert.Equal(SearchViewKind.Found, view.Kind);
        Assert.Equal(250, view.Hits.Count);
        Assert.Equal(
            Enumerable.Range(0, 250).Select(i => (i % 2 == 0 ? "N" : "n") + i.ToString("D3", System.Globalization.CultureInfo.InvariantCulture)),
            view.Hits.Select(h => h.Note));
        Assert.All(view.Hits, h => Assert.Equal(2, h.LineNumber));
        Assert.All(view.Hits, h => Assert.Equal(4, h.MatchStart));
        Assert.All(view.Hits, h => Assert.NotNull(h.Modified));
        Assert.Equal(["Kelvin"], index.Search("shared key", (note, _) => note).Where(n => n == "Kelvin"));
    }

    // 379 ---------------------------------------------------------------------------------------------------------

    private SearchView BuildWith(string text, DateOnly? from = null, DateOnly? to = null) =>
        SearchView.Build(index, store, text, from, to, Zone);

    private void Touch(string name, DateTime utc) =>
        File.SetLastWriteTimeUtc(Path.Combine([root, .. name.Split('/')]) + ".md", utc);

    // AC-1: #1234 finds the notes holding work item 1234 (not #12345), each with its first such line and the index of
    // that #; #7 works although it is under MinQueryLength; the item's own page is not a hit.
    [Fact]
    public void WorkItem_FindsNotesWithItem_FirstLineAndMatchStart()
    {
        Write("Alpha", "# Alpha\nsee #12345 first\nthen #12345 and #1234 here\nagain #1234");
        Write("beta", "```\n#1234 in code\n```\n- [ ] #1234 later");
        Write("Gamma", "only #12345 and x#1234");
        Write("Delta", "fix #7 now");
        Write("items", "# items");
        Write("items/1234", "# 1234\n#1234");

        SearchView view = BuildWith(" #1234 ");

        Assert.Equal(SearchViewKind.Found, view.Kind);
        Assert.Equal("#1234", view.Query);
        Assert.Equal(["Alpha", "beta"], view.Hits.Select(h => h.Note));
        SearchHit alpha = view.Hits[0];
        Assert.Equal(3, alpha.LineNumber);
        Assert.Equal("then #12345 and #1234 here", alpha.Line);
        Assert.Equal(alpha.Line.IndexOf("#1234 ", StringComparison.Ordinal), alpha.MatchStart);
        Assert.NotNull(alpha.Modified);
        SearchHit beta = view.Hits[1];
        Assert.Equal(4, beta.LineNumber);
        Assert.Equal(6, beta.MatchStart);

        SearchView seven = BuildWith("#7");
        Assert.Equal(SearchViewKind.Found, seven.Kind);
        SearchHit delta = Assert.Single(seven.Hits);
        Assert.Equal("Delta", delta.Note);
        Assert.Equal(4, delta.MatchStart);
        Assert.Equal(SearchViewKind.Found, SearchView.Build(index, store, "#7").Kind);
    }

    // 1019 AC-7: a lone AB#1234, AB in any case, is the same work item query as #1234.
    [Theory]
    [InlineData("AB#1234")]
    [InlineData(" ab#1234 ")]
    public void WorkItem_AzurePrefix_SameNotesAsNumber(string text)
    {
        Write("Alpha", "# Alpha\nsee #12345 first\nthen #1234 here");
        Write("Beta", "fix AB#1234 now");
        Write("Gamma", "only #12345 and AB#12345");

        SearchView view = BuildWith(text);

        Assert.Equal(SearchViewKind.Found, view.Kind);
        Assert.Equal(["Alpha", "Beta"], view.Hits.Select(h => h.Note));
        Assert.Equal(["then #1234 here", "fix AB#1234 now"], view.Hits.Select(h => h.Line));
        Assert.Equal([5, 6], view.Hits.Select(h => h.MatchStart));
    }

    // AC-4: with a range, notes outside it (by Modified in the zone) are left out, both bounds inclusive.
    [Fact]
    public void Range_FiltersNotesByZoneDate_Inclusive()
    {
        Write("Before", "#1234 before");
        Write("First", "#1234 first");
        Write("Last", "#1234 last");
        Write("After", "#1234 after");
        Touch("Before", new DateTime(2026, 9, 30, 22, 30, 0, DateTimeKind.Utc)); // 23:30 on 09-30 in the zone
        Touch("First", new DateTime(2026, 9, 30, 23, 30, 0, DateTimeKind.Utc)); // 00:30 on 10-01 in the zone
        Touch("Last", new DateTime(2026, 10, 31, 22, 59, 0, DateTimeKind.Utc)); // 23:59 on 10-31 in the zone
        Touch("After", new DateTime(2026, 10, 31, 23, 0, 0, DateTimeKind.Utc)); // 00:00 on 11-01 in the zone

        SearchView view = BuildWith("#1234", new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 31));

        Assert.Equal(["First", "Last"], view.Hits.Select(h => h.Note));
        Assert.Equal(["After", "Last"], BuildWith("#1234", from: new DateOnly(2026, 10, 31)).Hits.Select(h => h.Note));
        Assert.Equal(["Before"], BuildWith("#1234", to: new DateOnly(2026, 9, 30)).Hits.Select(h => h.Note));
    }

    // AC-5: from > to is InvalidRange with nothing read: no context.db is made.
    [Fact]
    public void Range_StartAfterEnd_InvalidRange_NothingRead()
    {
        Write("A", "#1234 abc");

        SearchView view = BuildWith("#1234", new DateOnly(2026, 10, 2), new DateOnly(2026, 10, 1));

        Assert.Equal(SearchViewKind.InvalidRange, view.Kind);
        Assert.Empty(view.Hits);
        Assert.False(File.Exists(DbPath));
        Assert.Equal(SearchViewKind.InvalidRange, BuildWith("abc", new DateOnly(2026, 10, 2), new DateOnly(2026, 10, 1)).Kind);
        Assert.False(File.Exists(DbPath));
        Assert.Equal(SearchViewKind.NoMatches, BuildWith("#1234", new DateOnly(2000, 1, 5), new DateOnly(2000, 1, 5)).Kind);
    }

    // AC-7: Found with note hits, NoMatches without; an unreadable index is IndexUnreadable with no hits.
    [Fact]
    public void Kind_FoundNoMatches_IndexUnreadable()
    {
        Write("A", "#1234 code review");

        Assert.Equal(SearchViewKind.Found, BuildWith("#1234").Kind);
        Assert.Equal(SearchViewKind.Found, BuildWith("code review").Kind);
        Assert.Equal(SearchViewKind.NoMatches, BuildWith("#4321").Kind);
        Assert.Equal(SearchViewKind.NoMatches, BuildWith("zzz").Kind);

        File.WriteAllText(DbPath, "this is not a database, just some text that fills the header....");
        SearchView broken = BuildWith("code review");
        Assert.Equal(SearchViewKind.IndexUnreadable, broken.Kind);
        Assert.Empty(broken.Hits);
    }

    private SearchView BuildPrivate(string text, bool leaveOutPrivate) =>
        SearchView.Build(index, store, text, null, null, Zone, leaveOutPrivate);

    // Job 933 AC-5: with leaveOutPrivate a subpage of a private note at any depth gives no hit (text or #<n> query);
    // Hiddenness and a subpage of a public note still do.
    [Fact]
    public void Build_LeaveOutPrivate_SubpagesOfPrivateNotesGiveNoHit()
    {
        Write("Hidden", "# Hidden\n#private\n");
        Write("Hidden/Child", "# Child\nzebra one #42\n");
        Write("Hidden/Child/Grand", "# Grand\nzebra two #42\n");
        Write("Hiddenness", "# Hiddenness\nzebra three #42\n");
        Write("Open", "# Open\n");
        Write("Open/Child", "# Child\nzebra four #42\n");

        Assert.Equal(["Hiddenness", "Open/Child"], BuildPrivate("zebra", true).Hits.Select(h => h.Note));
        Assert.Equal(["Hiddenness", "Open/Child"], BuildPrivate("#42", true).Hits.Select(h => h.Note));
    }

    // Job 933 AC-2: with leaveOutPrivate the hit line comes from the text with each private link replaced.
    [Fact]
    public void Build_LeaveOutPrivate_ReplacesPrivateLinksInTheHitLine()
    {
        Write("Hidden", "# Hidden\n#private\n");
        Write("Public", "# Public\r\n\r\nsee [[Hidden]] for zebra #42\r\n");

        SearchHit hit = Assert.Single(BuildPrivate("zebra", true).Hits);

        Assert.Equal(3, hit.LineNumber);
        Assert.Equal("see [[private note]] for zebra #42", hit.Line);
        Assert.Empty(BuildPrivate("Hidden", true).Hits);
    }

    // Job 933 AC-10: without leaveOutPrivate (CLI, desktop) the link stays as written and the subpage is a hit.
    [Fact]
    public void Build_WithoutLeaveOutPrivate_KeepsLinksAndSubpages()
    {
        Write("Hidden", "# Hidden\n#private\n");
        Write("Hidden/Child", "# Child\nzebra child\n");
        Write("Public", "# Public\nsee [[Hidden]] for zebra\n");

        SearchView view = BuildPrivate("zebra", false);

        Assert.Equal(["Hidden/Child", "Public"], view.Hits.Select(h => h.Note));
        Assert.Equal("see [[Hidden]] for zebra", view.Hits[1].Line);
    }
}
