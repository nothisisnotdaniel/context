using System.Text;
using Microsoft.Data.Sqlite;

namespace Context.Tests;

// 1110 AC-1, AC-7, AC-9, AC-10, AC-19, AC-20: one number series for !d and ?d that outlives context.db, the folder's new
// prefix when its counter is not known, and notes with markers of several graphs. Real files, a fake prefix source.
public sealed class DecisionSeriesTests : IDisposable
{
    private const string Other = "99999999-8888-7777-6666-555555555555";

    private const string OtherLine = "decision-folder:: " + Other;

    private static readonly Guid Own = new("11111111-2222-3333-4444-555555555555");

    private static readonly string Line = "decision-folder:: " + Own.ToString("D");

    private readonly string root = Path.Combine(Path.GetTempPath(), "context-decision-series-" + Guid.NewGuid().ToString("N"));
    private readonly NoteStore store;
    private readonly List<string> refused = [];
    private TagIndex index;
    private DateTime written = new(2026, 11, 1, 8, 0, 0, DateTimeKind.Utc);

    public DecisionSeriesTests()
    {
        Directory.CreateDirectory(root);
        store = new NoteStore(root);
        index = new TagIndex(root);
    }

    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private string NumbersPath => DecisionNumberFile.PathIn(root);

    private string FolderPath => DecisionFolder.PathIn(root);

    private DecisionFolder Folder => Assert.IsType<DecisionFolder>(DecisionFolder.Read(root));

    // decision-folder.json and, unless the counter is to be unknown, the matching decision-numbers.json.
    private void WriteFolder(string prefix = "ab12", bool numbers = true)
    {
        new DecisionFolder(prefix, Own, true).Write(root);
        if (numbers)
        {
            new DecisionNumberFile(prefix, 0, [], new Dictionary<string, IReadOnlyCollection<int>>()).Write(root);
        }
    }

    // A write by another program, one minute after the last one, so the index always sees it.
    private void Write(string name, string text)
    {
        string path = Path.Combine(root, name + ".md");
        File.WriteAllBytes(path, Encoding.UTF8.GetBytes(text));
        written = written.AddMinutes(1);
        File.SetLastWriteTimeUtc(path, written);
    }

    private string Read(string name) => File.ReadAllText(Path.Combine(root, name + ".md"));

    // A save as the app does it: number against the index, write, record what was decided. Returns the note's text.
    private string Save(string name, string text, Func<int, int>? draws = null)
    {
        DecisionFolder? folder = DecisionNumbering.EnsureFolder(index, store, draws, () => Own, refused.Add);
        DecisionEdits? edits = folder is null
            ? null
            : DecisionNumbering.Number(index, store, folder, name, text, draws, refused.Add);
        Write(name, edits?.Text ?? text);
        DecisionNumbering.RecordSaved(index, store, Read(name), refused.Add);
        return Read(name);
    }

    // Draws the letters of the prefixes in order, then fails the test when drawn again.
    private static Func<int, int> Draws(params string[] prefixes)
    {
        Queue<int> queue = new(string.Concat(prefixes).Select(c => DecisionFolder.Alphabet.IndexOf(c, StringComparison.Ordinal)));
        return _ => queue.Dequeue();
    }

    private void Delete(string name) => File.Delete(Path.Combine(root, name + ".md"));

    private void DeleteIndex()
    {
        foreach (string file in Directory.GetFiles(root, TagIndex.FileName + "*"))
        {
            File.Delete(file);
        }

        index = new TagIndex(root);
    }

    private DecisionsView View() => DecisionsView.Build(index, store, string.Empty, TimeZoneInfo.Utc);

    private DecisionsView Find(string reference)
    {
        Assert.True(DecisionParser.TryParseReference(reference, out DecisionRef parsed));
        return DecisionsView.Find(index, store, parsed, TimeZoneInfo.Utc);
    }

