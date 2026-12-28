namespace Context.Tests;

// 268: similar notes: title keys, shingles, candidate pairs and the view built from context.db.
public sealed class SimilarNotesTests : IDisposable
{
    private readonly string parent;
    private readonly string root;
    private readonly TagIndex index;
    private readonly NoteStore store;

    public SimilarNotesTests()
    {
        parent = Path.Combine(Path.GetTempPath(), "context-similar-" + Guid.NewGuid().ToString("N"));
        root = Path.Combine(parent, "Context");
        Directory.CreateDirectory(root);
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

    private void Write(string name, string text)
    {
        string path = Path.Combine([root, .. name.Split('/')]) + ".md";
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    // count distinct words <prefix>a, <prefix>b, ... (letters only, so no digit rule applies), joined by spaces.
    private static string Words(string prefix, int count) =>
        string.Join(' ', Enumerable.Range(0, count).Select(i => prefix + Letters(i)));

    private static string Letters(int number)
    {
        string text = string.Empty;
        do
        {
            text = (char)('a' + (number % 26)) + text;
            number /= 26;
        }
        while (number > 0);
        return text;
    }

    private static HashSet<string> Set(string prefix, int count) =>
        Enumerable.Range(0, count).Select(i => prefix + i).ToHashSet(StringComparer.Ordinal);

    private static string Describe(SimilarPair p) =>
        $"{p.First}|{p.Second}|{p.TitleMatch}|{(p.ContentScore is { } s ? s.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) : "-")}";

    // AC-1: the key is the last segment's letter-or-digit runs, lower-cased, joined by one space.
    [Theory]
    [InlineData("Projects/Q3 Plan--Draft!", "q3 plan draft")]
    [InlineData("  Budget   2027 ", "budget 2027")]
    [InlineData("ÄRGER über Müller", "ärger über müller")]
    [InlineData("2026-11-18", "2026 11 18")]
    [InlineData("---", "")]
    public void TitleKey_LastSegmentTokens(string title, string expected)
    {
        Assert.Equal(expected, SimilarNotes.TitleKey(title));
    }

    // AC-1: equal keys, one edit under 10 characters, two edits from 10 on; short keys, digit-only differences and keys
    // without a letter never match.
    [Theory]
    [InlineData("budget plan", "budget plan", "Same")]
    [InlineData("notes", "notez", "Similar")]
    [InlineData("budget", "budgets", "Similar")]
    [InlineData("budget", "budgetxy", "None")]
    [InlineData("budgets", "bxdgetz", "None")]
    [InlineData("project plan", "projekt plam", "Similar")]
    [InlineData("project plan", "projekt plan s", "None")]
    [InlineData("project plan", "prxjekt plam", "None")]
    [InlineData("plan", "plans", "None")]
    [InlineData("plan", "plam", "None")]
    [InlineData("notes 1", "notes 2", "None")]
    [InlineData("project plan 1", "project plan 22", "None")]
    [InlineData("notes", "notes 1", "None")]
    [InlineData("2026 11 18", "2026 11 18", "None")]
    [InlineData("2026 11 18", "2026 11 19", "None")]
    public void TitleMatch_Rules(string first, string second, string match)
    {
        TitleMatchKind expected = Enum.Parse<TitleMatchKind>(match);
        Assert.Equal(expected, SimilarNotes.TitleMatch(first, second));
        Assert.Equal(expected, SimilarNotes.TitleMatch(second, first));
    }

    // AC-1: the banded distance is exact up to the limit and limit + 1 beyond it.
    [Theory]
    [InlineData("kitten", "sitting", 3, 3)]
    [InlineData("kitten", "sitting", 2, 3)]
    [InlineData("abc", "abc", 1, 0)]
    [InlineData("", "ab", 2, 2)]
    [InlineData("abcdef", "abcxef", 1, 1)]
    [InlineData("abcdef", "badcfe", 2, 3)]
    [InlineData("abcdefghij", "abcdefgh", 1, 2)]
    public void Distance_Banded(string a, string b, int limit, int expected)
    {
        Assert.Equal(expected, SimilarNotes.Distance(a, b, limit));
    }

    // AC-2: shingles are the distinct runs of 3 tokens over the whole text.
    [Fact]
    public void Shingles_DistinctRunsOfThree()
    {
        Assert.Equal(
            ["a b c", "b c d", "c d a", "d a b"],
            SimilarNotes.Shingles("# A b\nc, D! a b c").Order(StringComparer.Ordinal));
        Assert.Empty(SimilarNotes.Shingles("one two"));
    }

    // AC-2: the threshold is inclusive (0.5 matches, 0.49 doesn't) and both need at least 10 shingles.
    [Fact]
    public void ContentScore_ThresholdAndMinimum()
    {
        HashSet<string> a = Set("s", 12);
        HashSet<string> b = Set("s", 8);
        b.UnionWith(Set("t", 4));
        Assert.Equal(0.5, SimilarNotes.ContentScore(a, b));

        HashSet<string> c = Set("s", 50);
        HashSet<string> d = Set("s", 33);
        d.UnionWith(Set("t", 17));
        Assert.Null(SimilarNotes.ContentScore(c, d));

        Assert.Equal(1.0, SimilarNotes.ContentScore(Set("s", 10), Set("s", 10)));
        Assert.Null(SimilarNotes.ContentScore(Set("s", 9), Set("s", 9)));
        Assert.Null(SimilarNotes.ContentScore(Set("s", 9), Set("s", 10)));
    }

    // AC-2: pairs by content come from shared shingles; a text under 10 shingles never pairs by content.
    [Fact]
    public void Pairs_ContentMatch_FromTexts()
    {
        string shared = Words("w", 20);
        List<(string, string)> notes =
        [
            ("Alpha", shared),
            ("Omega", shared + " " + Words("x", 3)),
            ("Short one", Words("y", 11)),
            ("Brief two", Words("y", 11)),
        ];

        List<SimilarPair> pairs = SimilarNotes.Pairs(notes);

        SimilarPair pair = Assert.Single(pairs);
        Assert.Equal("Alpha", pair.First);
        Assert.Equal("Omega", pair.Second);
        Assert.Equal(TitleMatchKind.None, pair.TitleMatch);
        Assert.Equal(18.0 / 21.0, pair.ContentScore);
    }

    // AC-2: boilerplate shared by more than 50 notes finds no pair; in 50 notes it still does.
    [Theory]
    [InlineData(51, 0)]
    [InlineData(50, 50 * 49 / 2)]
    public void Pairs_Boilerplate_SkippedOver50Notes(int count, int expected)
    {
        string boilerplate = Words("template", 40);
        List<(string, string)> notes = Enumerable.Range(0, count)
            .Select(i => ("n" + Letters(i), boilerplate + " " + Words("own" + Letters(i), 2)))
            .ToList();

        Assert.Equal(expected, SimilarNotes.Pairs(notes).Count);
    }

    // AC-3: each pair once, First before Second ignoring case; both reasons first, then the score, then the names.
    [Fact]
    public void Build_SortedAndOrderedPairs()
    {
        string budget = Words("budget", 20);
        Write("budget plan", budget);
        Write("Budget plans", budget);
        Write("Omega", Words("same", 20));
        Write("alpha", Words("same", 20));
        Write("Kappa", Words("part", 16) + " " + Words("kappa", 4));
        Write("Sigma", Words("part", 16) + " " + Words("sigma", 4));
        Write("Meeting notes", "one two");
        Write("meeting note", "three four");

        SimilarNotesView view = SimilarNotesView.Build(index, store);

        Assert.Equal(SimilarNotesKind.Found, view.Kind);
        Assert.Equal(
            [
                "budget plan|Budget plans|Similar|1",
                "alpha|Omega|None|1",
                "Kappa|Sigma|None|0.636",
                "meeting note|Meeting notes|Similar|-",
            ],
            view.Pairs.Select(Describe));
    }

    // AC-3: sensitive notes and notes that can't be read (over the edit limit) never appear; no pair is NoSimilar.
    [Fact]
    public void Build_SensitiveAndUnreadable_NeverAppear()
    {
        string text = Words("secret", 20);
        Write("Plain", text);
        File.WriteAllText(Path.Combine(root, "Plain copy.ctxs"), text);
        File.WriteAllText(Path.Combine(root, "Secret.ctxs"), text);
        Write("Archive", "archive");
        Write("Archive/Report", text);
        File.WriteAllBytes(Path.Combine(root, "Report.md"), new byte[NoteStore.MaxEditBytes + 1]);

        SimilarNotesView view = SimilarNotesView.Build(index, store);

        Assert.Equal(SimilarNotesKind.Found, view.Kind);
        Assert.Equal(["Archive/Report|Plain|None|1"], view.Pairs.Select(Describe));
    }

    // AC-3: one note is never paired with itself; no pair gives NoSimilar; texts are read through one NoteTexts call.
    [Fact]
    public void Build_OneNote_NoSimilar_OneTextRead()
    {
        Write("Only", Words("only", 30));
        index.Sync(store);
        int before = index.Reads;

        SimilarNotesView view = SimilarNotesView.Build(index, store);

        Assert.Equal(SimilarNotesKind.NoSimilar, view.Kind);
        Assert.Empty(view.Pairs);
        Assert.True(index.Reads - before <= 2);
    }

    // AC-3: a corrupt context.db is IndexUnreadable and is not overwritten.
    [Fact]
    public void Build_BadIndex_IndexUnreadable_FileUnchanged()
    {
        Write("Plan", "text");
        File.WriteAllText(DbPath, "this is not a database, just some text that fills the header....");
        byte[] before = File.ReadAllBytes(DbPath);

        SimilarNotesView view = SimilarNotesView.Build(index, store);

        Assert.Equal(SimilarNotesKind.IndexUnreadable, view.Kind);
        Assert.Empty(view.Pairs);
        Assert.Equal(before, File.ReadAllBytes(DbPath));
    }

    // 963 AC-1, AC-6: 200 notes with one title key compare only the first 50 full names (ordinal): 1225 Same pairs.
    [Fact]
    public void Pairs_TitleKey_CappedAt50()
    {
        List<(string Name, string Text)> notes = Enumerable.Range(0, 200)
            .Select(i => ("f" + Letters(i * 7 % 200) + "/Meeting", string.Empty))
            .ToList();
        HashSet<string> firstFifty = notes.Select(n => n.Name).Order(StringComparer.Ordinal).Take(50)
            .ToHashSet(StringComparer.Ordinal);

        List<SimilarPair> pairs = SimilarNotes.Pairs(notes);

        Assert.Equal(1225, pairs.Count);
        Assert.Equal(1225, pairs.Count(p => p.TitleMatch == TitleMatchKind.Same));
        Assert.All(pairs, p =>
        {
            Assert.Contains(p.First, firstFifty);
            Assert.Contains(p.Second, firstFifty);
        });
    }

    // 963 AC-2: the fuzzy neighbours (keys of length +1 and +2) pair only the capped notes of each key.
    [Fact]
    public void Pairs_FuzzyNeighbours_UseCappedNotes()
    {
        string[] titles = ["Weekly sync", "Weekly syncs", "Weekly syncup"];
        List<(string Name, string Text)> notes = [];
        Dictionary<string, HashSet<string>> firstFifty = new(StringComparer.Ordinal);
        foreach (string title in titles)
        {
            List<string> names = Enumerable.Range(0, 200).Select(i => "f" + Letters(i * 7 % 200) + "/" + title).ToList();
            notes.AddRange(names.Select(n => (n, string.Empty)));
            firstFifty[SimilarNotes.TitleKey(title)] = names.Order(StringComparer.Ordinal).Take(50)
                .ToHashSet(StringComparer.Ordinal);
        }

        List<SimilarPair> pairs = SimilarNotes.Pairs(notes);

        Assert.Equal(11175, pairs.Count);
        Assert.Equal(3 * 1225, pairs.Count(p => p.TitleMatch == TitleMatchKind.Same));
        Assert.Equal(3 * 2500, pairs.Count(p => p.TitleMatch == TitleMatchKind.Similar));
        Assert.All(pairs, p =>
        {
            Assert.Contains(p.First, firstFifty[SimilarNotes.TitleKey(p.First)]);
            Assert.Contains(p.Second, firstFifty[SimilarNotes.TitleKey(p.Second)]);
        });
    }

    // 963 AC-7: the cap is 50 and declared on the line right after MaxShingleNotes.
    [Fact]
    public void MaxTitleKeyNotes_Is50_NextToMaxShingleNotes()
    {
        Assert.Equal(50, SimilarNotes.MaxTitleKeyNotes);
        string[] lines = File.ReadAllLines(Path.Combine(RepoRoot(), "src", "Context.Core", "SimilarNotes.cs"));
        int shingle = Array.FindIndex(lines, l => l.Contains("public const int MaxShingleNotes", StringComparison.Ordinal));
        Assert.True(shingle >= 0);
        int next = shingle + 1;
        while (next < lines.Length && (lines[next].Trim().Length == 0 || lines[next].TrimStart().StartsWith("///", StringComparison.Ordinal)))
        {
            next++;
        }

        Assert.Contains("public const int MaxTitleKeyNotes = 50;", lines[next], StringComparison.Ordinal);
    }

    // 963 AC-8: a key with 50 notes is not capped, one with 51 is, with its full count; ordered by key.
    [Fact]
    public void CappedTitles_50Not_51Listed()
    {
        List<(string Name, string Text)> notes = [];
        notes.AddRange(Enumerable.Range(0, 50).Select(i => ("f" + Letters(i) + "/Plan", string.Empty)));
        notes.AddRange(Enumerable.Range(0, 51).Select(i => ("g" + Letters(i) + "/Weekly", string.Empty)));
        notes.AddRange(Enumerable.Range(0, 51).Select(i => ("h" + Letters(50 - i) + "/Agenda", string.Empty)));
        notes.AddRange(Enumerable.Range(0, 60).Select(i => ("n" + Letters(i) + "/2024", string.Empty)));

        List<CappedTitle> capped = SimilarNotes.CappedTitles(notes);

        Assert.Equal(
            ["agenda|Agenda|51", "weekly|Weekly|51"],
            capped.Select(c => $"{c.Key}|{c.Title}|{c.Count}"));
        Assert.Empty(SimilarNotes.CappedTitles(notes.Take(50).ToList()));
    }

    // 963 AC-3, AC-8: Build carries the capped key, title and count; 50 notes give an empty Capped.
    [Fact]
    public void Build_CappedKey_InView()
    {
        for (int i = 0; i < 200; i++)
        {
            Write("f" + Letters(i), "parent");
            Write("f" + Letters(i) + "/Meeting", "one two");
        }

        SimilarNotesView view = SimilarNotesView.Build(index, store);

        Assert.Equal(SimilarNotesKind.Found, view.Kind);
        CappedTitle capped = Assert.Single(view.Capped);
        Assert.Equal("meeting", capped.Key);
        Assert.Equal("Meeting", capped.Title);
        Assert.Equal(200, capped.Count);
        Assert.Equal(1225, view.Pairs.Count);
    }

    // 963 AC-8: exactly 50 notes of one key are not capped; NoSimilar and IndexUnreadable carry no capped titles.
    [Fact]
    public void Build_50Notes_NoSimilar_Unreadable_EmptyCapped()
    {
        for (int i = 0; i < 50; i++)
        {
            Write("f" + Letters(i), "parent");
            Write("f" + Letters(i) + "/Meeting", "one two");
        }

        SimilarNotesView fifty = SimilarNotesView.Build(index, store);
        Assert.Equal(SimilarNotesKind.Found, fifty.Kind);
        Assert.Equal(1225, fifty.Pairs.Count);
        Assert.Empty(fifty.Capped);

        File.WriteAllText(DbPath, "this is not a database, just some text that fills the header....");
        SimilarNotesView unreadable = SimilarNotesView.Build(index, store);
        Assert.Equal(SimilarNotesKind.IndexUnreadable, unreadable.Kind);
        Assert.Empty(unreadable.Capped);

        Assert.Empty(new SimilarNotesView(SimilarNotesKind.NoSimilar, []).Capped);
    }

    // 963 AC-8: a single note is NoSimilar with an empty Capped.
    [Fact]
    public void Build_NoSimilar_EmptyCapped()
    {
        Write("Only", "only");

        SimilarNotesView view = SimilarNotesView.Build(index, store);

        Assert.Equal(SimilarNotesKind.NoSimilar, view.Kind);
        Assert.Empty(view.Capped);
    }

    // 963 AC-8: CappedTitle prints only its type name.
    [Fact]
    public void CappedTitle_ToString_IsTypeName()
    {
        Assert.Equal("CappedTitle", new CappedTitle("meeting", "Meeting", 200).ToString());
    }

    private static string RepoRoot()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "src", "Context.Core", "SimilarNotes.cs")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("repository root not found");
    }

