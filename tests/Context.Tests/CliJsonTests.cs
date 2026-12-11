using System.Net;
using System.Text;
using System.Text.Json;

namespace Context.Tests;

public sealed class CliJsonTests : IDisposable
{
    private const string JsonOnly =
        "--json works only with version, todos, notes, note show, tags, find, search, current, review and item. Run 'context help'.";

    private static readonly DateOnly Today = new(2026, 10, 29);
    private static readonly DateTime Now = new(2026, 10, 29, 9, 0, 0, DateTimeKind.Utc);

    // A fixed zone one hour east of UTC, so times show a non-zero offset.
    private static readonly TimeZoneInfo Zone =
        TimeZoneInfo.CreateCustomTimeZone("Test+01", TimeSpan.FromHours(1), "Test+01", "Test+01");

    private readonly string parent;
    private readonly string root;
    private readonly string outside;
    private FakeHttpHandler http = FakeHttpHandler.Ok(CalendarFeedTests.Ics);

    public CliJsonTests()
    {
        parent = Path.Combine(Path.GetTempPath(), "context-clijson-" + Guid.NewGuid().ToString("N"));
        root = Path.Combine(parent, "Context");
        outside = Path.Combine(parent, "outside");
        Directory.CreateDirectory(outside);
    }

    public void Dispose()
    {
        if (Directory.Exists(parent))
        {
            Directory.Delete(parent, recursive: true);
        }
    }

    private sealed record Result(int Code, string Out, string Err)
    {
        public string[] ErrLines => Err.Split('\n', StringSplitOptions.RemoveEmptyEntries);
    }

    private Result Run(params string[] args)
    {
        StringWriter stdout = new StringWriter();
        StringWriter stderr = new StringWriter();
        Cli cli = new Cli(stdout, stderr, root, () => Today, () => Now, http, Zone);
        int code = cli.Run(args);
        return new Result(code, stdout.ToString(), stderr.ToString());
    }