    // AC-1: questions and decisions of every note draw from one series.
    [Fact]
    public void Number_QuestionsAndDecisions_OneSeries()
    {
        WriteFolder();

        Assert.Equal($"{Line}\n?d ab12-1 one\n\n!d ab12-2 two\n\n- ?d ab12-3 three\n", Save("Plan", "?d one\n\n!d two\n\n- ?d three\n"));
        Assert.Equal($"{Line}\n?d ab12-4 four\n", Save("Other", "?d four\n"));
        Assert.Empty(refused);
    }

    // AC-7: a deleted question's number is not given again, also after one of the two files is deleted.
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Number_DeletedQuestion_NeverReused(bool indexGone, bool numbersGone)
    {
        WriteFolder();
        Save("Plan", "?d one\n");
        Delete("Plan");
        index.Sync(store);
        if (indexGone)
        {
            DeleteIndex();
        }

        if (numbersGone)
        {
            File.Delete(NumbersPath);
        }

        Assert.Equal($"{Line}\n?d ab12-2 two\n", Save("Other", "?d two\n"));
        Assert.Equal(2, DecisionNumberFile.Read(root)!.High);
    }

    // AC-7: a number typed by another program is stepped over too, after its note and context.db are gone.
    [Fact]
    public void Number_TypedNumber_SteppedOver_AfterIndexIsGone()
    {
        WriteFolder();
        Write("Typed", "!d ab12-3 typed\n");
        Save("Plan", "!d one\n");
        Delete("Typed");
        index.Sync(store);
        DeleteIndex();

        Assert.Equal($"{Line}\n!d ab12-4 two\n\n!d ab12-5 three\n", Save("Other", "!d two\n\n!d three\n"));
    }

    // AC-7, AC-11: deciding reserves nothing but is recorded, so a ?d typed outside is turned back without context.db too.
    [Fact]
    public void RecordSaved_Decided_SurvivesIndexLoss()
    {
        WriteFolder();
        Save("Plan", "?d ship it\n");
        Assert.Empty(DecisionNumberFile.Read(root)!.Decided);

        Save("Plan", $"{Line}\n!d ab12-1 ship it\n");
        Assert.Equal([1], DecisionNumberFile.Read(root)!.Decided["ab12"]);

        DeleteIndex();
        Write("Plan", $"{Line}\n?d ab12-1 ship it\n");
        Assert.Empty(View().Questions);
        Assert.Equal($"{Line}\n!d ab12-1 ship it\n", Save("Plan", $"{Line}\n?d ab12-1 ship it\n"));
    }