    [Fact]
    public void ToString_IsTypeName()
    {
        Assert.Equal("SimilarNotesView", new SimilarNotesView(SimilarNotesKind.NoSimilar, []).ToString());
        Assert.Equal("SimilarPair", new SimilarPair("secret", "other", TitleMatchKind.Same, 1).ToString());
    }

    // Job 1065 AC-4: a meeting note's key holds its title and date, so two meetings of one day have different keys.
    [Fact]
    public void TitleKey_MeetingNotes_HoldTitleAndDate()
    {
        Assert.Equal("weekly sync 2026 11 15", SimilarNotes.TitleKey("Meetings/Weekly sync/2026-11-15"));
        Assert.NotEqual(
            SimilarNotes.TitleKey("Meetings/Weekly sync/2026-11-15"), SimilarNotes.TitleKey("Meetings/Planning/2026-11-15"));
    }

    // Job 1065 AC-10: two meetings of one day are no title pair, however close their titles; with largely the same text
    // they still pair by content.
    [Theory]
    [InlineData("Planning", "Retro")]
    [InlineData("1:1 Ann", "1:1 Jan")]
    [InlineData("Weekly sync A", "Weekly sync B")]
    public void Pairs_MeetingsOfOneDay_OnlyByContent(string first, string second)
    {
        string a = $"Meetings/{first}/2026-11-15";
        string b = $"Meetings/{second}/2026-11-15";

        Assert.Empty(SimilarNotes.Pairs([(a, Words("one", 40)), (b, Words("two", 40))]));

        SimilarPair pair = Assert.Single(SimilarNotes.Pairs([(a, Words("same", 40)), (b, Words("same", 40))]));
        Assert.Equal($"{a}|{b}|None|1", Describe(pair));
    }

    // Job 1065 AC-10: outside Meetings the same titles still match, also against one meeting note.
    [Fact]
    public void Pairs_OtherNotes_StillMatchByTitle()
    {
        Assert.Equal(
            ["Work/Ann report|Work/Jan report|Similar|-"],
            SimilarNotes.Pairs([("Work/Ann report", "x"), ("Work/Jan report", "y")]).Select(Describe));
        Assert.Equal(
            ["Meetings/Weekly/2026-11-15|Weekly 2026-11-15|Same|-"],
            SimilarNotes.Pairs([("Meetings/Weekly/2026-11-15", "x"), ("Weekly 2026-11-15", "y")]).Select(Describe));
    }
}