    private void WriteNote(string name, string text)
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, name + ".md"), text);
    }

    private void WriteSealed(string name)
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, name + ".ctxs"), "{\"v\":1,\"text\":\"c2VhbGVk\"}");
    }

    // todos.json written by hand: the JSON text of each todo's text, with its due date.
    private void WriteTodos(params (string Due, string TextJson)[] todos)
    {
        Directory.CreateDirectory(root);
        string items = string.Join(',', todos.Select(t => $"{{\"text\":{t.TextJson},\"due\":\"{t.Due}\"}}"));
        File.WriteAllText(Path.Combine(root, TodoStore.FileName), $"[{items}]");
    }

    private void WriteIcs(string name, string text)
    {
        string folder = Path.Combine(root, CalendarStore.FolderName);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, name), text);
    }

    private void BreakIndex() =>
        File.WriteAllText(Path.Combine(root, TagIndex.FileName), "not a database at all, not at all, really not");

    private Dictionary<string, string> Snapshot()
    {
        if (!Directory.Exists(root))
        {
            return [];
        }

        return Directory.GetFiles(root, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(root, f), f => Convert.ToBase64String(File.ReadAllBytes(f)));
    }

    // AC-2: exactly one compact object and one \n, nothing on stderr, no control byte but the last \n.
    private static JsonElement AssertDocument(Result result, int code = Cli.ExitOk)
    {
        Assert.Equal(code, result.Code);
        Assert.EndsWith("\n", result.Out, StringComparison.Ordinal);
        string body = result.Out[..^1];
        Assert.DoesNotContain(body, c => c < 0x20 || c > 0x7E);
        using JsonDocument document = JsonDocument.Parse(body);
        Assert.Equal(JsonValueKind.Object, document.RootElement.ValueKind);
        return document.RootElement.Clone();
    }

    private static void AssertError(Result result, int code, string line)
    {
        Assert.Equal(code, result.Code);
        Assert.Equal(string.Empty, result.Out);
        Assert.Equal([line], result.ErrLines);
    }

    private void Fixture()
    {
        WriteNote("A", "# A\n#work [[B]] [[Ghost]]\n");
        WriteNote("B", "#work #home\n");
        WriteSealed("Secret");
        WriteTodos(("2026-10-28", "\"late #work\""), ("2026-10-30", "\"later\""));
    }

    // AC-1 ---------------------------------------------------------------------------------------

    [Theory]
    [InlineData("--json", "todos")]
    [InlineData("todos", "--JSON")]
    [InlineData("--Json", "todos", "--json")]
    public void Flag_AnyPositionCaseAndRepeat_TurnsOnJson(params string[] args)
    {
        Fixture();

        Result result = Run(args);

        Assert.Equal(string.Empty, result.Err);
        Assert.Equal("{\"todos\":[{\"due\":\"2026-10-28\",\"time\":null,\"text\":\"late #work\",\"note\":null},{\"due\":\"2026-10-30\",\"time\":null,\"text\":\"later\",\"note\":null}]}\n", result.Out);
    }

    [Fact]
    public void Flag_IsRemovedBeforeArgumentsAreParsed()
    {
        Fixture();

        Assert.Equal("{\"name\":\"A\",\"text\":\"# A\\n#work [[B]] [[Ghost]]\\n\"}\n", Run("note", "--json", "show", "A").Out);
        Assert.Equal("{\"tag\":\"home\",\"notes\":[\"B\"]}\n", Run("tags", "--json", "home").Out);
        AssertDocument(Run("current", "--json"));
    }

    [Fact]
    public void Flag_OnlyAnExactToken()
    {
        Fixture();

        // "--jsonx" is no flag: todos takes no arguments.
        Result result = Run("todos", "--jsonx");

        Assert.Equal(Cli.ExitUsage, result.Code);
        Assert.Equal(["todos takes no arguments. Run 'context help'."], result.ErrLines);
    }

    [Fact]
    public void Flag_Alone_IsNoCommand()
    {
        AssertError(Run("--json"), Cli.ExitUsage, "No command given. Run 'context help'.");
        Assert.False(Directory.Exists(root));
    }

    [Fact]
    public void WithoutFlag_PlainOutputIsAsBefore()
    {
        Fixture();

        Assert.Equal($"Context {AppVersion.Current}\n", Run("version").Out);
        Assert.Equal("2026-10-28\tlate #work\n2026-10-30\tlater\n", Run("todos").Out);
        Assert.Equal("A\nB\nSecret\tlocked\n", Run("notes").Out);
        Assert.Equal("# A\n#work [[B]] [[Ghost]]\n", Run("note", "show", "A").Out);
        Assert.Equal("#home\t1\n#work\t2\n", Run("tags").Out);
        Assert.Equal("A\nB\n", Run("tags", "work").Out);
        Result current = Run("current");
        Assert.Equal((0, string.Empty), (current.Code, current.Err));
        Assert.Equal(
            "Today, 2026-10-29\nAppointments\nNo appointments today. Put .ics files in "
                + Path.Combine(Path.GetFullPath(root), CalendarStore.FolderName)
                + " to see them here.\nDue\n2026-10-28\tlate #work\nLinked notes\nA\t#work\nB\t#work\n",
            current.Out);
    }

    // AC-3 ---------------------------------------------------------------------------------------

    [Theory]
    [InlineData("version")]
    [InlineData("--version")]
    public void Version_IsOneObject_AndNeverTouchesTheFolder(string command)
    {
        Result result = Run(command, "--json");

        Assert.Equal($"{{\"version\":\"{AppVersion.Current}\"}}\n", result.Out);
        Assert.Equal(string.Empty, result.Err);
        AssertDocument(result);
        Assert.False(Directory.Exists(root));
    }

    // AC-4 ---------------------------------------------------------------------------------------

    [Fact]
    public void Todos_EmptyList()
    {
        Directory.CreateDirectory(root);

        Assert.Equal("{\"todos\":[]}\n", Run("todos", "--json").Out);
    }

    [Fact]
    public void Todos_HaveNoIdOrNumber()
    {
        Fixture();

        JsonElement todo = AssertDocument(Run("todos", "--json")).GetProperty("todos")[0];

        Assert.Equal(["due", "time", "text", "note"], todo.EnumerateObject().Select(p => p.Name));
    }

    // AC-5 ---------------------------------------------------------------------------------------

    [Fact]
    public void Notes_ListsSensitiveAsLocked()
    {
        Fixture();

        Assert.Equal(
            "{\"notes\":[{\"name\":\"A\",\"locked\":false},{\"name\":\"B\",\"locked\":false},{\"name\":\"Secret\",\"locked\":true}]}\n",
            Run("notes", "--json").Out);
    }

    // 152 AC-10: --json keeps {notes:[{name,locked}]} with each subpage's full name, in List() order.
    [Fact]
    public void Notes_Subpages_FullNames()
    {
        Fixture();
        Directory.CreateDirectory(Path.Combine(root, "A"));
        File.WriteAllText(Path.Combine(root, "A", "Child.md"), "c");

        Assert.Equal(
            "{\"notes\":[{\"name\":\"A\",\"locked\":false},{\"name\":\"A/Child\",\"locked\":false},{\"name\":\"B\",\"locked\":false},{\"name\":\"Secret\",\"locked\":true}]}\n",
            Run("notes", "--json").Out);
        Result shown = Run("note", "show", "a/child", "--json");
        Assert.Equal("{\"name\":\"A/Child\",\"text\":\"c\"}\n", shown.Out);
    }

    // AC-6 ---------------------------------------------------------------------------------------

    [Fact]
    public void NoteShow_StoredNameAndCleanedText_NoNewlineAdded()
    {
        WriteNote("Plan", "line1\r\n\tline2");

        Result result = Run("note", "show", "plan.md", "--json");

        Assert.Equal("{\"name\":\"Plan\",\"text\":\"line1\\n    line2\"}\n", result.Out);
        AssertDocument(result);
    }

    [Fact]
    public void NoteShow_MissingOrSensitive_IsThePlainError()
    {
        Fixture();

        AssertError(Run("note", "show", "Nope", "--json"), 1, "No note named Nope.");
        AssertError(Run("note", "show", "secret", "--json"), 1, Cli.SensitiveText("Secret"));
    }

    // AC-7 ---------------------------------------------------------------------------------------

    [Fact]
    public void Tags_AllTagsRaw()
    {
        Fixture();
        WriteNote("C", "#[two words]\n");

        Assert.Equal(
            "{\"tags\":[{\"tag\":\"home\",\"count\":1},{\"tag\":\"two words\",\"count\":1},{\"tag\":\"work\",\"count\":2}]}\n",
            Run("tags", "--json").Out);
    }

    [Theory]
    [InlineData("#work")]
    [InlineData("Work")]
    public void Tags_OneTag_NormalisedWithNotes(string tag)
    {
        Fixture();

        Assert.Equal("{\"tag\":\"work\",\"notes\":[\"A\",\"B\"]}\n", Run("tags", tag, "--json").Out);
    }

    [Fact]
    public void Tags_UnknownTag_EmptyNotes_ExitZero()
    {
        Fixture();

        Result result = Run("tags", "nope", "--json");

        Assert.Equal((0, string.Empty), (result.Code, result.Err));
        Assert.Equal("{\"tag\":\"nope\",\"notes\":[]}\n", result.Out);
    }

    // AC-9 ---------------------------------------------------------------------------------------

    [Fact]
    public void Current_FullDocument()
    {
        Fixture();
        WriteIcs(
            "work.ics",
            "BEGIN:VCALENDAR\r\n"
                + "BEGIN:VEVENT\r\nDTSTART;VALUE=DATE:20261029\r\nEND:VEVENT\r\n"
                + "BEGIN:VEVENT\r\nSUMMARY:Review\r\nLOCATION:Room 1\r\nDTSTART:20261029T100000Z\r\nDTEND:20261029T110000Z\r\nEND:VEVENT\r\n"
                + "END:VCALENDAR\r\n");
        WriteTodos(("2026-10-28", "\"late #work\""), ("2026-10-29", "\"now\""), ("2026-10-30", "\"later\""));

        Result result = Run("current", "--json");

        Assert.Equal((0, string.Empty), (result.Code, result.Err));
        Assert.Equal(
            "{\"today\":\"2026-10-29\",\"appointments\":["
                + "{\"start\":\"2026-10-29T00:00:00\\u002B01:00\",\"end\":\"2026-10-30T00:00:00\\u002B01:00\",\"allDay\":true,\"title\":\"\",\"location\":null,\"related\":[]},"
                + "{\"start\":\"2026-10-29T11:00:00\\u002B01:00\",\"end\":\"2026-10-29T12:00:00\\u002B01:00\",\"allDay\":false,\"title\":\"Review\",\"location\":\"Room 1\",\"related\":[]}],"
                + "\"calendar\":{\"status\":\"notConfigured\",\"cachedAt\":null,\"unreadableFiles\":[]},"
                + "\"due\":[{\"due\":\"2026-10-28\",\"text\":\"late #work\",\"overdue\":true},{\"due\":\"2026-10-29\",\"text\":\"now\",\"overdue\":false}],"
                + "\"linkedNotes\":[{\"name\":\"A\",\"tags\":[\"work\"]},{\"name\":\"B\",\"tags\":[\"work\"]}],\"times\":null}\n",
            result.Out);
        AssertDocument(result);
    }

    [Fact]
    public void Current_Empty_HasNoHintTexts()
    {
        Directory.CreateDirectory(root);

        Result result = Run("current", "--json");

        Assert.Equal((0, string.Empty), (result.Code, result.Err));
        Assert.Equal(
            "{\"today\":\"2026-10-29\",\"appointments\":[],"
                + "\"calendar\":{\"status\":\"notConfigured\",\"cachedAt\":null,\"unreadableFiles\":[]},\"due\":[],\"linkedNotes\":[],\"times\":null}\n",
            result.Out);
    }

    [Fact]
    public void Current_FreshFeed_HasCachedAtInTheZone()
    {
        new CalendarLink(Directory.CreateDirectory(root).FullName).Set(FakeHttpHandler.Link);

        Result result = Run("current", "--json");

        JsonElement document = AssertDocument(result);
        Assert.Equal(string.Empty, result.Err);
        Assert.Equal(
            "{\"status\":\"fresh\",\"cachedAt\":\"2026-10-29T10:00:00\\u002B01:00\",\"unreadableFiles\":[]}",
            document.GetProperty("calendar").GetRawText());
        Assert.Equal("Standup", document.GetProperty("appointments")[0].GetProperty("title").GetString());
        Assert.Equal("2026-10-29T10:00:00+01:00", document.GetProperty("calendar").GetProperty("cachedAt").GetString());
        Assert.Equal("2026-10-29T09:00:00+01:00", document.GetProperty("appointments")[0].GetProperty("start").GetString());
        Assert.DoesNotContain(FakeHttpHandler.PathToken, result.Out, StringComparison.Ordinal);
        Assert.DoesNotContain(FakeHttpHandler.QueryToken, result.Out, StringComparison.Ordinal);
    }

    [Fact]
    public void Current_StaleFeed_StatusAndCacheTime_NoOfflineText()
    {
        new CalendarLink(Directory.CreateDirectory(root).FullName).Set(FakeHttpHandler.Link);
        string cache = Path.Combine(root, CalendarFeed.CacheFileName);
        File.WriteAllText(cache, CalendarFeedTests.Ics);
        File.SetLastWriteTimeUtc(cache, new DateTime(2026, 10, 28, 17, 45, 0, DateTimeKind.Utc));
        http = FakeHttpHandler.Throw();

        Result result = Run("current", "--json");

        JsonElement document = AssertDocument(result);
        Assert.Equal(string.Empty, result.Err);
        Assert.Equal(
            "{\"status\":\"stale\",\"cachedAt\":\"2026-10-28T18:45:00\\u002B01:00\",\"unreadableFiles\":[]}",
            document.GetProperty("calendar").GetRawText());
        Assert.DoesNotContain("offline", result.Out, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("network", result.Out, StringComparison.OrdinalIgnoreCase);
    }

    // AC-10 --------------------------------------------------------------------------------------

    [Fact]
    public void Current_Problems_StillOneDocument_SameStderrAndExit()
    {
        WriteIcs("bad.ics", "not a calendar");
        new CalendarLink(Directory.CreateDirectory(root).FullName).Set(FakeHttpHandler.Link);
        http = FakeHttpHandler.Status(HttpStatusCode.InternalServerError);
        File.WriteAllText(Path.Combine(root, TodoStore.FileName), "{ bad");

        Result result = Run("current", "--json");

        JsonElement document = AssertDocument(result, Cli.ExitError);
        Assert.Equal(
            ["Can't read calendar/bad.ics", "Can't download the Exchange calendar (HTTP 500).", "Can't read todos.json."],
            result.ErrLines);
        Assert.Equal(
            "{\"status\":\"failed\",\"cachedAt\":null,\"unreadableFiles\":[\"bad.ics\"]}",
            document.GetProperty("calendar").GetRawText());
        Assert.Equal(JsonValueKind.Null, document.GetProperty("due").ValueKind);
        Assert.Equal(JsonValueKind.Null, document.GetProperty("linkedNotes").ValueKind);
        Assert.DoesNotContain(FakeHttpHandler.PathToken, result.Out + result.Err, StringComparison.Ordinal);
        Assert.DoesNotContain(FakeHttpHandler.QueryToken, result.Out + result.Err, StringComparison.Ordinal);
        Assert.DoesNotContain("HTTP 500", result.Out, StringComparison.Ordinal);
    }

    [Fact]
    public void Current_BadContextDb_LinkedNotesNull()
    {
        WriteNote("Plan", "#work");
        WriteTodos(("2026-10-29", "\"x #work\""));
        BreakIndex();

        Result result = Run("current", "--json");

        JsonElement document = AssertDocument(result, Cli.ExitError);
        Assert.Equal(["Can't read context.db."], result.ErrLines);
        Assert.Equal(
            "[{\"due\":\"2026-10-29\",\"text\":\"x #work\",\"overdue\":false}]",
            document.GetProperty("due").GetRawText());
        Assert.Equal(JsonValueKind.Null, document.GetProperty("linkedNotes").ValueKind);
    }

    [Fact]
    public void Current_BadContextDb_NothingDue_IsLikePlain()
    {
        Directory.CreateDirectory(root);
        BreakIndex();

        Result plain = Run("current");
        Result result = Run("current", "--json");

        Assert.Equal((plain.Code, plain.Err), (result.Code, result.Err));
        Assert.EndsWith("\"due\":[],\"linkedNotes\":[],\"times\":null}\n", result.Out, StringComparison.Ordinal);
    }

    // 160 AC-7: each current appointment has related:[{name,tags,words}], tags raw without #.
    [Fact]
    public void Current_Related_Shape()
    {
        Fixture();
        WriteNote("Home Office", "#[home office] #work\n");
        WriteIcs(
            "work.ics",
            "BEGIN:VCALENDAR\r\n"
                + "BEGIN:VEVENT\r\nSUMMARY:Work from home office\r\nDTSTART:20261029T100000Z\r\nDTEND:20261029T110000Z\r\nEND:VEVENT\r\n"
                + "END:VCALENDAR\r\n");

        Result result = Run("current", "--json");

        JsonElement document = AssertDocument(result);
        Assert.Equal(string.Empty, result.Err);
        Assert.Equal(
            "[{\"name\":\"Home Office\",\"tags\":[\"home office\",\"work\"],\"words\":[\"home\",\"office\"]},"
                + "{\"name\":\"B\",\"tags\":[\"home\",\"work\"],\"words\":[]},"
                + "{\"name\":\"A\",\"tags\":[\"work\"],\"words\":[]}]",
            document.GetProperty("appointments")[0].GetProperty("related").GetRawText());
    }

    // 160 AC-7: a bad context.db makes related null, with one stderr line, also when nothing is due.
    [Fact]
    public void Current_BadContextDb_RelatedNull()
    {
        WriteIcs(
            "work.ics",
            "BEGIN:VCALENDAR\r\nBEGIN:VEVENT\r\nSUMMARY:Plan\r\nDTSTART:20261029T100000Z\r\nDTEND:20261029T110000Z\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n");
        WriteNote("Plan", "#plan");
        BreakIndex();

        Result nothingDue = Run("current", "--json");

        JsonElement document = AssertDocument(nothingDue, Cli.ExitError);
        Assert.Equal(["Can't read context.db."], nothingDue.ErrLines);
        Assert.Equal(JsonValueKind.Null, document.GetProperty("appointments")[0].GetProperty("related").ValueKind);
        Assert.Equal("[]", document.GetProperty("linkedNotes").GetRawText());

        WriteTodos(("2026-10-29", "\"x #plan\""));
        Result due = Run("current", "--json");

        document = AssertDocument(due, Cli.ExitError);
        Assert.Equal(["Can't read context.db."], due.ErrLines);
        Assert.Equal(JsonValueKind.Null, document.GetProperty("appointments")[0].GetProperty("related").ValueKind);
        Assert.Equal(JsonValueKind.Null, document.GetProperty("linkedNotes").ValueKind);
    }

    // AC-11 --------------------------------------------------------------------------------------

    public static TheoryData<string[], int, string> Errors() => new()
    {
        { ["todos", "x", "--json"], Cli.ExitUsage, "todos takes no arguments. Run 'context help'." },
        { ["notes", "x", "--json"], Cli.ExitUsage, "notes takes no arguments. Run 'context help'." },
        { ["current", "x", "--json"], Cli.ExitUsage, "current takes no arguments. Run 'context help'." },
        { ["note", "--json"], Cli.ExitUsage, "Type: context note show <name>. Run 'context help'." },
        { ["nope", "--json"], Cli.ExitUsage, "Unknown command: nope. Run 'context help'." },
        { ["note", "show", "Nope", "--json"], Cli.ExitError, "No note named Nope." },
        { ["note", "show", "Secret", "--json"], Cli.ExitError, Cli.SensitiveText("Secret") },
    };

    [Theory]
    [MemberData(nameof(Errors))]
    public void ReadErrors_AreThePlainLine_StdoutEmpty(string[] args, int code, string line)
    {
        Fixture();

        string[] plain = [.. args.Where(a => a != "--json")];
        Result before = Run(plain);
        Result result = Run(args);

        AssertError(result, code, line);
        Assert.Equal((before.Code, before.Err), (result.Code, result.Err));
    }

    [Fact]
    public void UnreadableData_IsThePlainLine_StdoutEmpty()
    {
        Fixture();
        File.WriteAllText(Path.Combine(root, TodoStore.FileName), "{ bad");
        BreakIndex();

        AssertError(Run("todos", "--json"), 1, "Can't read todos.json.");
        AssertError(Run("tags", "--json"), 1, "Can't read context.db.");
        AssertError(Run("tags", "work", "--json"), 1, "Can't read context.db.");
    }

    // AC-12 --------------------------------------------------------------------------------------

    public static TheoryData<string[]> NotJson() => new()
    {
        { ["help", "--json"] },
        { ["--help", "--json"] },
        { ["--json", "-h"] },
        { ["capture", "hello", "--json"] },
        { ["todo", "add", "today", "x", "--json"] },
        { ["todo", "done", "late", "--json"] },
        { ["todo", "--json"] },
        { ["import", "x.md", "--json"] },
        { ["export", "A", "out.md", "--json"] },
    };

    [Theory]
    [MemberData(nameof(NotJson))]
    public void HelpAndWriteCommands_AreAUsageError_NoFolderCreated(string[] args)
    {
        AssertError(Run(args), Cli.ExitUsage, JsonOnly);
        Assert.False(Directory.Exists(root));
    }

    [Theory]
    [MemberData(nameof(NotJson))]
    public void HelpAndWriteCommands_WriteNothing(string[] args)
    {
        Fixture();
        string source = Path.Combine(outside, "Idea.md");
        File.WriteAllText(source, "# Idea\n");
        string target = Path.Combine(outside, "out.md");
        string[] withPaths = [.. args.Select(a => a == "x.md" ? source : a == "out.md" ? target : a)];
        Dictionary<string, string> before = Snapshot();

        AssertError(Run(withPaths), Cli.ExitUsage, JsonOnly);

        Assert.Equal(before, Snapshot());
        Assert.False(File.Exists(target));
    }

    // AC-13 --------------------------------------------------------------------------------------

    [Fact]
    public void Todos_HostileText_ParsesBackToTheCleanedValue()
    {
        string raw = "a\u0001b \"q\" back\\slash <b>&amp; é中\nnext\u0085end\u007f";
        WriteTodos(("2026-10-29", JsonSerializer.Serialize(raw)));

        JsonElement document = AssertDocument(Run("todos", "--json"));

        string expected = SafeText.Clean(raw).Replace('\n', ' ');
        Assert.Equal(expected, document.GetProperty("todos")[0].GetProperty("text").GetString());
        Assert.Contains('�', expected);
    }

    [Fact]
    public void NoteShow_HostileText_KeepsLineBreaks()
    {
        string raw = "# T\n\u001b[31mred\u001b[0m \"q\" \\ <script> ü\r\nend";
        WriteNote("T", raw);

        Result result = Run("note", "show", "T", "--json");

        JsonElement document = AssertDocument(result);
        Assert.Equal(SafeText.Clean(raw), document.GetProperty("text").GetString());
        Assert.DoesNotContain("<", result.Out, StringComparison.Ordinal);
    }

    [Fact]
    public void NonAsciiNoteName_ParsesBack()
    {
        string name = "Café & Co's 日本";
        WriteNote(name, $"#work [[{name}]]");
        WriteTodos(("2026-10-29", "\"x #work\""));

        string[] outputs = [Run("notes", "--json").Out, Run("current", "--json").Out, Run("tags", "work", "--json").Out];

        Assert.Equal(name, AssertDocument(new Result(0, outputs[0], string.Empty)).GetProperty("notes")[0].GetProperty("name").GetString());
        Assert.Equal(name, AssertDocument(new Result(0, outputs[1], string.Empty)).GetProperty("linkedNotes")[0].GetProperty("name").GetString());
        Assert.Equal(name, AssertDocument(new Result(0, outputs[2], string.Empty)).GetProperty("notes")[0].GetString());
    }

    // 173 AC-4: the refusal names exactly the JSON commands that are left.
    [Fact]
    public void WriteCommand_JsonRefusal_NamesTheKeptCommands()
    {
        AssertError(
            Run("capture", "x", "--json"),
            Cli.ExitUsage,
            "--json works only with version, todos, notes, note show, tags, find, search, current, review and item. Run 'context help'.");
        Assert.False(Directory.Exists(root));
    }

    // AC-14 --------------------------------------------------------------------------------------

    [Fact]
    public void Help_MentionsJsonAndItsCommands()
    {
        string help = Run("help").Out;

        string line = Assert.Single(help.Split('\n'), l => l.Contains("--json", StringComparison.Ordinal));
        Assert.StartsWith("context ", line, StringComparison.Ordinal);
        foreach (string command in new[] { "version", "todos", "notes", "note show", "tags", "current" })
        {
            Assert.Contains(command, line, StringComparison.Ordinal);
        }
    }

    // AC-15 --------------------------------------------------------------------------------------

    private static string RepoFile(string name)
    {
        DirectoryInfo? dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Context.slnx")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        return Path.Combine(dir.FullName, name);
    }

    [Fact]
    public void Readme_HasPowerShellExamples_ForReadCommandsOnly()
    {
        string readme = File.ReadAllText(RepoFile("README.md"), Encoding.UTF8);

        foreach (string command in new[] { "todos", "notes", "current" })
        {
            Assert.Contains($"context {command} --json | ConvertFrom-Json", readme, StringComparison.Ordinal);
        }

        string[] reads = ["version", "todos", "notes", "note show", "tags", "find", "current", "review", "item"];
        string[] jsonLines = [.. readme.Split('\n').Where(l => l.Contains("--json", StringComparison.Ordinal) && l.Contains("context ", StringComparison.Ordinal))];
        Assert.NotEmpty(jsonLines);
        foreach (string line in jsonLines)
        {
            int at = line.IndexOf("context ", StringComparison.Ordinal);
            string after = line[(at + "context ".Length)..];
            Assert.Contains(reads, r => after.StartsWith(r, StringComparison.Ordinal));
        }
    }

    // 332 AC-3: find --json lists a page by one part of its comma-separated affiliation.
    [Fact]
    public void Find_AffiliationListPart_InNotes()
    {
        WriteNote("Anna", "affiliation:: [[ACME]], Beta GmbH");

        Result result = Run("find", "--json", "affiliation", "Beta", "GmbH");

        AssertDocument(result);
        Assert.Equal("{\"key\":\"affiliation\",\"value\":\"Beta GmbH\",\"notes\":[\"Anna\"]}\n", result.Out);
    }

    // 157 AC-8: find pins its field names and order; no match gives an empty array; a bad index is the error line.
    [Fact]
    public void Find_FieldsInOrder()
    {
        WriteNote("b", "affiliation:: [[ACME]]");
        WriteNote("A", "Affiliation:: acme");
        WriteNote("C", "affiliation:: Other");

        Result result = Run("find", "--json", "AFFILIATION", "ACME");

        AssertDocument(result);
        Assert.Equal("{\"key\":\"affiliation\",\"value\":\"ACME\",\"notes\":[\"A\",\"b\"]}\n", result.Out);
        Assert.Equal(
            "{\"key\":\"role\",\"value\":\"Head \\u002B Co\",\"notes\":[]}\n",
            Run("find", "role", "Head", "+", "Co", "--json").Out);

        BreakIndex();
        AssertError(Run("find", "role", "x", "--json"), 1, "Can't read context.db.");
    }

    // 170 AC-9: search pins its field names and order; no hit gives an empty array; a bad index is the error line.
    [Fact]
    public void Search_FieldsInOrder()
    {
        WriteNote("b", "# b\nthe Budget 2027 & more\nbudget again");
        WriteNote("A", "budget");
        WriteNote("C", "nothing here");

        Result result = Run("search", "--json", "budget");

        AssertDocument(result);
        Assert.Equal(
            "{\"query\":\"budget\",\"results\":[{\"note\":\"A\",\"line\":1,\"text\":\"budget\"},"
                + "{\"note\":\"b\",\"line\":2,\"text\":\"the Budget 2027 \\u0026 more\"}],\"times\":[]}\n",
            result.Out);
        Assert.Equal("{\"query\":\"zzz top\",\"results\":[],\"times\":[]}\n", Run("search", "zzz", "top", "--json").Out);

        BreakIndex();
        AssertError(Run("search", "budget", "--json"), 1, "Can't read context.db.");
    }

    // 379 AC-10: --json always has times:[{date,workItem,names,minutes,open}], workItem null without one, from Times'
    // folder passed into Cli; --times changes nothing there.
    [Fact]
    public void Search_Times_FieldsInOrder()
    {
        WriteNote("A", "fix #1234 and review");
        string times = Path.Combine(parent, "Times");
        Directory.CreateDirectory(times);
        File.WriteAllText(Path.Combine(times, "2026-10-05.json"), "{\"entries\":["
            + "{\"kind\":\"checkpoint\",\"time\":\"08:00\",\"name\":\"Work\",\"workItem\":1234},"
            + "{\"kind\":\"checkpoint\",\"time\":\"09:30\",\"name\":\"Review\"},"
            + "{\"kind\":\"checkpoint\",\"time\":\"10:00\",\"name\":\"Late review\",\"workItem\":7}]}");

        StringWriter stdout = new StringWriter();
        StringWriter stderr = new StringWriter();
        int code = new Cli(stdout, stderr, root, () => Today, () => Now, http, Zone, times)
            .Run(["search", "--json", "--times", "review"]);

        Assert.Equal(0, code);
        Assert.Equal(string.Empty, stderr.ToString());
        Assert.Equal(
            "{\"query\":\"review\",\"results\":[{\"note\":\"A\",\"line\":1,\"text\":\"fix #1234 and review\"}],"
                + "\"times\":[{\"date\":\"2026-10-05\",\"workItem\":null,\"names\":[\"Review\"],\"minutes\":30,\"open\":false},"
                + "{\"date\":\"2026-10-05\",\"workItem\":7,\"names\":[\"Late review\"],\"minutes\":0,\"open\":true}]}\n",
            stdout.ToString());
    }

    // 169 AC-6: review pins its field names and order; a multi-day event once per day it touches.
    [Fact]
    public void Review_FieldsInOrder()
    {
        WriteNote("Plan", "# Plan\n");
        File.SetLastWriteTimeUtc(Path.Combine(root, "Plan.md"), new DateTime(2026, 10, 28, 13, 5, 0, DateTimeKind.Utc));
        File.WriteAllText(Path.Combine(root, TodoStore.FileName), "["
            + "{\"text\":\"Sent\",\"due\":\"2026-10-20\",\"created\":\"2026-10-01T00:00:00Z\",\"done\":\"2026-10-27T10:00:00Z\"},"
            + "{\"text\":\"Late\",\"due\":\"2026-10-25\",\"created\":\"2026-10-01T00:00:00Z\"}]");
        WriteDoneLog("# done\n- 2026-10-27 Sent (due 2026-10-20)\n- 2026-10-28 Called\n");
        WriteIcs("a.ics", "BEGIN:VCALENDAR\r\nBEGIN:VEVENT\r\nSUMMARY:Trip\r\nDTSTART:20261031T200000\r\n"
            + "DTEND:20261102T100000\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n");

        Result result = Run("review", "--json");

        AssertDocument(result);
        Assert.Equal(string.Empty, result.Err);
        string trip = "{\"start\":\"2026-10-31T20:00:00\\u002B01:00\",\"end\":\"2026-11-02T10:00:00\\u002B01:00\","
            + "\"allDay\":false,\"title\":\"Trip\",\"location\":null}";
        Assert.Equal(
            "{\"from\":\"2026-10-23\",\"to\":\"2026-10-29\","
            + "\"changedNotes\":[{\"name\":\"Plan\",\"modified\":\"2026-10-28T14:05:00\\u002B01:00\"}],"
            + "\"doneTodos\":[{\"due\":null,\"done\":\"2026-10-28\",\"text\":\"Called\"},"
            + "{\"due\":\"2026-10-20\",\"done\":\"2026-10-27\",\"text\":\"Sent\"}],"
            + "\"overdue\":[{\"due\":\"2026-10-25\",\"text\":\"Late\"}],"
            + $"\"appointments\":[{trip},{trip},{trip}],"
            + "\"calendar\":{\"status\":\"notConfigured\",\"cachedAt\":null,\"unreadableFiles\":[]}}\n",
            result.Out);
    }

    // 169 AC-6, job 293 AC-12: overdue is null when todos.json can't be read; doneTodos still comes from the log.
    [Fact]
    public void Review_UnreadableTodos_OverdueNull_DoneFilled()
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, TodoStore.FileName), "{ bad");
        WriteDoneLog("# done\n- 2026-10-29 Shipped\n");
        WriteIcs("bad.ics", "not a calendar");

        Result result = Run("review", "--json");

        JsonElement doc = AssertDocument(result, Cli.ExitError);
        Assert.Equal(["Can't read calendar/bad.ics", "Can't read todos.json."], result.ErrLines);
        JsonElement done = Assert.Single(doc.GetProperty("doneTodos").EnumerateArray());
        Assert.Equal("Shipped", done.GetProperty("text").GetString());
        Assert.Equal(JsonValueKind.Null, done.GetProperty("due").ValueKind);
        Assert.Equal(JsonValueKind.Null, doc.GetProperty("overdue").ValueKind);
        Assert.Equal(JsonValueKind.Array, doc.GetProperty("changedNotes").ValueKind);
        Assert.Equal("bad.ics", doc.GetProperty("calendar").GetProperty("unreadableFiles")[0].GetString());
        Assert.False(File.Exists(Path.Combine(root, TagIndex.FileName)));
    }

    // Job 293 AC-12: no entries in the week give doneTodos [] and exit 0.
    [Fact]
    public void Review_NoDoneEntries_EmptyArray()
    {
        WriteDoneLog("# done\n- 2026-10-01 Long ago\n");

        Result result = Run("review", "--json");

        JsonElement doc = AssertDocument(result);
        Assert.Equal(string.Empty, result.Err);
        Assert.Equal(0, doc.GetProperty("doneTodos").GetArrayLength());
    }

    // Job 293 AC-12: an unreadable done.md makes doneTodos null, prints the stderr line and exits 1.
    [Fact]
    public void Review_UnreadableDoneLog_Null()
    {
        Directory.CreateDirectory(root);
        using (FileStream big = File.Create(Path.Combine(root, "done.md")))
        {
            big.SetLength(NoteStore.MaxNoteBytes + 1);
        }

        Result result = Run("review", "--json");

        JsonElement doc = AssertDocument(result, Cli.ExitError);
        // 329 AC-10, 602 AC-7: the over-cap done log is also a note both todo marker conversions could not read.
        Assert.Equal(
            ["Can't convert the todos in done.", "Can't convert the todos in done.", "Can't read the done log."],
            result.ErrLines);
        Assert.Equal(JsonValueKind.Null, doc.GetProperty("doneTodos").ValueKind);
        Assert.Equal(JsonValueKind.Array, doc.GetProperty("overdue").ValueKind);
    }

    // done.md with a last-write time before every review window, so it is no changed note.
    private void WriteDoneLog(string text)
    {
        WriteNote(DoneLog.NoteName, text);
        File.SetLastWriteTimeUtc(Path.Combine(root, "done.md"), new DateTime(2026, 9, 1, 8, 0, 0, DateTimeKind.Utc));
    }

    // 361 AC-8: `item --json` lists an archived done todo as a done todo; a bad archive adds the stderr line, exit 1.
    [Fact]
    public void Item_Json_ArchivedTodos()
    {
        Directory.CreateDirectory(root);
        TodoArchiveFile.Write(
            Path.Combine(root, TodoStore.FileName),
            TodoArchiveFile.Entry(
                Guid.NewGuid(), "recent #1234", new DateOnly(2026, 10, 20), new DateTime(2026, 10, 1, 8, 0, 0, DateTimeKind.Utc),
                new DateTime(2026, 10, 27, 12, 0, 0, DateTimeKind.Utc)));
        TodoArchiveFile.Write(
            Path.Combine(root, TodoStore.ArchiveFileName),
            TodoArchiveFile.Entry(
                Guid.NewGuid(), "archived #1234", new DateOnly(2026, 8, 30), new DateTime(2026, 8, 1, 8, 0, 0, DateTimeKind.Utc),
                new DateTime(2026, 9, 1, 12, 0, 0, DateTimeKind.Utc)),
            TodoArchiveFile.Entry(
                Guid.NewGuid(), "archived #99", new DateOnly(2026, 8, 30), new DateTime(2026, 8, 1, 8, 0, 0, DateTimeKind.Utc),
                new DateTime(2026, 9, 1, 12, 0, 0, DateTimeKind.Utc)));

        Result result = Run("item", "1234", "--json");

        Assert.Equal((0, string.Empty), (result.Code, result.Err));
        using (JsonDocument document = JsonDocument.Parse(result.Out))
        {
            Assert.Equal(
                "[{\"due\":\"2026-10-20\",\"time\":null,\"text\":\"recent #1234\",\"done\":\"2026-10-27\"},"
                + "{\"due\":\"2026-08-30\",\"time\":null,\"text\":\"archived #1234\",\"done\":\"2026-09-01\"}]",
                document.RootElement.GetProperty("todos").GetRawText());
        }

        File.WriteAllText(Path.Combine(root, TodoStore.ArchiveFileName), "[{ broken");

        Result bad = Run("--json", "item", "1234");

        Assert.Equal((1, "Can't read todos-archive.json.\n"), (bad.Code, bad.Err));
        using JsonDocument partial = JsonDocument.Parse(bad.Out);
        Assert.Equal(
            ["recent #1234"],
            partial.RootElement.GetProperty("todos").EnumerateArray().Select(t => t.GetProperty("text").GetString()));
    }
}