    // AC-7: a numbers file that can't be read numbers nothing, the note stays as typed and the file as it was.
    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{\"prefix\":\"ab12\",\"high\":0,\"used\":[]}")]
    [InlineData("{\"prefix\":\"AB12\",\"high\":0,\"used\":[],\"decided\":{}}")]
    [InlineData("{\"prefix\":\"ab12\",\"high\":-1,\"used\":[],\"decided\":{}}")]
    [InlineData("{\"prefix\":\"ab12\",\"high\":0,\"used\":[0],\"decided\":{}}")]
    [InlineData("{\"prefix\":\"ab12\",\"high\":0,\"used\":[],\"decided\":{\"zz\":[1]}}")]
    [InlineData("{\"prefix\":\"ab12\",\"high\":0,\"used\":[],\"decided\":{},\"x\":1}")]
    [InlineData("{\"prefix\":\"ab12\",\"prefix\":\"ab12\",\"high\":0,\"used\":[],\"decided\":{}}")]
    public void Number_BrokenNumbersFile_NothingNumbered_FileKept(string content)
    {
        WriteFolder();
        File.WriteAllText(NumbersPath, content);

        Assert.Equal("?d one\n", Save("Plan", "?d one\n"));

        Assert.All(refused, r => Assert.Equal(DecisionNumberFile.FileName, r));
        Assert.NotEmpty(refused);
        Assert.Equal(content, File.ReadAllText(NumbersPath));
    }

    // AC-7: something in the file's place, or a file over the cap, refuses in the same way.
    [Fact]
    public void Number_NumbersFileUnusable_NothingNumbered()
    {
        WriteFolder(numbers: false);
        Directory.CreateDirectory(NumbersPath);
        Assert.Equal("!d one\n", Save("Plan", "!d one\n"));
        Assert.True(Directory.Exists(NumbersPath));

        Directory.Delete(NumbersPath);
        File.WriteAllBytes(NumbersPath, new byte[DecisionNumberFile.MaxFileBytes + 1]);
        Assert.Equal("!d one\n", Save("Plan", "!d one\n"));
        Assert.Equal(DecisionNumberFile.MaxFileBytes + 1, new FileInfo(NumbersPath).Length);
        Assert.All(refused, r => Assert.Equal(DecisionNumberFile.FileName, r));
    }

    // AC-7: a write that would pass the cap is refused and the old file stays.
    [Fact]
    public void NumberFile_WriteOverCap_Refused_OldFileStays()
    {
        WriteFolder();
        byte[] before = File.ReadAllBytes(NumbersPath);
        int[] many = Enumerable.Range(900_000_000, (DecisionNumberFile.MaxFileBytes / 10) + 1).ToArray();

        DecisionFileException refusal = Assert.Throws<DecisionFileException>(
            () => new DecisionNumberFile("ab12", 1, many, new Dictionary<string, IReadOnlyCollection<int>>()).Write(root));

        Assert.Equal(DecisionNumberFile.FileName, refusal.FileName);
        Assert.Equal(before, File.ReadAllBytes(NumbersPath));
    }

    // AC-9: a version 27 context.db keeps its counter, aliases and the prefix; the start step writes the file from it, no
    // note changes, and a ?d that stood there gets its number with the next save.
    [Fact]
    public void Start_Version27Database_WritesFile_KeepsPrefixAndNotes()
    {
        WriteFolder();
        Write("Plan", $"{Line}\n!d ab12-5 five\n\n?d open\n");
        Write("Theirs", $"{OtherLine}\n!d ab12-3 theirs\n");
        index.Sync(store);
        string alias = Assert.Single(index.DecisionFolderAliases()).Alias;
        Downgrade(high: 7);
        File.Delete(NumbersPath);
        byte[] folder = File.ReadAllBytes(FolderPath);
        (string Plan, string Theirs) before = (Read("Plan"), Read("Theirs"));

        DecisionFolder? started = DecisionNumbering.Start(index, store, Draws(), () => Own, refused.Add);

        Assert.Equal("ab12", started!.Prefix);
        Assert.Equal(folder, File.ReadAllBytes(FolderPath));
        Assert.Equal(before, (Read("Plan"), Read("Theirs")));
        DecisionNumberFile file = DecisionNumberFile.Read(root)!;
        Assert.Equal(("ab12", 7), (file.Prefix, file.High));
        Assert.Equal([5], file.Decided["ab12"]);
        Assert.Equal(alias, Assert.Single(index.DecisionFolderAliases()).Alias);
        Assert.Equal($"{Line}\n!d ab12-5 five\n\n?d ab12-8 open\n", Save("Plan", Read("Plan")));
        Assert.Empty(refused);
    }

    // The tables as version 27 had them.
    private void Downgrade(int high)
    {
        using SqliteConnection connection = new($"Data Source={Path.Combine(root, TagIndex.FileName)};Pooling=False");
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText =
            "ALTER TABLE note_decisions DROP COLUMN open; ALTER TABLE note_decisions DROP COLUMN options; "
            + "DROP TABLE decision_numbers; DROP TABLE decision_state; DROP TABLE decision_counter; "
            + "CREATE TABLE decision_counter(high INTEGER NOT NULL); INSERT INTO decision_counter(high) VALUES($high); "
            + "ALTER TABLE decision_folders RENAME TO old_folders; "
            + "CREATE TABLE decision_folders(guid TEXT NOT NULL PRIMARY KEY, prefix TEXT NOT NULL, alias TEXT NOT NULL, warned INTEGER NOT NULL DEFAULT 0); "
            + "INSERT INTO decision_folders SELECT guid, prefix, alias, warned FROM old_folders; DROP TABLE old_folders; "
            + "PRAGMA user_version = 27;";
        command.Parameters.AddWithValue("$high", high);
        command.ExecuteNonQuery();
    }

    // AC-10: a bare marker gets this folder's prefix whatever the note's folder line says; another graph's marker stays;
    // a line is added only when there is none.
    [Theory]
    [InlineData("", "?d")]
    [InlineData("decision-folder:: 11111111-2222-3333-4444-555555555555\n", "?d")]
    [InlineData(OtherLine + "\n", "?d")]
    [InlineData("decision-folder:: nope\n", "?d")]
    [InlineData("", "!d")]
    [InlineData(OtherLine + "\n", "!d")]
    public void Number_AnyFolderLine_OwnPrefix_OthersStay(string line, string marker)
    {
        WriteFolder();
        string body = $"{marker} zz99-3 theirs\n\n{marker} mine\n\nsee #!dzz99-3\n";

        string saved = Save("Plan", line + body);

        Assert.Equal(
            (line.Length == 0 ? Line + "\n" : line) + body.Replace(" mine", " ab12-1 mine", StringComparison.Ordinal), saved);
        DecisionsView view = View();
        Assert.Equal(["1", "zz99-3"], view.Decisions.Concat(view.Questions).Select(d => d.Label).Order(StringComparer.Ordinal));
        Assert.Equal("theirs", Single(Find("zz99-3")).Text);
        Assert.Empty(index.DecisionFolderAliases());
    }

    private static Decision Single(DecisionsView view) => Assert.Single(view.Decisions.Concat(view.Questions));

    // AC-10: numbers given, and a copy pasted, in another graph's note are this folder's, also after context.db is gone.
    [Fact]
    public void Number_OtherGraphsNote_OwnMarkersStayOwn()
    {
        WriteFolder();
        Save("Home", "!d home\n");
        Write("Theirs", $"{OtherLine}\ntext\n");
        index.Sync(store);

        Assert.Equal($"{OtherLine}\n!d ab12-1 home\n\n?d ab12-2 new\n", Save("Theirs", $"{OtherLine}\n!d ab12-1 home\n\n?d new\n"));

        Assert.Equal([(new Guid(Other), "ab12")], Folder.Joined);
        DeleteIndex();
        Assert.Equal("Theirs", Single(Find("2")).Note);
        Assert.Equal("Theirs", Assert.Single(Single(Find("1")).Places).Note);
        Assert.Empty(index.DecisionFolderAliases());
        Assert.Equal("ab12", Folder.Prefix);
    }

    // AC-10, AC-19: where another graph drew this folder's prefix, its markers stay under their alias, in a second note of
    // that graph too; numbering there takes a new prefix first and never joins the clashing pair.
    [Fact]
    public void Number_Clash_TakesNewPrefix_MarkersKeepAlias()
    {
        WriteFolder();
        Save("Home", "!d home\n");
        Write("Theirs", $"{OtherLine}\n!d ab12-3 theirs\n");
        Write("Second", $"{OtherLine}\ntext\n");
        index.Sync(store);
        string alias = Assert.Single(index.DecisionFolderAliases()).Alias;

        Assert.Equal(
            $"{OtherLine}\n!d ab12-4 pasted\n\n!d cd34-2 mine\n",
            Save("Second", $"{OtherLine}\n!d ab12-4 pasted\n\n!d mine\n", Draws("ab12", alias, "cd34")));

        Assert.Equal(("cd34", "ab12"), (Folder.Prefix, Assert.Single(Folder.Earlier)));
        Assert.Equal([(new Guid(Other), "cd34")], Folder.Joined);
        index.Sync(store);
        Assert.Equal(alias, Assert.Single(index.DecisionFolderAliases()).Alias);
        Assert.Equal("Theirs", Single(Find(alias + "-3")).Note);
        Assert.Equal("Second", Single(Find(alias + "-4")).Note);
        Assert.Equal("Home", Single(Find("ab12-1")).Note);
        Assert.Equal($"{OtherLine}\n!d ab12-3 theirs\n", Read("Theirs"));
    }

    // AC-19: with both files gone the folder takes a new prefix that nothing here knows; the GUID, the notes and a sealed
    // note stay, and new numbers step over every number a marker or plain link held.
    [Fact]
    public void Start_BothFilesGone_NewPrefix_AvoidsKnownOnes()
    {
        WriteFolder();
        Save("Plan", "!d one\n\nsee #!d2 and #!dyy88-9\n\n!d zz99-4 theirs\n");
        File.WriteAllText(Path.Combine(root, "Secret.ctxs"), "?d sealed ab12-7");
        string before = Read("Plan");
        File.Delete(NumbersPath);
        DeleteIndex();

        DecisionFolder? started = DecisionNumbering.Start(
            index, store, Draws("ab12", "zz99", "yy88", "cd34"), () => Own, refused.Add);

        Assert.Equal(("cd34", Own), (started!.Prefix, started.Guid));
        Assert.Equal(["ab12"], Folder.Earlier);
        Assert.Equal(before, Read("Plan"));
        Assert.Equal("?d sealed ab12-7", File.ReadAllText(Path.Combine(root, "Secret.ctxs")));
        Assert.Equal($"{Line}\n?d cd34-3 new\n", Save("Other", "?d new\n"));
        // A second start keeps the prefix.
        Assert.Equal("cd34", DecisionNumbering.Start(index, store, Draws(), () => Own)!.Prefix);
    }

    // AC-19: a folder id made anew avoids the prefixes in the notes too.
    [Fact]
    public void EnsureFolder_New_AvoidsPrefixesInNotes()
    {
        Write("Plan", "!d zz99-4 theirs, see #!dyy88-9\n");

        Assert.Equal("cd34", DecisionNumbering.EnsureFolder(index, store, Draws("zz99", "yy88", "cd34"), () => Own)!.Prefix);
    }

    // AC-19: stopped after decision-numbers.json was written for the new prefix but before decision-folder.json (and with
    // the index rolled back or gone): numbers given under the old prefix are still never given again.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Number_StoppedBeforeFolderFile_NoNumberReused(bool indexGone)
    {
        WriteFolder();
        Save("Plan", "!d one\n");
        new DecisionNumberFile("cd34", 1, [], new Dictionary<string, IReadOnlyCollection<int>>()).Write(root);
        if (indexGone)
        {
            DeleteIndex();
        }

        string saved = Save("Other", "!d two\n", Draws("cd34", "ef56"));

        Assert.Equal(indexGone ? $"{Line}\n!d ef56-2 two\n" : $"{Line}\n!d ab12-2 two\n", saved);
    }

    // AC-19: stopped after both files were written but before the index was: the new prefix stays and its counter counts.
    [Fact]
    public void Number_StoppedBeforeIndex_KeepsNewPrefix()
    {
        WriteFolder();
        Save("Plan", "!d one\n");
        new DecisionNumberFile("cd34", 1, [], new Dictionary<string, IReadOnlyCollection<int>>()).Write(root);
        (Folder with { Prefix = "cd34", Earlier = ["ab12"] }).Write(root);

        Assert.Equal($"{Line}\n!d cd34-2 two\n", Save("Other", "!d two\n", Draws()));
    }

    // AC-19: two processes that start at once take one new prefix, and one with an old folder id in hand numbers with it.
    [Fact]
    public async Task Start_TwoIndexes_OneNewPrefix()
    {
        WriteFolder(numbers: false);
        Write("Plan", "text\n");
        DecisionFolder stale = Folder;
        TagIndex second = new(root);

        DecisionFolder?[] started = await Task.WhenAll(
            Task.Run(() => DecisionNumbering.Start(index, store)), Task.Run(() => DecisionNumbering.Start(second, store)));

        string prefix = Folder.Prefix;
        Assert.NotEqual("ab12", prefix);
        Assert.All(started, s => Assert.Equal(prefix, s!.Prefix));
        Assert.Equal(["ab12"], Folder.Earlier);
        Assert.Equal([$"{prefix}-1"], DecisionNumbering.Number(second, store, stale, "Plan", "!d x\n")!.Set.Select(s => s.New));
        Assert.Equal([$"{prefix}-2"], DecisionNumbering.Number(index, store, stale, "Plan", "!d x\n")!.Set.Select(s => s.New));
    }

    // AC-20: decisions and questions under the earlier prefix stay listed and linkable, can be decided, are turned back
    // when reopened, and a copy with other text gets a fresh number.
    [Fact]
    public void EarlierPrefix_ListsLinksDecidesAndCopies()
    {
        WriteFolder();
        Save("Plan", "?d one\n\n!d two\n");
        File.Delete(NumbersPath);
        DeleteIndex();
        DecisionNumbering.Start(index, store, Draws("cd34"), () => Own);

        Assert.Equal("ab12-1", Assert.Single(View().Questions).Label);
        Assert.Equal("ab12-2", Assert.Single(View().Decisions).Label);
        Assert.Equal("one", Single(Find("1")).Text);
        Assert.Equal("two", Single(Find("ab12-0002")).Text);
        Assert.Empty(index.DecisionFolderAliases());

        // Decided, then reopened: a decision again.
        Assert.Equal($"{Line}\n!d ab12-1 one\n\n!d ab12-2 two\n", Save("Plan", $"{Line}\n!d ab12-1 one\n\n!d ab12-2 two\n"));
        Write("Plan", $"{Line}\n?d ab12-1 one\n\n!d ab12-2 two\n");
        Assert.Empty(View().Questions);
        Assert.Equal($"{Line}\n!d ab12-1 one\n\n!d ab12-2 two\n", Save("Plan", Read("Plan")));

        // A copy with the same text keeps its number, with another text it gets a new one; an unknown one stays.
        Assert.Equal(
            $"{Line}\n!d ab12-2 two\n\n?d cd34-3 another\n\n!d ab12-9 unknown\n",
            Save("Copy", $"{Line}\n!d ab12-2 two\n\n?d ab12-1 another\n\n!d ab12-9 unknown\n"));

        // A plain link means the current prefix's number once there is one.
        Write("Later", $"{Line}\n!d cd34-2 current\n");
        Assert.Equal("current", Single(Find("2")).Text);
        Assert.Equal("two", Single(Find("ab12-2")).Text);
    }

    // AC-19: a decision-folder.json that one more entry would take over the cap is not written, and nothing is numbered.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Number_FolderFileFull_Refused_FileKept(bool joined)
    {
        DecisionFolder full = FullFolder();
        full.Write(root);
        if (joined)
        {
            new DecisionNumberFile("ab12", 0, [], new Dictionary<string, IReadOnlyCollection<int>>()).Write(root);
        }

        byte[] before = File.ReadAllBytes(FolderPath);
        Assert.InRange(before.Length, DecisionFolder.MaxFileBytes - 10, DecisionFolder.MaxFileBytes);
        string text = (joined ? OtherLine : Line) + "\n?d new\n";

        Assert.Equal(text, Save("Plan", text));

        Assert.Equal(before, File.ReadAllBytes(FolderPath));
        Assert.Contains(DecisionFolder.FileName, refused);
    }

    // As many joined folders, then earlier prefixes, as fit.
    private static DecisionFolder FullFolder()
    {
        List<(Guid Guid, string Prefix)> pairs = [];
        DecisionFolder folder = new("ab12", Own, true);
        for (int i = 1; Fits(folder with { Joined = [.. pairs, (new Guid(i, 0, 0, new byte[8]), "zz99")] }); i++)
        {
            pairs.Add((new Guid(i, 0, 0, new byte[8]), "zz99"));
        }

        folder = folder with { Joined = pairs };
        for (int i = 0; ; i++)
        {
            string prefix = "x" + DecisionFolder.Alphabet[i / 32 % 32] + DecisionFolder.Alphabet[i % 32] + "0";
            DecisionFolder more = folder with { Earlier = [.. folder.Earlier, prefix] };
            if (!Fits(more))
            {
                return folder;
            }

            folder = more;
        }
    }

    private static bool Fits(DecisionFolder folder)
    {
        try
        {
            folder.CheckSize();
            return true;
        }
        catch (DecisionFileException)
        {
            return false;
        }
    }
}
